using System;
using System.Collections.Generic;
using System.IO;

// Decisions are for preview only. There is deliberately no mutation callback.
public static class Policy
{
    public static string Preview(string path, bool consent, bool allowed, bool verifiedLocal,
        bool restored, bool cancelled)
    {
        if (cancelled) return "CANCELLED";
        if (!consent || !allowed) return "NO_CONSENT";
        if (!verifiedLocal || !Targets.LocalRoot(path) || path.IndexOf(':',2) >= 0) return "EXCLUDED";
        if (restored) return "RESTORED";
        // Neither built-ins nor signed literal review hints constitute confirmed evidence.
        return "NO_CONFIRMED_RULE";
    }

    public static string PreviewFinding(Finding finding, string approvedRoot, bool consent, bool restored, bool cancelled)
    {
        if (cancelled) return "CANCELLED";
        if (!consent || String.IsNullOrWhiteSpace(approvedRoot)) return "NO_CONSENT";
        if (restored) return "RESTORED";
        if (!Vault.SameLocalSkill(finding,approvedRoot)) return "EXCLUDED";
        // Sync/backup status and a confirmed operational rule are not established.
        // A positive identity check alone never authorizes a move.
        return "NO_CONFIRMED_RULE";
    }

    public static string Expiry(DateTime created, DateTime? existing, DateTime now,
        DateTime previousCheck, int days, bool consent, bool applyExisting, bool cancelled)
    {
        if (cancelled) return "CANCELLED";
        if (!consent || days <= 0 || !applyExisting) return "NO_CONSENT";
        if (days > 3650) return "INVALID_PERIOD";
        if (created.Kind != DateTimeKind.Utc || now.Kind != DateTimeKind.Utc || previousCheck.Kind != DateTimeKind.Utc ||
            created > now || previousCheck > now || now - previousCheck > TimeSpan.FromDays(2) ||
            (existing.HasValue && (existing.Value.Kind != DateTimeKind.Utc || existing < created))) return "CLOCK_REVIEW";
        if ((DateTime.MaxValue - created).TotalDays < days) return "INVALID_PERIOD";
        DateTime proposed = created.AddDays(days);
        if (existing.HasValue && proposed < existing.Value) return "SHORTENING_REVIEW";
        return now < proposed ? "RETAIN" : "EXPIRED_PREVIEW_ONLY";
    }

    public static string Audit(string folder, IEnumerable<Finding> findings, bool cancelled)
    {
        int count = 0, excluded = 0;
        // No automatic-action scope has been approved in this build.
        string reason = cancelled ? "CANCELLED" : "NO_CONSENT";
        foreach (var f in findings)
        {
            if (f.Sha256 == null) continue;
            count++;
            if (PreviewFinding(f, null, false, false, cancelled) == reason) excluded++;
        }
        string summary = (cancelled ? "취소" : "모의 실행") + " · 단서 " + count + " · 제외 " + excluded + " · 실제 조치 0";
        return Record(folder,summary,reason);
    }

    internal static string Record(string folder, string summary, string reason)
    {
        Directory.CreateDirectory(folder);
        using (var file = new FileStream(Path.Combine(folder,Guid.NewGuid().ToString("N") + ".audit"),FileMode.CreateNew,FileAccess.Write))
        using (var w = new StreamWriter(file)) w.WriteLine(DateTime.UtcNow.ToString("O") + " " + summary + " " + reason);
        return summary;
    }
}
