# Partition Editor

A Windows partition manager that shows every change before it happens. Queue operations (create, resize, move,
format, delete, label, letters), see the resulting layout, then apply. Before anything is written the partition
table is backed up; interrupted moves resume from a journal.

![icon](src/PartitionEditor/Assets/app.ico)

## Install

**With [WTU](https://github.com/Sulpharus/WTU):** open **Addons** and add `Sulpharus/PartitionEditor`. WTU installs the
latest release into `Addons\partitioneditor\`, adds a Start menu entry and keeps it updated.

**By hand:** download `PartitionEditor.exe` from the [releases](https://github.com/Sulpharus/PartitionEditor/releases)
and run it from any writable folder. It's a single self-contained file; no .NET runtime needed.

Partition Editor asks for administrator rights when it starts (Windows only lets elevated programs change disks).

## Your safety data

`PartitionEditor-Backups\` next to the exe holds partition-table backups and the journals that let an interrupted
move resume. Keep this folder. WTU updates replace only the exe and leave it alone. If the folder next to the exe
isn't writable, `%LOCALAPPDATA%\PartitionEditor\Backups` is used instead.

## Command line

`PartitionEditor.exe --help-cli` lists the scriptable commands (`--list`, `--apply <plan>`, `--shrink-info`).
`--nosplash` skips the intro animation. `--selftest` runs the built-in tests against throw-away virtual disks.

## Build

```powershell
.\publish.ps1    # dist\PartitionEditor.exe (self-contained single file)
```

See [ROADMAP.md](ROADMAP.md) for what's planned.

## Licence

[PolyForm Noncommercial 1.0.0](LICENSE): free to use, share and modify for personal, educational and other noncommercial purposes. Commercial use is not covered; ask for permission first.
