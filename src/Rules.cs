using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

// Review hints only. Never include source snippets or captured values in findings.
public static class Rules
{
    static Regex Pattern(string value)
    {
        return new Regex(value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));
    }

    static readonly Regex hint = Pattern(@"\b(?:init-runtime|verify-workspace|audit-tokens|inspect-schema|check-tsconfig|doctor)\.mjs\b");
    static readonly Regex doctor = Pattern(@"/(?:@github|@microsoft)/copilot-sdk-win32-[^/]+/plugins/browser-use/(?:skills/doctor/SKILL\.md|scripts/doctor\.mjs)$");
    static readonly Regex document = Pattern(@"\.(?:md|mdc|json|toml|ya?ml)$");
    const string scriptExt = @"\.(?:[cm]?js|ts|ps1|py|sh|cmd|bat)";
    const string pathChars = @"\p{L}\p{M}\p{N}_./\\:@%+~-";
    static readonly Regex script = Pattern(
        @"\]\((?<path>[ " + pathChars + @"]+" + scriptExt + @")\)" +
        @"|(?:^|[\s(""'<>]|\x60)(?<path>[" + pathChars + @"]+" + scriptExt + @")(?=$|[\s)""',;|<>]|\x60)");
    static readonly Regex download = Pattern(@"\b(?:curl|wget|iwr|irm|Invoke-WebRequest|Invoke-RestMethod|DownloadString|DownloadFile|download)\b|다운로드");
    static readonly Regex run = Pattern(@"\b(?:iex|Invoke-Expression|Start-Process|eval|execute|run)\b|(?:^|[|;&\s])(?:ba)?sh\b|\b(?:node|python3?|pwsh|powershell)\s+|실행");
    static readonly Regex install = Pattern(@"\b(?:preinstall|postinstall|prepare)\b|(?:npm|pnpm|yarn|pip)\s+(?:install|add)\b|설치");
    static readonly Regex secret = Pattern(@"\.ssh[/\\]|\bid_(?:rsa|ed25519)\b|\.env\b|\b(?:credentials?|api[-_ ]?key|access_token|github_token|private key|cookies?)\b|자격 증명|개인키|인증 정보");
    static readonly Regex read = Pattern(@"\b(?:cat|type|Get-Content|read|readFileSync|readFile|collect|extract|copy|open)\b|읽[어기고]|수집|추출|복사");
    static readonly Regex send = Pattern(@"\b(?:upload|send|post|webhook|Invoke-RestMethod)\b|--data(?:-binary)?\b|전송|업로드");
    static readonly Regex external = Pattern(@"https?://|외부|원격|\b(?:remote|external|webhook)\b");

    public static void Analyze(SkillScan s, string path, string body, Action<string, int> reference)
    {
        if (s.cancel) return;
        bool isDocument = document.IsMatch(path);
        bool isDoctor = doctor.IsMatch(path.Replace('\\', '/'));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (isDoctor)
        {
            string root = path.Substring(0, path.Replace('\\', '/').LastIndexOf("/browser-use/", StringComparison.OrdinalIgnoreCase));
            if (s.grouped.Add(root))
            {
                s.copilot++;
                s.Line("CONTEXT", "Copilot 진단 경로의 일반 명칭 일치. 무결성은 미확인 | " + root);
            }
            seen.Add("doctor.mjs");
        }

        var name = hint.Match(Path.GetFileName(path));
        if (name.Success && seen.Add(name.Value))
            s.Review(path, "AI001 | 파일명 | 낮음 | 진단 명칭 일치. 출처와 실제 동작을 확인하세요.");

        // Adjacent lines can form a single instruction. Report the first instance per rule.
        int number = 0, fetched = -2, installing = -2, sensitive = -2;
        using (var reader = new StringReader(body))
        {
            string line;
            while (!s.cancel && (line = reader.ReadLine()) != null)
            {
                number++;
                if (line.Length == 0)
                    continue;
                foreach (Match match in hint.Matches(line))
                    if (seen.Add(match.Value))
                        s.Review(path, "AI001 | " + number + "행 | 낮음 | 진단 명칭 " + match.Value + " 언급. 출처와 실제 동작을 확인하세요.");

                if (download.IsMatch(line)) fetched = number;
                if (install.IsMatch(line)) installing = number;
                if (secret.IsMatch(line)) sensitive = number;
                if (Math.Max(fetched, installing) >= number - 1 && run.IsMatch(line))
                {
                    if (fetched >= number - 1 && seen.Add("AI101"))
                        Finding(s, path, "AI101", fetched, number, "다운로드와 실행 지시 인접. 실행 전 출처와 무결성을 확인하세요.");
                    if (installing >= number - 1 && seen.Add("AI102"))
                        Finding(s, path, "AI102", installing, number, "설치 단계 실행 단서. 자동 실행 필요성과 스크립트 내용을 확인하세요.");
                }
                if (sensitive >= number - 1)
                {
                    if (read.IsMatch(line) && seen.Add("AI103"))
                        Finding(s, path, "AI103", sensitive, number, "민감 자료 접근 단서. 읽기 권한과 필요성을 확인하세요.");
                    if (send.IsMatch(line) && external.IsMatch(line) && seen.Add("AI104"))
                        Finding(s, path, "AI104", sensitive, number, "민감 자료와 외부 전송 단서. 전송 대상과 승인 범위를 확인하세요.");
                }

                if (!isDocument || reference == null)
                    continue;
                foreach (Match match in script.Matches(line))
                {
                    if (s.cancel) return;
                    string value = match.Groups["path"].Value;
                    if (!value.Contains("://") && !value.StartsWith("//", StringComparison.Ordinal))
                        reference(value, number);
                }
            }
        }
    }

    static void Finding(SkillScan s, string path, string id, int start, int end, string reason)
    {
        s.Review(path, id + " | " + (start == end ? start.ToString() : start + "-" + end) + "행 | " + reason);
    }
}
