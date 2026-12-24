using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// No production feed or trust anchor has been authorized. No setting or file
// next to the executable can supply one. The synthetic store is instance-only.
public static class RuleUpdates
{
    public static RuleSnapshot Current { get { return RuleSnapshot.BuiltIn; } }
    public static bool Available { get { return false; } }
    public static string Status
    {
        get { return "내장 규칙 " + Current.Version + " · 외부 자동 갱신 꺼짐 · 규칙은 프로그램과 함께 업데이트됩니다."; }
    }
    public static bool Check() { return false; }
    public static bool CheckIfDue() { return false; }
}

public sealed class RuleSnapshot
{
    public const string BaseVersion = "1.0";
    internal static readonly RuleSnapshot BuiltIn = new RuleSnapshot(0, DateTime.MinValue, DateTime.MaxValue, null);
    readonly Dictionary<string, string> markers;
    internal readonly int Sequence;
    public string Version { get { return Sequence == 0 ? BaseVersion : BaseVersion + "+" + Sequence.ToString(CultureInfo.InvariantCulture); } }
    public DateTime PublishedUtc { get; private set; }
    public DateTime ExpiresUtc { get; private set; }

    internal RuleSnapshot(int number, DateTime issued, DateTime expires, Dictionary<string, string> rules)
    {
        Sequence = number;
        PublishedUtc = issued;
        ExpiresUtc = expires;
        markers = rules;
    }

    // Literal review hints only. Never pass a matched value to the report.
    public void Analyze(string body, Action<string, int> found)
    {
        if (markers == null) return;
        using (var reader = new StringReader(body))
        {
            int number = 0;
            string line;
            var seen = new HashSet<string>();
            while (seen.Count < markers.Count && (line = reader.ReadLine()) != null)
            {
                number++;
                foreach (var pair in markers)
                    if (!seen.Contains(pair.Key) && line.IndexOf(pair.Value, StringComparison.Ordinal) >= 0)
                    {
                        seen.Add(pair.Key);
                        found(pair.Key, number);
                    }
            }
        }
    }
}

// Local fixture protocol, never activated by the app. RSA signature followed
// by strictly limited UTF-8 data (LF separator, no trailing newline).
public sealed class LocalRuleStore
{
    const int Limit = 65536;
    readonly string directory, source, active, previous;
    readonly RSAParameters key;
    readonly object gate = new object();
    RuleSnapshot current = RuleSnapshot.BuiltIn;
    DateTime lastAttempt;
    string failure = "";
    bool usingPrevious;
    public DateTime? LastSuccessUtc { get; private set; }
    public RuleSnapshot Current
    {
        get
        {
            lock (gate)
            {
                var now = DateTime.UtcNow;
                return current.PublishedUtc <= now && now < current.ExpiresUtc ? current : RuleSnapshot.BuiltIn;
            }
        }
    }
    public string Status
    {
        get
        {
            lock (gate)
            {
                string dates = current.Sequence == 0 ? "" :
                    " · 마지막 적용 " + LastSuccessUtc.Value.ToString("u") +
                    " · 발행 " + current.PublishedUtc.ToString("u") + " · 만료 " + current.ExpiresUtc.ToString("u");
                return "시험 규칙 " + Current.Version + dates +
                    (Current == current ? "" : " · 유효기간 밖, 내장 규칙만 사용") +
                    (usingPrevious ? " · 이전 검증본 복구" : "") +
                    (failure.Length == 0 ? "" : " · " + failure);
            }
        }
    }

    public LocalRuleStore(string folder, string input, RSAParameters publicKey)
    {
        directory = LocalPath(folder);
        source = LocalPath(input);
        active = Path.Combine(directory, "active.bundle");
        previous = Path.Combine(directory, "previous.bundle");
        if (publicKey.Modulus == null || publicKey.Modulus.Length < 256 || publicKey.Exponent == null)
            throw new ArgumentException("시험 공개 키 확인 필요");
        key = new RSAParameters { Modulus = (byte[])publicKey.Modulus.Clone(), Exponent = (byte[])publicKey.Exponent.Clone() };
        if (!Load(active) && Load(previous)) usingPrevious = true;
    }

    static string LocalPath(string path)
    {
        if (!Regex.IsMatch(path, @"^[A-Za-z]:[\\/]")) throw new ArgumentException("로컬 경로 필요");
        string full = Path.GetFullPath(path);
        if (new DriveInfo(Path.GetPathRoot(full)).DriveType != DriveType.Fixed) throw new ArgumentException("고정 드라이브 필요");
        return full;
    }

