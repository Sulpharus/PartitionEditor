using System.Diagnostics;
using System.Security.Cryptography;
using PartitionEditor.Core;
using PartitionEditor.Raw;

namespace PartitionEditor;

/// <summary>
/// Headless end-to-end test: PartitionEditor.exe --selftest [--log path]
/// Creates throwaway VHDX files, runs every native and dangerous operation against them, verifies
/// data integrity with SHA-256 after each step, then detaches and deletes them. Never touches real disks.
/// </summary>
public static class SelfTest
{
    private static StreamWriter _log = null!;
    private static int _failures;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private static void Log(string s)
    {
        var line = $"[{Clock.Elapsed:mm\\:ss\\.f}] {s}";
        _log.WriteLine(line);
        _log.Flush();
    }

    public static int Run(string[] args)
    {
        int li = Array.FindIndex(args, a => a.Equals("--log", StringComparison.OrdinalIgnoreCase));
        string logPath = li >= 0 && li + 1 < args.Length ? args[li + 1] : Path.Combine(AppContext.BaseDirectory, "selftest.log");
        _log = new StreamWriter(logPath, false);
        Log("Partition Editor self-test");
        App.Dangerous.Log = s => Log("    · " + s);
        string? Opt(string name) { int i = Array.FindIndex(args, x => x.Equals(name, StringComparison.OrdinalIgnoreCase)); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        // --dir puts the throwaway VHDXs on another drive (their I/O lands on whatever disk hosts them);
        // --sectors 4096 re-runs one round only.
        var dir = Opt("--dir") ?? Path.Combine(Path.GetTempPath(), "PartitionEditorSelfTest");
        Directory.CreateDirectory(dir);
        var sizes = Opt("--sectors")?.Split(',').Select(int.Parse).ToArray() ?? [512, 4096];
        foreach (int ss in sizes)
        {
            Log($"================ sector size {ss} ================");
            var a = Path.Combine(dir, $"a-{ss}.vhdx");
            var b = Path.Combine(dir, $"b-{ss}.vhdx");
            foreach (var f in new[] { a, b }) // leftovers of an interrupted run
            {
                try { VirtualDisk.Detach(f); } catch { }
                try { File.Delete(f); } catch { }
            }
            try { RunSuite(a, b, ss); }
            catch (Exception ex) { Fail("suite aborted: " + ex); }
            finally
            {
                foreach (var f in new[] { a, b })
                {
                    try { VirtualDisk.Detach(f); } catch { }
                    try { File.Delete(f); } catch { }
                }
            }
        }
        Log(_failures == 0 ? "ALL TESTS PASSED" : $"{_failures} FAILURE(S)");
        _log.Dispose();
        return _failures == 0 ? 0 : 1;
    }


    private static void Fail(string msg) { _failures++; Log("FAIL: " + msg); }
    private static void Pass(string msg) => Log("PASS: " + msg);
    private static void Check(bool ok, string what) { if (ok) Pass(what); else Fail(what); }

    private static void Step(string name, Action a)
    {
        Log("-- " + name);
        try { a(); }
        catch (Exception ex) { Fail($"{name}: {ex.GetType().Name}: {ex.Message}"); throw; }
    }

    /// <summary>Like Step, but a failure is recorded without aborting the rest of the suite.</summary>
    private static void SoftStep(string name, Action a)
    {
        try { Step(name, a); } catch { }
    }

    /// <summary>Logs what the raw table, the volume manager and the Storage API each report for a disk.</summary>
    private static void Diag(int disk, string when)
    {
        try
        {
            Log($"    diag ({when}):");
            try
            {
                using var s = new System.Management.ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", $"SELECT * FROM MSFT_Disk WHERE Number={disk}");
                foreach (System.Management.ManagementObject o in s.Get())
                    Log($"      disk: offline={o["IsOffline"]} reason={o["OfflineReason"]} ro={o["IsReadOnly"]} sig={o["Signature"]} guid={o["Guid"]} style={o["PartitionStyle"]} op={string.Join(",", (ushort[]?)o["OperationalStatus"] ?? [])}");
            }
            catch (Exception ex) { Log("      disk query failed: " + ex.Message); }
            foreach (var e in App.Dangerous.ReadLayout(disk).Used)
                Log($"      entry #{e.PartitionNumber} @{e.StartingOffset} len={e.Length} mbr=0x{e.MbrType:X2} hidden={e.HiddenSectors} gpt={e.GptType}");
            foreach (var v in VolumeLock.FindVolumes(disk)) Log("      volume " + v);
            foreach (var p in Disk(disk).Partitions)
                Log($"      part @{p.Offset} vol={p.VolumePath ?? "null"} fs={p.FileSystem ?? "null"} letter={p.DriveLetter?.ToString() ?? "-"}");
        }
        catch (Exception ex) { Log("      diag failed: " + ex.Message); }
    }

    private static DiskModel Disk(int n)
    {
        App.Storage.RescanHost();
        return App.Storage.GetDisk(n) ?? throw new Exception($"disk {n} vanished");
    }

    private static void Apply(params PendingOperation[] ops)
    {
        App.Queue.SetRealDisks(App.Storage.GetDisks());
        foreach (var op in ops) App.Queue.Add(op);
        var (done, err) = App.Queue.Execute(App.Storage, s => Log("    " + s));
        App.Queue.Clear();
        if (err != null) throw new Exception($"queue failed after {done} op(s): {err.Message}");
    }

    /// <summary>Waits until Windows has mounted the partition at this offset with a filesystem.</summary>
    private static PartModel WaitMounted(int disk, long offset, string? fs = null)
    {
        string last = "";
        for (int i = 0; i < 40; i++)
        {
            var d = Disk(disk);
            var p = d.FindPartition(offset);
            last = p == null ? $"no partition (offline={d.IsOffline}, ro={d.IsReadOnly}, parts={string.Join(",", d.Partitions.Select(x => Units.Format(x.Offset)))})"
                             : $"vol={p.VolumePath ?? "null"} fs={p.FileSystem ?? "null"} offline={d.IsOffline} ro={d.IsReadOnly}";
            if (p?.VolumePath != null && p.FileSystem is not null and not "RAW" && (fs == null || p.FileSystem.Equals(fs, StringComparison.OrdinalIgnoreCase)))
            {
                try { Directory.GetFiles(p.VolumePath); return p; } catch (Exception ex) { last += " list=" + ex.GetType().Name + ": " + ex.Message; }
            }
            Thread.Sleep(500);
        }
        throw new Exception($"partition at {Units.Format(offset)} on disk {disk} did not mount{(fs != null ? " as " + fs : "")} — last seen: {last}");
    }

    private static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    private static void RunSuite(string vhdA, string vhdB, int ss)
    {
        const long M = Units.MiB;
        int a = -1, b = -1;
        long B = 0; // first usable aligned offset after Windows initializes the disk
        string expected = "";

        Step("create + attach VHDX", () =>
        {
            VirtualDisk.Create(vhdA, 3 * Units.GiB, false, ss);
            a = VirtualDisk.Attach(vhdA, false);
            Check(a > 0, $"attached as disk {a}");
            var d = Disk(a);
            Check(d.Style == PartitionStyle.Raw && d.LogicalSectorSize == ss, $"disk {a} is RAW with {d.LogicalSectorSize}-byte sectors");
            Check(!d.IsProtected, "disk is not protected");
        });

        // ---------------------------------------------------------------- native engine
        Step("native: initialize GPT", () =>
        {
            Apply(new InitializeDiskOp { DiskNumber = a, Style = PartitionStyle.Gpt });
            var di = Disk(a);
            Check(di.Style == PartitionStyle.Gpt, "disk is GPT");
            foreach (var p in di.Partitions) Log($"    existing partition: {p.TypeName} @ {p.Offset} size {p.Size}");
            B = di.FreeRegions().First().Offset;
            Log($"    first free offset: {B}");
        });

        Step("native: create NTFS, FAT32, exFAT partitions", () =>
        {
            Apply(
                new CreatePartitionOp { DiskNumber = a, Offset = B, Size = 512 * M, GptType = PartitionTypes.BasicData, Format = new("NTFS", "PE_NTFS") },
                new CreatePartitionOp { DiskNumber = a, Offset = (B + 512 * M), Size = 320 * M, GptType = PartitionTypes.BasicData, Format = new("FAT32", "PE_FAT") },
                new CreatePartitionOp { DiskNumber = a, Offset = (B + 832 * M), Size = 256 * M, GptType = PartitionTypes.BasicData, Format = new("exFAT", "PE_EXFAT") });
            var d = Disk(a);
            Check(d.FindPartition(B)?.FileSystem == "NTFS", "NTFS present");
            Check(d.FindPartition((B + 512 * M))?.FileSystem == "FAT32", "FAT32 present");
            Check(d.FindPartition((B + 832 * M))?.FileSystem == "exFAT", "exFAT present");
        });

        Step("write test file", () =>
        {
            var p = WaitMounted(a, B, "NTFS");
            var data = RandomNumberGenerator.GetBytes(24 * 1024 * 1024 + 123);
            var f = Path.Combine(p.VolumePath!, "pe-test.bin");
            File.WriteAllBytes(f, data);
            expected = Convert.ToHexString(SHA256.HashData(data));
            Check(Hash(f) == expected, "file written and read back");
        });

        void VerifyAt(int disk, long off, string what)
        {
            var p = WaitMounted(disk, off);
            Check(Hash(Path.Combine(p.VolumePath!, "pe-test.bin")) == expected, what);
        }

        Step("native: shrink, extend, label, letters, attributes", () =>
        {
            Apply(new ResizePartitionOp { DiskNumber = a, Offset = B, OldSize = 512 * M, NewSize = 400 * M, Name = "P1" });
            Check(Disk(a).FindPartition(B)?.Size == 400 * M, "shrunk to 400 MiB");
            Apply(new ResizePartitionOp { DiskNumber = a, Offset = B, OldSize = 400 * M, NewSize = 450 * M, Name = "P1" });
            Check(Disk(a).FindPartition(B)?.Size == 450 * M, "extended to 450 MiB");
            Apply(new SetLabelOp { DiskNumber = a, Offset = B, Label = "PE_RENAMED", Name = "P1" });
            Check(Disk(a).FindPartition(B)?.Label == "PE_RENAMED", "label changed");
            Apply(new ChangeLetterOp { DiskNumber = a, Offset = (B + 512 * M), Mode = LetterMode.Auto, Name = "P2" });
            var letter = Disk(a).FindPartition((B + 512 * M))?.DriveLetter;
            Check(letter != null, $"auto letter assigned ({letter}:)");
            Apply(new ChangeLetterOp { DiskNumber = a, Offset = (B + 512 * M), Mode = LetterMode.None, OldLetter = letter, Name = "P2" });
            Check(Disk(a).FindPartition((B + 512 * M))?.DriveLetter == null, "letter removed");
            Apply(new SetAttributesOp { DiskNumber = a, Offset = (B + 832 * M), NoDefaultLetter = true, Name = "P3" });
            Check(Disk(a).FindPartition((B + 832 * M))?.NoDefaultDriveLetter == true, "no-default-letter set");
            Apply(new FormatOp { DiskNumber = a, Offset = (B + 832 * M), Options = new("NTFS", "PE_REFMT"), Name = "P3" });
            Check(WaitMounted(a, (B + 832 * M)).FileSystem == "NTFS", "reformatted exFAT → NTFS");
            VerifyAt(a, B, "test file intact after native ops");
        });

        Step("native: queue rejects invalid plans", () =>
        {
            App.Queue.SetRealDisks(App.Storage.GetDisks());
            bool rejected = false;
            try { App.Queue.Add(new CreatePartitionOp { DiskNumber = a, Offset = (B + M), Size = 10 * M }); }
            catch (InvalidOperationPlanException) { rejected = true; }
            Check(rejected, "overlapping create rejected");
            rejected = false;
            try { App.Queue.Add(new ResizePartitionOp { DiskNumber = a, Offset = (B + 512 * M), OldSize = 320 * M, NewSize = 400 * M }); }
            catch (InvalidOperationPlanException) { rejected = true; }
            Check(rejected, "FAT32 resize rejected");
            App.Queue.Clear();
        });

        Step("native: delete partition", () =>
        {
            Apply(new DeletePartitionOp { DiskNumber = a, Offset = (B + 832 * M), Name = "P3" });
            Check(Disk(a).FindPartition((B + 832 * M)) == null, "deleted");
        });

        // ---------------------------------------------------------------- dangerous engine
        var t = App.Dangerous;
        Step("dangerous: move right (overlapping)", () =>
        {
            t.Move(a, B, (B + 32 * M), null);
            Check(Disk(a).FindPartition((B + 32 * M))?.Size == 450 * M, "partition now at 33 MiB");
            VerifyAt(a, (B + 32 * M), "file intact after move right");
            Check(Backups.ListJournals().All(j => j.DiskNumber != a), "journal removed");
        });

        Step("dangerous: move left", () =>
        {
            t.Move(a, (B + 32 * M), (B + M), null);
            VerifyAt(a, (B + M), "file intact after move left");
        });

        Step("dangerous: copy partition into free space", () =>
        {
            t.ClonePartition(a, (B + M), a, (B + 900 * M), null, CancellationToken.None);
            VerifyAt(a, (B + 900 * M), "copied file intact");
            VerifyAt(a, (B + M), "original still intact");
        });

        Step("dangerous: large-FAT32 formatter", () =>
        {
            t.FormatFat32(a, (B + 900 * M), "PE_BIGFAT", 0, null);
            var p = WaitMounted(a, (B + 900 * M), "FAT32");
            Check(p.FileSystem == "FAT32", "Windows mounts it as FAT32");
            var f = Path.Combine(p.VolumePath!, "hello.txt");
            File.WriteAllText(f, "hello fat32");
            Check(File.ReadAllText(f) == "hello fat32", "FAT32 is writable");
            // Storage-service scan (same engine as chkdsk /scan) — works even where launching chkdsk.exe is blocked.
            uint st = App.Storage.ScanVolume(a, (B + 900 * M));
            Check(st == 0, $"file-system scan finds no errors (status {st})");
        });

        var img = Path.Combine(Path.GetDirectoryName(vhdA)!, $"p1-{ss}.img");
        Step("dangerous: image → wipe → restore", () =>
        {
            t.ImageToFile(new(a, (B + M)), img, false, null, CancellationToken.None);
            Check(new FileInfo(img).Length == 450 * M, "image size matches");
            t.Wipe(new(a, (B + M)), DangerousTools.WipeMethod.Zero, null, CancellationToken.None);
            Thread.Sleep(1500);
            var p = Disk(a).FindPartition((B + M));
            Check(p?.FileSystem is null or "RAW", $"partition is blank after wipe ({p?.FileSystem ?? "null"})");
            t.ImageFromFile(img, new(a, (B + M)), null, CancellationToken.None);
            VerifyAt(a, (B + M), "file intact after restore");
            File.Delete(img);
        });

        SoftStep("feature: compressed + compacted image, checksum verify, corrupt copy rejected", () =>
        {
            var file = t.ImageToFile(new(a, (B + M)), Path.Combine(Path.GetDirectoryName(vhdA)!, $"p1c-{ss}.img"), false, null, CancellationToken.None, new ImageOptions(Compress: true, Compact: true));
            long len = new FileInfo(file).Length;
            Check(file.EndsWith(".gz") && File.Exists(ImageFile.MetaPath(file)), $"wrote {Path.GetFileName(file)} + sidecar");
            Check(len < 100 * M, $"compacted + compressed image is small ({len / M} MiB for a 450 MiB partition)");
            Check(ImageFile.Verify(file, null, CancellationToken.None).Ok, "checksum verifies");
            var bad = file.Replace(".img.gz", "-bad.img.gz");
            File.Copy(file, bad, true);
            File.Copy(ImageFile.MetaPath(file), ImageFile.MetaPath(bad), true);
            using (var fs = File.Open(bad, FileMode.Open)) { fs.Position = fs.Length / 2; int x = fs.ReadByte(); fs.Position--; fs.WriteByte((byte)(x ^ 0xFF)); }
            bool ok;
            try { ok = ImageFile.Verify(bad, null, CancellationToken.None).Ok; } catch (InvalidDataException) { ok = false; }
            Check(!ok, "corrupted copy fails verification");
            bool refused = false;
            try { t.ImageFromFile(bad, new(a, (B + M)), null, CancellationToken.None); } catch (InvalidDataException) { refused = true; }
            Check(refused, "restore refuses the corrupted copy before writing");
            VerifyAt(a, (B + M), "partition untouched by the refused restore");
            t.Wipe(new(a, (B + M)), DangerousTools.WipeMethod.Zero, null, CancellationToken.None);
            t.ImageFromFile(file, new(a, (B + M)), null, CancellationToken.None);
            VerifyAt(a, (B + M), "file intact after restoring the compacted image");
            foreach (var f in new[] { file, bad }) { File.Delete(f); File.Delete(ImageFile.MetaPath(f)); }
        });

        SoftStep("feature: surface scan", () =>
        {
            var r = t.SurfaceScan(new(a, (B + 512 * M)), null, CancellationToken.None);
            Check(r.BytesScanned == 320 * M && r.BadSectors.Count == 0, $"scanned {r.BytesScanned / M} MiB, {r.BadSectors.Count} bad sectors, {r.MiBPerSecond:F0} MiB/s");
        });

        SoftStep("feature: TRIM wipe", () =>
        {
            var support = DangerousTools.QueryTrimSupport(a);
            var plan = t.PlanWipe(new(a, (B + 900 * M)), DangerousTools.WipeMethod.Trim);
            if (!plan.CanRun) { Log($"    WARN: TRIM not available on this disk (support={support}): {string.Join(" ", plan.Blockers)} — skipped"); return; }
            t.Wipe(new(a, (B + 900 * M)), DangerousTools.WipeMethod.Trim, null, CancellationToken.None);
            Thread.Sleep(1500);
            var p = Disk(a).FindPartition((B + 900 * M));
            Check(p?.FileSystem is null or "RAW", $"partition is blank after TRIM ({p?.FileSystem ?? "null"})");
        });

        SoftStep("feature: BitLocker detection", () =>
        {
            long off = B + 900 * M;
            void Stamp(bool fake)
            {
                using var locks = VolumeLock.Acquire(a, off, off + 1);
                using var raw = new RawDisk(a, true);
                var sec = new byte[raw.SectorSize];
                if (fake) { sec[0] = 0xEB; sec[1] = 0x58; sec[2] = 0x90; "-FVE-FS-"u8.CopyTo(sec.AsSpan(3)); sec[510] = 0x55; sec[511] = 0xAA; }
                raw.WriteBytes(off, sec);
            }
            Stamp(true);
            try
            {
                Thread.Sleep(1000);
                var p = Disk(a).FindPartition(off);
                Check(p?.BitLocker == "Locked", $"fake BitLocker header detected as locked ({p?.BitLocker ?? "null"}, shown as \"{p?.FileSystemDisplay}\")");
                var mv = t.PlanMove(a, off, off + 16 * M);
                Check(mv.Blockers.Any(x => x.Contains("BitLocker")), "move of a locked BitLocker partition is blocked");
                var wp = t.PlanWipe(new(a, off));
                Check(wp.CanRun && wp.Warnings.Any(x => x.Contains("BitLocker")), "wipe is allowed but warns about BitLocker");
            }
            finally { Stamp(false); }
            Thread.Sleep(1000);
            Check(Disk(a).FindPartition(off)?.BitLocker == null, "flag clears once the header is gone");
        });

        Step("dangerous: GPT → MBR → GPT", () =>
        {
            t.GptToMbr(a);
            Check(Disk(a).Style == PartitionStyle.Mbr, "now MBR");
            VerifyAt(a, (B + M), "file intact on MBR");
            
            Check(WaitMounted(a, (B + 512 * M)).FileSystem == "FAT32", "FAT32 partition still mounts");
            t.MbrToGpt(a);
            Check(Disk(a).Style == PartitionStyle.Gpt, "back to GPT");
            VerifyAt(a, (B + M), "file intact on GPT");
        });

        SoftStep("dangerous: restore table backup", () =>
        {
            var bk = Backups.ListTables().First(x => x.DiskNumber == a && x.Reason.Contains("MBR→GPT"));
            Log($"    using backup {bk.Reason} sig={bk.Layout.MbrSignature} ss={bk.SectorSize}");
            t.RestoreTable(bk, a);
            Check(Disk(a).Style == PartitionStyle.Mbr, "restored MBR table from backup");
            try { VerifyAt(a, (B + M), "file intact after table restore"); }
            catch { Diag(a, "after restore (fails)"); throw; }
        });

        SoftStep("dangerous: edit raw table entry", () =>
        {
            var l = t.ReadLayout(a);
            var e = l.Used.First(x => x.StartingOffset == (B + 512 * M)).Clone();
            e.MbrType = 0x1C; // hidden FAT32
            t.WriteEntry(a, (B + 512 * M), e);
            Check(t.ReadLayout(a).Used.First(x => x.StartingOffset == (B + 512 * M)).MbrType == 0x1C, "type byte changed to 0x1C");
        });

        SoftStep("dangerous: clone disk", () =>
        {
            VirtualDisk.Create(vhdB, 4 * Units.GiB, false, ss);
            b = VirtualDisk.Attach(vhdB, false);
            Disk(b);
            t.CloneDisk(a, b, true, null, CancellationToken.None);
            Log($"    signatures after clone: a={t.ReadLayout(a).MbrSignature:X8} b={t.ReadLayout(b).MbrSignature:X8}");
            var db = Disk(b);
            Check(db.Style == PartitionStyle.Mbr && db.Partitions.Count == Disk(a).Partitions.Count, "clone has the same layout");
            Check(!db.IsOffline, "clone is online (new identifiers)");
            VerifyAt(b, (B + M), "file intact on cloned disk");
            t.Wipe(new(b, null), DangerousTools.WipeMethod.Zero, null, CancellationToken.None);
            Check(Disk(b).Style == PartitionStyle.Raw, "wiped disk is uninitialized");
        });

        SoftStep("native: wipe partition table", () =>
        {
            Apply(new ClearDiskOp { DiskNumber = a });
            Check(Disk(a).Style == PartitionStyle.Raw, "disk is RAW again");
        });

        SoftStep("feature: find + recover lost partitions", () =>
        {
            var found = t.ScanLostPartitions(a, null, CancellationToken.None);
            foreach (var f in found) Log("    found: " + f.Display);
            var ntfs = found.FirstOrDefault(f => f.Offset == B + M && f.Kind == "NTFS");
            Check(ntfs != null, "the deleted NTFS partition was found");
            if (ntfs == null) return;
            var plan = t.PlanRecover(a, [ntfs], PartitionStyle.Gpt);
            Check(plan.CanRun, "recovery plan has no blockers: " + string.Join(" ", plan.Blockers));
            t.Recover(a, [ntfs], PartitionStyle.Gpt);
            Check(Disk(a).Style == PartitionStyle.Gpt, "disk got a new GPT");
            VerifyAt(a, (B + M), "file intact on the recovered partition");
        });

        SoftStep("feature: write image to a stick (whole disk, verified)", () =>
        {
            if (b < 0) { VirtualDisk.Create(vhdB, 4 * Units.GiB, false, ss); b = VirtualDisk.Attach(vhdB, false); }
            var file = t.ImageToFile(new(a, null), Path.Combine(Path.GetDirectoryName(vhdA)!, $"disk-{ss}.img"), false, null, CancellationToken.None, new ImageOptions(Compress: true));
            Log($"    whole-disk image: {new FileInfo(file).Length / M} MiB");
            // The image carries disk a's identifiers; detach a so the copy doesn't collide with it (as with a real stick).
            VirtualDisk.Detach(vhdA);
            Check(!t.PlanWriteImageToDisk(file, b, false).CanRun, "a non-removable target is refused by default");
            var plan = t.PlanWriteImageToDisk(file, b, true);
            Check(plan.CanRun, "allowed with the override: " + string.Join(" ", plan.Blockers));
            t.WriteImageToDisk(file, b, true, true, null, CancellationToken.None);
            Pass("written and read back with a matching SHA-256");
            VerifyAt(b, (B + M), "file intact on the written disk");
            File.Delete(file); File.Delete(ImageFile.MetaPath(file));
        });

        // ---------------------------------------------------------------- guided repairs (all on the throwaway disk b)
        var r = App.Repairs;
        r.Log = s => Log("    · " + s);
        long Bb = 0;

        // Fresh GPT on b. Returns the first usable offset.
        long FreshGpt()
        {
            if (b < 0) { VirtualDisk.Create(vhdB, 4 * Units.GiB, false, ss); b = VirtualDisk.Attach(vhdB, false); }
            var d0 = Disk(b);
            if (d0.Style != PartitionStyle.Raw) Apply(new ClearDiskOp { DiskNumber = b });
            Apply(new InitializeDiskOp { DiskNumber = b, Style = PartitionStyle.Gpt });
            return Disk(b).FreeRegions().First().Offset;
        }
        string WriteFile(int disk, long off, string name, int size)
        {
            var p = WaitMounted(disk, off);
            var data = RandomNumberGenerator.GetBytes(size);
            File.WriteAllBytes(Path.Combine(p.VolumePath!, name), data);
            return Convert.ToHexString(SHA256.HashData(data));
        }
        bool FileIs(int disk, long off, string rel, string hash)
        {
            var p = WaitMounted(disk, off);
            var f = Path.Combine(p.VolumePath!, rel);
            return File.Exists(f) && Hash(f) == hash;
        }
        // Data partition (400 MiB) + recovery partition (300 MiB) + free space — the "Extend is greyed out" layout.
        (string dataHash, string recHash) RecoveryLayout()
        {
            Bb = FreshGpt();
            Apply(
                new CreatePartitionOp { DiskNumber = b, Offset = Bb, Size = 400 * M, GptType = PartitionTypes.BasicData, Format = new("NTFS", "PE_WIN") },
                new CreatePartitionOp { DiskNumber = b, Offset = Bb + 400 * M, Size = 300 * M, GptType = PartitionTypes.BasicData, Format = new("NTFS", "PE_REC") });
            string dh = WriteFile(b, Bb, "data.bin", 5 * 1024 * 1024 + 7);
            string rh = WriteFile(b, Bb + 400 * M, "winre-marker.bin", 3 * 1024 * 1024 + 11);
            Apply(new SetAttributesOp { DiskNumber = b, Offset = Bb + 400 * M, Name = "REC", GptType = PartitionTypes.WinRecovery });
            var d = Disk(b);
            Check(Repairs.IsRecovery(d.FindPartition(Bb + 400 * M)!), "layout: recovery partition right after the data partition");
            Check(Repairs.HasRecoveryBlock(d, d.FindPartition(Bb)!), "the 'recovery partition in the way' case is detected");
            return (dh, rh);
        }

        SoftStep("repair: extend past the recovery partition (move it, keep contents)", () =>
        {
            var (dh, rh) = RecoveryLayout();
            var plan = r.PlanExtendPastRecovery(b, Bb, Repairs.RecoveryMethod.MoveRaw);
            Check(plan.CanRun, "plan has no blockers: " + string.Join(" ", plan.Blockers));
            r.ExtendPastRecovery(b, Bb, Repairs.RecoveryMethod.MoveRaw, null);
            var d = Disk(b);
            var rec = d.Partitions.FirstOrDefault(Repairs.IsRecovery);
            Check(rec != null && rec.End > d.UsableEnd - 2 * M, $"recovery partition now at the end ({Units.Format(rec?.Offset ?? 0)})");
            Check(d.FindPartition(Bb)!.Size > 3 * Units.GiB, $"data partition extended to {Units.Format(d.FindPartition(Bb)!.Size)}");
            Check(FileIs(b, Bb, "data.bin", dh), "data partition files intact");
            if (rec != null) Check(FileIs(b, rec.Offset, "winre-marker.bin", rh), "recovery partition contents kept");
        });

        SoftStep("repair: extend past the recovery partition (recreate, KB5028997 steps)", () =>
        {
            var (dh, _) = RecoveryLayout();
            var plan = r.PlanExtendPastRecovery(b, Bb, Repairs.RecoveryMethod.Recreate);
            Check(plan.CanRun, "plan has no blockers: " + string.Join(" ", plan.Blockers));
            Check(!plan.Steps.Any(s => s.Contains("reagentc")), "no reagentc on a disk that isn't the running Windows'");
            r.ExtendPastRecovery(b, Bb, Repairs.RecoveryMethod.Recreate, null);
            var d = Disk(b);
            var rec = d.Partitions.FirstOrDefault(Repairs.IsRecovery);
            Check(rec != null && rec.End > d.UsableEnd - 2 * M && rec.Size >= 299 * M, $"new recovery partition at the end ({Units.Format(rec?.Size ?? 0)})");
            Check(rec?.FileSystem == "NTFS" && rec.Label == "Recovery", $"formatted NTFS \"Recovery\" ({rec?.FileSystem} \"{rec?.Label}\")");
            Check(d.FindPartition(Bb)!.Size > 3 * Units.GiB, $"data partition extended to {Units.Format(d.FindPartition(Bb)!.Size)}");
            Check(FileIs(b, Bb, "data.bin", dh), "data partition files intact");
        });

        SoftStep("repair: merge two partitions", () =>
        {
            Bb = FreshGpt();
            Apply(
                new CreatePartitionOp { DiskNumber = b, Offset = Bb, Size = 400 * M, GptType = PartitionTypes.BasicData, Format = new("NTFS", "PE_KEEP") },
                new CreatePartitionOp { DiskNumber = b, Offset = Bb + 400 * M, Size = 300 * M, GptType = PartitionTypes.BasicData, Format = new("NTFS", "PE_GONE") });
            string keep = WriteFile(b, Bb, "keep.bin", 2 * 1024 * 1024);
            var pb = WaitMounted(b, Bb + 400 * M);
            Directory.CreateDirectory(Path.Combine(pb.VolumePath!, @"photos\2024"));
            string h1 = WriteFile(b, Bb + 400 * M, "top.bin", 9 * 1024 * 1024 + 1);
            string h2 = WriteFile(b, Bb + 400 * M, @"photos\2024\deep.bin", 1234567);
            File.SetAttributes(Path.Combine(pb.VolumePath!, "top.bin"), FileAttributes.Hidden);
            var plan = r.PlanMerge(b, Bb, Bb + 400 * M);
            Check(plan.CanRun, "plan has no blockers: " + string.Join(" ", plan.Blockers));
            Check(!r.PlanMerge(b, Bb + 400 * M, Bb).CanRun, "merging leftwards is refused (Windows can only grow to the right)");
            var res = r.Merge(b, Bb, Bb + 400 * M, "Merged", true, null, CancellationToken.None);
            Check(res.Files == 2, $"{res.Files} files copied");
            var d = Disk(b);
            Check(d.Partitions.Count(x => x.FileSystem == "NTFS") == 1, "the merged partition is gone");
            Check(d.FindPartition(Bb)!.Size >= 699 * M, $"kept partition grew to {Units.Format(d.FindPartition(Bb)!.Size)}");
            Check(FileIs(b, Bb, "keep.bin", keep), "original files intact");
            Check(FileIs(b, Bb, @"Merged\top.bin", h1) && FileIs(b, Bb, @"Merged\photos\2024\deep.bin", h2), "merged files intact, folders kept");
            var kp = WaitMounted(b, Bb);
            Check(File.GetAttributes(Path.Combine(kp.VolumePath!, @"Merged\top.bin")).HasFlag(FileAttributes.Hidden), "attributes kept");
        });

        SoftStep("repair: convert FAT32 to NTFS keeping files", () =>
        {
            Bb = FreshGpt();
            Apply(new CreatePartitionOp { DiskNumber = b, Offset = Bb, Size = 300 * M, GptType = PartitionTypes.BasicData, Format = new("FAT32", "PE_CONV") });
            string h = WriteFile(b, Bb, "fat.bin", 4 * 1024 * 1024 + 3);
            var p = Disk(b).FindPartition(Bb)!;
            Check(r.PlanConvertToNtfs(p).CanRun, "plan has no blockers");
            int rc = r.ConvertToNtfs(p, s => Log("    convert: " + s));
            Check(rc == 0, $"convert.exe exit code {rc}");
            var after = WaitMounted(b, Bb, "NTFS");
            Check(after.FileSystem == "NTFS", "volume is NTFS now");
            Check(FileIs(b, Bb, "fat.bin", h), "file intact after conversion");
        });

        SoftStep("repair: boot repair plan + temporary EFI letter", () =>
        {
            Bb = FreshGpt();
            Apply(new CreatePartitionOp { DiskNumber = b, Offset = Bb, Size = 260 * M, GptType = PartitionTypes.Efi, Format = new("FAT32", "") });
            var esp = WaitMounted(b, Bb);
            Check(esp.GptType == PartitionTypes.Efi && esp.DriveLetter == null, "EFI partition without a drive letter");
            char letter;
            using (var m = r.TempMount(esp))
            {
                letter = m.Letter;
                File.WriteAllText($"{m.Letter}:\\pe-mount-test.txt", "ok");
                Check(File.ReadAllText($"{m.Letter}:\\pe-mount-test.txt") == "ok", $"mounted as {m.Letter}: and writable");
            }
            Check(!Directory.Exists(letter + ":\\"), "temporary letter removed again");
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var plan = r.PlanBootRepair(b, Bb, win, Repairs.Firmware.UEFI);
            Check(plan.CanRun, "UEFI plan for an EFI partition is valid: " + string.Join(" ", plan.Blockers));
            Check(!r.PlanBootRepair(b, Bb, @"C:\NotWindows", Repairs.Firmware.UEFI).CanRun, "a non-Windows folder is refused");
            // bcdboot itself is not run here: on a UEFI PC it also edits the firmware's boot list, which a test must never touch.
        });

        SoftStep("cli: plan file round trip", () =>
        {
            var ops = new PendingOperation[]
            {
                new CreatePartitionOp { DiskNumber = 7, Offset = 1 * M, Size = 100 * M, GptType = PartitionTypes.BasicData, Format = new("NTFS", "X") },
                new ResizePartitionOp { DiskNumber = 7, Offset = 1 * M, OldSize = 100 * M, NewSize = 50 * M, Name = "X" },
                new SetLabelOp { DiskNumber = 7, Offset = 1 * M, Name = "X", Label = "Y" },
                new InitializeDiskOp { DiskNumber = 8, Style = PartitionStyle.Mbr },
            };
            var f = Path.Combine(Path.GetDirectoryName(vhdA)!, "plan-test.json");
            File.WriteAllText(f, PlanFile.Serialize(ops, "test"));
            var back = PlanFile.Load(f).Operations;
            Check(back.Count == 4 && back.Zip(ops).All(x => x.First.GetType() == x.Second.GetType() && x.First.Title == x.Second.Title && x.First.DiskNumber == x.Second.DiskNumber),
                "every operation survives save + load: " + string.Join(" | ", back.Select(o => o.Title)));
            File.Delete(f);
        });
    }

}
