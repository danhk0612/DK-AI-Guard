using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

public partial class SkillScan
{
    // In-memory comparison only. Never export a stream name, hash or captured value.
    internal readonly HashSet<string> StreamEvidence = new HashSet<string>(StringComparer.Ordinal);
    string streamSource, streamLabel;

    void InspectStreams(FileStream input, string path, Vault.FileIdentity? identity)
    {
        Vault.NamedData[] streams;
        try
        {
            if (!identity.HasValue) throw new NotSupportedException();
            streams = Vault.CaptureStreams(input, path);
        }
        catch (Exception e) when (e is IOException || e is InvalidDataException || e is Win32Exception ||
            e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException ||
            e is System.Security.SecurityException)
        {
            var native = e as Win32Exception;
            if (native != null && (native.NativeErrorCode == 32 || native.NativeErrorCode == 33)) locked++;
            StreamResult(path, "추가 스트림", "ADS_UNCHECKED", "미확인", "목록 또는 내용 확인 불가");
            return;
        }
        AnalyzeStreams(path, streams);
    }

    void StreamResult(string path, string location, string rule, string category, string detail)
    {
        int split = detail.IndexOf(". ", StringComparison.Ordinal);
        var item = new Finding {
            Tool = origin != null && origin.Contains("CODEX_HOME") ? "Codex" : Targets.Tool(path),
            Path = path, Location = location, Rule = rule, Version = RuleVersion, Category = category,
            Reason = split < 0 ? detail : detail.Substring(0, split),
            Action = split < 0 ? "원본을 실행하지 말고 출처와 내용을 확인하세요." : detail.Substring(split + 2)
        };
        // Stream evidence cannot authorize any action on the primary file.
        Findings.Add(item);
        if (category == "미확인") skip++;
        else review++;
        Line("ADS", rule + " | " + category + " | " + location + " | " + item.Reason + " | " + path, review + skip <= 25);
    }

    static string StreamText(byte[] bytes)
    {
        Encoding encoding = new UTF8Encoding(false, true);
        int offset = 0;
        if (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf) offset = 3;
        else if (bytes.Length >= 2 && ((bytes[0] == 0xff && bytes[1] == 0xfe) ||
            (bytes[0] == 0xfe && bytes[1] == 0xff)))
        {
            encoding = new UnicodeEncoding(bytes[0] == 0xfe, false, true);
            offset = 2;
        }
        string text = encoding.GetString(bytes, offset, bytes.Length - offset);
        foreach (char c in text)
            if (Char.IsControl(c) && c != '\r' && c != '\n' && c != '\t') throw new InvalidDataException();
        return text;
    }

    static int Zone(string text)
    {
        int zone = -1;
        using (var reader = new StringReader(text))
        {
            if (!String.Equals(reader.ReadLine()?.Trim(), "[ZoneTransfer]", StringComparison.OrdinalIgnoreCase)) return -1;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                int pivot = line.IndexOf('=');
                if (pivot < 0 || !line.Substring(0, pivot).Trim().Equals("ZoneId", StringComparison.OrdinalIgnoreCase)) continue;
                string value = line.Substring(pivot + 1).Trim();
                if (zone >= 0 || value.Length != 1 || value[0] < '0' || value[0] > '4') return -1;
                zone = value[0] - '0';
            }
        }
        return zone;
    }

    internal void AnalyzeStreams(string path, Vault.NamedData[] streams)
    {
        if (streams.Length == 0) return;
        using (var sha = SHA256.Create())
        for (int i = 0; i < streams.Length && !cancel; i++)
        {
            var part = streams[i];
            string location = "추가 스트림 " + (i + 1);
            StreamEvidence.Add("ADS|" + path + "|" + i + "|" +
                Convert.ToBase64String(sha.ComputeHash(Encoding.Unicode.GetBytes(part.Name))) +
                Convert.ToBase64String(sha.ComputeHash(part.Value)));
            if (ConfirmedRule.Matches(part.Value))
            {
                StreamResult(path, location, "ADS002", "합성 확인", "합성 시험 자료와 정확히 일치. 실제 악성 판정이나 조치 대상이 아닙니다.");
                continue;
            }
            try
            {
                string body = StreamText(part.Value);
                if (part.Name.Equals("Zone.Identifier", StringComparison.OrdinalIgnoreCase))
                {
                    int zone = Zone(body);
                    if (zone < 0) StreamResult(path, location, "ADS_UNCHECKED", "미확인", "출처 영역 해석 불가");
                    else if (zone >= 3) StreamResult(path, location, "ADS001", "참고", "인터넷 또는 제한된 영역 출처 표시");
                }
                // Use a neutral filename and no resolver even for metadata streams.
                streamSource = path;
                streamLabel = location;
                AnalyzeText("stream.txt", body, null);
            }
            catch (Exception e) when (e is DecoderFallbackException || e is InvalidDataException || e is RegexMatchTimeoutException)
            {
                StreamResult(path, location, "ADS_UNCHECKED", "미확인", "바이너리 또는 분석 불가");
            }
            finally { streamSource = streamLabel = null; }
        }
    }
}
