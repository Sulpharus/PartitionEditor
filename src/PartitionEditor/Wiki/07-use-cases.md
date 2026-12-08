<!-- section: Layouts -->
# Recommended layouts by use case

Each recipe gives the layout, then why. "One partition" is the right answer more often than people expect. More partitions don't make a drive faster or safer; they only divide space.

## Second internal drive for games, media or projects

- **GPT**, **one NTFS partition** over the whole disk, default cluster size, a drive letter.
- *Why:* NTFS is what Windows and game launchers expect (Steam, Xbox app and others rely on NTFS features). One partition means no space is stranded.
- Video editors and large-file archives may use 64 KiB clusters.

## Laptop or desktop with one SSD

- Keep Windows' default layout (ESP, MSR, `C:`, Recovery).
- Optional `D:` data partition. See [The Windows system disk](wiki:windows-layout) for pros and cons.
- *Why:* a single SSD gains no speed from partitioning. Simplicity wins; back up to an external drive or the cloud.

## USB stick or external SSD that works everywhere

- **MBR** for maximum device compatibility (TVs, car stereos, older Macs); GPT is fine if you only use modern PCs and Macs.
- **One exFAT partition.**
- *Why:* exFAT is read/write on Windows, macOS and Linux and has no 4 GiB file limit. Eject before unplugging (no journal).
- If a device refuses exFAT, use FAT32 (Dangerous Tools › Large FAT32 above 32 GiB) and live with the 4 GiB file limit.

## SD card for a camera, drone, Switch or phone

- **Format it in the device.** Devices choose the layout and cluster size they're tested with.
- Otherwise: up to 32 GB use FAT32; above 32 GB (SDXC) use exFAT, MBR, one partition, default clusters.
- *Why:* the SD Association standard prescribes FAT32 for SDHC and exFAT for SDXC; devices rely on it.

## External hard drive for backups

- **GPT, one NTFS partition** for Windows-only backups (File History, image backups, permissions preserved).
- Mixed Windows/Mac: two partitions, NTFS for Windows backups and APFS (formatted on the Mac) for Time Machine. Or one exFAT if both just copy files.
- *Why:* backup software benefits from journaling. Separate partitions keep each OS's native format.

## Windows + Linux dual boot on one disk

See [Dual boot](wiki:dual-boot). Summary: GPT, one shared ESP (≥ 300 MiB is comfortable), Windows partitions, then Linux root (ext4 or Btrfs) and optionally swap or `/home`.

## Workstation with VMs, Docker and large datasets

- Separate fast drive: **one NTFS** (or **ReFS / Dev Drive** where available) partition, 64 KiB clusters for VM disks.
- *Why:* VM and container images are huge files that like large clusters. ReFS block cloning makes copying VHDX files instant.

## Developer machine (Windows 11)

- A **Dev Drive** (ReFS, at least 50 GiB) for source code and package caches speeds up builds. Create it from Windows Settings › System › Storage › Disks & volumes › Create Dev Drive. You can make free space for it here first (shrink `C:` or create an unformatted partition).

## Home server / NAS (Linux, TrueNAS, Unraid)

- Let the NAS OS partition its data disks. It needs full control for RAID/ZFS.
- If preparing disks in Windows: **wipe the partition table** (Disks & Partitions › Wipe disk) and leave them uninitialized.
- *Why:* ZFS, mdadm and Unraid write their own layouts; leftover partitions only confuse them.

## Bootable USB installer

- Use the installer tool (Media Creation Tool, Rufus, Ventoy, Raspberry Pi Imager, balenaEtcher). They write special layouts.
- To reuse the stick afterwards, it often shows as a tiny drive: Wipe disk → Initialize → one exFAT partition.

## Game consoles

- PlayStation and Xbox **format their own game storage** and erase whatever is on it. Don't pre-partition.
- For media playback (videos, music) on consoles: exFAT (or FAT32 for older models), MBR.

## Hard drive (spinning) performance tip

The start of a hard drive (outer tracks) is up to twice as fast as the end. Put the OS or frequently used data in the **first** partition. This doesn't apply to SSDs. See [SSDs and hard drives](wiki:ssd-hdd).
