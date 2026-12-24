using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

public sealed class VaultReceiptException : IOException
{
    internal VaultReceiptException(Exception inner) : base("파일 작업 완료 · 이력 확인 필요", inner) { }
}

public sealed partial class Vault
{
    // Tests can interrupt at a durable boundary. No command line or settings switch.
    internal Action<string> Checkpoint { get; set; }

    sealed class Operation
    {
        public string Name, Kind, Target, Digest, Staging;
        public FileIdentity Identity, Source;
    }

    sealed class OperationLock : IDisposable
    {
        readonly Mutex mutex;
        public OperationLock(string id)
        {
            mutex = new Mutex(false, @"Global\DKAI-Vault-" + id);
            try { if (mutex.WaitOne(0)) return; }
            catch (AbandonedMutexException) { return; }
            mutex.Dispose();
            throw new IOException("이미 처리 중인 항목입니다.");
        }
        public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
    }

    string Held(string id) => Path.Combine(root, id + ".held");

    void WriteRecord(string name, byte[] plain)
    {
        Publish(Path.Combine(root, name), ProtectedData.Protect(plain, Context(name), DataProtectionScope.CurrentUser));
    }

    byte[] ReadRecord(string name)
    {
        using (var file = Open(Path.Combine(root, name)))
            return ProtectedData.Unprotect(Read(file, 131072), Context(name), DataProtectionScope.CurrentUser);
    }

    Operation Prepare(VaultItem item, string kind, string target, FileStream file, string staging = null, FileIdentity? source = null)
    {
        var identity = Identify(file) ?? throw new IOException("파일 식별 정보 없음");
        string name = item.Id + "." + Guid.NewGuid().ToString("N") + ".intent";
        using (var data = new MemoryStream())
        using (var w = new BinaryWriter(data))
        {
            w.Write(DateTime.UtcNow.Ticks);
            w.Write(kind);
            w.Write(target);
            w.Write(item.Sha256);
            w.Write(identity.Volume);
            w.Write(identity.Low);
            w.Write(identity.High);
            if (source.HasValue)
            {
                w.Write(source.Value.Volume);
                w.Write(source.Value.Low);
                w.Write(source.Value.High);
            }
            if (staging != null) w.Write(Path.GetFileName(staging));
            w.Flush();
            var plain = data.ToArray();
            WriteRecord(name, plain);
            if (!plain.SequenceEqual(ReadRecord(name))) throw new InvalidDataException();
            Checkpoint?.Invoke("prepared");
            return new Operation { Name = name, Kind = kind, Target = target, Identity = identity, Digest = Hash(plain) };
        }
    }

    void Finish(Operation op, bool success)
    {
        WriteRecord(op.Name + ".result", Encoding.ASCII.GetBytes(op.Digest + (success ? ":ok" : ":unconfirmed")));
    }

    void Commit(Operation op)
    {
        try
        {
            Checkpoint?.Invoke("published");
            Finish(op, true);
        }
        catch (Exception e) { throw new VaultReceiptException(e); }
    }

