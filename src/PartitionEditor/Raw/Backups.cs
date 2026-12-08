using System.Text.Json;

namespace PartitionEditor.Raw;

/// <summary>Saved copy of a disk's partition table, written automatically before every dangerous operation.</summary>
public sealed class TableBackup
{
    public int DiskNumber { get; set; }
    public string DiskName { get; set; } = "";
    public long DiskSize { get; set; }
    public int SectorSize { get; set; }
    public DateTime CreatedUtc { get; set; }
    public string Reason { get; set; } = "";
    public DriveLayout Layout { get; set; } = new();
    /// <summary>Raw copy of the first sectors (MBR + primary GPT) — for forensic recovery with other tools.</summary>
    public string HeadSectorsBase64 { get; set; } = "";
    /// <summary>Raw copy of the last sectors (backup GPT).</summary>
    public string TailSectorsBase64 { get; set; } = "";

    public string FilePath { get; set; } = "";
    public string Display => $"{CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · Disk {DiskNumber} ({DiskName}) · {(Layout.Style == 1 ? "GPT" : Layout.Style == 0 ? "MBR" : "RAW")}, {Layout.Used.Count()} partitions · {Reason}";
}

/// <summary>Progress journal for partition moves, so an interrupted move (power loss, crash) can be resumed.</summary>
public sealed class MoveJournal
{
    public int DiskNumber { get; set; }
    public long DiskSize { get; set; }
    public long OldOffset { get; set; }
    public long NewOffset { get; set; }
    public long Length { get; set; }
    public int ChunkSize { get; set; }
    public long ChunksDone { get; set; }
    public DateTime StartedUtc { get; set; }
    public string FilePath { get; set; } = "";
    public long TotalChunks => (Length + ChunkSize - 1) / ChunkSize;
    public string Display => $"Disk {DiskNumber}: move from {PartitionEditor.Core.Units.Format(OldOffset)} to {PartitionEditor.Core.Units.Format(NewOffset)}, " +
                             $"{ChunksDone}/{TotalChunks} chunks done (started {StartedUtc.ToLocalTime():g})";
}

public static class Backups
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>"Backups" next to the exe (portable). Falls back to LocalAppData if that folder is not writable.</summary>
    public static string Folder
    {
        get
        {
            var exeDir = AppContext.BaseDirectory;
            var portable = Path.Combine(exeDir, "PartitionEditor-Backups");
            try
            {
                Directory.CreateDirectory(portable);
                var probe = Path.Combine(portable, ".write-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return portable;
            }
            catch
            {
                var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PartitionEditor", "Backups");
                Directory.CreateDirectory(fallback);
                return fallback;
            }
        }
    }

    public static TableBackup SaveTable(RawDisk disk, string diskName, string reason)
    {
        var layout = disk.GetLayout();
        int ss = disk.SectorSize;
        int headLen = 2 * ss + 16384;  // MBR + GPT header + entry array
        int tailLen = ss + 16384;      // backup entry array + backup header
        var b = new TableBackup
        {
            DiskNumber = disk.Number,
            DiskName = diskName,
            DiskSize = disk.Size,
            SectorSize = ss,
            CreatedUtc = DateTime.UtcNow,
            Reason = reason,
            Layout = layout,
            HeadSectorsBase64 = Convert.ToBase64String(disk.ReadBytes(0, headLen)),
            TailSectorsBase64 = Convert.ToBase64String(disk.ReadBytes(disk.Size - tailLen, tailLen)),
        };
        var path = Path.Combine(Folder, $"table-disk{disk.Number}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(b, Json));
        b.FilePath = path;
        return b;
    }

    public static List<TableBackup> ListTables()
    {
        var list = new List<TableBackup>();
        foreach (var f in Directory.EnumerateFiles(Folder, "table-disk*.json"))
        {
            try
            {
                var b = JsonSerializer.Deserialize<TableBackup>(File.ReadAllText(f));
                if (b != null) { b.FilePath = f; list.Add(b); }
            }
            catch { }
        }
        return list.OrderByDescending(b => b.CreatedUtc).ToList();
    }

    public static void SaveJournal(MoveJournal j)
    {
        if (string.IsNullOrEmpty(j.FilePath)) j.FilePath = Path.Combine(Folder, $"move-journal-disk{j.DiskNumber}.json");
        var tmp = j.FilePath + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            JsonSerializer.Serialize(fs, j, Json);
            fs.Flush(true);
        }
        File.Move(tmp, j.FilePath, true);
    }

    public static List<MoveJournal> ListJournals()
    {
        var list = new List<MoveJournal>();
        foreach (var f in Directory.EnumerateFiles(Folder, "move-journal-disk*.json"))
        {
            try
            {
                var j = JsonSerializer.Deserialize<MoveJournal>(File.ReadAllText(f));
                if (j != null) { j.FilePath = f; list.Add(j); }
            }
            catch { }
        }
        return list;
    }

    public static void DeleteJournal(MoveJournal j)
    {
        try { File.Delete(j.FilePath); } catch { }
    }
}
