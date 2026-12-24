using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

public sealed class ScanRecord
{
    public DateTime Time { get; private set; }
    public string Kind { get; private set; }
    public string Summary { get; private set; }
    public string Report { get; private set; }
    public string[] Paths { get; private set; }
    public string Scope => Paths.Length == 0 ? Kind : Kind + " · " + Paths.Length + "곳";
    public string Share
    {
        get
        {
            // Indexes may be edited. Only export allow-listed state and numeric totals.
            string safe = System.Text.RegularExpressions.Regex.IsMatch(Summary,
                @"\A(?:중단|부분 완료|검사 대상 없음|완료)  ·  분석 [0-9]{1,10}건  ·  검토 [0-9]{1,10}건  ·  미확인 [0-9]{1,10}건\z")
                ? Summary : "집계 확인 불가";
            return "DK AI Guard\r\n" + Time.ToString("yyyy-MM-dd") + "\r\n선택 경로 " + Paths.Length + "곳\r\n" + safe;
        }
    }

    public static ScanRecord Create(string report, string kind, string[] paths, string summary)
    {
        return new ScanRecord { Time = DateTime.Now, Report = report, Kind = kind, Paths = paths, Summary = summary };
    }

    public void Save()
    {
        using (var w = new StreamWriter(new FileStream(Report + ".index", FileMode.CreateNew, FileAccess.Write), Encoding.UTF8))
        {
            w.WriteLine(Kind);
            w.WriteLine(Summary);
            foreach (var path in Paths) w.WriteLine(path);
        }
    }

    public static IEnumerable<ScanRecord> Load(string folder)
    {
        if (!Directory.Exists(folder)) yield break;
        foreach (string name in Directory.EnumerateFiles(folder, "*.txt.index").OrderByDescending(p => p).Take(500))
        {
            ScanRecord item;
            try
            {
                var file = new FileInfo(name);
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > 1048576) continue;
                var data = File.ReadAllLines(name);
                if (data.Length < 2) continue;
                item = Create(name.Substring(0, name.Length - 6), data[0], data.Skip(2).ToArray(), data[1]);
                item.Time = file.LastWriteTime;
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            yield return item;
        }
    }
}
