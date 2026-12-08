<!-- section: Help -->
# Glossary

| Term | Meaning |
|---|---|
| Active partition | MBR flag marking the partition legacy BIOS boots from |
| Alignment | Starting partitions on boundaries that match the drive's internal block size (1 MiB covers all) |
| Allocation unit / cluster | Smallest block a filesystem allocates to a file |
| BCD | Boot Configuration Data, the Windows boot manager's settings store |
| BitLocker | Windows full-volume encryption |
| Block cloning | ReFS feature that copies file contents instantly by sharing blocks |
| CSM | Compatibility Support Module, the legacy BIOS emulation in UEFI firmware |
| Dev Drive | Windows 11 ReFS volume optimised for developer workloads |
| Dynamic disk | Deprecated Windows disk type for software RAID/spanning |
| EBR | Extended Boot Record, links logical partitions in an MBR extended partition |
| EFI System Partition (ESP) | FAT32 partition holding UEFI boot loaders |
| exFAT | Lightweight cross-platform filesystem for flash media |
| Extended partition | MBR container for logical partitions |
| FAT32 | Old, universally readable filesystem; 4 GiB file limit |
| Filesystem | Structure inside a partition that organises files |
| Format | Write a new, empty filesystem |
| GPT | GUID Partition Table, the modern partition table format |
| GUID | 128-bit globally unique identifier |
| Hidden sectors | Field in a boot sector recording the partition's start sector |
| Journal | Log that lets a filesystem recover consistently after a crash |
| LBA | Logical Block Address, a sector number |
| Logical partition | Partition inside an MBR extended partition |
| MBR | Master Boot Record, the legacy partition table format |
| MSR | Microsoft Reserved partition (16 MiB, GPT) |
| Mount point | Folder through which a volume is accessed |
| NTFS | Windows' main filesystem |
| Over-provisioning | Unused flash an SSD keeps for wear levelling and speed |
| Partition | Contiguous range of sectors listed in the partition table |
| Partition table | Structure listing a disk's partitions (GPT or MBR) |
| Primary partition | One of the four MBR slots |
| Protective MBR | Fake MBR on GPT disks that stops old tools from overwriting them |
| RAW | A partition whose filesystem Windows doesn't recognise |
| ReFS | Resilient File System |
| Sector | Smallest addressable unit of a disk (512 or 4096 bytes) |
| SMART | Self-monitoring data drives report about their health |
| SMR | Shingled Magnetic Recording, dense but slow-writing hard drive technology |
| TRIM | Command telling an SSD which blocks are no longer in use |
| UEFI | Modern firmware interface that replaced BIOS |
| Unallocated | Disk space not belonging to any partition |
| VHD / VHDX | Virtual hard disk file formats |
| Volume | Mounted, usable filesystem (drive letter, folder or GUID path) |
| WinRE | Windows Recovery Environment |
