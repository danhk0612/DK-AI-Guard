using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

public sealed class Finding
{
    internal Vault.FileIdentity? Identity;
    internal SkillScan FixtureScan;
    public string Tool, Category, Path, Rule, Version, Location, Reason, Action, Sha256;
}

public partial class SkillScan
{
    public readonly List<Finding> Findings = new List<Finding>();
    readonly RuleSnapshot snapshot = RuleUpdates.Current;
    public string RuleVersion => snapshot.Version;
    public string excludedRoot = "";
    string currentHash;
    Vault.FileIdentity? currentIdentity;
    public int UncheckedCount => Findings.Count(f => f.Category == "미확인");
    public string Outcome => (cancel ? "중단" : UncheckedCount > 0 || errors > 0 ? "부분 완료" :
        texts == 0 ? "검사 대상 없음" : "완료") + "  ·  분석 " + texts + "건  ·  검토 " + review +
        "건  ·  미확인 " + UncheckedCount + "건";

    bool IsExcluded(string path)
    {
        foreach (string root in new[] { outputDir, excludedRoot })
            if (!String.IsNullOrEmpty(root) && (Clean(path).TrimEnd('\\') + "\\")
                .StartsWith(Clean(root).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public void AnalyzeText(string path, string body, Action<string,int> reference)
    {
        Rules.Analyze(this, path, body, reference);
        if (!cancel) snapshot.Analyze(body, (id, row) => Review(path, id + " | " + row + "행 | 검토용 규칙 일치. 출처를 확인하세요."));
    }

    static readonly Dictionary<string,string> incomplete = new Dictionary<string,string> {
        {"LINK","연결 경로 생략"}, {"OFFLINE","오프라인 파일"}, {"UNSUPPORTED","지원하지 않는 형식"},
        {"TOO_LARGE","4 MiB 초과"}, {"AV_BLOCK","백신 접근 차단"}, {"LONG_PATH","경로 길이 초과"},
        {"DENIED","접근 거부"}, {"LOCKED","파일 사용 중"}, {"ERROR","처리 오류"},
        {"MISSING_REF","참조 대상 없음"}, {"OUTSIDE","검사 범위 밖 또는 해석 불가"}
    };

    void RecordGap(string type, string text)
    {
        string reason;
        if (!incomplete.TryGetValue(type, out reason)) return;
        var fields = Clean(text).Split(new[] { " | " }, StringSplitOptions.None);
        string path = fields.FirstOrDefault(x => Targets.LocalRoot(x) || x.StartsWith(@"\\")) ?? fields[0];
        Findings.Add(new Finding { Tool = Targets.Tool(path), Path = path, Category = "미확인",
            Rule = type, Version = RuleVersion, Location = fields.FirstOrDefault(x => x.EndsWith("행")) ?? "파일",
            Reason = reason, Action = type == "AV_BLOCK" ? "Windows 보안의 보호 기록을 확인하세요." :
                "경로와 읽기 가능 여부를 확인하고 지원되는 원본을 다시 검사하세요." });
    }
}
