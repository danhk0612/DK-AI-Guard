using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

public sealed class VaultItem
{
    public string Id { get; internal set; }
    public string OriginalPath { get; internal set; }
    public string Sha256 { get; internal set; }
    public string Reason { get; internal set; }
    public string RuleVersion { get; internal set; }
    public DateTime CreatedUtc { get; internal set; }
    public DateTime? OriginalCreatedUtc { get; internal set; }
    public DateTime? OriginalAccessUtc { get; internal set; }
    public DateTime? OriginalModifiedUtc { get; internal set; }
    public FileAttributes? OriginalAttributes { get; internal set; }
    public int StreamCount { get; internal set; }
    public int StreamBytes { get; internal set; }
    public long Size { get; internal set; }
    public string State { get; internal set; }
    public bool NeedsRecovery { get; internal set; }
    internal Vault.FileIdentity TrialIdentity;
    internal bool SealedTrial;
    public bool IsTrial { get; internal set; }
    public bool IsSeparated { get; internal set; }
    public bool HeldMissing { get; internal set; }
    public DateTime? ExpiresUtc { get; internal set; }
}

// User files remain copy-only. Separation is limited to generated trial files.
public sealed partial class Vault
{
    const int MaxBytes = 4 * 1024 * 1024;
    readonly string root;
    readonly SecurityIdentifier owner;

    public Vault(string root)
    {
        this.root = Local(root);
        using (var user = WindowsIdentity.GetCurrent()) owner = user.User;
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.SetOwner(owner);
        acl.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        using (new DirectoryLock(Path.GetDirectoryName(this.root)))
            Directory.CreateDirectory(this.root, acl);
        using (LockVault()) { }
    }

    DirectoryLock LockVault()
    {
        var guard = new DirectoryLock(root);
        try
        {
            var acl = Directory.GetAccessControl(root);
            if (!acl.AreAccessRulesProtected || !owner.Equals(acl.GetOwner(typeof(SecurityIdentifier))) ||
                acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                    .Any(a => !owner.Equals(a.IdentityReference)))
                throw new UnauthorizedAccessException("보호 저장소의 소유자와 전용 권한을 확인하세요.");
            return guard;
        }
        catch { guard.Dispose(); throw; }
    }

    static string Local(string path)
    {
        if (!Targets.LocalRoot(path) || path.IndexOf(':', 2) >= 0)
            throw new IOException("로컬 절대 경로만 사용할 수 있습니다.");
        path = Path.GetFullPath(path).TrimEnd('\\');
        if (path.Length < 4 || new DriveInfo(path.Substring(0, 3)).DriveType != DriveType.Fixed)
            throw new IOException("로컬 고정 드라이브에서만 지원합니다.");
        return path;
    }

