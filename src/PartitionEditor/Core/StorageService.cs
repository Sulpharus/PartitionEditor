using System.Management;

namespace PartitionEditor.Core;

public sealed class StorageException(string message, uint code = 0) : Exception(message)
{
    public uint Code { get; } = code;
}

/// <summary>
/// The safe, Windows-native engine. Every change goes through the Windows Storage Management API
/// (root\Microsoft\Windows\Storage: MSFT_Disk, MSFT_Partition, MSFT_Volume) — the same API used by
/// Disk Management and the PowerShell Storage cmdlets. Windows performs the actual writes.
/// </summary>
public sealed class StorageService
{
    private readonly ManagementScope _scope = new(@"\\.\root\Microsoft\Windows\Storage");

    private void Connect()
    {
        if (!_scope.IsConnected) _scope.Connect();
    }

    // ------------------------------------------------------------------ reading

    /// <summary>Asks Windows to rescan disks so the information we read is current.</summary>
    public void RescanHost()
    {
        try
        {
            Connect();
            using var cls = new ManagementClass(_scope, new ManagementPath("MSFT_StorageSetting"), null);
            cls.InvokeMethod("Update", null, null);
        }
        catch { /* non-fatal: needs admin; data is just possibly stale */ }
    }

    public List<DiskModel> GetDisks()
    {
        Connect();
        var volumes = Query("SELECT * FROM MSFT_Volume")
            .Where(v => Str(v, "Path") != null)
            .ToDictionary(v => Str(v, "Path")!, StringComparer.OrdinalIgnoreCase);
        var physical = Query("SELECT * FROM MSFT_PhysicalDisk")
            .GroupBy(p => Str(p, "DeviceId") ?? "")
            .ToDictionary(g => g.Key, g => g.First());

        var disks = new List<DiskModel>();
        foreach (var d in Query("SELECT * FROM MSFT_Disk"))
        {
            var disk = ReadDisk(d);
            if (physical.TryGetValue(disk.Number.ToString(), out var pd))
            {
                disk.MediaType = U16(pd, "MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Unspecified" };
                var ph = HealthName(U16(pd, "HealthStatus"));
                if (ph != "Unknown") disk.HealthStatus = ph;
            }
            foreach (var p in Query($"SELECT * FROM MSFT_Partition WHERE DiskNumber = {disk.Number}"))
            {
                var part = ReadPartition(p);
                if (part.VolumePath != null && volumes.TryGetValue(part.VolumePath, out var v)) ApplyVolume(part, v);
                disk.Partitions.Add(part);
            }
            disk.Partitions.Sort((a, b) => a.Offset.CompareTo(b.Offset));
            DetectEncryption(disk);
            disks.Add(disk);
        }
        return disks.OrderBy(d => d.Number).ToList();
    }

    public DiskModel? GetDisk(int number) => GetDisks().FirstOrDefault(d => d.Number == number);

    /// <summary>
    /// Marks BitLocker partitions by their boot-sector signature ("-FVE-FS-"). This works for locked volumes too, which
    /// Windows otherwise shows as RAW — the classic way to wipe an encrypted drive believing it is empty.
    /// Needs raw read access (administrator); without it the state stays unknown.
    /// </summary>
    private static void DetectEncryption(DiskModel disk)
    {
        if (disk.Partitions.Count == 0) return;
        try
        {
            using var raw = new Raw.RawDisk(disk.Number, false);
            foreach (var p in disk.Partitions.Where(p => !p.IsExtended && p.Size >= raw.SectorSize))
            {
                if (Raw.FsSignature.Detect(raw.ReadBytes(p.Offset, Math.Max(raw.SectorSize, 4096) / raw.SectorSize * raw.SectorSize)) is { Kind: "BitLocker" })
                    p.BitLocker = string.IsNullOrEmpty(p.FileSystem) || p.FileSystem == "RAW" ? "Locked" : "Unlocked";
            }
        }
        catch { /* not elevated or disk busy: leave unknown */ }
    }