    Operation ReadOperations(VaultItem item, List<string> history = null, HashSet<string> restored = null)
    {
        Operation pending = null;
        bool separated = false, returned = false;
        foreach (string path in Directory.EnumerateFiles(root, item.Id + ".*.intent"))
        {
            string name = Path.GetFileName(path);
            var plain = ReadRecord(name);
            using (var r = new BinaryReader(new MemoryStream(plain)))
            {
                var time = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
                var op = new Operation { Name = name, Kind = r.ReadString(), Target = r.ReadString(), Digest = Hash(plain) };
                if (r.ReadString() != item.Sha256 || (op.Kind != "분리" && op.Kind != "원복" && op.Kind != "복원" &&
                    op.Kind != "암호분리" && !Reserved(op.Kind)))
                    throw new InvalidDataException();
                op.Identity = new FileIdentity { Volume = r.ReadUInt64(), Low = r.ReadUInt64(), High = r.ReadUInt64() };
                if (op.Kind == "암호분리")
                {
                    op.Source = new FileIdentity { Volume = r.ReadUInt64(), Low = r.ReadUInt64(), High = r.ReadUInt64() };
                    if (r.BaseStream.Position != r.BaseStream.Length || item.SealedTrial) throw new InvalidDataException();
                    item.SealedTrial = true;
                    item.TrialIdentity = op.Identity;
                }
                // Older intents ended at the file identity. New restores also bind the staging name.
                if (r.BaseStream.Position < r.BaseStream.Length)
                {
                    string temp = r.ReadString();
                    Guid token;
                    if ((op.Kind != "복원" && !Reserved(op.Kind)) || temp.Length != 40 || !temp.EndsWith(".pending", StringComparison.Ordinal)
                        || !Guid.TryParseExact(temp.Substring(0,32), "N", out token)
                        || r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException();
                    op.Staging = Path.Combine(Path.GetDirectoryName(op.Target), temp);
                }
                if (Reserved(op.Kind) && op.Staging == null) throw new InvalidDataException();
                bool? success = null;
                try
                {
                    string status = Encoding.ASCII.GetString(ReadRecord(name + ".result"));
                    if (status == op.Digest + ":ok") success = true;
                    else if (status == op.Digest + ":unconfirmed") success = false;
                    else throw new InvalidDataException();
                }
                catch (Win32Exception e) when (e.NativeErrorCode == 2) { }
                if (!success.HasValue)
                {
                    if (pending != null) throw new InvalidDataException();
                    pending = op;
                }
                if (op.Kind != "복원" && op.Kind != "안전복원") item.IsTrial = true;
                if (success == true && (op.Kind == "분리" || op.Kind == "암호분리"))
                {
                    separated = true;
                    item.TrialIdentity = op.Identity;
                }
                if (success == true && (op.Kind == "원복" || op.Kind == "안전원복")) returned = true;
                if (success == true && op.Kind != "분리" && op.Kind != "암호분리") restored?.Add(op.Target);
                history?.Add(time.ToString("O") + " " + op.Kind +
                    (success == true ? " 완료" : success == false ? " 완료 미확인" : " 중단 확인 필요") + " · " + op.Target);
            }
        }
        if (pending == null && ((separated && !returned) || item.SealedTrial))
        {
            // Keep an independently verified backup available for alternate recovery.
            // Access denial and other errors must not be mistaken for a missing file.
            try
            {
                using (var held = Open(Held(item.Id)))
                {
                    if (!CheckHeld(held, item, item.TrialIdentity, item.SealedTrial))
                        throw new InvalidDataException("합성 격리 파일과 작업 이력이 다릅니다.");
                }
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 2) { item.HeldMissing = separated && !returned; }
        }
        else if (pending == null && File.Exists(Held(item.Id)))
            throw new InvalidDataException("격리 파일과 작업 이력이 다릅니다.");
        item.NeedsRecovery = pending != null;
        item.IsSeparated = separated && !returned;
        if (pending != null) item.State = "중단 확인 필요 · " + pending.Kind;
        else if (item.HeldMissing) item.State = "분리 파일 없음 · 다른 위치 복원만 가능";
        else if (item.IsTrial) item.State = returned ? "합성 원본 복원 완료" :
            separated ? "합성 원본 분리됨" : "합성 분리 미완료";
        return pending;
    }

    // Read-only evaluation. Neither a match nor an empty journal authorizes an action.
    public string PreviewAction(Finding finding, string approvedRoot, bool consent, bool cancelled)
    {
        string decision = Policy.PreviewFinding(finding, approvedRoot, consent, false, cancelled);
        if (decision != "NO_CONFIRMED_RULE") return decision;
        return CheckHistory(finding) ?? decision;
    }

    internal string CheckHistory(Finding finding)
    {
        try
        {
            using (LockVault())
            {
                foreach (var receipt in Directory.EnumerateFiles(root, "*.intent.result"))
                    if (!File.Exists(Path.ChangeExtension(receipt, null))) return "EXCLUDED";
                foreach (var intent in Directory.EnumerateFiles(root, "*.intent"))
                {
                    var parts = Path.GetFileName(intent).Split('.');
                    Guid token;
                    if (parts.Length != 3 || !Guid.TryParseExact(parts[1], "N", out token) ||
                        !File.Exists(Entry(parts[0]))) return "EXCLUDED";
                }
                bool matched = false;
                foreach (var path in Directory.EnumerateFiles(root, "*.dkv"))
                {
                    byte[] data;
                    var item = Load(Path.GetFileNameWithoutExtension(path), out data);
                    var restored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (ReadOperations(item, null, restored) != null || item.HeldMissing) return "EXCLUDED";
                    if (item.Sha256 == finding.Sha256 && restored.Contains(finding.Path)) matched = true;
                }
                return matched ? "RESTORED" : null;
            }
        }
        catch (Exception e) when (e is IOException || e is InvalidDataException || e is Win32Exception ||
            e is CryptographicException || e is UnauthorizedAccessException || e is ArgumentException ||
            e is System.Security.SecurityException) { return "EXCLUDED"; }
    }

    // A missing path is distinct from an unreadable, locked or replaced file.
    bool Matches(string path, Operation op, string hash, FileIdentity? identity = null, VaultItem metadata = null, NamedData[] streams = null)
    {
        FileStream file;
        try { file = Open(path); }
        catch (Win32Exception e) when (e.NativeErrorCode == 2) { return false; }
        using (file)
        {
            RequirePrivate(file);
            if (!(identity ?? op.Identity).Equals(Identify(file)) ||
                (path == op.Staging && Reserved(op.Kind) ? file.Length != 0 : Hash(Read(file, MaxBytes)) != hash))
                throw new IOException("파일 교체 또는 내용 변경 · 확인 보류");
            if (metadata != null) VerifyMetadata(file, metadata);
            if (streams == null || streams.Length == 0)
            {
                if (!SingleStream(file)) throw new IOException("추가 스트림 확인 필요");
            }
            else CompareStreams(streams, CaptureStreams(file, path));
            return true;
        }
    }

    // Reconciliation only records what can be proved. Never repeat a move or write a destination.
    public string Recover(string id)
    {
        Entry(id);
        using (LockVault())
        using (new OperationLock(id))
        {
            byte[] bytes;
            NamedData[] streams;
            var item = Load(id, out bytes, out streams);
            var op = ReadOperations(item);
            if (op == null) return "확인할 중단 작업 없음";
            if (op.Kind == "암호분리") return RecoverSeal(item, op);
            bool move = op.Kind == "분리" || op.Kind == "원복";
            string target = op.Kind == "분리" ? Held(id) : Outside(op.Target);
            string source = op.Kind == "분리" ? Outside(item.OriginalPath) : Held(id);
            using (new DirectoryLock(Path.GetDirectoryName(op.Kind == "분리" ? source : target)))
            {
                if (op.Staging != null && Matches(op.Staging, op, item.Sha256))
                    throw new IOException("복원 임시 파일 확인 필요");
                bool published = Matches(target, op, item.Sha256, null, item, streams);
                if (move && Matches(source, op, item.Sha256) == published)
                    throw new IOException("원본과 격리 위치 대조 필요");
                Finish(op, published);
                return published ? "파일 확인 완료 · 이력 복구" : "대상 없음 · 완료 미확인으로 기록";
            }
        }
    }

    // Recheck the operation and still-open staging handle after the user confirms.
    // An interrupted restore is never resumed merely by opening the list.
    public string StagedTarget(string id)
    {
        Entry(id);
        using (LockVault())
        using (new OperationLock(id))
        {
            byte[] bytes;
            var item = Load(id, out bytes);
            var op = ReadOperations(item);
            if (op?.Staging == null) return null;
            string target = Outside(op.Target);
            using (new DirectoryLock(Path.GetDirectoryName(target)))
                return Matches(op.Staging, op, item.Sha256) ? target : null;
        }
    }

    public void ResumeRestore(string id, string confirmedTarget)
    {
        Entry(id);
        using (LockVault())
        using (new OperationLock(id))
        {
            byte[] bytes;
            NamedData[] streams;
            var item = Load(id, out bytes, out streams);
            var op = ReadOperations(item);
            if (op?.Staging == null || Outside(op.Target) != confirmedTarget ||
                !String.Equals(Path.GetExtension(confirmedTarget), Path.GetExtension(item.OriginalPath), StringComparison.OrdinalIgnoreCase))
                throw new IOException("복원 대상을 다시 확인하세요.");
            var scan = Analyze(item, bytes, streams);
            if (scan.errors != 0 || scan.cancel) throw new IOException("재검사를 완료하지 못했습니다.");
            using (new DirectoryLock(Path.GetDirectoryName(confirmedTarget)))
            using (var file = new FileStream(Checked(op.Staging, false, true, Reserved(op.Kind)),
                Reserved(op.Kind) ? FileAccess.ReadWrite : FileAccess.Read))
            {
                RequirePrivate(file);
                if (!SingleStream(file) || !op.Identity.Equals(Identify(file)) || (!Reserved(op.Kind) && !bytes.SequenceEqual(Read(file, MaxBytes))))
                    throw new IOException("복원 임시 파일이 변경되었습니다.");
                if (Reserved(op.Kind)) CompleteReservation(file, confirmedTarget, bytes, item, streams);
                else Rename(file.SafeFileHandle, confirmedTarget);
                Commit(op);
            }
        }
    }

    static bool Reserved(string kind) => kind == "안전복원" || kind == "안전원복";

    bool CheckHeld(FileStream held, VaultItem item, FileIdentity identity, bool encrypted)
    {
        RequirePrivate(held);
        if (!SingleStream(held) || !identity.Equals(Identify(held))) return false;
        var data = Read(held, MaxBytes + 131072);
        if (encrypted)
            data = ProtectedData.Unprotect(data, Context(item.Id + ".held"), DataProtectionScope.CurrentUser);
        return Hash(data) == item.Sha256;
    }

    // Both callers create the document themselves. No path from a scan is accepted here.
    void SealTrial(VaultItem item, FileIdentity original, Action scope = null, Action finalCheck = null)
    {
        Operation op = null;
        using (var backup = Open(Entry(item.Id)))
        using (var source = new FileStream(Checked(item.OriginalPath, false, true), FileAccess.Read))
        {
            RequirePrivate(source);
            byte[] verified;
            Load(item.Id, out verified);
            if (item.StreamCount != 0 || !SingleStream(source) || !original.Equals(Identify(source)) || !(finalCheck == null ? verified.SequenceEqual(TrialBytes(item.OriginalPath)) : ConfirmedRule.Matches(verified)) ||
                !verified.SequenceEqual(Read(source, MaxBytes))) throw new IOException("합성 원본 확인 실패");
            var envelope = ProtectedData.Protect(verified, Context(item.Id + ".held"), DataProtectionScope.CurrentUser);
            Publish(Held(item.Id), envelope, (f,temp) =>
                op = Prepare(item, "암호분리", Held(item.Id), f, null, original));
            using (var sealedFile = Open(Held(item.Id)))
            {
                if (!CheckHeld(sealedFile, item, op.Identity, true)) throw new InvalidDataException();
                Checkpoint?.Invoke("sealed");
                scope?.Invoke();
                FileInfoNative current;
                if (!GetFileInformationByHandle(source.SafeFileHandle, out current) || current.Links != 1 ||
                    (current.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.System | FileAttributes.ReadOnly)) != 0)
                    throw new IOException("시험 원본 상태 변경");
                RequirePrivate(source);
                if (item.StreamCount != 0 || !SingleStream(source)) throw new IOException("추가 스트림 분리 금지");
                VerifyMetadata(source, item);
                finalCheck?.Invoke();
                // Never remove a caller-selected path. Only discard this exact trial handle.
                Disposition(source.SafeFileHandle, true);
            }
        }
        Commit(op);
    }

