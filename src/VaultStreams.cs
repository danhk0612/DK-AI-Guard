using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

public sealed partial class Vault
{
    const int StreamTag = 0x31534441; // ADS1, inside the authenticated envelope
    const int StreamLimit = 16;
    const int StreamBytesLimit = 1024 * 1024;
    static readonly UnicodeEncoding StrictNames = new UnicodeEncoding(false, false, true);

    internal sealed class NamedData
    {
        internal string Name;
        internal byte[] Value;
    }

    static bool ValidName(string name)
    {
        return name.Length > 0 && name.Length <= 255 && name != "." && name != ".." &&
            name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.Any(Char.IsControl);
    }

    static SortedDictionary<string,int> Layout(FileStream file)
    {
        var names = new SortedDictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        var data = new byte[16384];
        if (!ReadStreams(file.SafeFileHandle, 7, data, data.Length))
            throw new NotSupportedException("스트림 목록을 확인할 수 없습니다.");
        bool main = false;
        int remaining = StreamBytesLimit;
        for (int pos = 0; ; )
        {
            if (pos > data.Length - 24) throw new InvalidDataException();
            int next = BitConverter.ToInt32(data, pos);
            int n = BitConverter.ToInt32(data, pos + 4);
            long length = BitConverter.ToInt64(data, pos + 8);
            if (n < 14 || n > 524 || n % 2 != 0 || n > data.Length - pos - 24 ||
                (next != 0 && (next < 24 + n || next > data.Length - pos))) throw new InvalidDataException();
            string full = StrictNames.GetString(data, pos + 24, n);
            if (full == "::$DATA" && !main) main = true;
            else
            {
                if (!full.StartsWith(":", StringComparison.Ordinal) || !full.EndsWith(":$DATA", StringComparison.Ordinal))
                    throw new NotSupportedException();
                string name = full.Substring(1, full.Length - 7);
                if (!ValidName(name) || names.ContainsKey(name) || names.Count >= StreamLimit ||
                    length < 0 || length > remaining) throw new NotSupportedException();
                names.Add(name, (int)length);
                remaining -= (int)length;
            }
            if (next == 0) break;
            pos += next;
        }
        if (!main) throw new InvalidDataException();
        return names;
    }

    // Only use a validated, single stream component on an already locked file.
    static FileStream OpenNamed(FileStream file, string path, string name, bool create)
    {
        var identity = Identify(file);
        if (!identity.HasValue || !ValidName(name)) throw new InvalidDataException();
        var handle = CreateFile(SkillScan.Extended(path) + ":" + name + ":$DATA",
            create ? 0xC0000000u : 0x80000000u, create ? FileShare.Delete : FileShare.Read,
            IntPtr.Zero, create ? FileMode.CreateNew : FileMode.Open, 0x00200000, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var stream = new FileStream(handle, create ? FileAccess.ReadWrite : FileAccess.Read);
            if (identity.Equals(Identify(stream))) return stream;
            stream.Dispose();
            throw new IOException("스트림의 파일 식별 정보가 다릅니다.");
        }
        catch { handle.Dispose(); throw; }
    }

    internal static NamedData[] CaptureStreams(FileStream file, string path)
    {
        var result = new List<NamedData>();
        foreach (var entry in Layout(file))
        using (var stream = OpenNamed(file, path, entry.Key, false))
        {
            var value = Read(stream, entry.Value);
            if (value.Length != entry.Value) throw new IOException("스트림 크기 변경");
            result.Add(new NamedData { Name = entry.Key, Value = value });
        }
        return result.ToArray();
    }

    static void CompareStreams(NamedData[] expected, NamedData[] actual)
    {
        if (expected.Length != actual.Length || expected.Where((s,i) =>
            s.Name != actual[i].Name || !s.Value.SequenceEqual(actual[i].Value)).Any())
            throw new IOException("추가 데이터 스트림이 변경되었습니다.");
    }

    static void WriteNamedData(BinaryWriter writer, NamedData[] streams)
    {
        if (streams.Length == 0) return;
        writer.Write(StreamTag);
        writer.Write(streams.Length);
        foreach (var stream in streams)
        {
            var name = StrictNames.GetBytes(stream.Name);
            writer.Write(name.Length);
            writer.Write(name);
            writer.Write(stream.Value.Length);
            writer.Write(stream.Value);
        }
    }

    static NamedData[] ReadNamedData(BinaryReader reader)
    {
        if (reader.ReadInt32() != StreamTag) throw new InvalidDataException();
        int count = reader.ReadInt32(), remaining = StreamBytesLimit;
        if (count < 1 || count > StreamLimit) throw new InvalidDataException();
        var streams = new NamedData[count];
        for (int i = 0; i < count; i++)
        {
            int n = reader.ReadInt32();
            if (n <= 0 || n > 510 || n % 2 != 0) throw new InvalidDataException();
            string name = StrictNames.GetString(reader.ReadBytes(n));
            int size = reader.ReadInt32();
            if (!ValidName(name) || (i != 0 && StringComparer.OrdinalIgnoreCase.Compare(streams[i-1].Name, name) >= 0)
                || size < 0 || size > remaining) throw new InvalidDataException();
            var value = reader.ReadBytes(size);
            if (value.Length != size) throw new InvalidDataException();
            streams[i] = new NamedData { Name = name, Value = value };
            remaining -= size;
        }
        if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException();
        return streams;
    }

    void RestoreStreams(FileStream file, string target, NamedData[] streams)
    {
        var opened = new List<FileStream>();
        try
        {
            // Open empty streams before delete-pending prevents new opens.
            foreach (var s in streams) opened.Add(OpenNamed(file, target, s.Name, true));
            Disposition(file.SafeFileHandle, true);
            for (int i = 0; i < streams.Length; i++)
            {
                var part = opened[i];
                var data = streams[i].Value;
                part.Write(data, 0, data.Length);
                part.Flush(true);
                Checkpoint?.Invoke("restore.stream");
                part.Position = 0;
                if (!data.SequenceEqual(Read(part, data.Length))) throw new IOException("스트림 복원 검증 실패");
            }
        }
        catch
        {
            SetFileInformationByHandle(file.SafeFileHandle, 4, new byte[] { 1 }, 1);
            throw;
        }
        finally { foreach (var part in opened) part.Dispose(); }
        var layout = Layout(file);
        if (layout.Count != streams.Length || streams.Any(s => !layout.ContainsKey(s.Name) || layout[s.Name] != s.Value.Length))
            throw new IOException("복원 스트림 목록 확인 실패");
    }
}