    private static DiskModel ReadDisk(ManagementBaseObject d)
    {
        var disk = new DiskModel
        {
            Number = (int)U32(d, "Number"),
            FriendlyName = Str(d, "FriendlyName") ?? "Disk",
            Model = Str(d, "Model"),
            SerialNumber = Str(d, "SerialNumber")?.Trim(),
            FirmwareVersion = Str(d, "FirmwareVersion"),
            Location = Str(d, "Location"),
            UniqueId = Str(d, "UniqueId"),
            Size = I64(d, "Size"),
            AllocatedSize = I64(d, "AllocatedSize"),
            LogicalSectorSize = (int)Math.Max(512, U32(d, "LogicalSectorSize")),
            PhysicalSectorSize = (int)Math.Max(512, U32(d, "PhysicalSectorSize")),
            Style = (PartitionStyle)U16(d, "PartitionStyle"),
            BusType = BusName(U16(d, "BusType")),
            HealthStatus = HealthName(U16(d, "HealthStatus")),
            IsOffline = Bool(d, "IsOffline"),
            IsReadOnly = Bool(d, "IsReadOnly"),
            IsBoot = Bool(d, "IsBoot"),
            IsSystem = Bool(d, "IsSystem"),
            IsClustered = Bool(d, "IsClustered"),
        };
        if (disk.IsOffline) disk.OfflineReason = U16(d, "OfflineReason") switch
        {
            1 => "Policy (SAN policy keeps new disks offline)",
            2 => "Redundant path",
            3 => "Snapshot",
            4 => "Collision (another disk has the same signature/GUID)",
            5 => "Resource exhaustion",
            6 => "Critical write failures",
            7 => "Data integrity scan required",
            _ => "Offline",
        };
        if (Guid.TryParse(Str(d, "Guid"), out var g)) disk.DiskGuid = g;
        var sig = U32(d, "Signature");
        if (sig != 0) disk.MbrSignature = sig;
        disk.IsRemovable = disk.BusType is "USB" or "SD" or "MMC";
        return disk;
    }

    private static PartModel ReadPartition(ManagementBaseObject p)
    {
        var part = new PartModel
        {
            DiskNumber = (int)U32(p, "DiskNumber"),
            PartitionNumber = (int)U32(p, "PartitionNumber"),
            Offset = I64(p, "Offset"),
            Size = I64(p, "Size"),
            IsActive = Bool(p, "IsActive"),
            IsBoot = Bool(p, "IsBoot"),
            IsSystem = Bool(p, "IsSystem"),
            IsHidden = Bool(p, "IsHidden"),
            IsReadOnly = Bool(p, "IsReadOnly"),
            IsOffline = Bool(p, "IsOffline"),
            IsShadowCopy = Bool(p, "IsShadowCopy"),
            NoDefaultDriveLetter = Bool(p, "NoDefaultDriveLetter"),
        };
        if (Guid.TryParse(Str(p, "GptType"), out var gt)) part.GptType = gt;
        else
        {
            var mbr = U16(p, "MbrType");
            if (mbr != 0) part.MbrType = (byte)mbr;
        }
        if (Guid.TryParse(Str(p, "Guid"), out var ug)) part.UniqueGuid = ug;
        var letter = Get(p, "DriveLetter");
        if (letter is char c && char.IsLetter(c)) part.DriveLetter = char.ToUpperInvariant(c);
        if (Get(p, "AccessPaths") is string[] paths)
        {
            part.AccessPaths = [.. paths];
            part.VolumePath = paths.FirstOrDefault(s => s.StartsWith(@"\\?\Volume", StringComparison.OrdinalIgnoreCase));
        }
        return part;
    }

    private static void ApplyVolume(PartModel part, ManagementBaseObject v)
    {
        var fs = Str(v, "FileSystem");
        part.FileSystem = string.IsNullOrEmpty(fs) ? "RAW" : fs;
        part.Label = Str(v, "FileSystemLabel");
        var size = I64(v, "Size");
        if (size > 0) part.FreeBytes = I64(v, "SizeRemaining");
        var au = U32(v, "AllocationUnitSize");
        if (au > 0) part.ClusterSize = au;
        part.VolumeHealth = HealthName(U16(v, "HealthStatus"));
    }

    public (long Min, long Max) GetSupportedSize(int disk, long offset)
    {
        var p = PartitionObject(disk, offset);
        var o = Invoke(p, "GetSupportedSize", []);
        return (Convert.ToInt64(o["SizeMin"]), Convert.ToInt64(o["SizeMax"]));
    }