    static void CheckPath(string path)
    {
        var parents = new Stack<string>();
        for (string p = path; p != null; p = Path.GetDirectoryName(p)) parents.Push(p);
        foreach (var p in parents)
            if ((File.GetAttributes(p) & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException("링크 또는 오프라인 경로");
    }

    bool Load(string path)
    {
        try
        {
            // Keep the sequence of a valid but expired bundle across restarts.
            // Current falls back to built-ins until a newer valid update arrives.
            var snapshot = Verify(Read(path), true);
            LastSuccessUtc = File.GetLastWriteTimeUtc(path);
            current = snapshot;
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (Exception e) { return Failed(e); }
    }

    static byte[] Read(string path)
    {
        CheckPath(path);
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (file.Length > Limit) throw new InvalidDataException("크기 제한 초과");
            using (var reader = new BinaryReader(file)) return reader.ReadBytes((int)file.Length);
        }
    }

    RuleSnapshot Verify(byte[] bytes, bool installed = false)
    {
        int size = key.Modulus.Length;
        if (bytes.Length <= size) throw new InvalidDataException("불완전한 묶음");
        var signature = new byte[size];
        Buffer.BlockCopy(bytes, 0, signature, 0, size);
        using (var rsa = RSA.Create())
        {
            rsa.ImportParameters(key);
            if (!rsa.VerifyData(bytes, size, bytes.Length - size, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new InvalidDataException("서명 불일치");
        }
        string[] lines = new UTF8Encoding(false, true).GetString(bytes, size, bytes.Length - size).Split('\n');
        var fields = lines[0].Split('|');
        int version;
        DateTime issued, expires;
        const string utc = "yyyy-MM-dd'T'HH:mm:ss'Z'";
        const DateTimeStyles style = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
        var culture = CultureInfo.InvariantCulture;
        if (lines.Length < 2 || lines.Length > 33 || fields.Length != 6 ||
            fields[0] != "DKAI-TEST" || fields[1] != "1" || fields[2] != RuleSnapshot.BaseVersion ||
            !int.TryParse(fields[3], NumberStyles.None, culture, out version) || version < 1 ||
            !DateTime.TryParseExact(fields[4], utc, culture, style, out issued) ||
            !DateTime.TryParseExact(fields[5], utc, culture, style, out expires))
            throw new InvalidDataException("묶음 형식 또는 호환 버전 오류");
        var now = DateTime.UtcNow;
        if (issued >= expires || (!installed && (issued > now || expires <= now)))
            throw new InvalidDataException("유효기간 밖");
        var rules = new Dictionary<string, string>();
        for (int i = 1; i < lines.Length; i++)
        {
            var parts = lines[i].Split('|');
            if (parts.Length != 2 || !Regex.IsMatch(parts[0], @"\ATEST[0-9]{3}\z") ||
                !Regex.IsMatch(parts[1], @"\ADKTEST_[A-Z0-9_]{3,64}\z") || rules.ContainsKey(parts[0]))
                throw new InvalidDataException("시험 규칙 형식 오류");
            rules.Add(parts[0], parts[1]);
        }
        return new RuleSnapshot(version, issued, expires, rules);
    }

    public bool CheckIfDue()
    {
        lock (gate) return DateTime.UtcNow - lastAttempt >= TimeSpan.FromHours(24) && Check();
    }

    public bool Check()
    {
        lock (gate)
        {
            lastAttempt = DateTime.UtcNow;
            string staging = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            bool staged = false;
            try
            {
                byte[] bytes = Read(source);
                var next = Verify(bytes);
                if (next.Sequence <= current.Sequence) throw new InvalidDataException("동일하거나 이전 버전");
                CheckPath(directory);
                using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    staged = true;
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                if (!System.Linq.Enumerable.SequenceEqual(bytes, Read(staging))) throw new InvalidDataException("저장 검증 실패");
                if (File.Exists(active))
                {
                    CheckPath(active);
                    if (File.Exists(previous)) CheckPath(previous);
                    File.Replace(staging, active, usingPrevious ? null : previous);
                }
                else File.Move(staging, active);
                staged = false;
                current = next;
                usingPrevious = false;
                LastSuccessUtc = DateTime.UtcNow;
                failure = "";
                return true;
            }
            catch (Exception e) { return Failed(e); }
            finally
            {
                if (staged)
                {
                    try { File.Delete(staging); }
                    catch (IOException) { failure += " · 임시 파일 정리 필요"; }
                    catch (UnauthorizedAccessException) { failure += " · 임시 파일 정리 필요"; }
                }
            }
        }
    }

    bool Failed(Exception e)
    {
        failure = e is InvalidDataException ? e.Message :
            e is CryptographicException ? "서명 검증 오류" :
            e is DecoderFallbackException ? "문자 인코딩 오류" : "파일 읽기 또는 교체 실패";
        return false;
    }
}