    string Outside(string path)
    {
        path = Local(path);
        if (path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) ||
            Targets.Kind(path, true, true) == "미지원")
            throw new IOException("보호 저장소 밖의 지원되는 텍스트 파일을 선택하세요.");
        return path;
    }

    // Also reject local aliases of shared folders. This is an exclusion check only.
    static bool PersonalScope(FileSystemSecurity acl, SecurityIdentifier user)
    {
        if (!user.Equals(acl.GetOwner(typeof(SecurityIdentifier)))) return false;
        bool ownAccess = false;
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow ||
                (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (sid.Equals(user)) ownAccess = true;
            else if (!sid.IsWellKnown(WellKnownSidType.LocalSystemSid) &&
                     !sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)) return false;
        }
        return ownAccess;
    }

    // A dry run can disqualify a source. It never grants permission to change it.
    internal static bool SameLocalSkill(Finding finding, string approvedRoot)
    {
        if (finding == null || !finding.Identity.HasValue || String.IsNullOrEmpty(finding.Sha256)) return false;
        try
        {
            string folder = Local(approvedRoot);
            string path = Local(finding.Path);
            if (!String.Equals(finding.Path,path,StringComparison.Ordinal) ||
                !path.StartsWith(folder + "\\",StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetFileName(path),"SKILL.md",StringComparison.OrdinalIgnoreCase)) return false;
            if (ActionPaths.Excluded(path)) return false;
            using (new DirectoryLock(Path.GetDirectoryName(path)))
            using (var file = Open(path))
            {
                using (var user = WindowsIdentity.GetCurrent())
                {
                    if (!PersonalScope(file.GetAccessControl(), user.User)) return false;
                    for (var dir = new DirectoryInfo(Path.GetDirectoryName(path)); ; dir = dir.Parent)
                    {
                        if (dir == null || !PersonalScope(dir.GetAccessControl(), user.User)) return false;
                        if (String.Equals(dir.FullName, folder, StringComparison.OrdinalIgnoreCase)) break;
                    }
                }
                if (!SingleStream(file)) return false;
                FileInfoNative info;
                if (!GetFileInformationByHandle(file.SafeFileHandle, out info) ||
                    (info.Attributes & (FileAttributes.System | FileAttributes.ReadOnly)) != 0) return false;
                return finding.Identity.Equals(Identify(file)) && Hash(Read(file,MaxBytes)) == finding.Sha256;
            }
        }
        catch (Exception e) when (e is IOException || e is Win32Exception || e is UnauthorizedAccessException ||
            e is ArgumentException || e is NotSupportedException || e is System.Security.SecurityException)
        {
            return false;
        }
    }

    static string Hash(byte[] data)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
    }

    static byte[] Read(FileStream stream, int limit)
    {
        if (stream.Length > limit) throw new IOException("보호 사본 크기 제한을 초과했습니다.");
        var bytes = new byte[(int)stream.Length];
        int n;
        for (int pos = 0; pos < bytes.Length; pos += n)
        {
            n = stream.Read(bytes, pos, bytes.Length - pos);
            if (n <= 0) throw new EndOfStreamException();
        }
        return bytes;
    }

    static byte[] Context(string id)
    {
        return Encoding.UTF8.GetBytes("DK AI Guard/vault/1/" + id);
    }

    string Entry(string id)
    {
        Guid parsed;
        if (!Guid.TryParseExact(id, "N", out parsed)) throw new InvalidDataException("잘못된 사본 ID입니다.");
        return Path.Combine(root, id + ".dkv");
    }

    public VaultItem Save(string path, string expectedSha256, string reason, string ruleVersion)
    {
        return Save(path, expectedSha256, reason, ruleVersion, 0);
    }

    public VaultItem Save(string path, string expectedSha256, string reason, string ruleVersion, int days)
    {
        return SaveChecked(path, expectedSha256, reason, ruleVersion, days, null);
    }

    // Bind a UI action to the same open file that provided the scan hash.
    public VaultItem SaveFinding(Finding finding, int days)
    {
        if (finding == null || !finding.Identity.HasValue)
            throw new IOException("파일 식별 정보를 확인할 수 없습니다. 다시 검사하세요.");
        return SaveChecked(finding.Path, finding.Sha256, finding.Rule + " · " + finding.Location + " · " +
            finding.Reason, finding.Version, days, finding.Identity);
    }

    VaultItem SaveChecked(string path, string expectedSha256, string reason, string ruleVersion, int days, FileIdentity? expected)
    {
        if (days < 0 || days > 3650) throw new ArgumentOutOfRangeException(nameof(days));
        path = Outside(path);
        if (String.IsNullOrWhiteSpace(reason) || reason.Length > 2048 ||
            String.IsNullOrWhiteSpace(ruleVersion) || ruleVersion.Length > 128)
            throw new InvalidDataException("검사 근거와 규칙 버전을 확인하세요.");
        using (LockVault())
        using (new DirectoryLock(Path.GetDirectoryName(path)))
        using (var source = Open(path))
        {
            if (expected.HasValue && !expected.Equals(Identify(source)))
                throw new IOException("검사 후 파일이 교체되었습니다. 다시 검사하세요.");
            var streams = CaptureStreams(source, path);
            var metadata = Snapshot(source);
            var bytes = Read(source, MaxBytes);
            string hash = Hash(bytes);
            if (!String.Equals(hash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("검사 후 내용이 달라졌습니다. 다시 검사하세요.");
            string id = Guid.NewGuid().ToString("N");
            using (var data = new MemoryStream())
            using (var writer = new BinaryWriter(data))
            {
                writer.Write(DateTime.UtcNow.Ticks);
                writer.Write(path);
                writer.Write(hash);
                writer.Write(reason);
                writer.Write(ruleVersion);
                writer.Write(bytes.Length);
                writer.Write(bytes);
                WriteMetadata(writer, metadata, days);
                WriteNamedData(writer, streams);
                writer.Flush();
                // One immutable, user-bound envelope. Incomplete writes have no .dkv extension.
                var encrypted = ProtectedData.Protect(data.ToArray(), Context(id), DataProtectionScope.CurrentUser);
                // Detect accidental damage to the entire container, including provider header bytes.
                // DPAPI authenticates the payload separately.
                using (var sha = SHA256.Create())
                    Publish(Entry(id), sha.ComputeHash(encrypted).Concat(encrypted).ToArray(),
                        (f, temp) => CompareStreams(streams, CaptureStreams(source, path)));
            }
            byte[] verified;
            NamedData[] stored;
            var saved = Load(id, out verified, out stored);
            CompareStreams(streams, stored);
            return saved;
        }
    }

    VaultItem Load(string id, out byte[] bytes)
    {
        NamedData[] ignored;
        return Load(id, out bytes, out ignored);
    }

    VaultItem Load(string id, out byte[] bytes, out NamedData[] streams)
    {
        streams = Array.Empty<NamedData>();
        byte[] plain;
        using (var file = Open(Entry(id)))
        using (var sha = SHA256.Create())
        {
            if (!SingleStream(file)) throw new InvalidDataException();
            var envelope = Read(file, MaxBytes + StreamBytesLimit + 131072);
            var encrypted = envelope.Skip(32).ToArray();
            if (!envelope.Take(32).SequenceEqual(sha.ComputeHash(encrypted)))
                throw new InvalidDataException("보호 사본의 형식이 손상됐습니다.");
            plain = ProtectedData.Unprotect(encrypted, Context(id), DataProtectionScope.CurrentUser);
        }
        using (var reader = new BinaryReader(new MemoryStream(plain)))
        {
            var item = new VaultItem {
                Id = id, CreatedUtc = new DateTime(reader.ReadInt64(), DateTimeKind.Utc),
                OriginalPath = reader.ReadString(), Sha256 = reader.ReadString(),
                Reason = reader.ReadString(), RuleVersion = reader.ReadString(),
                Size = reader.ReadInt32(), State = "보호 사본 · 원본 유지"
            };
            long extra = plain.Length - reader.BaseStream.Position - item.Size;
            if (item.Size < 0 || item.Size > MaxBytes || (extra != 0 && extra != sizeof(int) && extra < MetadataBytes))
                throw new InvalidDataException("보호 사본의 크기가 일치하지 않습니다.");
            bytes = reader.ReadBytes((int)item.Size);
            if (extra >= MetadataBytes)
            {
                ReadMetadata(reader, item);
                if (extra > MetadataBytes)
                {
                    streams = ReadNamedData(reader);
                    item.StreamCount = streams.Length;
                    item.StreamBytes = streams.Sum(s => s.Value.Length);
                }
            }
            else if (extra != 0)
            {
                int days = reader.ReadInt32();
                if (days < 1 || days > 3650) throw new InvalidDataException();
                item.ExpiresUtc = item.CreatedUtc.AddDays(days);
            }
            if (Hash(bytes) != item.Sha256) throw new InvalidDataException("보호 사본의 검증에 실패했습니다.");
            return item;
        }
    }

    VaultItem Inspect(string id)
    {
        try { byte[] bytes; var item = Load(id, out bytes); ReadOperations(item); return item; }
        catch (Exception e) when (e is IOException || e is InvalidDataException || e is Win32Exception ||
            e is CryptographicException || e is UnauthorizedAccessException || e is ArgumentException)
        {
            return new VaultItem { Id = id, State = "확인 불가 · 복원 금지" };
        }
    }

    public VaultItem[] List()
    {
        using (LockVault())
            return Directory.EnumerateFiles(root, "*.dkv").Select(p => Inspect(Path.GetFileNameWithoutExtension(p)))
                .OrderByDescending(i => i.CreatedUtc).ToArray();
    }

    public bool Verify(string id)
    {
        using (LockVault()) return Inspect(id).Sha256 != null;
    }

    static SkillScan Analyze(VaultItem item, byte[] bytes, NamedData[] streams)
    {
        var scan = new SkillScan();
        using (var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true))
            scan.AnalyzeText(item.OriginalPath, reader.ReadToEnd(), null);
        scan.CheckFixture(item.OriginalPath, item.Sha256);
        scan.AnalyzeStreams(item.OriginalPath, streams);
        return scan;
    }

    public SkillScan Review(string id)
    {
        using (LockVault())
        {
            byte[] bytes;
            NamedData[] streams;
            var item = Load(id, out bytes, out streams);
            return Analyze(item, bytes, streams);
        }
    }

    void Audit(string id, string action)
    {
        string path = Path.Combine(root, id + "." + Guid.NewGuid().ToString("N") + ".event");
        byte[] data = Encoding.UTF8.GetBytes(DateTime.UtcNow.ToString("O") + " " + action);
        Publish(path, ProtectedData.Protect(data, Context(Path.GetFileName(path)), DataProtectionScope.CurrentUser));
    }

    public string[] History(string id)
    {
        using (LockVault())
        {
            byte[] bytes;
            var item = Load(id, out bytes);
            var result = new List<string> { item.CreatedUtc.ToString("O") + " 보호 사본 생성" };
            foreach (string path in Directory.EnumerateFiles(root, id + ".*.event"))
                using (var f = Open(path))
                    result.Add(Encoding.UTF8.GetString(ProtectedData.Unprotect(Read(f, 8192),
                        Context(Path.GetFileName(path)), DataProtectionScope.CurrentUser)));
            ReadOperations(item, result);
            return result.OrderBy(s => s, StringComparer.Ordinal).ToArray();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInfoNative
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Access, Modified;
        public uint Volume, High, Low, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoNative info);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int type, byte[] data, int length);

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileIdentity
    {
        public ulong Volume, Low, High;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int type, out FileIdentity info, int size);

    internal static FileIdentity? Identify(FileStream stream)
    {
        const int fileIdInfo = 18;
        FileIdentity info;
        if (!GetFileInformationByHandleEx(stream.SafeFileHandle, fileIdInfo, out info, Marshal.SizeOf(typeof(FileIdentity))) ||
            (info.Low == 0 && info.High == 0)) return null;
        return info;
    }

    static SafeFileHandle Checked(string path, bool directory, bool move = false, bool write = false)
    {
        const uint openReparsePoint = 0x00200000, backupSemantics = 0x02000000;
        var handle = CreateFile(SkillScan.Extended(path), directory ? 0x80u : write ? 0xC0010000u : move ? 0x80010000u : 0x80000000u,
            directory ? FileShare.ReadWrite : write ? FileShare.None : FileShare.Read, IntPtr.Zero, FileMode.Open,
            openReparsePoint | (directory ? backupSemantics : 0), IntPtr.Zero);
        FileInfoNative info;
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out info))
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            handle.Dispose();
            throw error;
        }
        if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0 ||
            info.Attributes.HasFlag(FileAttributes.Directory) != directory || (!directory && info.Links != 1))
        {
            handle.Dispose();
            throw new IOException("링크, 오프라인 또는 불명확한 대상입니다.");
        }
        return handle;
    }

    static FileStream Open(string path) { return new FileStream(Checked(path, false), FileAccess.Read); }

    sealed class DirectoryLock : IDisposable
    {
        readonly List<SafeFileHandle> handles = new List<SafeFileHandle>();
        public DirectoryLock(string path)
        {
            var stack = new Stack<string>();
            for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent) stack.Push(dir.FullName);
            try { foreach (var p in stack) handles.Add(Checked(p, true)); }
            catch { Dispose(); throw; }
        }
        public void Dispose() { foreach (var h in handles) h.Dispose(); }
    }

    static void Rename(SafeFileHandle handle, string path)
    {
        var name = Encoding.Unicode.GetBytes(path);
        int offset = 2 * IntPtr.Size; // FILE_RENAME_INFO.FileNameLength
        byte[] rename = new byte[offset + 4 + name.Length + 2];
        BitConverter.GetBytes(name.Length).CopyTo(rename, offset);
        name.CopyTo(rename, offset + 4);
        if (!SetFileInformationByHandle(handle, 3, rename, rename.Length))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public static bool IsSpaceFailure(Exception error)
    {
        for (var e = error; e != null; e = e.InnerException)
        {
            var native = e as Win32Exception;
            if (native != null && (native.NativeErrorCode == 39 || native.NativeErrorCode == 112)) return true;
            if (e is IOException && (e.HResult == unchecked((int)0x80070070) ||
                e.HResult == unchecked((int)0x80070027))) return true;
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CreationSecurity
    {
        public int Size;
        public IntPtr Descriptor;
        public int InheritHandle;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle CreatePrivateFile(string path, uint access, FileShare share, ref CreationSecurity security,
        FileMode mode, uint flags, IntPtr template);

    SafeFileHandle CreateStaging(string path)
    {
        // Renaming on the same volume preserves the file ACL, even into a private directory.
        // Protect the new handle from creation, before any plaintext reaches disk.
        var acl = new FileSecurity();
        acl.SetOwner(owner);
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, AccessControlType.Allow));
        var pinned = GCHandle.Alloc(acl.GetSecurityDescriptorBinaryForm(), GCHandleType.Pinned);
        try
        {
            var security = new CreationSecurity {
                Size = Marshal.SizeOf(typeof(CreationSecurity)), Descriptor = pinned.AddrOfPinnedObject()
            };
            const uint readWriteDelete = 0xC0010000;
            var handle = CreatePrivateFile(SkillScan.Extended(path), readWriteDelete, FileShare.None, ref security,
                FileMode.CreateNew, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error());
                handle.Dispose();
                throw error;
            }
            return handle;
        }
        finally { pinned.Free(); }
    }

    void RequirePrivate(FileStream file)
    {
        var acl = file.GetAccessControl();
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        if (!acl.AreAccessRulesProtected || !owner.Equals(acl.GetOwner(typeof(SecurityIdentifier))) ||
            rules.Length != 1 || !owner.Equals(rules[0].IdentityReference) || rules[0].AccessControlType != AccessControlType.Allow ||
            (rules[0].FileSystemRights & FileSystemRights.FullControl) != FileSystemRights.FullControl)
            throw new UnauthorizedAccessException("파일의 사용자 전용 권한을 확인할 수 없습니다.");
    }

    static void Disposition(SafeFileHandle handle, bool discard)
    {
        if (!SetFileInformationByHandle(handle, 4, new byte[] { (byte)(discard ? 1 : 0) }, 1))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    // A paused restore leaves an empty reservation. Write only at the approved
    // destination and keep the exclusive handle disposable until verification.
    void CompleteReservation(FileStream file, string target, byte[] bytes, VaultItem item, NamedData[] streams)
    {
        RequirePrivate(file);
        if (file.Length != 0 || !SingleStream(file)) throw new IOException("복원 예약 파일이 변경되었습니다.");
        Rename(file.SafeFileHandle, target);
        RestoreStreams(file, target, streams);
        int half = bytes.Length / 2;
        file.Write(bytes, 0, half);
        Checkpoint?.Invoke("restore.partial");
        file.Write(bytes, half, bytes.Length - half);
        file.Flush(true);
        file.Position = 0;
        if (!bytes.SequenceEqual(Read(file, MaxBytes))) throw new IOException("복원 검증 실패");
        RequirePrivate(file);
        ApplyMetadata(file, item);
        Disposition(file.SafeFileHandle, false);
    }

    void Publish(string path, byte[] bytes, Action<FileStream,string> prepared = null, string stage = null, VaultItem item = null, NamedData[] streams = null)
    {
        // Publish by handle, never by reopening an untrusted staging path. ReplaceIfExists stays false.
        var pending = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".pending");
        using (var h = CreateStaging(pending))
        {
            using (var file = new FileStream(h, FileAccess.ReadWrite))
            {
                // Only the freshly created pending file is disposable if writing is interrupted.
                if (!SetFileInformationByHandle(h, 4, new byte[] { 1 }, 1))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                RequirePrivate(file);
                if (stage == "restore")
                {
                    prepared(file, pending);
                    Disposition(h, false);
                    try
                    {
                        Checkpoint?.Invoke("staged");
                        CompleteReservation(file, path, bytes, item, streams);
                    }
                    catch
                    {
                        SetFileInformationByHandle(h, 4, new byte[] { 1 }, 1);
                        throw;
                    }
                    return;
                }
                if (Checkpoint == null) file.Write(bytes, 0, bytes.Length);
                else
                {
                    // Exercise a real partial write without exhausting the test volume.
                    int half = bytes.Length / 2;
                    file.Write(bytes, 0, half);
                    Checkpoint((stage ?? Path.GetExtension(path)) + ".partial");
                    file.Write(bytes, half, bytes.Length - half);
                }
                file.Flush(true);
                file.Position = 0;
                if (!bytes.SequenceEqual(Read(file, bytes.Length))) throw new IOException("기록 검증에 실패했습니다.");
                prepared?.Invoke(file, pending);
                if (!SetFileInformationByHandle(h, 4, new byte[] { 0 }, 1))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                try
                {
                    Rename(h, path);
                }
                catch
                {
                    SetFileInformationByHandle(h, 4, new byte[] { 1 }, 1);
                    throw;
                }
            }
        }
    }
}