    public ReliabilityInfo? GetReliability(int disk)
    {
        Connect();
        var pd = Query($"SELECT * FROM MSFT_PhysicalDisk WHERE DeviceId = '{disk}'").FirstOrDefault() as ManagementObject;
        if (pd == null) return null;
        foreach (ManagementObject r in pd.GetRelated("MSFT_StorageReliabilityCounter"))
        {
            long? L(string n) => Get(r, n) is { } x ? Convert.ToInt64(x) : null;
            int? I(string n) => Get(r, n) is { } x ? Convert.ToInt32(x) : null;
            return new ReliabilityInfo
            {
                Temperature = I("Temperature"),
                TemperatureMax = I("TemperatureMax"),
                WearPercent = I("Wear"),
                PowerOnHours = L("PowerOnHours"),
                ReadErrorsTotal = L("ReadErrorsTotal"),
                ReadErrorsCorrected = L("ReadErrorsCorrected"),
                ReadErrorsUncorrected = L("ReadErrorsUncorrected"),
                WriteErrorsTotal = L("WriteErrorsTotal"),
                WriteErrorsUncorrected = L("WriteErrorsUncorrected"),
                StartStopCycleCount = L("StartStopCycleCount"),
                LoadUnloadCycleCount = L("LoadUnloadCycleCount"),
                ReadLatencyMax = L("ReadLatencyMax"),
                WriteLatencyMax = L("WriteLatencyMax"),
                FlushLatencyMax = L("FlushLatencyMax"),
            };
        }
        return null;
    }

    // ------------------------------------------------------------------ disk operations

    public void InitializeDisk(int disk, PartitionStyle style) =>
        Invoke(DiskObject(disk), "Initialize", new() { ["PartitionStyle"] = (ushort)style });

    /// <summary>Removes all partitions; the disk becomes uninitialized (RAW). Optionally zeroes every sector.</summary>
    public void ClearDisk(int disk, bool removeOem, bool zeroOut) =>
        Invoke(DiskObject(disk), "Clear", new() { ["RemoveData"] = true, ["RemoveOEM"] = removeOem, ["ZeroOutEntireDisk"] = zeroOut });

    /// <summary>Converts an EMPTY disk between MBR and GPT (Windows refuses if partitions exist).</summary>
    public void ConvertStyle(int disk, PartitionStyle style) =>
        Invoke(DiskObject(disk), "ConvertStyle", new() { ["PartitionStyle"] = (ushort)style });

    public void SetDiskOnline(int disk, bool online) => Invoke(DiskObject(disk), online ? "Online" : "Offline", []);

    public void SetDiskReadOnly(int disk, bool readOnly) =>
        Invoke(DiskObject(disk), "SetAttributes", new() { ["IsReadOnly"] = readOnly });

    /// <summary>Creates a partition at an exact offset. Returns the offset Windows actually used.</summary>
    public long CreatePartition(int disk, long offset, long size, Guid? gptType, byte? mbrType, bool isActive, bool isHidden)
    {
        var args = new Dictionary<string, object?>
        {
            ["Offset"] = (ulong)offset,
            ["Size"] = (ulong)size,
            ["AssignDriveLetter"] = false, // a letter on a RAW partition makes Explorer nag "format this disk"; added after formatting
        };
        if (gptType is { } g) args["GptType"] = "{" + g + "}";
        if (mbrType is { } m) args["MbrType"] = (ushort)m;
        if (isActive) args["IsActive"] = true;
        if (isHidden) args["IsHidden"] = true;
        var o = Invoke(DiskObject(disk), "CreatePartition", args);
        if (o["CreatedPartition"] is ManagementBaseObject created) return Convert.ToInt64(created["Offset"]);
        return offset;
    }

    public void DeletePartition(int disk, long offset) => Invoke(PartitionObject(disk, offset), "DeleteObject", []);

    /// <summary>Resizes the partition and, for NTFS/ReFS, the filesystem inside it.</summary>
    public void ResizePartition(int disk, long offset, long newSize) =>
        Invoke(PartitionObject(disk, offset), "Resize", new() { ["Size"] = (ulong)newSize });

