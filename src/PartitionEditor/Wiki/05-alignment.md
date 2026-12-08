<!-- section: Fundamentals -->
# Sectors, alignment and Advanced Format

## Sector sizes

Drives expose a **logical sector size** (the unit the OS addresses) and have a **physical sector size** (the unit they actually write).

| Type | Logical | Physical | Typical |
|---|---|---|---|
| 512n | 512 B | 512 B | Old hard drives |
| 512e (Advanced Format) | 512 B | 4096 B | Most hard drives since ~2011, many SSDs |
| 4Kn (4K native) | 4096 B | 4096 B | Some enterprise and NAS drives |

See your disk's values in the chip row of Disks & Partitions or under *Details & health*.

## Why alignment matters

If a partition starts in the middle of a physical sector (or an SSD flash page), every filesystem block straddles two physical units. Each write becomes a read-modify-write of both. That halves write performance and adds wear on SSDs.

Windows Vista and later start partitions at **1 MiB** boundaries. 1 MiB is a multiple of every sector, page and erase-block size in use, so alignment is automatic. Partition Editor always aligns new partitions to 1 MiB.

Partitions created by Windows XP and older tools start at sector 63 (31.5 KiB) and are **misaligned** on 512e and SSD drives. Fixes:
- Back up, delete and recreate the partition, then restore.
- Or Dangerous Tools › *Move a partition* to a 1 MiB-aligned position (the program warns when a position is not aligned).

## 4Kn drives and compatibility

- Data written on a 4Kn disk can't simply be copied sector-for-sector to a 512-byte-sector disk (and vice versa). Filesystems record sector-based positions. Partition Editor refuses such copies.
- With 4Kn, FAT32 needs at least ~65,525 clusters, so the EFI partition must be at least ~260 MiB. Microsoft uses 260 MiB on 4Kn disks for this reason.
- MBR with 4K sectors could in theory address 16 TiB, but firmware and tools rarely support it. Use GPT.

## Units: GiB vs GB

Drive makers use decimal units (1 TB = 1,000,000,000,000 bytes). Windows and this program use binary units (1 TiB = 1,099,511,627,776 bytes) and label them GiB/TiB. A "1 TB" drive therefore shows as about 931 GiB. Nothing is missing. Partition Editor shows both where it matters.

## Finding and fixing misaligned partitions

Partitions that don't start on a 4 KiB boundary show **MISALIGNED** in the Flags column. Every cluster then straddles two physical sectors (or flash pages), so each write becomes a read-modify-write — noticeably slower on SSDs and Advanced-Format hard drives. It mostly happens with partitions made by Windows XP-era tools (start at sector 63).

Fix: Dangerous Tools › **Move a partition** to a 1 MiB-aligned position (any multiple of 1 MiB, e.g. one MiB further right). The move updates the boot sector, so the volume keeps working; if it's a boot partition, run **Repair boot files** afterwards.
