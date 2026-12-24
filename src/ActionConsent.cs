using System;
using System.IO;
using System.Security.Cryptography;

internal static class ConfirmedRule
{
    // Exact UTF-8 test vector only. No operational verdicts or mutable rule imports.
    internal const string Digest = "B050D461A5B6E7154CA506E68E7A93489196FAA69A9B6BA26349728127A0031E";
    // This test-only rule must never act on partial, ambiguous or stream evidence.
    internal static bool SingleMatch(SkillScan scan, string path, Vault.FileIdentity? identity)
    {
        if (scan == null || scan.cancel || scan.errors != 0 || scan.skip != 0 || scan.links != 0 ||
            scan.excluded != 0 || scan.blocked != 0 || scan.locked != 0 || scan.StreamEvidence.Count != 0 ||
            scan.files != 1 || scan.texts != 1 || scan.review != 1 || scan.Findings.Count != 1) return false;
        var f = scan.Findings[0];
        return f != null && f.FixtureScan == scan && f.Path == path && identity.HasValue &&
            identity.Equals(f.Identity) && f.Rule == "TEST001" && f.Sha256 == Digest &&
            f.Version == RuleUpdates.Current.Version && f.Category == "합성 확인" && f.Location == "주 데이터";
    }

    internal static bool Matches(byte[] bytes)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "") == Digest;
    }
}

public partial class SkillScan
{
    internal void CheckFixture(string path, string digest)
    {
        if (!cancel && digest == ConfirmedRule.Digest)
        {
            Review(path, "TEST001 | 주 데이터 | 합성 시험 자료 v1과 정확히 일치. 실제 악성 판정이 아닙니다.");
            if (currentIdentity.HasValue) Findings[Findings.Count - 1].FixtureScan = this;
        }
    }
}

// Session-only simulation. Neither a decision string nor a grant can move or delete a file.
public sealed class ActionConsent
{
    sealed class Grant
    {
        internal string Path, Version;
        internal Vault.FileIdentity Identity;
        internal DateTime Start, Last;
        internal readonly System.Diagnostics.Stopwatch Elapsed = System.Diagnostics.Stopwatch.StartNew();
    }

    readonly Vault vault;
    readonly object gate = new object();
    Grant manual, automatic;
    internal Func<DateTime> Clock = () => DateTime.UtcNow;
    public ActionConsent(Vault vault) { this.vault = vault ?? throw new ArgumentNullException(nameof(vault)); }

    public void Revoke()
    {
        lock (gate) { manual = automatic = null; }
    }

    string Verify(Finding f)
    {
        if (f?.Rule != "TEST001" || f.Sha256 != ConfirmedRule.Digest ||
            f.Version != RuleUpdates.Current.Version || !f.Identity.HasValue) return "NO_CONFIRMED_RULE";
        if (!ConfirmedRule.SingleMatch(f.FixtureScan,f.Path,f.Identity) ||
            f.FixtureScan.Findings[0] != f) return "INCOMPLETE";
        if (String.IsNullOrEmpty(f.Path) || f.Path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
            !Vault.SameLocalSkill(f, Path.GetDirectoryName(f.Path))) return "EXCLUDED";
        var fresh = new SkillScan();
        fresh.Scan(f.Path,true);
        if (!ConfirmedRule.SingleMatch(fresh,f.Path,f.Identity)) return "INCOMPLETE";
        return vault.CheckHistory(f) ?? "TEST_ONLY";
    }

    public string Request(Finding f, bool auto, bool confirmed)
    {
        lock (gate)
        {
            if (auto) automatic = null; else manual = null;
            if (!confirmed) return "CANCELLED";
            string result = Verify(f);
            if (result != "TEST_ONLY") return result;
            var grant = new Grant { Path = f.Path, Version = f.Version, Identity = f.Identity.Value, Start = Clock() };
            grant.Last = grant.Start;
            if (auto) automatic = grant; else manual = grant;
            return "TEST_CONSENT";
        }
    }

    public string Preview(Finding f, bool auto)
    {
        lock (gate)
        {
            var grant = auto ? automatic : manual;
            if (grant == null) return "NO_CONSENT";
            if (!auto) manual = null;
            var now = Clock();
            var age = now - grant.Start;
            var limit = TimeSpan.FromMinutes(auto ? 10 : 1);
            if (now < grant.Last || age >= limit || grant.Elapsed.Elapsed >= limit)
            {
                if (auto) automatic = null;
                return "EXPIRED";
            }
            grant.Last = now;
            if (f == null || grant.Path != f.Path) return "OUT_OF_SCOPE";
            if (grant.Version != f.Version || !grant.Identity.Equals(f.Identity))
            {
                if (auto) automatic = null;
                return "OUT_OF_SCOPE";
            }
            string result = Verify(f);
            if (auto && result != "TEST_ONLY") automatic = null;
            return result;
        }
    }
}
