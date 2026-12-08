<!-- section: Layouts -->
# Dual boot: Windows with Linux (or a second Windows)

## Best option: separate drives

If you can, install each OS on its **own physical drive** and choose the OS from the firmware boot menu (usually F8/F11/F12/Esc). Neither installer touches the other's disk, and a Windows update can't overwrite the Linux boot loader. This is by far the most robust setup.

## One disk: recommended GPT/UEFI layout

| # | Partition | Size | Filesystem | Notes |
|---|---|---|---|---|
| 1 | EFI System Partition | 300–1000 MiB | FAT32 | Shared by both OSes. Windows' default 100 MiB gets tight with several Linux kernels |
| 2 | MSR | 16 MiB | – | Windows |
| 3 | Windows `C:` | ≥ 150 GiB | NTFS | |
| 4 | Windows Recovery | ~1 GiB | NTFS | |
| 5 | Linux root `/` | ≥ 50 GiB | ext4 or Btrfs | Type *Linux root (x86-64)* or *Linux filesystem* |
| 6 | Linux swap (optional) | 2–8 GiB, or RAM size for hibernation | swap | Many distros use a swap file instead |
| 7 | Shared data (optional) | rest | exFAT or NTFS | Readable by both systems |

## Steps (Windows already installed)

1. **Back up**, and note your BitLocker recovery key if `C:` is encrypted.
2. **Disable Fast Startup** in Windows (Control Panel › Power Options › "Choose what the power buttons do"). With it on, Windows leaves NTFS partitions "hibernated" and Linux mounts them read-only (or risks corruption).
3. In Partition Editor, **shrink `C:`** (Resize) to free space for Linux. Leave the space **unallocated**: the Linux installer partitions it best. Or create partitions with filesystem *None* and Linux types if you want to plan exact sizes.
4. Apply, then boot the Linux installer and choose "Install alongside Windows" or manual partitioning into the free space. Point it to the **existing** EFI partition. Don't format that partition.
5. Linux's boot manager (GRUB/systemd-boot) usually detects Windows. If Windows boots directly, select GRUB in the firmware boot order.

## Sharing files

- Linux reads and writes NTFS (kernel ntfs3 driver). Windows can't read ext4/Btrfs without WSL (`wsl --mount`).
- A shared **exFAT** partition is the most neutral option. NTFS works too if Fast Startup is off.

## Two Windows installations

Install the second Windows into unallocated space. Setup reuses the existing ESP and adds itself to the boot menu. BitLocker on both requires care: each install only knows its own keys.

## Removing a Linux install later

1. In Windows, delete the Linux partitions (they show as *Linux filesystem*/*swap* types). Extend a neighbouring partition into the space, or create a new one.
2. Remove the Linux boot entry from the ESP: run `bcdedit /enum firmware` to find it, then `bcdedit /delete {identifier}` for it, and delete its folder under `\EFI\` (mount the ESP with `mountvol S: /S`). Otherwise the firmware may still try GRUB first.
