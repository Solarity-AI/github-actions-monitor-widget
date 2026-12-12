# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
<#
.SYNOPSIS
    Builds the release download in dist\ and checks that the version is the same everywhere.
.DESCRIPTION
    dist\ci-widget-windows.zip   the widget's source, its build script and the double-click installer and uninstaller
    dist\SHA256SUMS.txt          checksums of the zips
    dist\release-notes.md        this version's section of CHANGELOG.md

    The widget compiles on the user's PC with the C# compiler inside Windows, so the zip holds what the installer
    builds from: "Install CI Widget (Windows).cmd" compiles windows\src into %LOCALAPPDATA%\Programs\CI Widget.
    windows\widget-release-update.ps1 rides along: the installer registers it as the hourly release check, which
    downloads this zip and SHA256SUMS.txt from the newest release.
    The version comes from Program.Version in windows\src\App.cs. It must match the newest numbered CHANGELOG.md
    heading and, when -Version is given (a release workflow passes the tag without its "v"), that value too.
    -OutDir writes somewhere else than dist\ (the tests use a scratch folder).
.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\package.ps1
#>
param([string]$Version, [string]$OutDir)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$dist = $(if ($OutDir) { [IO.Path]::GetFullPath($OutDir) } else { Join-Path $root 'dist' })
$repo = 'Solarity-AI/github-actions-monitor-widget'

$appSrc = [IO.File]::ReadAllText((Join-Path $root 'windows\src\App.cs'))
$m = [regex]::Match($appSrc, 'public const string Version = "([0-9]+\.[0-9]+\.[0-9]+)"')
if (-not $m.Success) { throw 'No Program.Version found in windows\src\App.cs' }
$ver = $m.Groups[1].Value
$changelog = [IO.File]::ReadAllText((Join-Path $root 'CHANGELOG.md'))
$h = [regex]::Match($changelog, '(?m)^## \[?([0-9]+\.[0-9]+\.[0-9]+)\]?')
if (-not $h.Success -or $h.Groups[1].Value -ne $ver) { throw "CHANGELOG.md's newest release ($($h.Groups[1].Value)) is not the widget version ($ver)" }
if ($Version -and $Version -ne $ver) { throw "Tag version $Version does not match the widget version $ver" }

# This version's notes: from its heading to the next "## " heading.
$start = $h.Index + $h.Length
$next = [regex]::Match($changelog.Substring($start), '(?m)^## ')
$notes = $(if ($next.Success) { $changelog.Substring($start, $next.Index) } else { $changelog.Substring($start) })
$notes = ($notes -replace '^[^\n]*\n', '').Trim()

# What the installer needs, plus the README, license and changelog. Paths use forward slashes inside the zip.
$files = @('Install CI Widget (Windows).cmd', 'Uninstall CI Widget (Windows).cmd', 'LICENSE', 'CHANGELOG.md',
           'windows/build.cmd', 'windows/build.ps1', 'windows/app.manifest', 'windows/widget-release-update.ps1')
$files += @(Get-ChildItem -LiteralPath (Join-Path $root 'windows\src') -Filter *.cs | Sort-Object Name | ForEach-Object { 'windows/src/' + $_.Name })
foreach ($f in $files) { if (-not (Test-Path -LiteralPath (Join-Path $root $f))) { throw "Missing $f" } }

# The zip has no docs\ folder: point the README's links to files outside the zip at this release on GitHub.
function ConvertTo-ZipReadme([string]$Text, [string]$Version) {
    $inZip = $files
    $isLocal = { param($u) $u -and $u -notmatch '^(?:[a-z][a-z0-9+.-]*:|#|/)' -and $inZip -notcontains $u }
    $Text = [regex]::Replace($Text, '(srcset|src|href)="([^"]+)"', { param($m) if (& $isLocal $m.Groups[2].Value) { '{0}="https://raw.githubusercontent.com/{1}/v{2}/{3}"' -f $m.Groups[1].Value, $repo, $Version, $m.Groups[2].Value } else { $m.Value } })
    $Text = [regex]::Replace($Text, '\]\(([^)\s]+)\)', { param($m)
        $u = $m.Groups[1].Value
        if (-not (& $isLocal $u)) { return $m.Value }
        $base = $(if ($u -match '\.(png|jpe?g|gif|svg|webp)$') { "https://raw.githubusercontent.com/$repo/v$Version/" } else { "https://github.com/$repo/blob/v$Version/" })
        return '](' + $base + $u + ')' })
    return $Text
}

if (Test-Path -LiteralPath $dist) { Remove-Item -LiteralPath $dist -Recurse -Force }
[void](New-Item -ItemType Directory -Path $dist)
$zipName = 'ci-widget-windows.zip'
# Entries sit at the zip's root, so "Extract All" gives a folder holding the installer next to windows\.
$zip = [IO.Compression.ZipFile]::Open((Join-Path $dist $zipName), 'Create')
try {
    foreach ($f in $files) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $root ($f -replace '/', '\')), $f, 'Optimal')
    }
    $entry = $zip.CreateEntry('README.md', 'Optimal')
    $w = New-Object IO.StreamWriter($entry.Open(), (New-Object Text.UTF8Encoding($false)))
    try { $w.Write((ConvertTo-ZipReadme ([IO.File]::ReadAllText((Join-Path $root 'README.md'))) $ver)) } finally { $w.Dispose() }
} finally { $zip.Dispose() }

$sums = Get-ChildItem -LiteralPath $dist -Filter *.zip | Sort-Object Name | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }
[IO.File]::WriteAllText((Join-Path $dist 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"), (New-Object Text.UTF8Encoding($false)))
$verify = "Verify a download in PowerShell: ``Get-FileHash .\$zipName`` and compare with ``SHA256SUMS.txt``."
[IO.File]::WriteAllText((Join-Path $dist 'release-notes.md'), ($notes + "`n`n" + $verify + "`n"), (New-Object Text.UTF8Encoding($false)))

"Packaged version $ver into ${dist}:"
Get-ChildItem -LiteralPath $dist | ForEach-Object { '  {0,-24} {1,8:N0} bytes' -f $_.Name, $_.Length }
