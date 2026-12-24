using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

// Negative evidence only. The absence of a marker does not establish a private path.
internal static class ActionPaths
{
    static readonly HashSet<string> managedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "OneDrive", "Dropbox", "Google Drive", "GoogleDrive", "iCloud Drive", "iCloudDrive",
        "Box", "Box Sync", "SynologyDrive", "Synology Drive", "Nextcloud", "Sync", "동기화",
        "Backup", "Backups", "WindowsImageBackup", "FileHistory", "백업", "Shared", "공유"
    };

    static IEnumerable<string> ExcludedRoots()
    {
        foreach (string name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            string value = Environment.GetEnvironmentVariable(name);
            if (!String.IsNullOrEmpty(value)) yield return value;
        }

        // Read the local server's persisted share paths only. Never connect to a share.
        using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Shares"))
        {
            if (key == null) throw new IOException("로컬 공유 설정을 확인할 수 없습니다.");
            foreach (string name in key.GetValueNames())
            {
                var fields = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string[];
                if (fields == null) throw new IOException("공유 형식을 확인할 수 없습니다.");
                bool found = false;
                foreach (string field in fields)
                {
                    if (!field.StartsWith("Path=", StringComparison.OrdinalIgnoreCase)) continue;
                    found = true;
                    yield return field.Substring(5);
                }
                if (!found) throw new IOException("공유 경로를 확인할 수 없습니다.");
            }
        }
    }

    static bool UnderRoot(string path, string root)
    {
        // An invalid exclusion is never silently discarded.
        if (!Targets.LocalRoot(root) || root.IndexOf(':', 2) >= 0) return true;
        root = Path.GetFullPath(root).TrimEnd('\\');
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
    }

    static bool ManagedAttributes(FileAttributes attributes)
    {
        // RECALL_ON_OPEN, PINNED, UNPINNED and RECALL_ON_DATA_ACCESS on Windows.
        const FileAttributes cloud = (FileAttributes)(0x40000 | 0x80000 | 0x100000 | 0x400000);
        return (attributes & (cloud | FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0;
    }

    // Fixed names only. Do not enumerate siblings, read configuration or follow a marker.
    static readonly string[] rootMarkers = {
        ".stfolder", ".stignore", ".stversions", ".dropbox", ".dropbox.cache",
        ".sync", ".syncignore", ".duplicacy", "kopia.repository"
    };

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFileAttributes(string path);

    static bool HasEntry(string directory, string name)
    {
        uint attributes = GetFileAttributes(SkillScan.Extended(Path.Combine(directory, name)));
        if (attributes != UInt32.MaxValue) return true;
        int error = Marshal.GetLastWin32Error();
        if (error == 2) return false; // Only ERROR_FILE_NOT_FOUND means an absent marker.
        throw new System.ComponentModel.Win32Exception(error);
    }

    static bool HasManagedMarker(string directory)
    {
        foreach (string marker in rootMarkers)
            if (HasEntry(directory, marker)) return true;
        // A restic-like layout is a reason to exclude, not proof of a provider.
        return HasEntry(directory, "config") && HasEntry(directory, "snapshots") &&
            HasEntry(directory, "index") && HasEntry(directory, "data");
    }

    // The persisted SMB key omits temporary shares. Ask only about the local
    // ancestors of this candidate, never a remote server or the share contents.
    static bool HasLocalShare(string path)
    {
        var filter = new StringBuilder();
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(path)); dir != null; dir = dir.Parent)
        {
            if (dir.FullName.Contains("\"") || filter.Length > 16000) return true;
            if (filter.Length != 0) filter.Append(" OR ");
            filter.Append("Path=\"").Append(dir.FullName.Replace("\\", "\\\\")).Append("\"");
        }
        object service = null, results = null;
        try
        {
            service = Marshal.BindToMoniker(@"winmgmts:\\.\root\cimv2");
            string query = "SELECT Path FROM Win32_Share WHERE (Type=0 OR Type=1073741824) AND (" + filter + ")";
            results = service.GetType().InvokeMember("ExecQuery", BindingFlags.InvokeMethod,
                null, service, new object[] { query });
            return (int)results.GetType().InvokeMember("Count", BindingFlags.GetProperty,
                null, results, null) != 0;
        }
        catch (Exception e) when (e is COMException || e is TargetInvocationException ||
            e is MissingMemberException || e is InvalidCastException) { return true; }
        finally
        {
            if (results != null) Marshal.ReleaseComObject(results);
            if (service != null) Marshal.ReleaseComObject(service);
        }
    }

    // Called with a normalized local path. The caller treats lookup failures as exclusions.
    internal static bool Excluded(string path)
    {
        foreach (string root in ExcludedRoots())
            if (UnderRoot(path, root)) return true;
        string current = Path.GetPathRoot(path);
        foreach (string component in path.Substring(current.Length).Split('\\'))
        {
            // Check the containing directory, including ancestors above the approved root.
            if (HasManagedMarker(current)) return true;
            if (managedFolders.Contains(component) ||
                component.StartsWith("OneDrive - ", StringComparison.OrdinalIgnoreCase) ||
                component.StartsWith("Dropbox (", StringComparison.OrdinalIgnoreCase)) return true;
            current = Path.Combine(current, component);
            if (ManagedAttributes(File.GetAttributes(SkillScan.Extended(current)))) return true;
        }
        return HasLocalShare(path);
    }
}
