# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
# Windows checks with 1 exit code: builds CIWidget.exe the installer's way, runs its --selftest and
# windows\tests\scripts-test.ps1. Run: powershell -NoProfile -ExecutionPolicy Bypass -File windows\tests\run.ps1
# -SkipScripts stops after the self-test: the fast loop for a change in windows\src (sh tools/verify.sh windows-core).
# The self-test's PASS lines stay in the report file (-Report, printed at the end); only the rest is shown.
param([string]$Report = (Join-Path ([IO.Path]::GetTempPath()) "ciwidget-selftest-$PID.txt"), [switch]$SkipScripts)
$win = Split-Path $PSScriptRoot
$exe = Join-Path $win 'bin\CIWidget.exe'
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $win 'build.ps1')
if ($LASTEXITCODE -ne 0) { Write-Host 'FAIL build'; exit 1 }
Start-Process -FilePath $exe -ArgumentList '--selftest', "`"$Report`"" -Wait
if (-not (Test-Path -LiteralPath $Report)) { Write-Host "FAIL self-test wrote no report to $Report"; exit 1 }
# Only what needs reading: failing lines, their details and the count (472 PASS lines were ~26 KB per run).
Get-Content -LiteralPath $Report | Where-Object { $_ -notmatch '^PASS ' }
Write-Host "Self-test report: $Report"
if ((Get-Content -LiteralPath $Report -Tail 1) -notmatch ' 0 failed') { Write-Host 'FAIL self-test'; exit 1 }
if ($SkipScripts) { Write-Host 'PASS windows-core (scripts-test.ps1 skipped)'; exit 0 }
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'scripts-test.ps1')
if ($LASTEXITCODE -ne 0) { Write-Host 'FAIL scripts-test.ps1'; exit 1 }
Write-Host 'PASS windows'
exit 0