    string RecoverSeal(VaultItem item, Operation op)
    {
        bool exists;
        try
        {
            using (var held = Open(Held(item.Id)))
                if (!CheckHeld(held, item, op.Identity, true)) throw new InvalidDataException();
            exists = true;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 2) { exists = false; }
        using (new DirectoryLock(Path.GetDirectoryName(Outside(item.OriginalPath))))
        {
            bool original = Matches(item.OriginalPath, op, item.Sha256, op.Source, item);
            if (!original && !exists) throw new IOException("원본과 분리 파일 확인 필요");
            Finish(op, !original);
            return original ? "원본 유지 · 분리 미완료" : "암호화 분리 확인 · 이력 복구";
        }
    }

    static byte[] TrialBytes(string path)
    {
        return Encoding.UTF8.GetBytes("DK AI Guard synthetic isolation only\n" + Path.GetFileName(path) + "\n");
    }

    // No caller-supplied path or contents. Only this new synthetic document may be moved.
    public VaultItem SeparateTrial()
    {
        using (LockVault())
        {
            string path = Path.Combine(Path.GetDirectoryName(root), "DK-Trial-" + Guid.NewGuid().ToString("N") + ".md");
            var bytes = TrialBytes(path);
            FileIdentity? original = null;
            Publish(path, bytes, (f,temp) => original = Identify(f) ?? throw new IOException("파일 식별 정보 없음"), "trial");
            var item = SaveChecked(path, Hash(bytes), "합성 격리 시험", new SkillScan().RuleVersion, 0, original);
            using (new OperationLock(item.Id))
            {
                Checkpoint?.Invoke("verified");
                SealTrial(item, original.Value);
            }
            ReadOperations(item);
            return item;
        }
    }

