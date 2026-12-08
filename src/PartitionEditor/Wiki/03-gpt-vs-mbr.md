<!-- section: Fundamentals -->
# GPT vs MBR

Every disk needs a partition table before it can hold partitions. Two formats exist.

## Short answer

**Use GPT** for every new disk unless something specific forces MBR. GPT is required for UEFI boot of Windows 11 and for using more than 2 TiB of a disk with 512-byte sectors.

Choose **MBR** only for:
- booting an old PC in legacy BIOS mode (no UEFI),
- devices that only read MBR: some TVs, car stereos, cameras, older game consoles, embedded boards,
- USB sticks you want to work in very old hardware.

## Comparison

| | GPT (GUID Partition Table) | MBR (Master Boot Record) |
|---|---|---|
| Introduced | ~2000 (part of UEFI) | 1983 |
| Max partitions | 128 by default | 4 primary (or 3 + extended with logicals) |
| Max disk size | 8 ZiB (practically unlimited) | 2 TiB with 512-byte sectors |
| Redundancy | Backup table at the end of the disk, CRC32 checksums | Single copy, no checksum |
| Partition IDs | Type GUID + unique GUID + 36-char name + attribute bits | One type byte, one "active" flag |
| Boots Windows via | UEFI | Legacy BIOS (CSM) |
| Compatibility | Every OS since ~2008, all UEFI firmware | Everything, including ancient hardware |

## How each one is laid out

**MBR.** Sector 0 holds boot code, a 32-bit disk signature and four 16-byte partition entries. Partition start and length are 32-bit sector numbers, so 2³² × 512 bytes = 2 TiB. Logical partitions are chained through extra "EBR" sectors inside the extended partition.

**GPT.** Sector 0 holds a *protective MBR* (one entry of type `0xEE` covering the disk) so old tools see the disk as in use and don't overwrite it. Sector 1 holds the GPT header; the following 16 KiB hold 128 entries of 128 bytes. A backup header and entry array sit at the very end of the disk. Both are checksummed, so a damaged primary table can be rebuilt from the backup.

> **Note:** Because GPT keeps a backup at the end of the disk, cloning a GPT disk to a larger disk requires rewriting the table so the backup moves to the new end. Partition Editor's disk clone and image restore do this automatically.

## Converting between them

- **Empty disk:** Disks & Partitions › *Convert style* (Windows does it, no risk).
- **Disk with partitions:** Dangerous Tools › *Convert MBR ⇄ GPT*. Partitions stay where they are and only the table is rewritten. Conditions:
  - MBR → GPT: the first partition must start after the first ~17 KiB, and the last must end ~17 KiB before the end of the disk. With modern 1 MiB alignment this is almost always true.
  - GPT → MBR: at most 4 partitions, all ending below 2 TiB. The Microsoft Reserved (MSR) partition is dropped, which is safe because it holds no files.
- **Windows system disk:** use Microsoft's `mbr2gpt.exe` from Windows itself. It also rebuilds the boot files and is designed for this. Then switch the firmware from Legacy/CSM to UEFI.

## Bootability depends on the firmware mode

A disk's table format and the PC's firmware mode must match for the OS on it to boot:

| Firmware mode | Boots from | Needs |
|---|---|---|
| UEFI | GPT (also MBR on most firmware) | An EFI System Partition (FAT32) |
| Legacy BIOS / CSM | MBR | An *active* partition with boot code |

Data disks don't care: any OS reads GPT and MBR data disks regardless of how it booted.
