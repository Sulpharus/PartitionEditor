# Builds the portable single-file exe into .\dist\PartitionEditor.exe
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
dotnet publish "$root\src\PartitionEditor\PartitionEditor.csproj" -c Release -o "$root\dist" --nologo
Remove-Item "$root\dist\*.pdb" -ErrorAction SilentlyContinue
Get-Item "$root\dist\PartitionEditor.exe" | Select-Object FullName, @{n='MB';e={[math]::Round($_.Length/1MB,1)}}