    public void SetPartitionAttributes(int disk, long offset, bool? hidden = null, bool? active = null, bool? readOnly = null,
        bool? noDefaultLetter = null, Guid? gptType = null, byte? mbrType = null)
    {
        var args = new Dictionary<string, object?>();
        if (hidden is { } h) args["IsHidden"] = h;
        if (active is { } a) args["IsActive"] = a;
        if (readOnly is { } r) args["IsReadOnly"] = r;
        if (noDefaultLetter is { } n) args["NoDefaultDriveLetter"] = n;
        if (gptType is { } g) args["GptType"] = "{" + g + "}";
        if (mbrType is { } m) args["MbrType"] = (ushort)m;
        if (args.Count == 0) return;
        Invoke(PartitionObject(disk, offset), "SetAttributes", args);
    }

    public void AddAccessPath(int disk, long offset, string path)
    {
        var p = PartitionObject(disk, offset);
        try
        {
            Invoke(p, "AddAccessPath", new() { ["AccessPath"] = path });
        }
        catch (StorageException) when (path.Length == 3 && path.EndsWith(":\\"))
        {
            // Some Windows builds want "X:" rather than "X:\"
            Invoke(PartitionObject(disk, offset), "AddAccessPath", new() { ["AccessPath"] = path[..2] });
        }
    }

    public void AssignAnyDriveLetter(int disk, long offset) =>
        Invoke(PartitionObject(disk, offset), "AddAccessPath", new() { ["AssignDriveLetter"] = true });

    public void RemoveAccessPath(int disk, long offset, string path) =>
        Invoke(PartitionObject(disk, offset), "RemoveAccessPath", new() { ["AccessPath"] = path });

    public void SetPartitionOnline(int disk, long offset, bool online) =>
        Invoke(PartitionObject(disk, offset), online ? "Online" : "Offline", []);

    // ------------------------------------------------------------------ volume operations

    public sealed record FormatOptions(string FileSystem, string? Label, uint AllocationUnit = 0, bool Full = false,
        bool Compress = false, bool LargeFrs = false, bool ShortNames = false, bool IntegrityStreams = false);

