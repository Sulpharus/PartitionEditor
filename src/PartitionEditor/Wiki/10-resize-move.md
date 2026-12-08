<!-- section: Operations -->
# Resizing and moving partitions

## What Windows can do (safe engine)

| Filesystem | Shrink | Extend |
|---|---|---|
| NTFS | Yes, from the end | Yes, into free space directly after |
| ReFS | Recent Windows only | Yes |
| FAT32, exFAT | No | No |
| Unformatted / Linux | Partition only (no filesystem to adjust) | Partition only |

Resizing moves only the **end** of a partition. The start never moves. To grow a partition into space that lies **before** it, or after a neighbour, you need to **move** partitions (Dangerous Tools) or delete and recreate.

## "Why can't I shrink more?"

NTFS can only shrink down to its last **unmovable** file. Common culprits:

| Blocker | Fix (temporarily) |
|---|---|
| Hibernation file `hiberfil.sys` | `powercfg /h off` (admin terminal), turn back on afterwards |
| Page file `pagefile.sys` | System Properties › Advanced › Performance › Virtual memory › No paging file, restart |
| Restore points / shadow copies | System Protection › Configure › Delete (or turn off) |
| MFT and its mirror, NTFS log | Run *Optimize* (defrag) first, then retry |

**Partition Editor tells you which one it is.** When the Resize dialog sees that Windows' limit is well above what your files need, it lists the blockers it found: the last unmovable file Windows reports (Event Viewer › Application › *Defrag*, event 259), plus page/hibernation/swap files and restore-point storage on that volume, each with the fix. From a terminal: `PartitionEditor.exe --shrink-info C`.

A common surprise is the **NTFS change journal** (`$Extend\$UsnJrnl`) sitting at the very end of the volume, so even an almost empty drive can't shrink at all. `fsutil usn deletejournal /d C:` (administrator) removes it; shrink straight away, and Windows recreates the journal by itself.

After shrinking, turn the page file, hibernation and protection back on.

## "Why is Extend greyed out?"

Windows can't find unallocated space directly after the partition. Usually the recovery partition is in the way: right-click the partition › **Extend past the recovery partition…** does the whole fix (see [The Windows system disk](wiki:windows-layout)). Other causes: the free space is inside (or outside) an MBR extended partition, or the filesystem is FAT32/exFAT.

## Merging two partitions

Right-click a partition › **Merge with the next partition…** folds the partition directly after it into this one:

1. every file on the next partition is copied into a folder here (you choose the name), skipping *System Volume Information* and the recycle bin;
2. each copy is checked (size, and SHA-256 unless you turn it off) — if anything doesn't match, nothing is deleted;
3. the next partition is deleted and this one is extended over its space.

It needs enough free space here for the other partition's files, and it only works rightwards (Windows can only grow a partition to the right). Permissions (ACLs) are not copied; attributes and timestamps are. Programs installed on the merged drive must be reinstalled or re-pointed, because its drive letter disappears.

## Moving partitions (Dangerous Tools)

*Move a partition* slides a partition into adjacent free space by copying it sector by sector:

- It copies in the safe direction (first block first when moving left, last block first when moving right), so overlapping ranges are handled.
- It keeps a **journal**. If the PC crashes or loses power mid-move, the partition is unusable until you run *Resume an interrupted move*, which finishes the job. Don't touch the disk with other tools first.
- It updates the filesystem's "hidden sectors" field (NTFS, FAT, exFAT) and the partition table.
- Duration: the whole partition is read and written. Allow time based on drive speed (see [SSDs and hard drives](wiki:ssd-hdd)).

Typical use: there's free space at the end of the disk, and a partition sits between it and the one you want to extend. Move that partition to the end, then extend the first one with the safe engine.

> **Warning:** Moving a partition an operating system boots from changes where its files are. Windows boot entries normally refer to partitions by GUID, so data partitions are fine, but boot loaders (especially for legacy BIOS) may need repair afterwards (Startup Repair / `bcdboot`, or `grub-install`).

## Safer alternative to moving

For a partition with modest data: copy its files elsewhere, delete it, create the new layout, copy the files back. It takes more steps but nothing low-level can go wrong.
