# Roadmap

Larger features deliberately deferred. Everything else that belongs in a partition manager is built.

## 1. Migrate OS to a new SSD
Clone the system disk to a larger (or smaller-but-sufficient) disk in one guided flow:
- clone with the last partition (usually C:) grown to fill the target, or shrunk to fit;
- give the copy fresh disk/partition identities so both drives can stay connected;
- run boot repair (`bcdboot`) on the target's EFI / active partition;
- tell the user to switch the boot order in firmware, then optionally wipe the old disk.

Builds on: Clone disk, Resize, Boot repair.

## 2. Bootable rescue USB (WinPE)
A running Windows cannot move or shrink its own C: offline, and the raw engine refuses disks that are in use.
A "Make rescue stick" action would build a bootable WinPE (or WinRE-based) USB with Partition Editor on it,
so every operation also works on the system disk.
- Source image: Windows ADK WinPE add-on, or the local `winre.wim` (no download needed).
- Needs: x64 WinPE with WMI + Storage + .NET-free-or-self-contained exe (this exe is self-contained),
  `startnet.cmd` that launches the editor, and the WPF dependencies WinPE lacks (verify).

## Out of scope (belongs in specialised tools)
Resizing Linux filesystems (ext4/btrfs/xfs), dynamic-disk ↔ basic conversion, file undelete/carving,
RAID/Storage Spaces management.
