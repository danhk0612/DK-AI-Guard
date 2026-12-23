using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

public class SkillScan
{
    // Local, low-confidence review hints only. Never use these for automatic actions.
    static readonly Regex signals = new Regex(@"\b(?:init-runtime|verify-workspace|audit-tokens|inspect-schema|check-tsconfig|doctor)\.mjs\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex textExt = new Regex(@"^\.(js|mjs|cjs|ts|json|md|ps1|py|sh|cmd|bat|yaml|yml|txt)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex bad = new Regex(@"[\x00-\x1f\u202a-\u202e\u2066-\u2069]");
    public int blocked, access, longErrors, locked, copilot, active, failures, uncheckedScan, protectionOff;
    public bool gotStatus;
    readonly HashSet<string> grouped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
        string text = Clean(path) + " | 0x" + e.HResult.ToString("X8") + " | " + e.Message;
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
            if (errors + uncheckedScan > 0 || cancel)
                return 1;
            return 0;
        }
    }

    public string Verdict()
    {
        string title = Level == 3 ? "우선 확인" : Level == 2 ? "검토 필요" : Level == 1 ? "일부 미확인" : "기록 확인";
        return title + "  |  지표 " + (review) + "  백신 차단 " + blocked + (gotStatus ? "  활성 " + active + "  실패 이력 " + failures : "  Defender 상태 미조회") + "  오류 " + errors;
    }

    static bool Doctor(string path)
    {
        return Regex.IsMatch(path.Replace('\\', '/'), @"/(?:@github|@microsoft)/copilot-sdk-win32-[^/]+/plugins/browser-use/(?:skills/doctor/SKILL\.md|scripts/doctor\.mjs)$", RegexOptions.IgnoreCase);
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

    void Review(string path, string reason)
    {
        review++;
        Line("REVIEW", reason + " | " + path, review <= 25);
    }

    bool Omit(FileSystemInfo f)
    {
        var a = f.Attributes;
        if ((int)a == -1)
            throw new IOException("대상 속성 조회 실패");
        if ((a & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0)
            return false;
        links++;
        Line("LINK", f.FullName, false);
        return true;
    }

    void Inspect(FileInfo f, bool inside, bool direct)
    {
        string path = f.FullName, name = f.Name.ToLowerInvariant(), ext = f.Extension.ToLowerInvariant();
        if (String.Equals(self, Clean(path), StringComparison.OrdinalIgnoreCase))
            return;
        bool txt = textExt.IsMatch(ext) && (inside || name == "agents.md" || name == "claude.md" || name == "skills-lock.json" || name == ".skill-lock.json" || name == "mcp.json" || name == ".mcp.json");
        bool special = inside && signals.IsMatch(name);
        if (!txt)
        {
            if (direct)
            {
                skip++;
                Line("SKIP", "지원하지 않는 형식 | " + path);
            }

            return;
        }

        files++;
        if (name == "skill.md")
        {
            skills++;
            Line("SKILL", path, false);
        }

        bool doctor = Doctor(path);
        if (special && !doctor)
            Review(path, "파일명 일치");
        if (Omit(f))
            return;
        if (f.Length > 4194304)
        {
            skip++;
            Line("SKIP", "텍스트 4MB 초과 | " + path, false);
            return;
        }

        string body = File.ReadAllText(path);
        texts++;
        {
            var m = signals.Match(body);
            while (m.Success && (m.Value.Equals(name, StringComparison.OrdinalIgnoreCase) || (doctor && m.Value.Equals("doctor.mjs", StringComparison.OrdinalIgnoreCase))))
                m = m.NextMatch();
            if (m.Success)
                Review(path, "문자열 " + m.Value);
            else if (doctor)
            {
                string root = path.Replace('\\', '/');
                root = root.Substring(0, root.LastIndexOf("/browser-use/", StringComparison.OrdinalIgnoreCase));
                if (grouped.Add(root))
                {
                    copilot++;
                    Line("CONTEXT", "Copilot 진단 경로의 일반 명칭 일치. 무결성은 미확인 | " + root);
                }

                Line("COPILOT", path, false);
            }
        }
    }

    public void Scan(string path, bool deep)
    {
        Line("ROOT", path);
        try
        {
            if (Path.DirectorySeparatorChar == '\\')
                path = Extended(Path.GetFullPath(path));
            if ((File.GetAttributes(path) & FileAttributes.Directory) == 0)
            {
                Inspect(new FileInfo(path), true, true);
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
                    if (String.Equals(Clean(d.FullName).TrimEnd(Path.DirectorySeparatorChar), outputDir, StringComparison.OrdinalIgnoreCase))
                    {
                        excluded++;
                        Line("EXCLUDED", d.FullName, false);
                        continue;
                    }

                    dirs++;
                    var items = d.GetFiles();
                    bool inside = node.Item2 || d.Name.Equals("skills", StringComparison.OrdinalIgnoreCase) || d.Name.Equals("skills-cursor", StringComparison.OrdinalIgnoreCase) || items.Any(f => f.Name.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase));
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

                    foreach (var child in d.GetDirectories())
                    {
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
            Failure(path, ex);
        }
    }

    public void Summary()
    {
        Line("SUMMARY", "백신 차단 " + blocked + "   접근 거부 " + access + "   경로 초과 " + longErrors + "   파일 잠금 " + locked + "   기타 오류 " + (errors - access - longErrors - locked) + "   Copilot 진단 그룹 " + copilot);
        Line("SUMMARY", "REVIEW=" + review + "  SKILL=" + skills + "  ERROR=" + errors);
        Line("SUMMARY", "폴더 " + dirs + "   후보 " + files + "   텍스트 " + texts + "   링크 " + links + "   크기 생략 " + skip + "   제외 폴더 " + excluded);
        Line("RESULT", cancel ? "중단됨. 일부만 검사했습니다." : blocked > 0 ? "백신이 접근을 차단했습니다. Defender 보호 기록에서 경로와 조치 상태를 확인하세요." : review > 0 ? "검토할 단서가 있습니다. 파일명이나 문구만으로 감염을 판단할 수 없습니다." : files == 0 ? "검사 가능한 후보 파일이 없습니다." : "검토 문구 미발견. 악성 여부를 판정하지 않습니다. 누락 항목과 오류도 확인하세요.");
    }
}
