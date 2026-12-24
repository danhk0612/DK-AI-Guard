using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// A notification invalidates one selected folder. Never open a path supplied by an event.
public sealed class WatchService : IDisposable
{
    readonly object gate = new object();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly string excludedRoot;
    readonly Action<SkillScan> completed;
    readonly Timer timer;
    FileSystemWatcher watcher;
    SkillScan active, lastScan;
    bool disposed, paused, running, reconnect = true, pending;
    long first, due, nextProbe, lastWake;
    DateTime lastWakeUtc = DateTime.UtcNow;
    int retries;
    string status = "연결 중";
    DateTime? lastChecked;
    HashSet<string> previous;
    DirectoryIdentity bound;

    public string Root { get; private set; }
    public string Status { get { lock (gate) return status; } }
    public DateTime? LastChecked { get { lock (gate) return lastChecked; } }
    public SkillScan LastScan { get { lock (gate) return lastScan; } }
    public bool Paused { get { lock (gate) return paused; } }

    public WatchService(string root, string excludedRoot, Action<SkillScan> completed)
    {
        if (String.IsNullOrWhiteSpace(root) || (!Targets.LocalRoot(root) && !root.StartsWith(@"\\"))
            || root.StartsWith(@"\\?\") || root.StartsWith(@"\\.\"))
            throw new ArgumentException("감시할 폴더의 전체 경로를 선택하세요.");
        Root = Path.GetFullPath(root).TrimEnd('\\');
        this.excludedRoot = Path.GetFullPath(excludedRoot).TrimEnd('\\');
        if (Root.Length <= Path.GetPathRoot(Root).TrimEnd('\\').Length || Excluded(Root))
            throw new ArgumentException("드라이브 전체나 앱 저장소는 감시할 수 없습니다.");
        this.completed = completed ?? throw new ArgumentNullException(nameof(completed));
        timer = new Timer(Tick, null, 0, 250);
    }

    bool Excluded(string path)
    {
        return path.Equals(excludedRoot, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(excludedRoot + "\\", StringComparison.OrdinalIgnoreCase)
            || (path + "\\").IndexOf(@"\.git\", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    void Changed(object sender, FileSystemEventArgs e)
    {
        lock (gate)
        {
            if (disposed || paused || watcher != sender) return;
            var rename = e as RenamedEventArgs;
            if (Excluded(e.FullPath) && (rename == null || Excluded(rename.OldFullPath))) return;
            long now = clock.ElapsedMilliseconds;
            if (!pending) first = now;
            pending = true;
            // Bound the delay even if a stream of unrelated writes never goes quiet.
            due = Math.Min(first + 5000, now + 750);
        }
    }

    void LostEvents(object sender, ErrorEventArgs e)
    {
        lock (gate)
        {
            if (watcher == sender && !disposed && !paused)
                Reset("이벤트 누락 · 재연결 중");
        }
    }

    void Reset(string message)
    {
        if (active != null) active.cancel = true;
        status = message;
        reconnect = true;
        nextProbe = 0;
        pending = false;
        retries = 0;
    }

    public void Retry()
    {
        lock (gate)
            if (!disposed && !paused) Reset("다시 확인 중");
    }

    public void Resume()
    {
        lock (gate)
        {
            if (disposed || !paused) return;
            paused = false;
            Reset("재개 중");
        }
    }

    public void Pause() { Stop(false); }
    public void Dispose() { Stop(true); }

    void Stop(bool permanently)
    {
        FileSystemWatcher old;
        lock (gate)
        {
            if (disposed) return;
            disposed = permanently;
            paused = true;
            if (disposed) timer.Dispose();
            Reset(disposed ? "종료" : "일시 중지");
            old = watcher;
            watcher = null;
        }
        old?.Dispose();
    }

    void Tick(object state)
    {
        bool probe, connect;
        FileSystemWatcher old = null;
        lock (gate)
        {
            if (disposed || paused || running) return;
            long now = clock.ElapsedMilliseconds;
            // The guest's monotonic clock can pause with a suspended VM.
            // Clock jumps only invalidate the watch. They never authorize a file action.
            DateTime utc = DateTime.UtcNow;
            if (now - lastWake > 120000 || utc - lastWakeUtc > TimeSpan.FromMinutes(2) ||
                lastWakeUtc - utc > TimeSpan.FromMinutes(2)) Reset("복귀 후 확인 중");
            lastWake = now;
            lastWakeUtc = utc;
            probe = now >= nextProbe;
            if (!probe && (!pending || now < due || reconnect)) return;
            running = true;
            connect = reconnect;
            if (connect)
            {
                old = watcher;
                watcher = null;
                reconnect = false;
            }
        }

        try
        {
            old?.Dispose();
            // Probe off the UI thread, including mapped drives and disconnected shares.
            var current = Identity();
            if (!connect && (current.Volume != bound.Volume || current.Index != bound.Index))
            {
                // A renamed folder's notification handle may remain valid even after
                // an entirely different folder replaces it at the selected path.
                Retry();
                return;
            }
            if (connect)
            {
                Connect();
                bound = current;
            }
            lock (gate)
            {
                if (disposed || paused || reconnect) return;
                if (probe) nextProbe = clock.ElapsedMilliseconds + 5000;
                if (!pending || clock.ElapsedMilliseconds < due) return;
                pending = false;
                active = new SkillScan { excludedRoot = excludedRoot };
                status = "변경 감시 · 확인 중";
            }
            Inspect(active);
        }
        catch (Exception)
        {
            lock (gate)
            {
                if (disposed || paused) return;
                Reset(active == null ? "연결 끊김 또는 접근 불가 · 재시도 대기" : "검사 또는 결과 처리 실패 · 재시도 대기");
                nextProbe = clock.ElapsedMilliseconds + 5000;
            }
        }
        finally
        {
            lock (gate)
            {
                active = null;
                lastWake = clock.ElapsedMilliseconds;
                lastWakeUtc = DateTime.UtcNow;
                running = false;
            }
        }
    }

    void Connect()
    {
        var fresh = new FileSystemWatcher(Root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes
        };
        fresh.Changed += Changed;
        fresh.Created += Changed;
        fresh.Deleted += Changed;
        fresh.Renamed += Changed;
        fresh.Error += LostEvents;
        lock (gate)
        {
            if (disposed || paused || reconnect)
            {
                fresh.Dispose();
                return;
            }
            watcher = fresh;
            pending = true;
            first = due = clock.ElapsedMilliseconds;
        }
        fresh.EnableRaisingEvents = true;
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    struct DirectoryIdentity
    {
        [FieldOffset(0)] public FileAttributes Attributes;
        [FieldOffset(28)] public uint Volume;
        [FieldOffset(44)] public ulong Index;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out DirectoryIdentity info);

    DirectoryIdentity Identity()
    {
        if (!Targets.SafeParents(Root, new SkillScan())) throw new IOException();
        const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        using (var handle = CreateFile(SkillScan.Extended(Root), 0, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, FileMode.Open, backupSemantics | openReparsePoint, IntPtr.Zero))
        {
            DirectoryIdentity info;
            const FileAttributes mask = FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline;
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out info)
                || (info.Attributes & mask) != FileAttributes.Directory) throw new IOException();
            return info;
        }
    }

    void Inspect(SkillScan scan)
    {
        scan.Scan(Root, true);
        var evidence = new HashSet<string>(scan.StreamEvidence, StringComparer.Ordinal);
        foreach (var item in scan.Findings)
        {
            // A replacement at the same name may have the same bytes but a different scan identity.
            var id = item.Identity;
            string key = id.HasValue ? id.Value.Volume.ToString("X16") + id.Value.High.ToString("X16") +
                id.Value.Low.ToString("X16") : "";
            evidence.Add(String.Join("|", item.Path, item.Rule, item.Version, item.Location, item.Sha256, key));
        }
        lock (gate)
        {
            if (disposed || paused || scan.cancel) return;
            if (scan.locked > 0 && retries++ < 4)
            {
                pending = true;
                first = clock.ElapsedMilliseconds;
                due = first + 1000;
                status = "파일 저장 대기 중";
                return;
            }
            if (scan.locked > 0)
            {
                // Unlocking a file without modifying it may produce no notification.
                if (!pending)
                {
                    pending = true;
                    first = clock.ElapsedMilliseconds;
                    due = first + 30000;
                }
            }
            else retries = 0;
            // Keep the latest counts even when the evidence does not warrant another alert.
            lastScan = scan;
            lastChecked = DateTime.Now;
            status = scan.errors + scan.UncheckedCount > 0
                ? "감시 중 · 일부 미확인" : "감시 중";
            if (previous != null && previous.SetEquals(evidence)) return;
        }
        completed(scan);
        lock (gate)
            if (!scan.cancel) previous = evidence;
    }
}
