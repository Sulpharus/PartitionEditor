<!-- section: Operations -->
# How the Dangerous Tools work

The Dangerous Tools write to the disk directly (`\\.\PhysicalDriveN`) and rewrite partition tables with low-level Windows calls (`IOCTL_DISK_SET_DRIVE_LAYOUT_EX`). Windows' storage engine doesn't check these operations, which is why they can do things Windows refuses to, and why mistakes are expensive.

## What every tool does first

1. Refuses to run if the target disk hosts the running Windows, or is read-only.
2. Shows a plan: **blockers** (it won't run), **warnings** and **steps**.
3. Requires a backup confirmation and a typed phrase.
4. Saves a partition table backup.
5. Locks and dismounts the affected volumes, so no program writes to them during the operation. If a volume is in use, the tool stops before changing anything.
6. Checks for BitLocker. A **locked** BitLocker partition blocks tools that must keep its data (move, copy, image); unlock it first. Tools that destroy the contents (wipe, format) warn you that the partition isn't empty, just encrypted. See [Encryption](wiki:encryption).

## The tools

**Convert MBR ⇄ GPT.** Writes a new, empty table of the other style, then adds every partition back at exactly the same start and length. File data isn't moved. Types are mapped (for example 0x07 ↔ Basic data, 0xEF ↔ EFI, 0x83 ↔ Linux). If writing fails, the original table is restored automatically.

**Move a partition.** Copies the partition block by block to its new position, in the order that's safe for overlapping ranges, with a progress journal. Then it updates the filesystem's own record of its position and the table entry. Interrupted moves can be resumed. See [Resizing and moving](wiki:resize-move).

**Copy a partition.** Copies a partition into free space on the same or another disk, then adds a table entry with a new unique GUID. Use it to duplicate a data partition or to migrate one partition to another drive.

**Clone a whole disk.** Copies everything up to the end of the last partition to another disk, then rewrites the target's table for its own size. That fixes the GPT backup position on larger disks and, by default, gives the copy new identifiers. Both disks can then stay connected without a collision.

**Image backup and restore.** Raw `.img` files (compatible with `dd` and most imaging tools), optionally gzip-compressed (`.img.gz`). For NTFS partitions, *Skip unused space* writes zeros instead of the contents of free clusters, so the compressed image only holds what is actually used. Every image gets a `.json` sidecar with its SHA-256 checksum; restoring checks it first and refuses a damaged image before writing anything. Restoring a whole-disk image to a different-sized disk relocates the GPT backup automatically.

**Verify an image file.** Re-reads an image and compares it with the checksum recorded when it was made. It only reads, so do it after copying an image to another drive or the cloud, and before you rely on it.

**Write an image to a USB stick.** Copies an `.img`, `.img.gz` or hybrid `.iso` (most Linux ISOs) byte for byte to a removable disk, then reads it back and compares checksums. Internal disks are refused unless you tick the override. Windows installation ISOs aren't hybrid and won't boot this way; the tool says so and points you to Microsoft's Media Creation Tool or Rufus.

**Find lost partitions.** Searches a disk for partitions that are no longer in the table: first both GPT copies (the backup at the end of the disk often survives when the start was overwritten), then filesystem signatures in unallocated space (NTFS, FAT, exFAT, ReFS, ext2/3/4, Linux swap, BitLocker). Tick the ones to bring back and it adds table entries for them. Nothing inside the partitions is written. See [Backups and recovery](wiki:backup-recovery).

**Surface scan.** Reads every sector of a disk or partition and reports unreadable sectors and unusually slow areas. It only reads. Slow areas on a hard drive often appear before outright read errors.

**Large FAT32 format.** Writes a FAT32 filesystem directly, following Microsoft's FAT specification, without the 32 GiB limit of Windows' format. Files are still limited to 4 GiB.

**Secure wipe.** Overwrites every sector with zeros, random data, or three passes. On SSDs, choose **TRIM** instead: it tells the drive that every block is free, which takes seconds, causes no wear, and the controller erases the flash itself. Overwriting an SSD can't reach its spare cells anyway; for a guaranteed wipe use the drive's own Secure Erase (see [SSDs and hard drives](wiki:ssd-hdd)).

**Edit a partition table entry.** Direct access to the type GUID / type byte, unique GUID, GPT attribute bits, name and boot flag. Useful for repairing a wrong type, hiding a partition from Windows, or fixing multi-boot setups.

**Restore a partition table backup.** Writes a saved table back. See [Backups and recovery](wiki:backup-recovery).

## Why you should practise on a virtual disk

Attach a VHDX (sidebar › Virtual Disks), create partitions with some files, and run every tool on it. Check the files afterwards. That shows exactly what each tool does without risk.

## Not supported yet

Creating or resizing Linux filesystems (ext4, Btrfs, XFS), resizing FAT32/exFAT filesystems, moving logical partitions, and merging partitions. For those, use GParted Live (a bootable Linux system).
