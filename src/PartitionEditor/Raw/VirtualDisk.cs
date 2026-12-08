using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PartitionEditor.Raw;

/// <summary>Create, attach and detach VHD/VHDX files via virtdisk.dll. Virtual disks are the safe way to practise.</summary>
public static class VirtualDisk
{
    private static readonly Guid VendorMicrosoft = new("EC984AEC-A0F9-47e9-901F-71415A66345B");

    [StructLayout(LayoutKind.Sequential)]
    private struct VIRTUAL_STORAGE_TYPE
    {
        public uint DeviceId;   // 0 unknown (by extension), 2 VHD, 3 VHDX
        public Guid VendorId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CREATE_VIRTUAL_DISK_PARAMETERS_V2
    {
        public int Version;     // 2
        public Guid UniqueId;
        public ulong MaximumSize;
        public uint BlockSizeInBytes;
        public uint SectorSizeInBytes;
        public uint PhysicalSectorSizeInBytes;
        public IntPtr ParentPath;
        public IntPtr SourcePath;
        public uint OpenFlags;
        public VIRTUAL_STORAGE_TYPE ParentVirtualStorageType;
        public VIRTUAL_STORAGE_TYPE SourceVirtualStorageType;
        public Guid ResiliencyGuid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ATTACH_VIRTUAL_DISK_PARAMETERS
    {
        public int Version;     // 1
        public int Reserved;
    }

    [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
    private static extern uint CreateVirtualDisk(ref VIRTUAL_STORAGE_TYPE type, string path, uint accessMask, IntPtr securityDescriptor,
        uint flags, uint providerFlags, ref CREATE_VIRTUAL_DISK_PARAMETERS_V2 parameters, IntPtr overlapped, out SafeFileHandle handle);

    [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
    private static extern uint OpenVirtualDisk(ref VIRTUAL_STORAGE_TYPE type, string path, uint accessMask, uint flags, IntPtr parameters, out SafeFileHandle handle);

    [DllImport("virtdisk.dll")]
    private static extern uint AttachVirtualDisk(SafeFileHandle handle, IntPtr securityDescriptor, uint flags, uint providerFlags,
        ref ATTACH_VIRTUAL_DISK_PARAMETERS parameters, IntPtr overlapped);

    [DllImport("virtdisk.dll")]
    private static extern uint DetachVirtualDisk(SafeFileHandle handle, uint flags, uint providerFlags);

    [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetVirtualDiskPhysicalPath(SafeFileHandle handle, ref int size, StringBuilder path);

    private const uint CREATE_FLAG_FULL_PHYSICAL_ALLOCATION = 1;
    private const uint ATTACH_FLAG_READ_ONLY = 1;
    private const uint ATTACH_FLAG_NO_DRIVE_LETTER = 2;
    private const uint ATTACH_FLAG_PERMANENT_LIFETIME = 4;
    private const uint ACCESS_ALL = 0x003f0000;

    private static void Check(uint rc, string what)
    {
        if (rc != 0) throw new Win32Exception((int)rc, $"{what}: {new Win32Exception((int)rc).Message} (error {rc})");
    }

    /// <summary>Creates a VHD or VHDX (chosen by extension). Fixed allocation writes the whole file up front.</summary>
    public static void Create(string path, long size, bool fixedSize, int sectorSize)
    {
        bool vhdx = path.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase);
        var type = new VIRTUAL_STORAGE_TYPE { DeviceId = vhdx ? 3u : 2u, VendorId = VendorMicrosoft };
        var p = new CREATE_VIRTUAL_DISK_PARAMETERS_V2
        {
            Version = 2,
            UniqueId = Guid.NewGuid(),
            MaximumSize = (ulong)size,
            SectorSizeInBytes = vhdx ? (uint)sectorSize : 512,
            PhysicalSectorSizeInBytes = vhdx ? (uint)Math.Max(sectorSize, 4096) : 512,
        };
        Check(CreateVirtualDisk(ref type, path, 0, IntPtr.Zero, fixedSize ? CREATE_FLAG_FULL_PHYSICAL_ALLOCATION : 0, 0, ref p, IntPtr.Zero, out var h), "Creating virtual disk");
        h.Dispose();
    }

    private static SafeFileHandle Open(string path)
    {
        var type = new VIRTUAL_STORAGE_TYPE { DeviceId = 0, VendorId = Guid.Empty };
        Check(OpenVirtualDisk(ref type, path, ACCESS_ALL, 0, IntPtr.Zero, out var h), "Opening virtual disk");
        return h;
    }

    /// <summary>Attaches the file as a disk until it is detached or Windows restarts. Returns the disk number.</summary>
    public static int Attach(string path, bool readOnly)
    {
        using var h = Open(path);
        var ap = new ATTACH_VIRTUAL_DISK_PARAMETERS { Version = 1 };
        uint flags = ATTACH_FLAG_PERMANENT_LIFETIME | (readOnly ? ATTACH_FLAG_READ_ONLY : 0);
        Check(AttachVirtualDisk(h, IntPtr.Zero, flags, 0, ref ap, IntPtr.Zero), "Attaching virtual disk");
        int size = 520;
        var sb = new StringBuilder(size / 2);
        for (int i = 0; i < 20; i++)
        {
            if (GetVirtualDiskPhysicalPath(h, ref size, sb) == 0)
            {
                var s = sb.ToString();
                int idx = s.IndexOf("PhysicalDrive", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0 && int.TryParse(s[(idx + 13)..], out int n)) return n;
            }
            Thread.Sleep(250);
        }
        return -1;
    }

    public static void Detach(string path)
    {
        using var h = Open(path);
        Check(DetachVirtualDisk(h, 0, 0), "Detaching virtual disk");
    }
}
