<!-- section: Operations -->
# Encryption (BitLocker, VeraCrypt, LUKS)

## BitLocker

- **Save your recovery key first** (Settings › Privacy & security › Device encryption, or `manage-bde -protectors -get C:`). Changes to the system disk's layout or boot files can make the TPM refuse to release the key at the next boot. Windows then asks for the 48-digit recovery key.
- **Suspend BitLocker** on the system drive before changing its layout or boot partitions: `manage-bde -protectors -disable C: -RebootCount 1`. It resumes automatically after one restart.
- **Resizing:** an unlocked BitLocker volume can be shrunk and extended in Disks & Partitions like normal NTFS.
- **Formatting** a BitLocker volume removes the encryption with the data.
- **Move / copy / image (Dangerous Tools)** copy the encrypted sectors as they are. The result is still encrypted with the same key. A partition-level copy of a BitLocker volume is valid; you unlock it with the same password or recovery key.
- **Locked volumes** (not yet unlocked) show as *BitLocker (locked)* in the partition list. Partition Editor recognises them from the BitLocker header at the start of the partition, so a locked volume isn't mistaken for an empty RAW partition. Unlock it (double-click it in Explorer, or `manage-bde -unlock X: -RecoveryPassword …`) to see free space or resize it.
- **Dangerous Tools and BitLocker:** moving, copying or imaging a *locked* volume is blocked. The copy would be valid, but unlocking first lets the tool check the filesystem and lets you confirm you're copying the right thing. Wiping or formatting a locked volume is allowed but warns you: it looks empty to Windows, yet holds encrypted data.

## VeraCrypt / TrueCrypt

- **System encryption:** decrypt or keep the VeraCrypt Rescue Disk ready before changing the system disk's layout. Its boot loader depends on exact positions.
- **Partition/device-hosted volumes** look like unformatted (RAW) partitions to Windows. **Don't format them** when Windows offers. Moving or copying them with Dangerous Tools keeps them intact.

## LUKS (Linux)

- LUKS partitions show as *Linux LUKS* (GPT) or *Linux* (MBR) with no readable filesystem. Windows can't resize them. Use Linux tools (`cryptsetup resize`, then resize the filesystem inside).
- Moving or copying them with Dangerous Tools preserves them byte for byte.
