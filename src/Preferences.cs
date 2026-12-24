using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;

public sealed class Preferences
{
    public bool KeepTray, ResumeWatch, IncludeExisting;
    public int RetentionDays;
    public string[] Paths = new string[0];

    public static Preferences Load(string path)
    {
        if (!File.Exists(path)) return new Preferences();
        if (new FileInfo(path).Length > 1048576) throw new InvalidDataException();
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
        string[] rows = Encoding.UTF8.GetString(bytes).Split('\n');
        if (rows.Length < 5 || rows[0] != "DKAI-PREF-2" || rows.Length > 37 ||
            rows.Skip(1).Take(3).Any(s => s != "1" && s != "0")) throw new InvalidDataException();
        int days;
        if (!Int32.TryParse(rows[4],out days) || days < 0 || days > 3650) throw new InvalidDataException();
        return new Preferences { KeepTray = rows[1] == "1", ResumeWatch = rows[2] == "1",
            IncludeExisting = rows[3] == "1", RetentionDays = days, Paths = rows.Skip(5).ToArray() };
    }

    public void Save(string path)
    {
        if (RetentionDays < 0 || RetentionDays > 3650 || Paths.Length > 32 || Paths.Any(p => p.Contains("\n"))) throw new InvalidDataException();
        var rows = new[] { "DKAI-PREF-2", KeepTray ? "1" : "0", ResumeWatch ? "1" : "0", IncludeExisting ? "1" : "0", RetentionDays.ToString() }.Concat(Paths);
        byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(String.Join("\n",rows)),null,DataProtectionScope.CurrentUser);
        string temp = path + "." + Guid.NewGuid().ToString("N");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write))
            {
                created = true;
                stream.Write(data,0,data.Length);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
        }
        catch
        {
            if (created)
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
    }
}
