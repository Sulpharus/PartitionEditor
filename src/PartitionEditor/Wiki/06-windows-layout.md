<!-- section: Layouts -->
# The Windows system disk explained

A disk that boots Windows contains several partitions besides `C:`. Each has a job.

## UEFI / GPT (all modern PCs, required for Windows 11)

| # | Partition | Size | Filesystem | Purpose |
|---|---|---|---|---|
| 1 | EFI System Partition (ESP) | 100–300 MiB (260 MiB on 4Kn disks) | FAT32 | UEFI boot loaders (`\EFI\Microsoft\Boot\bootmgfw.efi`), also GRUB/systemd-boot for Linux |
| 2 | Microsoft Reserved (MSR) | 16 MiB | none | Reserved space Windows can use for conversions; holds no files |
| 3 | Windows (`C:`) | the rest | NTFS | Operating system, programs, user data |
| 4 | Recovery (WinRE) | 0.5–1 GiB | NTFS, hidden | Windows Recovery Environment: *Reset this PC*, Startup Repair, System Restore from boot |

Microsoft places the recovery partition **directly after** the Windows partition, so it can be enlarged when a WinRE update needs more space. OEM machines may add their own recovery or tool partitions.

## Legacy BIOS / MBR

| # | Partition | Size | Purpose |
|---|---|---|---|
| 1 | System Reserved (active) | 50–600 MiB, NTFS | Boot manager and BCD, sometimes WinRE |
| 2 | Windows (`C:`) | rest | OS |
| 3 | Recovery (type `0x27`) | optional | WinRE |

## Why you can't (and shouldn't) delete these

- **ESP / System Reserved:** without it, nothing boots. Partition Editor protects the running system's ESP.
- **MSR:** deleting it frees 16 MiB and can break later disk conversions. Leave it.
- **Recovery:** you can delete it, but then *Reset this PC* and automatic repair stop working unless WinRE is relocated (see below).

## The classic problem: "Extend Volume" is greyed out for C:

Windows only extends into unallocated space **directly after** a partition. On most PCs the recovery partition sits right after `C:`, so space freed or added after it can't be used.

**The one-click fix:** right-click `C:` › **Extend past the recovery partition…**. On the running Windows' disk Partition Editor runs option A below for you — including the checks: it stops before deleting anything if `reagentc /disable` didn't park the recovery image on `C:`. On any other disk (a clone, a disk in a USB enclosure) it moves the recovery partition instead and keeps its contents (option B).

**Option A: move WinRE out of the way (Microsoft's supported method).** Microsoft's support article *KB5028997* covers resizing the WinRE partition. By hand, from an administrator terminal:

```
reagentc /info              (note where WinRE lives)
reagentc /disable           (moves winre.wim into C:\Windows\System32\Recovery)
```

Then in Partition Editor: delete the recovery partition, extend `C:`, optionally create a new recovery partition at the end of the disk (type *Windows Recovery*, NTFS, ~1 GiB), apply. Then:

```
reagentc /enable
reagentc /info              (check it reports Enabled)
```

Windows recreates WinRE in the new recovery partition, or keeps it on `C:` if there is none. Both work.

**Option B: move the recovery partition.** Moving it past the free space puts the free space next to `C:`. Partition Editor does this for any disk other than the running system disk. On the running system disk the raw engine refuses (Windows is using it), so option A is used there.

## Fresh install: let Windows Setup partition

When installing Windows on an empty disk, select the unallocated space in Setup and click Next. Setup creates the correct layout for the firmware mode it was booted in. To reserve space for something else (e.g. Linux), first create the Windows partition at the size you want in Setup, or shrink `C:` afterwards.

## Separate data partition: worth it?

A second partition for personal files (`D:`) lets you reinstall Windows without touching your data. Downsides: one of the two always runs out of space first, and it doesn't protect against disk failure. A **second physical drive** or a good backup is more valuable. On a single large drive, a data partition is reasonable; size Windows generously (at least 150–250 GiB if you install games or large tools to `C:`).
