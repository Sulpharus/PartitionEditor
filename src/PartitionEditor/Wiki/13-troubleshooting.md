<!-- section: Help -->
# Troubleshooting

## A new disk shows "Not initialized"

New drives come blank. Select the disk › *Initialize…* › GPT, then create a partition. Only do this for a disk you expect to be empty. An existing disk showing as uninitialized may have a damaged table; see [Backups and recovery](wiki:backup-recovery) before initializing it.

## The disk is "Offline"

The disk list shows the reason:
- **Signature/GUID collision:** two disks have the same identifiers, typically after cloning. Bring one online and Windows assigns new IDs, or clone with "new identifiers" (default in Partition Editor).
- **Policy:** the SAN policy keeps new disks offline (common on Windows Server). Bring it online.
- **Critical write failures:** the drive is failing. Copy data off.

## The disk or volume is read-only

- A **physical switch** on SD cards, SD adapters or some USB sticks. Slide it.
- The **disk read-only flag**: click *Read-only* in Disks & Partitions to clear it.
- A **partition read-only flag**: *Type & flags* › untick Read-only.
- A worn-out flash drive often turns itself permanently read-only as a protective end-of-life mode. Copy data off and replace it.
- Group Policy or registry write protection (`HKLM\SYSTEM\CurrentControlSet\Control\StorageDevicePolicies\WriteProtect`), often in corporate setups.

## A partition shows filesystem "RAW"

Windows doesn't recognise the filesystem. It may be a Linux or macOS filesystem, an encrypted volume (VeraCrypt, LUKS, locked BitLocker), or a damaged one.

> **Warning:** If Windows offers to "format the disk before you can use it" and the partition held data, click **Cancel**.

For damaged NTFS/FAT: *Check* › Scan and fix. If that fails, use recovery tools on an image of the partition.

## A USB stick shows only a few MB or GB

It probably holds a bootable image (Linux ISO, Raspberry Pi image) with an unusual layout. Select it › *Wipe disk* › apply › *Initialize* (MBR for widest compatibility) › *New* › exFAT. Check that you picked the stick: compare name and size.

## Windows can't format FAT32 above 32 GiB

That's a Windows limit, not a FAT32 one. Use exFAT, or create the partition unformatted and use Dangerous Tools › *Large FAT32 format*.

## "There is not enough space available" when creating or extending

- Extending needs free space directly after the partition. See [Resizing and moving](wiki:resize-move).
- MBR disks: 4 primary partitions maximum, and nothing past 2 TiB. Convert to GPT.
- Free space inside an MBR extended partition can only hold logical partitions.

## Shrinking leaves less space than expected

Unmovable files limit shrinking. See [Resizing and moving › Why can't I shrink more?](wiki:resize-move).

## A partition operation fails with "access denied"

- The program must run as administrator (shown at the bottom of the sidebar).
- Antivirus or encryption software sometimes blocks raw disk access. Check its logs.
- The volume is in use: close Explorer windows, terminals and programs using it.

## Dangerous tool says the volume "could not be locked"

Something has files open on it: Explorer, a terminal in that folder, an indexer, antivirus, a page file, or a database. Close them and retry. The volume holding the program itself or its backups folder can't be locked; run Partition Editor from another drive.

## A drive doesn't appear at all

- Check cables, the USB port and power (external 3.5" drives need their own power supply).
- Check firmware settings (the SATA/NVMe port is enabled; RAID/VMD mode may hide NVMe drives from older installers).
- If it shows in Device Manager but not here, update the storage driver.

## After cloning, the new disk doesn't boot

- The firmware boot order still points at the old disk, or the firmware mode (UEFI vs Legacy) doesn't match the disk style.
- Fix the boot files: in Partition Editor right-click the new disk's **EFI partition** (GPT) or its **active / System Reserved** partition (MBR) › **Repair boot files…** and pick the Windows folder on that disk. It runs `bcdboot` for you and gives the EFI partition a temporary drive letter if it needs one.
- If no Windows starts at all: boot the install media › Repair › Command Prompt › `bcdboot C:\Windows` (adjust the letter).
- BitLocker may ask for the recovery key once.

## Windows doesn't boot after converting MBR⇄GPT or moving partitions

The boot menu (BCD) still points at the old layout, or the firmware is in the wrong mode. Converting to GPT means switching the firmware to **UEFI** (and off *CSM/Legacy*); converting to MBR means **Legacy/CSM**. Then right-click the boot partition › **Repair boot files…** (from another Windows, or from install media with `bcdboot`). On UEFI PCs `bcdboot` also re-adds *Windows Boot Manager* to the firmware's boot list.

## "chkdsk.exe could not be started"

Some security software and company policies block disk tools from starting. *Check filesystem* then falls back to Windows' storage service (`Repair-Volume`), which runs the same checks without starting a separate program. Only the bad-sector pass (`/r`) has no equivalent there — use Dangerous Tools › Surface scan for that.
