<!-- section: Fundamentals -->
# SSDs and hard drives

## SSDs (SATA, NVMe, USB flash, SD cards)

- **Partitioning doesn't change SSD speed.** There are no "outer tracks"; every block is equally fast.
- **TRIM** tells the SSD which blocks are free, so it can erase them in the background and keep writes fast. Windows does this weekly (Optimize Drives). Run it manually with *Optimize* after deleting lots of data or partitions.
- **Never defragment an SSD.** It wears the flash for no benefit. Windows' *Optimize* already does the right thing; Partition Editor's *Automatic* mode follows it.
- **Over-provisioning.** SSDs keep hidden spare flash for wear levelling. Leaving 5–10% of a TRIMmed SSD **unallocated** adds to that pool. It helps sustained heavy-write workloads (databases, video capture, a nearly full drive) and does nothing for typical desktop use. Consumer drives already reserve some.
- **Moving and cloning wear the SSD** by writing every block once, which is harmless in normal amounts. Modern SSDs are rated for hundreds of full writes.
- **Erasing an SSD.** Overwriting can't reach spare and remapped cells, and it costs a full drive write of wear. Dangerous Tools › *Secure wipe* › **TRIM** marks every block of the disk or partition as free instead. The controller then erases the flash itself, usually within seconds, and reads return zeros. That's enough for reusing or selling a drive you didn't encrypt. For a guaranteed wipe, use the drive's built-in *Secure Erase / Sanitize* (manufacturer tool or BIOS), or keep data encrypted (BitLocker) and destroy the key. USB sticks and SD cards usually don't support TRIM; the tool tells you and you can overwrite instead.
- **Keep free space.** SSDs and filesystems both slow down when nearly full. Aim to keep at least 10–15% free.

## Hard drives (spinning)

- **The start of the disk is faster.** Outer tracks pass more data per rotation, typically 1.5–2× the speed of the inner end. Put the OS or busy data in the first partition. *Short-stroking* (using only the first part of a disk) boosts speed at the cost of capacity.
- **Defragmentation helps.** Windows defragments HDDs automatically.
- **Moving or resizing large partitions takes hours**, at roughly 100–250 MB/s depending on the drive.
- **SMR drives** (shingled, common in 2–8 TB "archive" and some laptop drives) get very slow on long writes such as moving, cloning and full formats. That's normal, not a failure. Let it finish.

## Health

Open *Details & health* for temperature, wear (SSD life used), power-on hours and error counters. Warning signs:
- Uncorrected read or write errors greater than 0.
- SSD wear at 90% or more.
- Health status *Warning* or *Unhealthy*.

If you see these, **copy your data off first** (file copy or image), then partition. Moving or resizing stresses a failing drive.

Dangerous Tools › *Surface scan* reads every sector and reports unreadable sectors and slow areas. It only reads, but it is a long, continuous load, so on a drive that already shows errors, copy your data off **before** scanning, not after.

## USB enclosures and card readers

- Many USB bridges hide SMART data, so health shows *Unknown*. That isn't a fault.
- Some USB bridges show 4K sectors to Windows (512-byte inside), so a disk partitioned in an enclosure may not read when installed internally, and vice versa. Partition the drive in the place it will be used.
- SD cards behind a reader with a write-protect slider show as **read-only**. The physical switch wins over any software setting.
