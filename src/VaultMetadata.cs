using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public sealed partial class Vault
{
    // Versioned suffix inside the DPAPI envelope. Older records had zero or four suffix bytes.
    const int MetadataTag = 0x314D4B44;
    const int MetadataBytes = 36;
    const FileAttributes RestoreMask = FileAttributes.ReadOnly | FileAttributes.Archive | FileAttributes.NotContentIndexed;

    [StructLayout(LayoutKind.Sequential)]
    internal struct BasicInfo
    {
        public long Creation, Access, Modified, Change;
        public FileAttributes Attributes;
    }

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")]
    static extern bool ReadBasic(SafeFileHandle handle, int kind, out BasicInfo data, int size);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetFileInformationByHandle")]
    static extern bool WriteBasic(SafeFileHandle handle, int kind, ref BasicInfo data, int size);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")]
    static extern bool ReadStreams(SafeFileHandle handle, int kind, [Out] byte[] data, int size);

    // Automatic actions and empty reservations must not contain any named streams.
    static bool SingleStream(FileStream file)
    {
        var data = new byte[1024];
        return ReadStreams(file.SafeFileHandle, 7, data, data.Length) &&
            BitConverter.ToInt32(data, 0) == 0 && BitConverter.ToInt32(data, 4) == 14 &&
            System.Text.Encoding.Unicode.GetString(data, 24, 14) == "::$DATA";
    }

    static BasicInfo Snapshot(FileStream file)
    {
        BasicInfo info;
        if (!ReadBasic(file.SafeFileHandle, 0, out info, Marshal.SizeOf(typeof(BasicInfo))))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return info;
    }

    static void WriteMetadata(BinaryWriter writer, BasicInfo info, int days)
    {
        writer.Write(MetadataTag);
        writer.Write(days);
        writer.Write(info.Creation);
        writer.Write(info.Access);
        writer.Write(info.Modified);
        writer.Write((int)info.Attributes);
    }

    static void ReadMetadata(BinaryReader reader, VaultItem item)
    {
        if (reader.ReadInt32() != MetadataTag) throw new InvalidDataException();
        int days = reader.ReadInt32();
        if (days < 0 || days > 3650) throw new InvalidDataException();
        if (days > 0) item.ExpiresUtc = item.CreatedUtc.AddDays(days);
        item.OriginalCreatedUtc = DateTime.FromFileTimeUtc(reader.ReadInt64());
        item.OriginalAccessUtc = DateTime.FromFileTimeUtc(reader.ReadInt64());
        item.OriginalModifiedUtc = DateTime.FromFileTimeUtc(reader.ReadInt64());
        item.OriginalAttributes = (FileAttributes)reader.ReadInt32();
    }

    static void VerifyMetadata(FileStream file, VaultItem item)
    {
        if (!item.OriginalCreatedUtc.HasValue) return;
        var actual = Snapshot(file);
        // Last access can advance when Windows or another reader opens the restored file.
        if (actual.Creation != item.OriginalCreatedUtc.Value.ToFileTimeUtc() ||
            actual.Modified != item.OriginalModifiedUtc.Value.ToFileTimeUtc() ||
            (actual.Attributes & RestoreMask) != (item.OriginalAttributes.Value & RestoreMask)) throw new IOException("파일 시각, 속성 또는 데이터 스트림 확인 필요");
    }

    static void ApplyMetadata(FileStream file, VaultItem item)
    {
        if (!item.OriginalCreatedUtc.HasValue) return;
        var attributes = item.OriginalAttributes.Value & RestoreMask;
        var info = new BasicInfo {
            Creation = item.OriginalCreatedUtc.Value.ToFileTimeUtc(),
            Access = item.OriginalAccessUtc.Value.ToFileTimeUtc(),
            Modified = item.OriginalModifiedUtc.Value.ToFileTimeUtc(),
            Attributes = attributes == 0 ? FileAttributes.Normal : attributes
        };
        if (!WriteBasic(file.SafeFileHandle, 0, ref info, Marshal.SizeOf(typeof(BasicInfo))))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        VerifyMetadata(file, item);
    }
}