    public void Format(int disk, long offset, FormatOptions opt)
    {
        var vol = VolumeObject(disk, offset);
        var args = new Dictionary<string, object?>
        {
            ["FileSystem"] = opt.FileSystem,
            ["FileSystemLabel"] = opt.Label ?? "",
            ["Full"] = opt.Full,
            ["Force"] = true,
        };
        if (opt.AllocationUnit > 0) args["AllocationUnitSize"] = opt.AllocationUnit;
        if (opt.FileSystem.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
        {
            args["Compress"] = opt.Compress;
            args["UseLargeFRS"] = opt.LargeFrs;
            args["ShortFileNameSupport"] = opt.ShortNames;
        }
        if (opt.FileSystem.Equals("ReFS", StringComparison.OrdinalIgnoreCase))
            args["SetIntegrityStreams"] = opt.IntegrityStreams;
        Invoke(vol, "Format", args);
    }

    /// <summary>Read-only file-system check through the Storage service (MSFT_Volume.Repair with Scan), no chkdsk.exe needed.
    /// Returns the RepairStatus output: 0 = no errors found, 1 = errors fixed, 2 = errors found.</summary>
    public uint ScanVolume(int disk, long offset) => RepairVolume(disk, offset, "Scan");

    /// <summary>MSFT_Volume.Repair with one of: "Scan" (online, read-only), "SpotFix" (brief offline fix of logged errors),
    /// "OfflineScanAndFix" (full chkdsk /f equivalent; the volume is dismounted). Returns the RepairStatus output.</summary>
    public uint RepairVolume(int disk, long offset, string mode)
    {
        var o = Invoke(VolumeObject(disk, offset), "Repair", new() { [mode] = true });
        return o["Output"] is { } v ? Convert.ToUInt32(v) : 0;
    }

    public static string RepairStatusText(uint s) => s switch
    {
        0 => "No errors found.",
        1 => "Errors were found and fixed.",
        2 => "Errors were found. Run 'Scan and fix' to repair them.",
        _ => $"Status {s}.",
    };

    public void SetLabel(int disk, long offset, string label) =>
        Invoke(VolumeObject(disk, offset), "SetFileSystemLabel", new() { ["FileSystemLabel"] = label });

    // ------------------------------------------------------------------ WMI plumbing

    private IEnumerable<ManagementBaseObject> Query(string wql)
    {
        Connect();
        using var s = new ManagementObjectSearcher(_scope, new ObjectQuery(wql));
        return s.Get().Cast<ManagementBaseObject>().ToList();
    }

    private ManagementObject DiskObject(int disk) =>
        Query($"SELECT * FROM MSFT_Disk WHERE Number = {disk}").FirstOrDefault() as ManagementObject
        ?? throw new StorageException($"Disk {disk} was not found. It may have been removed.");

    private ManagementObject PartitionObject(int disk, long offset) =>
        Query($"SELECT * FROM MSFT_Partition WHERE DiskNumber = {disk} AND Offset = {offset}").FirstOrDefault() as ManagementObject
        ?? throw new StorageException($"No partition at offset {Units.Format(offset)} on disk {disk}.");

    private ManagementObject VolumeObject(int disk, long offset)
    {
        // A freshly created partition can take a moment before its volume object appears.
        for (int attempt = 0; attempt < 20; attempt++)
        {
            var p = PartitionObject(disk, offset);
            foreach (ManagementObject v in p.GetRelated("MSFT_Volume")) return v;
            Thread.Sleep(500);
            RescanHost();
        }
        throw new StorageException($"The partition at {Units.Format(offset)} on disk {disk} has no volume Windows can format. " +
                                   "This happens for partition types Windows does not mount (EFI, MSR, Linux, hidden).");
    }

    private ManagementBaseObject Invoke(ManagementObject target, string method, Dictionary<string, object?> args)
    {
        ManagementBaseObject? inParams = null;
        if (args.Count > 0)
        {
            inParams = target.GetMethodParameters(method);
            foreach (var (k, v) in args) inParams[k] = v;
        }
        ManagementBaseObject outParams;
        try
        {
            outParams = target.InvokeMethod(method, inParams, null);
        }
        catch (ManagementException ex)
        {
            throw new StorageException($"{method} failed: {ex.Message}");
        }
        catch (UnauthorizedAccessException)
        {
            throw new StorageException("Access denied. Partition Editor must run as administrator.");
        }
        uint rv = outParams?["ReturnValue"] is { } r ? Convert.ToUInt32(r) : 0;
        if (rv != 0)
        {
            string? ext = null;
            try
            {
                var es = outParams!["ExtendedStatus"];
                if (es is ManagementBaseObject emo) ext = emo["Message"] as string;
                else if (es is string s && s.Length > 0) ext = s;
            }
            catch { }
            throw new StorageException($"{method} failed: {ext ?? ReturnCodeText(rv)} (code {rv})", rv);
        }
        return outParams!;
    }

    public static string ReturnCodeText(uint code) => code switch
    {
        1 => "Not supported",
        2 => "Unspecified error",
        3 => "Timed out",
        4 => "Failed",
        5 => "Invalid parameter",
        40001 => "Access denied",
        40002 => "Not enough resources to complete the operation",
        41000 => "The disk has not been initialized",
        41001 => "The disk is already initialized",
        41002 => "The disk is read-only",
        41003 => "The disk is offline",
        _ => "Windows reported an error",
    };

    // ------------------------------------------------------------------ property helpers

    private static object? Get(ManagementBaseObject o, string name)
    {
        try { return o[name]; } catch { return null; }
    }
    private static string? Str(ManagementBaseObject o, string n) => Get(o, n) as string;
    private static bool Bool(ManagementBaseObject o, string n) => Get(o, n) is bool b && b;
    private static ushort U16(ManagementBaseObject o, string n) => Get(o, n) is { } v ? Convert.ToUInt16(v) : (ushort)0;
    private static uint U32(ManagementBaseObject o, string n) => Get(o, n) is { } v ? Convert.ToUInt32(v) : 0u;
    private static long I64(ManagementBaseObject o, string n) => Get(o, n) is { } v ? (long)Convert.ToUInt64(v) : 0L;

    private static string HealthName(ushort h) => h switch { 0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => "Unknown" };

    private static string BusName(ushort b) => b switch
    {
        1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "IEEE 1394", 5 => "SSA", 6 => "Fibre Channel", 7 => "USB",
        8 => "RAID", 9 => "iSCSI", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC", 14 => "Virtual",
        15 => "File Backed Virtual", 16 => "Storage Spaces", 17 => "NVMe", 18 => "SCM", 19 => "UFS",
        _ => "Unknown",
    };
}