    void MoveTrial(VaultItem item, string source, string target, FileIdentity expected, string kind)
    {
        using (var file = new FileStream(Checked(source, false, true), FileAccess.Read))
        {
            RequirePrivate(file);
            var bytes = Read(file, MaxBytes);
            if (!SingleStream(file) || !expected.Equals(Identify(file)) || !bytes.SequenceEqual(TrialBytes(item.OriginalPath)) ||
                Hash(bytes) != item.Sha256) throw new IOException("합성 파일 대조 실패");
            using (var backup = Open(Entry(item.Id)))
            {
                byte[] verified;
                Load(item.Id, out verified);
                if (!verified.SequenceEqual(bytes)) throw new InvalidDataException();
                var op = Prepare(item, kind, target, file);
                Rename(file.SafeFileHandle, target);
                Commit(op);
            }
        }
    }

    public string Restore(string id, string destination)
    {
        Entry(id);
        using (LockVault())
        using (new OperationLock(id))
        {
            byte[] bytes;
            NamedData[] streams;
            var item = Load(id, out bytes, out streams);
            if (ReadOperations(item) != null) throw new IOException("중단 작업을 먼저 확인하세요.");
            string target = Outside(destination ?? item.OriginalPath);
            if (!String.Equals(Path.GetExtension(target), Path.GetExtension(item.OriginalPath), StringComparison.OrdinalIgnoreCase))
                throw new IOException("원래 확장자를 유지하세요.");
            var scan = Analyze(item, bytes, streams);
            if (scan.errors != 0 || scan.cancel) throw new IOException("재검사를 완료하지 못했습니다.");
            using (new DirectoryLock(Path.GetDirectoryName(target)))
            {
                bool returning = item.IsSeparated && String.Equals(target, item.OriginalPath, StringComparison.OrdinalIgnoreCase);
                if (returning)
                {
                    if (item.HeldMissing) throw new IOException("분리 파일 없음 · 다른 위치 복원만 가능합니다.");
                    if (File.Exists(target) || Directory.Exists(target)) throw new IOException("복원 경로 사용 중");
                    if (!item.SealedTrial)
                    {
                        MoveTrial(item, Held(id), target, item.TrialIdentity, "원복");
                        return target;
                    }
                }
                {
                    Audit(id, "복원 요청");
                    Operation op = null;
                    try { Publish(target, bytes, (f,temp) => op = Prepare(item, returning ? "안전원복" : "안전복원", target, f, temp), "restore", item, streams); }
                    catch
                    {
                        if (op != null) Finish(op, false);
                        Audit(id, "복원 실패 · 대상 경로와 중복 여부 확인");
                        throw;
                    }
                    Commit(op);
                }
                return target;
            }
        }
    }
}
