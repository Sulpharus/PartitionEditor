using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Serialization;

namespace PartitionEditor.Raw;

/// <summary>One entry of a partition table as Windows' partition manager sees it (PARTITION_INFORMATION_EX).</summary>
public sealed class LayoutEntry
{
    public long StartingOffset { get; set; }
    public long Length { get; set; }
    public int PartitionNumber { get; set; }
    public bool Rewrite { get; set; }
    // MBR
    public byte MbrType { get; set; }
    public bool BootIndicator { get; set; }
    public uint HiddenSectors { get; set; }
    // GPT
    public Guid GptType { get; set; }
    public Guid GptId { get; set; }
    public ulong GptAttributes { get; set; }
    public string GptName { get; set; } = "";

    [JsonIgnore] public long End => StartingOffset + Length;
    public LayoutEntry Clone() => (LayoutEntry)MemberwiseClone();
}

/// <summary>DRIVE_LAYOUT_INFORMATION_EX, serialized by hand so the byte layout is exact (x64).</summary>
public sealed class DriveLayout
{
    public const int HeaderSize = 48;
    public const int EntrySize = 144;
    public const ulong GptAttrNoDriveLetter = 0x8000000000000000;
    public const ulong GptAttrHidden = 0x4000000000000000;
    public const ulong GptAttrShadowCopy = 0x2000000000000000;
    public const ulong GptAttrReadOnly = 0x1000000000000000;
    public const ulong GptAttrRequired = 0x0000000000000001;

    public int Style { get; set; }                 // 0 = MBR, 1 = GPT, 2 = RAW
    public uint MbrSignature { get; set; }
    public Guid GptDiskId { get; set; }
    public long GptStartingUsableOffset { get; set; }
    public long GptUsableLength { get; set; }
    public uint GptMaxPartitionCount { get; set; } = 128;
    public List<LayoutEntry> Entries { get; set; } = [];

    /// <summary>Real partitions only (MBR layouts contain empty placeholder slots).</summary>
    [JsonIgnore]
    public IEnumerable<LayoutEntry> Used => Style == 0 ? Entries.Where(e => e.MbrType != 0 && e.Length > 0) : Entries.Where(e => e.Length > 0);

    public static DriveLayout Parse(byte[] b)
    {
        var l = new DriveLayout
        {
            Style = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(0)),
        };
        int count = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4));
        if (l.Style == 0)
        {
            l.MbrSignature = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(8));
        }
        else if (l.Style == 1)
        {
            l.GptDiskId = new Guid(b.AsSpan(8, 16));
            l.GptStartingUsableOffset = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(24));
            l.GptUsableLength = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(32));
            l.GptMaxPartitionCount = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(40));
        }
        for (int i = 0; i < count; i++)
        {
            int o = HeaderSize + i * EntrySize;
            if (o + EntrySize > b.Length) break;
            var s = b.AsSpan(o, EntrySize);
            var e = new LayoutEntry
            {
                StartingOffset = BinaryPrimitives.ReadInt64LittleEndian(s[8..]),
                Length = BinaryPrimitives.ReadInt64LittleEndian(s[16..]),
                PartitionNumber = BinaryPrimitives.ReadInt32LittleEndian(s[24..]),
            };
            int pstyle = BinaryPrimitives.ReadInt32LittleEndian(s);
            if (pstyle == 0)
            {
                e.MbrType = s[32];
                e.BootIndicator = s[33] != 0;
                e.HiddenSectors = BinaryPrimitives.ReadUInt32LittleEndian(s[36..]);
            }
            else if (pstyle == 1)
            {
                e.GptType = new Guid(s.Slice(32, 16));
                e.GptId = new Guid(s.Slice(48, 16));
                e.GptAttributes = BinaryPrimitives.ReadUInt64LittleEndian(s[64..]);
                e.GptName = Encoding.Unicode.GetString(s.Slice(72, 72)).TrimEnd('\0');
            }
            l.Entries.Add(e);
        }
        return l;
    }

    public byte[] Serialize()
    {
        var entries = Entries;
        if (Style == 0)
        {
            // MBR layouts must contain a multiple of 4 entries.
            entries = [.. Entries];
            while (entries.Count % 4 != 0 || entries.Count == 0) entries.Add(new LayoutEntry());
        }
        var b = new byte[HeaderSize + EntrySize * entries.Count];
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0), Style);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), entries.Count);
        if (Style == 0)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), MbrSignature);
        }
        else if (Style == 1)
        {
            GptDiskId.TryWriteBytes(b.AsSpan(8, 16));
            BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(24), GptStartingUsableOffset);
            BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(32), GptUsableLength);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(40), GptMaxPartitionCount);
        }
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            var s = b.AsSpan(HeaderSize + i * EntrySize, EntrySize);
            BinaryPrimitives.WriteInt32LittleEndian(s, Style);
            BinaryPrimitives.WriteInt64LittleEndian(s[8..], e.StartingOffset);
            BinaryPrimitives.WriteInt64LittleEndian(s[16..], e.Length);
            BinaryPrimitives.WriteInt32LittleEndian(s[24..], e.PartitionNumber);
            s[28] = (byte)(e.Rewrite ? 1 : 0);
            if (Style == 0)
            {
                s[32] = e.MbrType;
                s[33] = (byte)(e.BootIndicator ? 1 : 0);
                s[34] = (byte)(e.MbrType != 0 && e.Length > 0 ? 1 : 0); // RecognizedPartition — never on empty slots
                BinaryPrimitives.WriteUInt32LittleEndian(s[36..], e.HiddenSectors);
            }
            else
            {
                e.GptType.TryWriteBytes(s.Slice(32, 16));
                e.GptId.TryWriteBytes(s.Slice(48, 16));
                BinaryPrimitives.WriteUInt64LittleEndian(s[64..], e.GptAttributes);
                var name = Encoding.Unicode.GetBytes(e.GptName.Length > 36 ? e.GptName[..36] : e.GptName);
                name.CopyTo(s.Slice(72, 72));
            }
        }
        return b;
    }

    public static byte[] CreateDiskBuffer(int style, uint mbrSignature, Guid gptDiskId, uint maxPartitions = 128)
    {
        // CREATE_DISK: PARTITION_STYLE (4) + union { MBR: DWORD Signature; GPT: GUID DiskId; DWORD MaxPartitionCount } → 24 bytes
        var b = new byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(b, style);
        if (style == 0) BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), mbrSignature);
        else
        {
            gptDiskId.TryWriteBytes(b.AsSpan(4, 16));
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(20), maxPartitions);
        }
        return b;
    }

    public DriveLayout Clone()
    {
        var c = (DriveLayout)MemberwiseClone();
        c.Entries = Entries.Select(e => e.Clone()).ToList();
        return c;
    }
}
