<!-- section: Operations -->
# Backups and recovery

## Before partitioning: back up your files

Partition operations are normally reliable, but each one has a failure window: power cuts, crashes, failing drives, choosing the wrong disk. A rule of thumb from professional data handling is **3-2-1**: three copies of your data, on two kinds of media, one off-site (cloud or another location).

Quick options:
- Copy important folders to an external drive or cloud storage.
- Create an image: Dangerous Tools › *Back up to an image file* (sector by sector, read-only for the source). With *Compress* and *Skip unused space* (NTFS), the image is roughly as large as the data actually stored. Store it on a different disk, and run *Verify an image file* after copying it anywhere. An image you have never verified is a hope, not a backup.
- Windows' own *Backup and Restore (Windows 7)* system image, or any imaging tool.

## Partition table backups (automatic)

Before every dangerous operation, Partition Editor saves the disk's partition table to `PartitionEditor-Backups\table-diskN-<date>.json` next to the program. If the program runs from a read-only location, it uses `%LOCALAPPDATA%\PartitionEditor\Backups` instead. Each backup contains:
- the full partition layout (positions, types, GUIDs, names, attributes),
- a raw copy of the first and last sectors of the disk (MBR and both GPT copies), for forensic tools.

**Restore:** Dangerous Tools › *Restore a partition table backup*. It rewrites only the table; partition contents aren't touched. That undoes a wrong delete or a failed conversion, **as long as the data inside hasn't been overwritten since**.

> **Note:** A table backup doesn't contain your files. If data inside a partition was overwritten (formatted with a full format, wiped, a new partition written over it), restoring the table can't bring it back.

## Undo in the safe engine

Pending changes are only a plan. Undo, Remove or Discard all cost nothing. Once applied, changes made by Windows have no undo. Recreating a deleted partition at **exactly** the same position and size, without formatting, usually brings the old data back (see below).

## A partition was deleted by mistake

1. **Stop writing to that disk.** Don't create or format partitions on it.
2. If a Partition Editor table backup exists from before the deletion, restore it.
3. Otherwise run Dangerous Tools › *Find lost partitions*. It reads the surviving GPT copies and searches unallocated space for filesystem boot sectors, then lists what it found with size and label. Recover only the partitions you recognise; the tool only adds table entries and never writes inside them, so a wrong guess can be deleted again without harm. TestDisk (free, open source) is a good second opinion for unusual cases.
4. If files are needed rather than the partition, file-carving tools (PhotoRec, or commercial recovery suites) scan for file signatures.

**Why the search works:** deleting a partition only removes its table entry. The filesystem's own boot sector, which records its size, stays at the partition's first sector until something overwrites it. NTFS even keeps a second copy in its last sector. Partitions almost always start on a 1 MiB boundary (older disks: cylinder or sector 63), so the search only needs to look there.

## A quick format happened by mistake

Quick format writes new, empty filesystem structures. Most file data is still physically present until overwritten. On an SSD, though, Windows sends TRIM for the formatted space and the SSD may erase it within seconds to minutes. Stop using the drive and use recovery tools immediately. Chances on SSDs are poor; on hard drives they are good.

## A dangerous operation was interrupted

- **Move:** run *Resume an interrupted move* before anything else. The journal records progress.
- **Conversion or table edit:** the program restores the original table automatically on failure. If that also failed, use *Restore a partition table backup*.
- **Clone, copy, image restore, wipe:** the target is partly overwritten. The source of a clone or copy is unchanged. Repeat the operation.
