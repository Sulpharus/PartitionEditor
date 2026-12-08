<!-- section: Getting started -->
# Start here: using Partition Editor safely

Partition Editor manages disks, partitions and filesystems on any storage Windows can see: internal SSDs and hard drives, NVMe, USB sticks, SD cards, external drives and virtual disks (VHD/VHDX). It has two engines.

| Engine | Where | What it does | Risk |
|---|---|---|---|
| Native (Windows) | Disks & Partitions | Create, delete, resize, format, letters, labels, types, flags, initialize, check, TRIM | Low. Windows performs every change itself. |
| Raw (GParted-class) | Dangerous Tools | Move, copy, clone, lossless MBR⇄GPT, imaging, wiping, large FAT32, raw table editing | High. Writes sectors directly. |

## The workflow: plan, review, apply

1. **Select a disk** on the left. The bar shows its partitions to scale; tiny ones are widened so you can click them. Hover anything for details.
2. **Select a partition or unallocated space** in the bar or the table, then pick an action (New, Resize, Format…). Right-click works too.
3. **The change is queued, not written.** The bar immediately shows the result (striped = new, "changed" = modified). Keep planning; every step is checked against the plan so far.
4. **Review the pending list** at the bottom. Remove single items or Undo.
5. **Apply.** You get the full list once more, then Windows executes it in order. The first failure stops the rest.

Nothing touches your disks until you click Apply. Closing the program discards the plan.

## Safety rules built into the program

- The disk Windows is running from is marked **SYSTEM DISK · protected**. Its boot and system partitions can't be deleted, formatted, hidden or retyped, and the Dangerous Tools refuse to write to that disk at all.
- Destructive steps are shown in red before you apply.
- Every dangerous tool saves a **partition table backup** first (see [Backups and recovery](wiki:backup-recovery)).
- Wiping a disk requires typing its number. Dangerous tools require ticking "I have a backup" and typing a confirmation phrase.

> **Tip:** Practise first. Go to **Virtual Disks**, create a 4 GiB VHDX and try everything on it, including the Dangerous Tools. A mistake there only costs a test file.

## Before you change a real disk

- **Back up anything you care about.** Partitioning is usually reliable, but power cuts, failing drives and wrong clicks happen. A partition table backup does not contain your files. See [Backups and recovery](wiki:backup-recovery).
- **Check the disk's health** (Details & health). Don't resize or move partitions on a drive reporting errors; copy the data off first.
- **Laptops: plug in the charger.**
- **BitLocker:** have your recovery key ready before changing the system disk. See [Encryption](wiki:encryption).

## Where to go next

- New to this? Read [Disks, partitions, volumes and filesystems](wiki:basics).
- Choosing a layout: [Recommended layouts by use case](wiki:use-cases).
- Setting up a new disk: [GPT vs MBR](wiki:gpt-vs-mbr), then [Choosing a filesystem](wiki:filesystems).
- Something not working: [Troubleshooting](wiki:troubleshooting).

## Command line

For scripts (run from an administrator terminal):

```
PartitionEditor.exe --list                     disks, partitions, free space
PartitionEditor.exe --shrink-info C            how far C: can shrink and what blocks it
PartitionEditor.exe --apply plan.json          check a saved plan and print it (changes nothing)
PartitionEditor.exe --apply plan.json --yes    run it
... --out result.txt                           also write the output to a file
```

Make `plan.json` in the program: queue your changes, then **Save plan** next to *Discard all*. The plan stores disk numbers and offsets, so it only fits a PC whose disks are numbered the same way; it is re-checked against the real disks before anything runs. Other switches: `--nosplash` (no intro), `--theme dark|light`, `--page wiki|virtual|danger`.
