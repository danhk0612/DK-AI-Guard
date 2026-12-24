using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

internal static class Targets
{
    static readonly string[] paths = {
        ".agents/skills", ".codex/skills", ".cursor/skills", ".claude/skills", ".gemini/skills",
        ".codex/plugins", ".cursor/plugins", ".claude/plugins", ".gemini/extensions",
        ".cursor/rules", ".cursor/mcp.json", ".claude.json", ".mcp.json", ".gemini/settings.json",
        ".gemini/GEMINI.md", ".codex/config.toml", ".codex/AGENTS.md", ".claude/CLAUDE.md", "AGENTS.md", "CLAUDE.md"
    };

    public static bool LocalRoot(string path)
    {
        return !String.IsNullOrEmpty(path) && Regex.IsMatch(path, @"^[A-Za-z]:[\\/]");
    }

    public static IEnumerable<string> Candidates(string home, string codex)
    {
        if (!String.IsNullOrWhiteSpace(home))
            foreach (string p in paths) yield return Path.Combine(home, p);
        if (LocalRoot(codex))
            foreach (string p in new[] { "skills", "plugins", "config.toml", "AGENTS.md" })
                yield return Path.Combine(codex, p);
    }

    public static string Tool(string path)
    {
        string p = path.Replace('\\', '/').ToLowerInvariant();
        if (p.Contains("/.cursor")) return "Cursor";
        if (p.Contains("/.claude") || p.EndsWith("/claude.md")) return "Claude";
        if (p.Contains("/.gemini") || p.EndsWith("/gemini-extension.json")) return "Gemini";
        if (p.Contains("/.codex") || p.EndsWith("/agents.md")) return "Codex 호환";
        if (p.Contains("/.vscode/")) return "VS Code";
        return "공통/도구 미확인";
    }

    public static bool Area(string path)
    {
        return Regex.IsMatch(path.Replace('\\', '/'), @"/(?:\.cursor/rules|\.(?:cursor|codex|claude)/plugins|\.gemini/extensions)/?$", RegexOptions.IgnoreCase);
    }

    public static string Kind(string path, bool inside, bool direct)
    {
        string p = path.Replace('\\', '/').ToLowerInvariant();
        string name = Path.GetFileName(p);
        switch (name)
        {
            case "skill.md": return "스킬";
            case "agents.md": case "claude.md": case "gemini.md": return "프로젝트 지침";
            case ".mcp.json": case "mcp.json": case ".claude.json": return "MCP 설정 후보";
            case "config.toml": if (direct || p.EndsWith("/.codex/config.toml")) return "Codex MCP 설정 후보"; break;
            case "settings.json": if (p.EndsWith("/.gemini/settings.json")) return "Gemini MCP 설정 후보"; break;
            case "plugin.json": case "gemini-extension.json": case "marketplace.json": return "플러그인 매니페스트 후보";
            case ".skill-lock.json": case "skills-lock.json": return "스킬 잠금";
            case "package-lock.json": case "pnpm-lock.yaml": case "yarn.lock": case "uv.lock": case "poetry.lock":
                if (inside || direct) return "패키지 잠금";
                break;
        }
        if (!inside && !direct) return null;
        if (p.Contains("/.cursor/rules/") && (p.EndsWith(".mdc") || p.EndsWith(".md"))) return "Cursor 규칙";
        if (Regex.IsMatch(p, @"\.(?:[cm]?js|ts|ps1|py|sh|cmd|bat)$")) return "스크립트";
        if (Regex.IsMatch(p, @"\.(?:mdc?|json|toml|ya?ml|txt)$")) return "관련 문서";
        return "미지원";
    }

    public static bool SafeParents(string path, SkillScan scan)
    {
        var parents = new Stack<DirectoryInfo>();
        for (var d = Directory.GetParent(path); d != null; d = d.Parent) parents.Push(d);
        foreach (var d in parents)
        {
            if (scan.cancel) return false;
            if ((File.GetAttributes(SkillScan.Extended(d.FullName)) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0) continue;
            scan.links++;
            scan.Line("LINK", d.FullName, false);
            return false;
        }
        return true;
    }

    public static string Resolve(string root, string source, string value)
    {
        if (root == null || Path.IsPathRooted(value) || value.Contains(":")) return null;
        foreach (string part in value.Split('/', '\\'))
            if (part.Equals(".git", StringComparison.OrdinalIgnoreCase) || part.EndsWith(" ") ||
                (part != "." && part != ".." && part.EndsWith("."))) return null;
        // Normalize relative references before testing the directory boundary.
        string full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source), value));
        return full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
