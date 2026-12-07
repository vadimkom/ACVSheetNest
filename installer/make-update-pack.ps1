# Writes the update pack beside the MSI (2026-12-04, the user: "an update with only what changed"):
#   SheetNest-<v>-files.json  every file of the publish folder with its SHA-256, and whether it is in the pack;
#   SheetNest-<v>-update.zip  every file that is not the .NET runtime (ours, the NuGet libraries, the engines).
# The program compares the list with its own folder: when every runtime file is the same, it takes the zip
# (~6 MB) instead of the MSI (~54 MB). The runtime is what deps.json lists under its runtimepack entries.
param(
  [Parameter(Mandatory = $true)][string]$Version,
  [Parameter(Mandatory = $true)][string]$PublishDir
)
$ErrorActionPreference = "Stop"
$publish = (Resolve-Path $PublishDir).Path.TrimEnd('\')
$deps = Get-Content (Join-Path $publish "SheetNest.deps.json") -Raw | ConvertFrom-Json
$runtime = @{}
foreach ($target in $deps.targets.PSObject.Properties) {
  foreach ($lib in $target.Value.PSObject.Properties) {
    if ($lib.Name -notlike 'runtimepack.*') { continue }
    foreach ($kind in 'runtime', 'native') {
      if ($lib.Value.$kind) { $lib.Value.$kind.PSObject.Properties.Name | ForEach-Object { $runtime[$_.ToLowerInvariant()] = $true } }
    }
    if ($lib.Value.resources) { $lib.Value.resources.PSObject.Properties.Name | ForEach-Object { $runtime[$_.ToLowerInvariant()] = $true } }
  }
}
if ($runtime.Count -lt 100) { throw "deps.json lists only $($runtime.Count) runtime files: not a self-contained publish?" }

$files = Get-ChildItem $publish -Recurse -File | Sort-Object FullName | ForEach-Object {
  $rel = $_.FullName.Substring($publish.Length + 1).Replace('\', '/')
  [ordered]@{
    path   = $rel
    sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    size   = $_.Length
    pack   = -not $runtime.ContainsKey($rel.ToLowerInvariant())
  }
}

$manifest = "SheetNest-$Version-files.json"
$zip = "SheetNest-$Version-update.zip"
[ordered]@{ version = $Version; files = @($files) } | ConvertTo-Json -Depth 4 | Set-Content $manifest -Encoding utf8NoBOM

if (Test-Path $zip) { Remove-Item $zip }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::Open((Join-Path (Get-Location) $zip), 'Create')
try {
  foreach ($f in $files | Where-Object { $_.pack }) {
    [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $publish $f.path), $f.path, 'Optimal')
  }
}
finally {
  $archive.Dispose()
}

$packed = @($files | Where-Object { $_.pack })
$mb = [math]::Round((Get-Item $zip).Length / 1048576, 1)
Write-Output "Update pack: $zip ($mb MB, $($packed.Count) of $(@($files).Count) files), $manifest"
