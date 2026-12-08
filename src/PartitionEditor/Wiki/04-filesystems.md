<!-- section: Fundamentals -->
# Choosing a filesystem

The filesystem decides which devices can read the drive, the largest file it can hold, and how well it survives crashes.

## Quick decision

- **Internal drive used by Windows:** NTFS.
- **USB stick, SD card or external drive shared between Windows, macOS, Linux, TVs, cameras:** exFAT.
- **Device that only accepts FAT32** (car stereo, old console, 3D printer, BIOS/firmware update stick, EFI System Partition): FAT32.
- **Huge data or VM volumes on Windows Pro for Workstations / Server, or a Dev Drive:** ReFS.
- **Linux-only partition:** create it here with filesystem *None* and type *Linux*, then format ext4/Btrfs/XFS from Linux.
- **Mac-only external drive:** format APFS on the Mac.

## Compatibility and limits

| | NTFS | exFAT | FAT32 | ReFS |
|---|---|---|---|---|
| Windows | Read/write, can boot | Read/write | Read/write | Read/write, cannot boot |
| macOS | Read-only (write needs 3rd-party driver) | Read/write | Read/write | No |
| Linux | Read/write (kernel ntfs3, 5.15+) | Read/write (5.4+) | Read/write | No |
| TVs, cameras, consoles | Some | Most modern ones | Nearly all | No |
| Max file size | Practically unlimited | Practically unlimited | **4 GiB − 1 byte** | Practically unlimited |
| Max volume (Windows creates) | Many PiB | Many PiB | **32 GiB** (format limit; 2 TiB in spec) | Many PiB |
| Journaling (crash safety) | Yes | No | No | Yes + checksums |
| Permissions, encryption, compression | Yes (ACLs, BitLocker, EFS, compression) | No | No | ACLs, BitLocker, integrity streams |
| Resize in Windows | Shrink + extend | No | No | Extend (shrink on recent builds) |

## Details and trade-offs

**NTFS.** The Windows default since 2001. Its journal means a crash or power loss rarely corrupts the filesystem (files being written can still be lost). It supports permissions, hard links, alternate data streams, compression, EFS and shadow copies. Its weakness is portability: macOS only reads it.

**exFAT.** Microsoft's lightweight successor to FAT32 for flash media, made an open specification in 2019. It has no 4 GiB file limit and very wide support. It has no journal, so **always eject before unplugging**: a yanked exFAT drive can lose its directory structures. Mandated by the SD standard for SDXC cards (over 32 GB).

**FAT32.** Readable by practically anything with a USB port. Files are limited to 4 GiB, so no large videos, ISOs or disk images. Windows only *formats* FAT32 up to 32 GiB, but larger FAT32 volumes work fine. Use Dangerous Tools › *Large FAT32 format* to create them. UEFI firmware only guarantees reading FAT, which is why the EFI System Partition is FAT32.

**ReFS.** The Resilient File System checksums metadata (optionally data), repairs itself from Storage Spaces mirrors, and makes VM file operations fast (block cloning). It can't hold Windows itself and lacks NTFS features such as compression and EFS. Windows 11 Pro can only create ReFS as a *Dev Drive*. Full ReFS formatting needs Pro for Workstations, Enterprise or Server.

**Linux filesystems (ext4, Btrfs, XFS).** Windows can't read these natively. `wsl --mount` can attach them through WSL2. Partition Editor creates the partition with the right type but leaves formatting to Linux.

## Cluster size (allocation unit)

A cluster is the smallest block a file can occupy. A 1-byte file uses a whole cluster.

| Use | Recommended |
|---|---|
| General NTFS | Default (4 KiB) |
| Drive storing only large media/backups/VMs | 64 KiB (slightly faster, less metadata) |
| NTFS with compression | 4 KiB or smaller (compression needs ≤ 4 KiB) |
| exFAT on SD cards | Default, or what the camera chooses when it formats the card |
| FAT32 > 32 GiB | 32 KiB |

The default is right in almost every case. Larger clusters waste space on small files: 10,000 tiny files on 64 KiB clusters use 625 MiB.

## Quick vs full format

A **quick format** writes fresh filesystem structures in seconds. Old data stays on the disk until overwritten. A **full format** also writes zeros over the whole partition and checks for bad sectors. Use it for second-hand drives, for drives you suspect, or when handing a drive on (see [Secure wipe](wiki:dangerous-tools) for SSDs).

## Converting FAT32 to NTFS without formatting

Right-click a FAT32 partition › **Convert to NTFS (keeps files)…** runs Windows' own `convert.exe` in place: the files stay, the 4 GiB file-size limit goes away. It is one-way (back to FAT32 means formatting), it needs a few percent of free space for the new NTFS metadata, and it can't convert exFAT — for exFAT copy the files off, format, copy back. Keep USB sticks for consoles, cameras, TVs and car stereos on FAT32/exFAT: most of them can't read NTFS.
