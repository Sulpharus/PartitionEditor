<!-- section: Getting started -->
# Disks, partitions, volumes and filesystems

Storage is organised in layers. Knowing which layer you are changing tells you what can go wrong.

## The layers

1. **Disk.** The physical (or virtual) device, a long row of numbered *sectors* (usually 512 or 4096 bytes each). Windows numbers disks: Disk 0, Disk 1… These numbers can change after a restart or when you plug devices in. Always identify a disk by name and size, not only by number.
2. **Partition table.** A small structure at the start of the disk (GPT also keeps a copy at the end) that lists the partitions: where each starts, how long it is, and what type it is. Two formats exist: [GPT and MBR](wiki:gpt-vs-mbr). A disk without one is *not initialized*.
3. **Partition.** A contiguous range of sectors on the disk. The table only records the range and type; the contents are up to the filesystem.
4. **Filesystem.** The format *inside* a partition that organises files and folders: NTFS, exFAT, FAT32, ReFS, ext4, APFS… *Formatting* writes a new, empty filesystem. See [Choosing a filesystem](wiki:filesystems).
5. **Volume.** What Windows mounts: a partition with a filesystem it understands, reachable through a drive letter (`D:`), a folder mount point, or a volume GUID path (`\\?\Volume{…}\`).

## What each operation changes

| Operation | Layer | Data inside |
|---|---|---|
| Initialize disk | Partition table (new) | Disk must be empty |
| Create partition | Partition table | Unaffected (only free space is used) |
| Delete partition | Partition table | Becomes unreachable (often recoverable until overwritten) |
| Format | Filesystem | Erased |
| Resize (shrink/extend) | Partition table + filesystem | Kept |
| Change letter, label, flags | Volume / table entry | Kept |
| Change partition type | Table entry | Kept, but OSes may treat it differently |
| Move or copy (Dangerous) | Sectors + table | Copied, so the risk is high if interrupted |

## Unallocated space

Space not covered by any partition is *unallocated*. You can create partitions there, or extend the partition directly **before** it into it. Windows can only extend a partition into unallocated space that directly follows it on the same disk. If the free space is somewhere else, you need to [move a partition](wiki:resize-move) or delete and recreate.

## Primary, extended and logical (MBR only)

An MBR disk has four slots. To get more than four partitions, one slot can hold an *extended partition*: a container for any number of *logical partitions*. GPT doesn't need this trick; it has 128 slots.

## Basic and dynamic disks

Windows once offered *dynamic disks* (spanned, striped, mirrored volumes). They are deprecated. Use Storage Spaces for pooling and redundancy, and keep disks *basic*. Partition Editor shows dynamic disks but does not edit them.

## Drive letters and mount points

A drive letter is only a name Windows gives a volume. Changing it doesn't touch the data, but programs and shortcuts that refer to the old letter break. A volume can also appear inside an empty folder on an NTFS drive (`C:\Media`). This is useful to add space without new letters. Partitions without a letter are still mounted and reachable through their volume path.
