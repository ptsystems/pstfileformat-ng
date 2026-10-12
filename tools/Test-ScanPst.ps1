# SPDX-License-Identifier: LGPL-3.0-or-later
# Run in Windows with classic Outlook installed. Only a disposable copy is scanned.
param(
    [Parameter(Mandatory=$true)][string]$PstPath,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [string]$ScanPst = 'C:\Program Files\Microsoft Office\root\Office16\SCANPST.EXE',
    [ValidateRange(1,86400)][int]$TimeoutSeconds = 60
)
$ErrorActionPreference='Stop'
if (!(Test-Path -LiteralPath $ScanPst)) { throw "SCANPST not found: $ScanPst" }
if (Test-Path -LiteralPath $OutputDirectory) { throw 'OutputDirectory must not exist' }
$source=(Resolve-Path -LiteralPath $PstPath).Path
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
$output=(Resolve-Path -LiteralPath $OutputDirectory).Path
$copy=Join-Path $output 'input.pst'
Copy-Item -LiteralPath $source -Destination $copy
$hash=(Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash
$arguments='-file "{0}" -silent -no repair -log replace' -f $copy
$process=Start-Process -FilePath $ScanPst -ArgumentList $arguments -PassThru
if (!$process.WaitForExit($TimeoutSeconds * 1000)) { throw "SCANPST timeout; inspect PID $($process.Id)" }
$log=Join-Path $output 'input.log'
if (!(Test-Path -LiteralPath $log)) { throw 'SCANPST produced no log' }
# This build emits UTF-16LE without a BOM. Default Get-Content misdecodes it.
$text=[IO.File]::ReadAllText($log,[Text.Encoding]::Unicode)
$text | Set-Content (Join-Path $output 'scanpst.txt') -Encoding UTF8
$diagnostics=@($text -split '\r?\n' | Where-Object {$_ -match '^\s*(!!|\?\?)'})
$complete=$text -match 'Finished Scanning'
$unchanged=$hash -eq (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash
$result=[pscustomobject]@{
    Version=(Get-Item -LiteralPath $ScanPst).VersionInfo.FileVersion
    ExitCode=$process.ExitCode
    Complete=$complete
    Unchanged=$unchanged
    DiagnosticCount=$diagnostics.Count
    Diagnostics=$diagnostics
    CleanLog=($complete -and $unchanged -and $diagnostics.Count -eq 0)
}
$result | ConvertTo-Json -Depth 3 | Set-Content (Join-Path $output 'result.json') -Encoding UTF8
$result
if (!$result.CleanLog) { throw 'SCANPST validation incomplete or diagnostics present; inspect scanpst.txt' }
# ExitCode 1 was observed both with and without errors. Never use it as the sole verdict.
