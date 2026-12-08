using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Text.RegularExpressions;

namespace PartitionEditor.Core;

/// <summary>
/// Explains why Windows will not shrink a volume further. Windows' own shrink query (the one behind
/// MSFT_Partition.GetSupportedSize) logs Application event 259 "the last unmovable file appears to be: …";
/// we read that and add what we can see ourselves (page/hibernation/swap files, restore-point storage).
/// </summary>
public static class ShrinkAnalysis
{
    public sealed record Finding(string What, string Why, string Fix);

    /// <summary>True when the shrink limit is well above what the files actually need.</summary>
    public static bool IsLimited(PartModel p, long minSize) =>
        p.FreeBytes is { } free && minSize > (p.Size - free) + Math.Max(Units.GiB, p.Size / 20);

    public static List<Finding> Explain(PartModel p, DateTime querySince)
    {
        var list = new List<Finding>();
        if (LastUnmovableFile(p, querySince) is { } blocker) list.Add(Describe(blocker, p));

        string? root = p.DriveLetter is { } l ? l + ":\\" : p.VolumePath;
        if (root != null)
        {
            foreach (var (name, why, fix) in new[]
                     {
                         ("pagefile.sys", "the page file (virtual memory) cannot be moved while Windows runs",
                             "System › About › Advanced system settings › Performance › Advanced › Virtual memory: set this drive to 'No paging file', restart, shrink, then turn it back on."),
                         ("hiberfil.sys", "the hibernation file cannot be moved while Windows runs",
                             "Run  powercfg /h off  as administrator, shrink, then  powercfg /h on  (turns hibernation / Fast Startup off meanwhile)."),
                         ("swapfile.sys", "the swap file for Store apps is tied to the page file",
                             "Disappears together with the page file (see page file)."),
                     })
            {
                long size = FileSize(Path.Combine(root, name));
                if (size > 0) list.Add(new Finding($"{name} ({Units.Format(size)})", why, fix));
            }
        }
        if (p.VolumePath is { } vp && ShadowStorageUsed(vp) is { } used && used > 0)
            list.Add(new Finding($"Restore points / shadow copies ({Units.Format(used)})",
                "System Restore snapshots live in 'System Volume Information' and are not moved by a shrink",
                "Control Panel › Recovery › Configure System Restore: delete restore points for this drive (or turn protection off), shrink, then turn it back on."));
        if (list.Count == 0)
            list.Add(new Finding("An unmovable NTFS file", "Windows reported no specific file",
                "Run Optimize on the volume, then try again. Files that still won't move can only be moved offline (boot from a rescue medium)."));
        return list;
    }

    private static Finding Describe(string file, PartModel p)
    {
        string drive = p.DriveLetter is { } l ? l + ":" : "the volume";
        string f = file.TrimStart('\\');
        if (f.StartsWith("$Extend\\$UsnJrnl", StringComparison.OrdinalIgnoreCase))
            return new Finding("NTFS change journal ($UsnJrnl) — last unmovable file",
                "the USN journal records file changes for indexing/backup and Windows never moves it",
                $"Run  fsutil usn deletejournal /d {drive}  as administrator, shrink right away, then Windows recreates the journal on its own.");
        if (f.StartsWith("$Mft", StringComparison.OrdinalIgnoreCase) || f.StartsWith("$LogFile", StringComparison.OrdinalIgnoreCase))
            return new Finding($"NTFS metadata ({f}) — last unmovable file",
                "the master file table / log never moves while the volume is mounted",
                "Optimize first (it may compact behind it). Otherwise only an offline move from a rescue medium gets past it.");
        if (f.Contains("System Volume Information", StringComparison.OrdinalIgnoreCase))
            return new Finding("Restore point data — last unmovable file", "System Restore snapshots are not moved",
                "Delete restore points for this drive (Control Panel › Recovery › Configure System Restore), shrink, re-enable.");
        if (f.EndsWith("pagefile.sys", StringComparison.OrdinalIgnoreCase) || f.EndsWith("swapfile.sys", StringComparison.OrdinalIgnoreCase))
            return new Finding($"{f} — last unmovable file", "the page file cannot be moved while Windows runs",
                "Turn the page file off for this drive, restart, shrink, turn it back on.");
        if (f.EndsWith("hiberfil.sys", StringComparison.OrdinalIgnoreCase))
            return new Finding("hiberfil.sys — last unmovable file", "the hibernation file cannot be moved while Windows runs",
                "powercfg /h off, shrink, powercfg /h on.");
        return new Finding($"{file} — last unmovable file", "Windows reports this file as the one that stops the shrink",
            "Close programs that use it, or delete/move it if you know what it is; run Optimize and try again.");
    }

    /// <summary>Newest event 259 (Microsoft-Windows-Defrag) about this volume since the query started.</summary>
    private static string? LastUnmovableFile(PartModel p, DateTime since)
    {
        try
        {
            string q = $"*[System[(EventID=259) and TimeCreated[@SystemTime>='{since.ToUniversalTime().AddSeconds(-5):o}']]]";
            using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, q) { ReverseDirection = true });
            for (var e = reader.ReadEvent(); e != null; e = reader.ReadEvent())
            {
                using (e)
                {
                    string msg = e.FormatDescription() ?? string.Join("\n", e.Properties.Select(x => x.Value?.ToString()));
                    bool ours = (p.DriveLetter is { } l && msg.Contains($"({l}:)", StringComparison.OrdinalIgnoreCase)) ||
                                (p.VolumePath is { } v && msg.Contains(v.TrimEnd('\\').Replace(@"\\?\", ""), StringComparison.OrdinalIgnoreCase));
                    if (!ours) continue;
                    var m = Regex.Match(msg, @"-\s[^\r\n:]*:\s*(\\[^\r\n]+)");
                    if (m.Success) return m.Groups[1].Value.Trim();
                }
            }
        }
        catch { /* event log unavailable — fall back to our own checks */ }
        return null;
    }

    private static long FileSize(string path)
    {
        try
        {
            // FindFirstFile metadata works even for locked system files like pagefile.sys.
            var dir = new DirectoryInfo(Path.GetDirectoryName(path)!);
            var fi = dir.EnumerateFiles(Path.GetFileName(path), new System.IO.EnumerationOptions { AttributesToSkip = 0 }).FirstOrDefault();
            return fi?.Length ?? 0;
        }
        catch { return 0; }
    }

    private static long? ShadowStorageUsed(string volumeGuidPath)
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT Volume, UsedSpace FROM Win32_ShadowStorage");
            foreach (ManagementObject o in s.Get())
            {
                if (o["Volume"]?.ToString() is { } vref && vref.Replace(@"\\", @"\").Contains(volumeGuidPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return Convert.ToInt64(o["UsedSpace"]);
            }
        }
        catch { }
        return null;
    }
}
