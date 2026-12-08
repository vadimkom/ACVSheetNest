<#
.SYNOPSIS
  Прогоняет движок протокола v2 по заданиям из jobs-v2\, проверяет ответы и сравнивает с тем, что делает
  SheetNest сейчас (reference-v2\: лист пути v1 — Sparrow и обходы программы).

.EXAMPLE
  .\run-all2.ps1 -Engine dist\my-engine.exe
  .\run-all2.ps1 -Engine dist\my-engine.exe -Seeds 1,2,3 -Effort 3
  .\run-all2.ps1 -Engine dist\my-engine.exe -Jobs kit3-sides-440x500 -Seeds (1..8)

  Для каждого задания и зерна создаётся пустая папка runs2\<имя>\<job>-s<seed>\, движок запускается в ней:
    <engine> --protocol 2 -i <job.json> -o <папка>\result.json --seed S --effort E --time-limit-ms T --threads 1
  Попытки идут по одной, не параллельно. tools\check2.mjs проверяет result.json, рисует layout.svg и сравнивает
  с reference-v2\<job>.json по правилу п. 5 протокола: ЛУЧШЕ / вровень / хуже. Итог — таблица и
  runs2\<имя>\summary.csv.
#>
param(
  [Parameter(Mandatory = $true)] [string] $Engine,
  [int] $Effort = 3,
  [int[]] $Seeds = @(1),
  [string[]] $Jobs = @(),
  [string] $Name = '',
  [int] $TimeLimitSec = 60,
  [string] $ExtraArgs = ''
)

$ErrorActionPreference = 'Stop'
$kit = $PSScriptRoot
$Engine = (Resolve-Path $Engine).Path
if (-not $Name) { $Name = [IO.Path]::GetFileNameWithoutExtension($Engine) }
$out = Join-Path $kit "runs2\$Name"
New-Item -ItemType Directory -Force $out | Out-Null

$jobFiles = Get-ChildItem (Join-Path $kit 'jobs-v2') -Filter *.json | Sort-Object Name
if ($Jobs.Count) { $jobFiles = $jobFiles | Where-Object { $Jobs -contains $_.BaseName } }

$inv = [Globalization.CultureInfo]::InvariantCulture
$rows = @()
foreach ($job in $jobFiles) {
  foreach ($seed in $Seeds) {
    $dir = Join-Path $out "$($job.BaseName)-s$seed"
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
    New-Item -ItemType Directory $dir | Out-Null
    $result = Join-Path $dir 'result.json'

    $limitMs = $TimeLimitSec * 1000
    $argLine = "--protocol 2 -i `"$($job.FullName)`" -o `"$result`" --seed $seed --effort $Effort --time-limit-ms $limitMs --threads 1 $ExtraArgs".Trim()
    $psi = New-Object Diagnostics.ProcessStartInfo $Engine, $argLine
    $psi.WorkingDirectory = $dir
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($psi)
    $stdout = $p.StandardOutput.ReadToEndAsync()
    $stderr = $p.StandardError.ReadToEndAsync()
    # Сторож с запасом сверх --time-limit-ms: движок обязан уложиться сам.
    $timedOut = -not $p.WaitForExit(($TimeLimitSec + 30) * 1000)
    if ($timedOut) { $p.Kill($true); $p.WaitForExit() }
    $clock.Stop()
    Set-Content -Path (Join-Path $dir 'log.txt') -Value ($stdout.Result + $stderr.Result) -Encoding utf8

    $row = [ordered]@{ job = $job.BaseName; seed = $seed; ok = $false; placed = ''; util = ''; used = ''; fill = ''; vs_v1 = ''; seconds = $clock.Elapsed.TotalSeconds.ToString('F2', $inv); note = '' }
    if ($timedOut) {
      $row.note = "killed after $($TimeLimitSec + 30) s"
    } elseif (-not (Test-Path $result)) {
      $row.note = "no result.json (exit $($p.ExitCode))"
    } else {
      $ref = Join-Path $kit "reference-v2\$($job.BaseName).json"
      $checkArgs = @($job.FullName, $result, '--svg', (Join-Path $dir 'layout.svg'), '--json')
      if (Test-Path $ref) { $checkArgs += @('--vs', $ref) }
      $r = (& node (Join-Path $kit 'tools\check2.mjs') @checkArgs) | ConvertFrom-Json
      $row.ok = [bool]$r.ok
      $row.placed = $r.placed
      $row.util = ([double]$r.score.utilization * 100).ToString('F2', $inv)
      $row.used = ([double]$r.score.usedLength).ToString('F1', $inv)
      $row.fill = $r.score.fillArea
      if ($r.vs) { $row.vs_v1 = @{ better = 'ЛУЧШЕ'; worse = 'хуже'; equal = 'вровень' }[$r.vs.verdict] + $(if ($r.vs.why) { " ($($r.vs.why))" } else { '' }) }
      $row.note = (@($r.errors) | Select-Object -First 3) -join '; '
    }
    $rows += [pscustomobject]$row
  }
}

$rows | Export-Csv -NoTypeInformation -Encoding utf8 (Join-Path $out 'summary.csv')
$rows | Format-Table job, seed, ok, placed, util, used, fill, vs_v1, seconds, note -AutoSize | Out-String -Width 240
$better = @($rows | Where-Object { $_.vs_v1 -like 'ЛУЧШЕ*' }).Count
$worse = @($rows | Where-Object { $_.vs_v1 -like 'хуже*' }).Count
Write-Host "vs_v1 — к листу, который SheetNest делает сейчас (Sparrow и обходы программы): лучше $better, хуже $worse из $($rows.Count)."
Write-Host "Ответы и картинки: $out"
if ($rows | Where-Object { -not $_.ok }) { exit 1 }
