using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// A single run has one immutable mode and one randomly generated target.
// The displayed path and the execution path come from the same request.
internal sealed class TrialApproval
{
    internal readonly bool Automatic;
    internal readonly string Folder, Target, Version;
    readonly Stopwatch elapsed = new Stopwatch();
    DateTime start, last;
    int state;

    internal TrialApproval(string parent, bool automatic)
    {
        Automatic = automatic;
        Version = RuleUpdates.Current.Version;
        Folder = Path.Combine(parent,"DK-Action-" + Guid.NewGuid().ToString("N"));
        Target = Path.Combine(Folder,"SKILL.md");
    }

    internal void Decide(bool confirmed)
    {
        if (Interlocked.CompareExchange(ref state, -1, 0) != 0) throw new InvalidOperationException();
        if (!confirmed) return;
        start = last = DateTime.UtcNow;
        elapsed.Start();
        Volatile.Write(ref state,1);
    }

    internal void Consume(string parent)
    {
        if (Interlocked.Exchange(ref state,2) != 1 || parent != Path.GetDirectoryName(Folder))
            throw new OperationCanceledException();
    }

    internal void Check(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var now = DateTime.UtcNow;
        if (state != 2 || Version != RuleUpdates.Current.Version || now < last ||
            (now - start).TotalSeconds >= 60 || elapsed.Elapsed.TotalSeconds >= 60)
            throw new OperationCanceledException();
        last = now;
    }
}

public sealed partial class Vault
{
    // Consent to create and isolate one new fixture. Neither an existing path nor a
    // finding, rule update, saved preference or preview grant can be supplied.
    public VaultItem RunActionTrial(bool automatic, bool confirmed, CancellationToken cancel)
    {
        var request = new TrialApproval(Path.GetDirectoryName(root),automatic);
        request.Decide(confirmed);
        return ExecuteTrial(request,cancel);
    }

    internal VaultItem ExecuteTrial(TrialApproval request, CancellationToken cancel)
    {
        request.Consume(Path.GetDirectoryName(root));
        Action check = () => request.Check(cancel);
        bool automatic = request.Automatic;
        check();
        using (LockVault())
        {
            string folder = request.Folder;
            string path = request.Target;
            if (Directory.Exists(folder) || File.Exists(folder)) throw new IOException();
            Directory.CreateDirectory(folder, Directory.GetAccessControl(root));
            using (new DirectoryLock(folder))
            {
                if (ActionPaths.Excluded(folder)) throw new IOException("시험 폴더 제외");
                Action scope = () => {
                    if (ActionPaths.Excluded(path) || !PersonalScope(Directory.GetAccessControl(folder),owner))
                        throw new IOException("시험 경로 확인 필요");
                    check();
                };
                FileIdentity? identity = null;
                Action create = () => {
                    check();
                    var bytes = Encoding.UTF8.GetBytes("DK AI Guard synthetic confirmation v1");
                    if (!ConfirmedRule.Matches(bytes)) throw new InvalidDataException();
                    Publish(path,bytes,(file,temp) => identity = Identify(file) ?? throw new IOException(),"trial");
                    Checkpoint?.Invoke("created");
                };
                SkillScan scan;
                if (automatic)
                {
                    var baseline = new TaskCompletionSource<SkillScan>();
                    var change = new TaskCompletionSource<SkillScan>();
                    using (var watch = new WatchService(folder, root, result => {
                        if (!baseline.TrySetResult(result)) change.TrySetResult(result);
                    }))
                    {
                        if (!baseline.Task.Wait(6000,cancel) || baseline.Task.Result.files != 0 ||
                            baseline.Task.Result.errors != 0 || baseline.Task.Result.Findings.Count != 0 ||
                            baseline.Task.Result.cancel || baseline.Task.Result.skip != 0 ||
                            baseline.Task.Result.links != 0 || baseline.Task.Result.excluded != 0)
                            throw new IOException("감시 초기 상태 확인 필요");
                        create();
                        if (!change.Task.Wait(10000,cancel)) throw new IOException("변경 감지 시간 초과");
                        if (!ConfirmedRule.SingleMatch(change.Task.Result,path,identity))
                            throw new IOException("변경 감지 근거 불일치");
                    }
                }
                else create();
                // Watcher disposal cancels the active scan. Always get fresh evidence independently.
                scan = new SkillScan();
                scan.Scan(path,true);
                check();
                if (!ConfirmedRule.SingleMatch(scan,path,identity)) throw new IOException("합성 검사 불완전");
                var f = scan.Findings[0];
                Checkpoint?.Invoke("detected");
                if (!SameLocalSkill(f,folder) || CheckHistory(f) != null) throw new IOException("조치 보류");
                check();
                var item = SaveChecked(path,ConfirmedRule.Digest,
                    (automatic ? "자동 격리 시험" : "수동 격리 시험") + " · TEST001", f.Version, 0, identity);
                using (new OperationLock(item.Id))
                {
                    Checkpoint?.Invoke("verified");
                    if (!SameLocalSkill(f,folder) || CheckHistory(f) != null) throw new IOException("재검증 보류");
                    check();
                    SealTrial(item,identity.Value,scope,check);
                }
                ReadOperations(item);
                return item;
            }
        }
    }
}
