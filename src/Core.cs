using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

public partial class SkillScan
{
    static readonly Regex bad = new Regex(@"[\x00-\x1f\u202a-\u202e\u2066-\u2069]");
    public int blocked, access, longErrors, locked, copilot, active, failures, uncheckedScan, protectionOff;
    public bool gotStatus;
    internal readonly HashSet<string> grouped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public static string Extended(string p)
    {
        if (p.StartsWith(@"\\?\"))
            return p;
        if (p.StartsWith(@"\\"))
            return @"\\?\UNC\" + p.Substring(2);
        return @"\\?\" + p;
    }

    public static string Clean(string p)
    {
        return p.Replace(@"\\?\UNC\", @"\\").Replace(@"\\?\", "");
    }

    public void Failure(string path, Exception ex)
    {
        var e = ex.GetBaseException();
        int code = e.HResult & 65535;
        string text = Clean(path) + " | 0x" + e.HResult.ToString("X8") + " | " + e.GetType().Name;
        if (code == 225 || code == 226)
        {
            blocked++;
            Line("AV_BLOCK", "백신 차단 또는 제거 | " + text, blocked <= 20);
            return;
        }

        if (e is PathTooLongException || code == 206)
        {
            longErrors++;
            Line("LONG_PATH", text, longErrors <= 3);
        }
        else if (e is UnauthorizedAccessException || code == 5)
        {
            access++;
            Line("DENIED", text, false);
        }
        else if (code == 32 || code == 33)
        {
            locked++;
            Line("LOCKED", text, false);
        }
        else
        {
            Error(text);
            return;
        }

        errors++;
    }

    public int Level
    {
        get
        {
            if (blocked + active > 0)
                return 3;
            if (failures + review + protectionOff > 0)
                return 2;
            if (errors + uncheckedScan + links + skip > 0 || cancel)
                return 1;
            return 0;
        }
    }

    public string Verdict()
    {
        string title = Level == 3 ? "우선 확인" : Level == 2 ? "검토 필요" : Level == 1 ? "일부 미확인" : "기록 확인";
        return title + "  |  지표 " + (review) + "  백신 차단 " + blocked + (gotStatus ? "  활성 " + active + "  실패 이력 " + failures : "  Defender 상태 미조회") + "  오류 " + errors;
    }

    public int review, errors, skip, links, excluded, skills, dirs, files, texts;
    public volatile bool cancel;
    public Action<string> show = delegate
    {
    };
    public Action<string> progress = delegate
    {
    };
    public TextWriter log = TextWriter.Null;
    public string outputDir = "", self = "";
    Stopwatch timer = Stopwatch.StartNew();
    public void Line(string type, string s, bool display = true)
    {
        RecordGap(type, s);
        string line = "[" + type + "] " + bad.Replace(Clean(s), "?");
        log.WriteLine(line);
        if (display)
            show(line);
    }

    public void Error(string msg)
    {
        errors++;
        Line("ERROR", msg, errors <= 6);
    }

    public void Review(string path, string reason)
    {
        var fields = reason.Split(new[] { " | " }, StringSplitOptions.None);
        if (streamSource != null)
        {
            // In particular, AI001 may contain a captured name. Use only the rule and row.
            StreamResult(streamSource, streamLabel + " · " + fields[1], fields[0],
                fields[0] == "AI001" ? "참고" : "검토 필요",
                fields[0] == "AI001" ? "진단 명칭 언급" : fields.Last());
            return;
        }
        review++;
        string detail = fields.Last();
        int split = detail.IndexOf(". ", StringComparison.Ordinal);
        var item = new Finding {
            Tool = origin != null && origin.Contains("CODEX_HOME") ? "Codex" : Targets.Tool(path),
            Category = fields[0] == "TEST001" ? "합성 확인" : fields[0] == "AI001" ? "참고" : "검토 필요", Path = path,
            Rule = fields[0], Version = RuleVersion, Location = fields.Length > 1 ? fields[1] : "파일",
            Reason = split < 0 ? detail : detail.Substring(0, split),
            Action = split < 0 ? "출처와 실행 내용을 확인하세요." : detail.Substring(split + 2), Sha256 = currentHash,
            Identity = currentIdentity
        };
        Findings.Add(item);
        Line("REVIEW", reason + " | " + path + " | " + item.Tool + " | 규칙 " + RuleVersion, review <= 25);
    }

    bool Omit(FileSystemInfo f)
    {
        var a = f.Attributes;
        if ((int)a == -1)
            throw new IOException("대상 속성 조회 실패");
        if ((a & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0)
            return false;
        links++;
        Line((a & FileAttributes.ReparsePoint) != 0 ? "LINK" : "OFFLINE", f.FullName, false);
        return true;
    }

    readonly HashSet<string> inspected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    string origin, boundary;
    int references;

    void Inspect(FileInfo f, bool inside, bool direct, bool referenced = false)
    {
        string path = Clean(f.FullName);
        if (IsExcluded(path) || String.Equals(self, path, StringComparison.OrdinalIgnoreCase)) return;
        string kind = Targets.Kind(path, inside, direct);
        if (kind == null || !inspected.Add(path) || Omit(f)) return;
        string tool = origin.Contains("CODEX_HOME") ? "Codex" : Targets.Tool(path);
        string description = origin + " | " + tool + " | " + (referenced ? "참조 " : "") + kind + " | " + path;
        if (kind == "미지원" || f.Length > 4194304)
        {
            skip++;
            Line(kind == "미지원" ? "UNSUPPORTED" : "TOO_LARGE", description, skip <= 5);
            return;
        }
        files++;
        if (kind == "스킬") skills++;
        Line("TARGET", "텍스트 지원 | " + description, files <= 12);
        string body, hash;
        Vault.FileIdentity? identity;
        using (var input = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (input.Length > 4194304)
            {
                skip++;
                Line("TOO_LARGE", path, false);
                return;
            }
            identity = Targets.LocalRoot(path) ? Vault.Identify(input) : null;
            InspectStreams(input, path, identity);
            using (var sha = System.Security.Cryptography.SHA256.Create())
                hash = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
            input.Position = 0;
            using (var reader = new StreamReader(input, new UTF8Encoding(false, true), true))
                body = reader.ReadToEnd();
        }
        if (body.IndexOf('\0') >= 0)
        {
            skip++;
            Line("UNSUPPORTED", "바이너리 | " + path, false);
            return;
        }
        texts++;
        string previous = currentHash;
        var previousIdentity = currentIdentity;
        currentIdentity = identity;
        currentHash = hash;
        try { CheckFixture(path, hash); AnalyzeText(path, body, (value, row) => Follow(path, row, value)); }
        finally { currentHash = previous; currentIdentity = previousIdentity; }
    }

    void Follow(string source, int row, string value)
    {
        if (++references > 4096)
        {
            if (references == 4097)
                Error("참조 4096개 초과 · 추가 스크립트 추적 생략");
            return;
        }
        string from = source + " | " + row + "행";
        try
        {
            string target = Targets.Resolve(boundary, source, value);
            if (target == null || IsExcluded(target))
            {
                Line("OUTSIDE", from + " | 승인 범위 밖 또는 해석 불가. 추적 생략", false);
                return;
            }
            if (Targets.SafeParents(target, this))
            {
                File.GetAttributes(Extended(target));
                Line("REFERENCE", from + " → " + target, false);
                Inspect(new FileInfo(Extended(target)), true, true, true);
            }
        }
        catch (FileNotFoundException) { Line("MISSING_REF", from, false); }
        catch (DirectoryNotFoundException) { Line("MISSING_REF", from, false); }
        catch (Exception e) { Failure(from, e); }
    }

    public void Discover(string home, string codexHome)
    {
        if (!String.IsNullOrEmpty(codexHome) && !Targets.LocalRoot(codexHome))
            Error("CODEX_HOME 자동 발견 생략 · 로컬 드라이브 절대 경로만 지원합니다.");
        foreach (var item in Targets.Candidates(home, codexHome))
        {
            if (cancel) return;
            bool custom = !String.IsNullOrEmpty(codexHome) && item.StartsWith(codexHome, StringComparison.OrdinalIgnoreCase);
            ScanRoot(item, true, custom ? "사용자 자동 발견 · CODEX_HOME" : "사용자 자동 발견", true);
        }
    }

    public void Scan(string path, bool deep)
    {
        ScanRoot(path, false, deep ? "직접 선택" : "드라이브 탐색", false);
    }

    void ScanRoot(string path, bool deep, string source, bool optional)
    {
        origin = source;
        Line("ROOT", source + " | " + path, !optional);
        try
        {
            boundary = Path.GetFullPath(Clean(path));
            if (IsExcluded(boundary) || !Targets.SafeParents(boundary, this)) return;
            path = Extended(boundary);
            if ((File.GetAttributes(path) & FileAttributes.Directory) == 0)
            {
                boundary = null; // A selected file grants no access to siblings.
                Inspect(new FileInfo(path), true, true);
                return;
            }

            if (optional && Path.HasExtension(path))
            {
                Error("설정 파일 위치에 디렉터리가 있습니다 | " + path);
                return;
            }
            var stack = new Stack<Tuple<DirectoryInfo, bool>>();
            stack.Push(Tuple.Create(new DirectoryInfo(path), deep));
            while (stack.Count > 0 && !cancel)
            {
                var node = stack.Pop();
                var d = node.Item1;
                try
                {
                    if (Omit(d))
                        continue;
                    if (IsExcluded(d.FullName))
                    {
                        excluded++;
                        Line("EXCLUDED", d.FullName, false);
                        continue;
                    }

                    dirs++;
                    var items = new List<FileInfo>();
                    foreach (var item in d.EnumerateFiles())
                    {
                        if (cancel) return;
                        items.Add(item);
                    }
                    bool inside = node.Item2 || Targets.Area(Clean(d.FullName)) || d.Name.Equals("skills", StringComparison.OrdinalIgnoreCase) || d.Name.Equals("skills-cursor", StringComparison.OrdinalIgnoreCase) || items.Any(f => f.Name.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase));
                    foreach (var f in items)
                    {
                        if (cancel)
                            return;
                        if (timer.ElapsedMilliseconds > 700)
                        {
                            progress("폴더 " + dirs.ToString("N0") + "   ·   후보 " + files.ToString("N0") + "   ·   " + d.FullName);
                            timer.Restart();
                            log.Flush();
                        }

                        try
                        {
                            Inspect(f, inside, false);
                        }
                        catch (Exception ex)
                        {
                            Failure(f.FullName, ex);
                        }
                    }

                    foreach (var child in d.EnumerateDirectories())
                    {
                        if (cancel) return;
                        var n = child.Name.ToLowerInvariant();
                        if (n == ".git" || (!inside && (n == "node_modules" || n == ".venv")))
                        {
                            excluded++;
                            Line("EXCLUDED", child.FullName, false);
                            continue;
                        }

                        stack.Push(Tuple.Create(child, inside));
                    }
                }
                catch (Exception ex)
                {
                    Failure(d.FullName, ex);
                }
            }
        }
        catch (Exception ex)
        {
            if (optional && (ex is FileNotFoundException || ex is DirectoryNotFoundException))
                Line("ABSENT", path, false);
            else
                Failure(path, ex);
        }
    }

    public void Summary()
    {
        Line("SUMMARY", "백신 차단 " + blocked + "   접근 거부 " + access + "   경로 초과 " + longErrors + "   파일 잠금 " + locked + "   기타 오류 " + (errors - access - longErrors - locked) + "   Copilot 진단 그룹 " + copilot);
        Line("SUMMARY", "REVIEW=" + review + "  SKILL=" + skills + "  ERROR=" + errors);
        Line("SUMMARY", "폴더 " + dirs + "   후보 " + files + "   텍스트 " + texts + "   링크 " + links + "   미지원·크기 생략 " + skip + "   제외 폴더 " + excluded);
        Line("RESULT", cancel ? "중단됨. 일부만 검사했습니다." : blocked > 0 ? "백신이 접근을 차단했습니다. Defender 보호 기록에서 경로와 조치 상태를 확인하세요." : UncheckedCount > 0 ? Outcome + " · 미확인 항목을 확인하세요." : review > 0 ? "검토할 단서가 있습니다. 파일명이나 문구만으로 감염을 판단할 수 없습니다." : files == 0 ? "검사 가능한 후보 파일이 없습니다." : "검토 문구 미발견. 악성 여부를 판정하지 않습니다. 누락 항목과 오류도 확인하세요.");
    }
}
