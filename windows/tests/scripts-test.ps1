# SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
# SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
# Checks the build and the exe's own install and uninstall steps against scratch folders, without touching the
# real Startup folder or the real config. Run: powershell -File windows\tests\scripts-test.ps1
$fails = 0
function Check([string]$name, [bool]$ok) { if ($ok) { Write-Host "PASS $name" } else { Write-Host "FAIL $name"; $script:fails++ } }
$win = Split-Path $PSScriptRoot
$root = Split-Path $win
# The build works from folders with brackets, spaces, parentheses and &, like a GitHub zip unpacked twice.
foreach ($name in @("ciwidget-[1]-$PID", "ci widget-main (1) & co-$PID", "ciwidget&co-$PID")) {
    $box = Join-Path ([IO.Path]::GetTempPath()) $name
    [IO.Directory]::CreateDirectory((Join-Path $box 'src')) | Out-Null
    foreach ($f in @('build.cmd', 'build.ps1', 'app.manifest') + @(Get-ChildItem -LiteralPath (Join-Path $win 'src') -Filter *.cs | ForEach-Object { "src\$($_.Name)" })) {
        [IO.File]::Copy((Join-Path $win $f), (Join-Path $box $f), $true)
    }
    $exe = Join-Path $box 'bin\CIWidget.exe'
    $log = & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $box 'build.ps1') -Out $exe 2>&1 | Out-String
    Check "build: folder '$name' builds" (($LASTEXITCODE -eq 0) -and (Test-Path -LiteralPath $exe))
    Check "build: folder '$name' prints no cmd errors" ($log -notmatch 'cannot find|not recognized|syntax is incorrect')
    # TC-136: once the self-test returns, nothing it started still holds its redirected output, so the installer's
    # sandbox wrapper can write to that log at once.
    if ($name.StartsWith('ciwidget-[') -and (Test-Path -LiteralPath $exe)) {
        $probe = Join-Path $box 'lock.cmd'
        [IO.File]::WriteAllText($probe, "@echo off`r`n`"%~1`" --selftest `"%~dp0st.txt`" > `"%~dp0lock.log`" 2>&1`r`n(echo x>> `"%~dp0lock.log`") 2>nul && echo APPEND-OK || echo APPEND-FAIL`r`n")
        $said = & cmd.exe /c "`"$probe`" `"$exe`"" 2>&1 | Out-String
        Check "TC-136 self-test leaves its output file free ($($said.Trim()))" ($said -match 'APPEND-OK')
    }
    if ($name -like 'ci widget*' -and (Test-Path -LiteralPath $exe)) {
        $startup = Join-Path $box 'Startup'
        $lnk = Join-Path $startup 'CI Widget.lnk'
        $cfgHome = Join-Path $box 'home'
        $env:CIWIDGET_HOME = $cfgHome
        Set-Content -LiteralPath (Join-Path $box 'bin\selftest.txt') '99 passed, 0 failed'
        $p = Start-Process -FilePath $exe -ArgumentList '--install', '--startup', "`"$startup`"", '--no-launch' -Wait -PassThru
        Check 'install: exit code 0' ($p.ExitCode -eq 0)
        $last = Get-Content -LiteralPath (Join-Path $box 'bin\selftest.txt') -Tail 1
        Check 'install: a fresh self-test report replaced the old one' (($last -match '^\d+ passed, 0 failed$') -and ($last -ne '99 passed, 0 failed'))
        Check 'install: Startup shortcut written to the scratch folder' (Test-Path -LiteralPath $lnk)
        Check 'install: example config written to CIWIDGET_HOME' (Test-Path -LiteralPath (Join-Path $cfgHome 'config.example.json'))
        if (Test-Path -LiteralPath $lnk) {
            $target = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk).TargetPath
            Check 'install: shortcut points at the exe' ($target -eq $exe)
        }
        $p = Start-Process -FilePath $exe -ArgumentList '--uninstall', '--startup', "`"$startup`"" -Wait -PassThru
        Check 'uninstall: exit code 0' ($p.ExitCode -eq 0)
        Check 'uninstall: shortcut removed' (-not (Test-Path -LiteralPath $lnk))
        Check 'uninstall: config folder kept' (Test-Path -LiteralPath (Join-Path $cfgHome 'config.example.json'))
        Remove-Item Env:CIWIDGET_HOME
    }
    Remove-Item -LiteralPath $box -Recurse -Force -ErrorAction SilentlyContinue
}
# The root installers: right names, no leftovers from the widget they were adapted from.
$inst = [IO.File]::ReadAllText((Join-Path $root 'Install CI Widget (Windows).cmd'))
$unin = [IO.File]::ReadAllText((Join-Path $root 'Uninstall CI Widget (Windows).cmd'))
Check 'installer: builds CIWidget.exe into Programs\CI Widget' (($inst -match 'Programs\\CI Widget') -and ($inst -match 'CIWidget\.exe'))
# TC-136: the sandbox rerun's end is its own file, so a log still held by another process cannot hide it.
Check 'TC-136 installer: the sandbox rerun ends in its own done file' (($inst -match 'install-outside\.done') -and ($inst -match 'if exist "%DONE%"'))
Check 'installers: no leftover names' (($inst + $unin) -notmatch 'HW ?Widget|HWW_|cpu-temp')
Check 'installers: CRLF line endings' (($inst -match "`r`n") -and ($unin -match "`r`n") -and ($inst -notmatch "[^`r]`n") -and ($unin -notmatch "[^`r]`n"))
Check 'uninstaller: keeps the config folder' ($unin -notmatch 'rmdir[^\r\n]*ci-widget')
# TC-59: the root uninstaller, run in a scratch copy with scratch app folders and a stand-in taskkill (a real widget is never
# stopped), finds and removes windows\bin\CIWidget.exe next to it.
$box = Join-Path ([IO.Path]::GetTempPath()) "ciwidget-unin-$PID"
$fake = Join-Path $box 'fakebin'
foreach ($d in @('windows\bin', 'fakebin', 'local', 'roaming')) { [IO.Directory]::CreateDirectory((Join-Path $box $d)) | Out-Null }
[IO.File]::Copy((Join-Path $env:SystemRoot 'System32\where.exe'), (Join-Path $fake 'taskkill.exe'), $true)   # a .cmd stand-in would end the script
[IO.File]::Copy((Join-Path $env:SystemRoot 'System32\where.exe'), (Join-Path $fake 'schtasks.exe'), $true)   # the real watchdog task is never touched
$copy = Join-Path $box 'Uninstall CI Widget (Windows).cmd'
[IO.File]::Copy((Join-Path $root 'Uninstall CI Widget (Windows).cmd'), $copy, $true)
$binExe = Join-Path $box 'windows\bin\CIWidget.exe'
[IO.File]::Copy((Join-Path $env:SystemRoot 'System32\where.exe'), $binExe, $true)
$stdin = Join-Path $box 'stdin.txt'; [IO.File]::WriteAllText($stdin, "`r`n")
$stdout = Join-Path $box 'stdout.txt'
$saved = @($env:LOCALAPPDATA, $env:APPDATA, $env:PATH, $env:SOLARITY_WIDGET_UPDATE_HOME, $env:SOLARITY_WIDGET_UPDATE_NO_TASK)
$env:LOCALAPPDATA = Join-Path $box 'local'; $env:APPDATA = Join-Path $box 'roaming'; $env:PATH = "$fake;$($env:PATH)"
$env:SOLARITY_WIDGET_UPDATE_HOME = Join-Path $box 'updates'; $env:SOLARITY_WIDGET_UPDATE_NO_TASK = '1'
try { Start-Process -FilePath $copy -Wait -NoNewWindow -RedirectStandardInput $stdin -RedirectStandardOutput $stdout | Out-Null }
finally { $env:LOCALAPPDATA = $saved[0]; $env:APPDATA = $saved[1]; $env:PATH = $saved[2]; $env:SOLARITY_WIDGET_UPDATE_HOME = $saved[3]; $env:SOLARITY_WIDGET_UPDATE_NO_TASK = $saved[4] }
Check 'TC-59 uninstaller: removes windows\bin\CIWidget.exe next to it' (-not (Test-Path -LiteralPath $binExe))
Check 'TC-59 uninstaller: says CI Widget was removed' ((Get-Content -LiteralPath $stdout -Raw) -match 'CI Widget removed')
Check 'TC-59 uninstaller: no control characters in the script' ($unin -notmatch '[\x00-\x08\x0B\x0C\x0E-\x1F]')

# TC-177: the website in site/: every local link and image exists, and nothing is left from the site it was copied from.
$site = Join-Path $root 'site'
$html = [IO.File]::ReadAllText((Join-Path $site 'index.html'))
$refs = @([regex]::Matches($html, '(?:src|href)="([^"#:]+)"') | ForEach-Object { $_.Groups[1].Value } | Where-Object { $_ -ne './' } | Sort-Object -Unique)
$missing = @($refs | Where-Object { -not (Test-Path -LiteralPath (Join-Path $site $_)) })
Check "TC-177 site: every local link and image exists ($($refs.Count) checked; missing: $($missing -join ', '))" (($refs.Count -ge 5) -and ($missing.Count -eq 0))
$left = @([regex]::Matches($html, '(?i)claude|codex|antigravity|anthropic|chatgpt|usage widget|ai-weekly') | ForEach-Object { $_.Value } | Sort-Object -Unique)
Check "TC-177 site: no names left from the AI usage widgets' site ($($left -join ', '))" ($left.Count -eq 0)
Check 'TC-177 site: canonical, og:url and the sitemap point at this repo''s Pages address' (($html -match '<link rel="canonical" href="https://solarity-ai\.github\.io/github-actions-monitor-widget/">') -and ($html -match '<meta property="og:url" content="https://solarity-ai\.github\.io/github-actions-monitor-widget/">') -and ([IO.File]::ReadAllText((Join-Path $site 'sitemap.xml')) -match '<loc>https://solarity-ai\.github\.io/github-actions-monitor-widget/</loc>'))
$imgs = @(Get-ChildItem -LiteralPath (Join-Path $site 'images') -Filter *.png | ForEach-Object { $_.Name })
$unused = @($imgs | Where-Object { $html -notmatch [regex]::Escape("images/$_") })
Check "TC-177 site: every image in site/images is used ($($unused -join ', '))" ($unused.Count -eq 0)
Check 'TC-170 uninstaller: removes the watchdog task even when the exe is gone' ($unin -match 'schtasks /Delete /F /TN "CI Widget watchdog"')
# TC-150: the About line shows the version in App.cs, which is the top release in CHANGELOG.md.
$appCs = [IO.File]::ReadAllText((Join-Path $win 'src\App.cs'))
$ver = [regex]::Match($appCs, 'Version = "([^"]+)"').Groups[1].Value
$top = [regex]::Match([IO.File]::ReadAllText((Join-Path $root 'CHANGELOG.md')), '(?m)^## (\d+\.\d+\.\d+)').Groups[1].Value
Check "TC-150 About version ($ver) is the top CHANGELOG release ($top)" (($ver.Length -gt 0) -and ($ver -eq $top))
# TC-272: a release bumps every copy of the version: GNOME's model.js, the Swift core and app.manifest (x.y.z.0) match App.cs.
$jsVer = [regex]::Match([IO.File]::ReadAllText((Join-Path $root 'linux\gnome-extension\ciwidget@solarity-ai\model.js')), "export const VERSION = '([^']+)'").Groups[1].Value
$swiftVer = [regex]::Match([IO.File]::ReadAllText((Join-Path $root 'macos\Sources\Core.swift')), 'let appVersion = "([^"]+)"').Groups[1].Value
$manVer = [regex]::Match([IO.File]::ReadAllText((Join-Path $win 'app.manifest')), '<assemblyIdentity version="([^"]+)"').Groups[1].Value
Check "TC-272 every version copy matches App.cs $ver (model.js $jsVer, Core.swift $swiftVer, app.manifest $manVer)" (($ver.Length -gt 0) -and ($jsVer -eq $ver) -and ($swiftVer -eq $ver) -and ($manVer -eq "$ver.0"))
$inst = [IO.File]::ReadAllText((Join-Path $root 'Install CI Widget (Windows).cmd'))
Check 'TC-151 installer puts the uninstaller beside the installed exe (the Uninstall menu item runs it)' ($inst -match 'copy /y "%~dp0Uninstall CI Widget \(Windows\)\.cmd" "%DIR%\\"')
# TC-294: merging a version bump publishes it (release.yml on push to main), so the release skill must not also push the
# vX.Y.Z tag: that starts a 2nd Release run that races the 1st and fails at "gh release create" (issue #303).
$relSkill = [IO.File]::ReadAllText((Join-Path $root '.claude\skills\release\SKILL.md'))
Check 'TC-294 release skill does not push a vX.Y.Z tag after the merge' ($relSkill -notmatch 'git push origin v')
# TC-294 (#305): any 2 Release runs for 1 version share 1 concurrency group (no ref in it), and the publish step accepts a
# release the other run already made, so the slower run skips instead of failing.
$relYml = [IO.File]::ReadAllText((Join-Path $root '.github\workflows\release.yml'))
$relGroup = [regex]::Match($relYml, '(?m)^concurrency:\s*\r?\n\s+group:\s*(.+?)\s*$').Groups[1].Value
Check "TC-294 release.yml has 1 concurrency group for main and tags ('$relGroup')" (($relGroup.Length -gt 0) -and ($relGroup -notmatch 'github\.(ref|ref_name|sha|run_id)'))
Check 'TC-294 release.yml publish step accepts a release another run already made' ($relYml -match '(?s)gh release create .*?gh release view \$tag')
Check 'release.yml titles the release with the tag and the Dallas date' ($relYml -match '\$title = "\$tag \$\(\[char\]0xB7\) \$day"[\s\S]*--title \$title ')
Remove-Item -LiteralPath $box -Recurse -Force -ErrorAction SilentlyContinue

# Behaviour tests on copies of the root installer (ported from HW Widget's scripts-test.ps1). In each copy taskkill and
# schtasks call a stub exe that only logs its arguments; %LOCALAPPDATA% and %APPDATA% point at scratch folders and
# windows\build.cmd is a stub too, so nothing reaches the real widget, scheduled tasks or Startup folder. The same stub
# stands in for CIWidget.exe and returns the exit code a test asks for; "previous version" exes are a second build of it.
$tbox = Join-Path ([IO.Path]::GetTempPath()) "ciwidget-cmd-$PID"
$stubs = Join-Path $tbox 'stubs'
[IO.Directory]::CreateDirectory($stubs) | Out-Null
[IO.File]::WriteAllText((Join-Path $stubs 'stub.cs'), @'
using System;
using System.IO;
using System.Text;
using System.Threading;

// Test stand-in for taskkill, schtasks, the build and CIWidget.exe; its file name is its role. It logs every call to
// %CIW_T_STATE%\log.txt and writes files only inside the test's scratch folder (%CIW_T_ROOT%).
static class Stub
{
    static string Env(string name) { return Environment.GetEnvironmentVariable(name) ?? ""; }

    static bool Inside(string path)
    {
        try
        {
            string root = Path.GetFullPath(Env("CIW_T_ROOT")).TrimEnd('\\') + "\\";
            return Env("CIW_T_ROOT").Length > 0 && Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static void Log(string line)
    {
        for (int i = 0; i < 50; i++)
        {
            try { File.AppendAllText(Path.Combine(Env("CIW_T_STATE"), "log.txt"), line + "\r\n", Encoding.UTF8); return; }
            catch (IOException) { Thread.Sleep(100); }
        }
    }

    static int Code(string name) { int rc; return int.TryParse(Env(name), out rc) ? rc : 0; }

    static int Main(string[] args)
    {
        string self = Environment.GetCommandLineArgs()[0];
        string role = Path.GetFileNameWithoutExtension(self).ToLowerInvariant();
        Log(role + "|" + self + "|" + string.Join("|", args));
        if (role == "build") return Build(args.Length > 0 ? args[0] : "");
        if (role == "ciwidget" && args.Length > 0 && args[0] == "--install") return Code("CIW_T_INSTALL_RC");
        if (role == "schtasks") return Schtasks(args);
        return 0;
    }

    // /Create keeps the task's command (/TR); /Run runs it and waits when CIW_T_RUN_TASK is 1, as Task Scheduler would
    // run it outside an app's sandbox.
    static int Schtasks(string[] args)
    {
        string saved = Path.Combine(Env("CIW_T_STATE"), "task-tr.txt");
        int i = Array.IndexOf(args, "/TR");
        if (i >= 0 && i + 1 < args.Length) File.WriteAllText(saved, args[i + 1]);
        if (Array.IndexOf(args, "/Run") >= 0 && Env("CIW_T_RUN_TASK") == "1" && File.Exists(saved))
        {
            string cmd = File.ReadAllText(saved).Trim().Trim('"');
            if (!Inside(cmd)) { Log("refused|" + cmd); return 1; }
            var psi = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec"), "/d /c \"\"" + cmd + "\"\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            System.Diagnostics.Process.Start(psi).WaitForExit();
        }
        return Code("CIW_T_SCHTASKS_RC");
    }

    // CIW_T_BUILD: "fail" fails every build; "programs" fails builds into Programs\CI Widget; "programs-nofile" also
    // reports success elsewhere without leaving the exe (as when an antivirus removes a fresh exe at once).
    static int Build(string output)
    {
        string mode = Env("CIW_T_BUILD");
        if (!Inside(output)) { Log("refused|" + output); return 1; }
        if (mode == "fail") return 1;
        bool programs = output.IndexOf("\\Programs\\CI Widget\\", StringComparison.OrdinalIgnoreCase) >= 0;
        if (mode.StartsWith("programs") && programs) return 1;
        if (mode == "programs-nofile") return 0;
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        File.Copy(Path.Combine(Env("CIW_T_STUBS"), "CIWidget.exe"), output, true);
        return 0;
    }
}
'@)
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
foreach ($n in 'stub', 'old') { & $csc /nologo /target:winexe "/out:$(Join-Path $stubs "$n.exe")" (Join-Path $stubs 'stub.cs') | Out-Null }
foreach ($n in 'taskkill', 'schtasks', 'build', 'CIWidget') { Copy-Item -LiteralPath (Join-Path $stubs 'stub.exe') -Destination (Join-Path $stubs "$n.exe") }
# A "previous version" is a second build of the stub: same behaviour, other bytes.
$oldExe = Join-Path $stubs 'old.exe'
$oldHash = (Get-FileHash -LiteralPath $oldExe).Hash
if ($oldHash -eq (Get-FileHash -LiteralPath (Join-Path $stubs 'stub.exe')).Hash) { throw 'The two stub builds are identical.' }
function Set-Old([string]$path) { [IO.Directory]::CreateDirectory((Split-Path $path)) | Out-Null; Copy-Item -LiteralPath $oldExe -Destination $path -Force }
function Test-Old([string]$path) { (Test-Path -LiteralPath $path) -and ((Get-FileHash -LiteralPath $path).Hash -eq $oldHash) }
# A scenario: its own scratch %LOCALAPPDATA%, %APPDATA% and stub log, as the environment for a copy. The release
# updater keeps its settings in the scenario too and never touches Task Scheduler (it uses the ScheduledTasks cmdlets,
# which the schtasks stub would not catch).
function New-Scenario([string]$name) {
    $s = Join-Path $tbox $name
    foreach ($d in 'lad\Programs\CI Widget', 'appdata') { [IO.Directory]::CreateDirectory((Join-Path $s $d)) | Out-Null }
    @{ CIW_T_ROOT = $tbox; CIW_T_STATE = $s; CIW_T_STUBS = $stubs; LOCALAPPDATA = (Join-Path $s 'lad'); APPDATA = (Join-Path $s 'appdata')
       SOLARITY_WIDGET_UPDATE_NO_TASK = '1'; SOLARITY_WIDGET_UPDATE_HOME = (Join-Path $s 'updates') }
}
# The release updater's settings for CI Widget in a scenario, or $null when it was not registered.
function Get-UpdateCfg([hashtable]$v) {
    $f = Join-Path $v.SOLARITY_WIDGET_UPDATE_HOME 'ci-widget\config.json'
    if (-not (Test-Path -LiteralPath $f)) { return $null }
    Get-Content -LiteralPath $f -Raw | ConvertFrom-Json
}
$appVersion = [regex]::Match([IO.File]::ReadAllText((Join-Path $win 'src\App.cs')), 'Version = "([^"]+)"').Groups[1].Value
# Copies the installer into $box with taskkill and schtasks pointed at the stubs, next to a stub windows\build.cmd,
# the release updater and CHANGELOG.md (the version the updater records). It refuses a copy that still names one of
# the real tools.
function New-Copy([string]$box, [string]$script) {
    [IO.Directory]::CreateDirectory((Join-Path $box 'windows')) | Out-Null
    $t = [IO.File]::ReadAllText((Join-Path $root $script))
    $t = $t -replace '\btaskkill\b', '"%CIW_T_STUBS%\taskkill.exe"' -replace '\bschtasks\b', '"%CIW_T_STUBS%\schtasks.exe"'
    $rest = $t.Replace('"%CIW_T_STUBS%\taskkill.exe"', '').Replace('"%CIW_T_STUBS%\schtasks.exe"', '')
    if ($rest -match 'taskkill|schtasks') { throw "The copy of $script still names a real tool." }
    $copy = Join-Path $box $script
    [IO.File]::WriteAllText($copy, $t, [Text.Encoding]::ASCII)
    [IO.File]::WriteAllText((Join-Path $box 'windows\build.cmd'), "@echo off`r`n`"%CIW_T_STUBS%\build.exe`" `"%~1`"`r`nexit /b %errorlevel%`r`n", [Text.Encoding]::ASCII)
    Copy-Item -LiteralPath (Join-Path $win 'widget-release-update.ps1') -Destination (Join-Path $box 'windows\widget-release-update.ps1')
    Copy-Item -LiteralPath (Join-Path $root 'CHANGELOG.md') -Destination (Join-Path $box 'CHANGELOG.md')
    $copy
}
# Stops a process this script started and every process started under it. A CIWidget.exe outside the scratch folder
# is never stopped.
function Stop-Tree([int]$id) {
    $all = @(Get-CimInstance Win32_Process)
    $tree = @($all | Where-Object { $_.ProcessId -eq $id })
    for ($i = 0; $i -lt $tree.Count; $i++) {
        $tree += @($all | Where-Object { $_.ParentProcessId -eq $tree[$i].ProcessId -and $_.CreationDate -ge $tree[$i].CreationDate })
    }
    foreach ($t in $tree) {
        if ($t.Name -eq 'CIWidget.exe' -and -not ("$($t.ExecutablePath)".StartsWith($tbox, 'OrdinalIgnoreCase'))) { continue }
        try { (Get-Process -Id $t.ProcessId -ErrorAction Stop).Kill() } catch { }
    }
}
# Runs a copy with the scenario's environment and no input, so pause returns at once. Its exit code goes to
# $script:LastRc (-1 after a timeout).
function Invoke-Copy([string]$copy, [string]$arguments, [hashtable]$v, [int]$seconds = 60) {
    $out = Join-Path $v.CIW_T_STATE 'out.txt'
    $psi = New-Object Diagnostics.ProcessStartInfo $env:ComSpec, ('/d /v:off /c ""' + $copy + '" ' + $arguments + ' < nul > "' + $out + '" 2>&1"')
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.EnvironmentVariables.Remove('CIW_OUTSIDE')
    foreach ($k in $v.Keys) { $psi.EnvironmentVariables[$k] = [string]$v[$k] }
    $p = [Diagnostics.Process]::Start($psi)
    $timedOut = -not $p.WaitForExit($seconds * 1000)
    if ($timedOut) { Stop-Tree $p.Id; $p.WaitForExit(); $script:LastRc = -1 } else { $script:LastRc = $p.ExitCode }
    $text = ''
    if (Test-Path -LiteralPath $out) {
        $fs = New-Object IO.FileStream $out, 'Open', 'Read', 'ReadWrite, Delete'
        try { $text = (New-Object IO.StreamReader $fs).ReadToEnd() } finally { $fs.Dispose() }
    }
    if ($timedOut) { $text += "`r`nTIMEOUT after $seconds s" }
    $text
}
function Get-Log([hashtable]$v) {
    $f = Join-Path $v.CIW_T_STATE 'log.txt'
    if (-not (Test-Path -LiteralPath $f)) { return @() }
    $fs = New-Object IO.FileStream $f, 'Open', 'Read', 'ReadWrite, Delete'
    try { $text = (New-Object IO.StreamReader $fs, ([Text.Encoding]::UTF8)).ReadToEnd() } finally { $fs.Dispose() }
    @($text -split "`r?`n" | Where-Object { $_ -ne '' })
}
# A restart uses start without /wait, so its log line can come a moment later.
function Wait-Log([hashtable]$v, [string]$line) {
    for ($i = 0; $i -lt 50; $i++) { if ((Get-Log $v) -contains $line) { return $true }; Start-Sleep -Milliseconds 100 }
    $false
}
function CheckRun([string]$name, [bool]$ok, [string]$out, [hashtable]$v) {
    Check $name $ok
    if (-not $ok) { Write-Host ('    ' + ((($out.Trim() + "`n-- stub log:`n" + ((Get-Log $v) -join "`n")) -split "`r?`n") -join "`n    ")) }
}
$installerName = 'Install CI Widget (Windows).cmd'
try {
    # TC-152: a failed self-test (exit code 3) puts the previous version back and restarts it.
    $v = New-Scenario 'rc3'
    $copy = New-Copy (Join-Path $v.CIW_T_STATE 'repo') $installerName
    $exe = Join-Path $v.LOCALAPPDATA 'Programs\CI Widget\CIWidget.exe'
    Set-Old $exe
    $v.CIW_T_INSTALL_RC = '3'
    $out = Invoke-Copy $copy '' $v
    $ok = ($out -match 'Self-test failed') -and ($out -match 'previous version was put back') -and (Test-Old $exe) -and (Wait-Log $v "ciwidget|$exe|") -and
        -not (Test-Path -LiteralPath (Join-Path $v.LOCALAPPDATA 'Programs\CI Widget\CIWidget.old.exe'))
    CheckRun 'TC-152 installer: a failed self-test puts the previous version back and restarts it' $ok $out $v
    CheckRun "TC-206 installer: a failed self-test exits non-zero (got $script:LastRc) and turns on no release check" (($script:LastRc -ne 0) -and -not (Get-UpdateCfg $v)) $out $v
    # TC-171: the watchdog task is paused before the old widget is stopped and turned back on after the rollback.
    $lines = @(Get-Log $v)
    $dis = -1; $kill = -1; $ena = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($dis -lt 0 -and $lines[$i] -match '^schtasks\|[^|]*\|/Change\|/TN\|CI Widget watchdog\|/DISABLE') { $dis = $i }
        if ($kill -lt 0 -and $dis -ge 0 -and $lines[$i] -match '^taskkill\|') { $kill = $i }
        if ($lines[$i] -match '^schtasks\|[^|]*\|/Change\|/TN\|CI Widget watchdog\|/ENABLE') { $ena = $i }
    }
    CheckRun "TC-171 installer: watchdog paused before the swap ($dis < $kill) and back on after a rollback ($ena)" (($dis -ge 0) -and ($kill -gt $dis) -and ($ena -gt $kill)) $out $v
    # TC-153: any other exit code but 0, 4, 5 and 6 (a crash, a stopped exe) rolls back like a failed self-test.
    foreach ($rc in 2, -532462766) {
        $v = New-Scenario "rc$rc"
        $copy = New-Copy (Join-Path $v.CIW_T_STATE 'repo') $installerName
        $exe = Join-Path $v.LOCALAPPDATA 'Programs\CI Widget\CIWidget.exe'
        Set-Old $exe
        $v.CIW_T_INSTALL_RC = "$rc"
        $out = Invoke-Copy $copy '' $v
        $ok = ($out -match "exit code $rc") -and (Test-Old $exe) -and (Wait-Log $v "ciwidget|$exe|")
        CheckRun "TC-153 installer: exit code $rc puts the previous version back, restarts it and prints the code" $ok $out $v
        CheckRun "TC-206 installer: exit code $rc exits non-zero (got $script:LastRc) and turns on no release check" (($script:LastRc -ne 0) -and -not (Get-UpdateCfg $v)) $out $v
    }
    # TC-154: after the switch to windows\bin, a failed self-test or swap restarts the previous version that still sits
    # in Programs\CI Widget (windows\bin has no previous copy to put back).
    foreach ($case in @(@('selftest', 'programs', 'Self-test failed'), @('swap', 'programs-nofile', 'Could not replace'))) {
        $v = New-Scenario "fallback-$($case[0])"
        $copy = New-Copy (Join-Path $v.CIW_T_STATE 'repo') $installerName
        $prev = Join-Path $v.LOCALAPPDATA 'Programs\CI Widget\CIWidget.exe'
        Set-Old $prev
        $v.CIW_T_BUILD = $case[1]; $v.CIW_T_INSTALL_RC = '3'
        $out = Invoke-Copy $copy '' $v
        $ok = ($out -match 'Installing into this folder instead') -and ($out -match $case[2]) -and (Test-Old $prev) -and (Wait-Log $v "ciwidget|$prev|")
        CheckRun "TC-154 installer: a failed $($case[0]) after the switch to windows\bin restarts the previous version" $ok $out $v
        CheckRun "TC-206 installer: a failed $($case[0]) after the switch exits non-zero (got $script:LastRc) and turns on no release check" (($script:LastRc -ne 0) -and -not (Get-UpdateCfg $v)) $out $v
    }
    # TC-155: a passing install keeps the new version and removes the rollback copy; exit codes 4, 5 and 6 (the widget
    # runs, but the Startup shortcut or the watchdog task could not be made) keep it too and say what is missing.
    foreach ($case in @(@('0', 'OK   CI Widget installed'), @('4', 'WARN CI Widget is running, but the Startup shortcut'), @('5', 'WARN CI Widget is running, but the watchdog task'), @('6', 'WARN CI Widget is running, but the Startup shortcut and the watchdog task'))) {
        $v = New-Scenario "ok$($case[0])"
        $copy = New-Copy (Join-Path $v.CIW_T_STATE 'repo') $installerName
        $exe = Join-Path $v.LOCALAPPDATA 'Programs\CI Widget\CIWidget.exe'
        Set-Old $exe
        $v.CIW_T_INSTALL_RC = $case[0]
        $out = Invoke-Copy $copy '' $v
        $ok = $out.Contains($case[1]) -and ($out -notmatch 'ERROR') -and (Test-Path -LiteralPath $exe) -and -not (Test-Old $exe) -and
            -not (Test-Path -LiteralPath (Join-Path $v.LOCALAPPDATA 'Programs\CI Widget\CIWidget.old.exe'))
        CheckRun "TC-155 installer: exit code $($case[0]) keeps the new version and removes the rollback copy" $ok $out $v
        # TC-206: only a good install turns on the hourly release check, with this repo's values and version.
        $c = Get-UpdateCfg $v
        $ok = ($script:LastRc -eq 0) -and $c -and ($c.repo -eq 'Solarity-AI/github-actions-monitor-widget') -and ($c.asset -eq 'ci-widget-windows.zip') -and
            ($c.installer -eq 'Install CI Widget (Windows).cmd') -and ($c.outsideVar -eq 'CIW_OUTSIDE') -and ($c.version -eq $appVersion) -and
            (Test-Path -LiteralPath (Join-Path $v.SOLARITY_WIDGET_UPDATE_HOME 'ci-widget\widget-release-update.ps1')) -and $out.Contains('Updates: every hour it installs')
        CheckRun "TC-206 installer: exit code $($case[0]) exits 0 (got $script:LastRc) and registers the release check for $appVersion" $ok $out $v
    }
    # TC-212: an old exe that stays in use for a while after taskkill (a busy PC, a watchdog check that was running) is
    # retried until it is free: the install still succeeds. A helper holds the old exe open for 8 seconds.
    $v = New-Scenario 'held'
    $copy = New-Copy (Join-Path $v.CIW_T_STATE 'repo') $installerName
    $exe = Join-Path $v.LOCALAPPDATA 'Programs\CI Widget\CIWidget.exe'
    Set-Old $exe
    $v.CIW_T_INSTALL_RC = '0'
    $ready = Join-Path $v.CIW_T_STATE 'held.ready'
    $hold = "`$f = [IO.File]::Open('$exe', 'Open', 'Read', 'Read'); [IO.File]::WriteAllText('$ready', 'x'); Start-Sleep 8; `$f.Close()"
    $holder = Start-Process powershell -ArgumentList '-NoProfile', '-Command', $hold -WindowStyle Hidden -PassThru
    for ($i = 0; $i -lt 100 -and -not (Test-Path -LiteralPath $ready); $i++) { Start-Sleep -Milliseconds 100 }
    $out = Invoke-Copy $copy '' $v 90
    try { $holder.WaitForExit(15000) | Out-Null } catch { }
    $ok = (Test-Path -LiteralPath $ready) -and ($script:LastRc -eq 0) -and $out.Contains('OK   CI Widget installed') -and ($out -notmatch 'ERROR') -and -not (Test-Old $exe)
    CheckRun "TC-212 installer: an old exe held for 8 s after taskkill is retried and replaced (exit $script:LastRc)" $ok $out $v
    # TC-207: a release check that cannot be turned on (the updater is missing, or it fails) only warns: the install
    # still exits 0.
    foreach ($case in 'missing', 'fails') {
        $v = New-Scenario "register-$case"
        $copy = New-Copy (Join-Path $v.CIW_T_STATE 'repo') $installerName
        if ($case -eq 'missing') { Remove-Item -LiteralPath (Join-Path $v.CIW_T_STATE 'repo\windows\widget-release-update.ps1') }
        else { [IO.File]::WriteAllText($v.SOLARITY_WIDGET_UPDATE_HOME, 'a file where the updater wants its folder') }
        $out = Invoke-Copy $copy '' $v
        $ok = ($script:LastRc -eq 0) -and $out.Contains('OK   CI Widget installed') -and $out.Contains('WARN The hourly release check could not be turned on') -and ($out -notmatch 'ERROR')
        CheckRun "TC-207 installer: a release check that cannot be turned on ($case) only warns; the install exits 0 (got $script:LastRc)" $ok $out $v
    }
    # TC-209: inside an app's sandbox the install runs again through Task Scheduler (the stub runs the task here); this
    # window exits with that run's code and the release check is registered by that run only.
    foreach ($case in @(@('0', 0), @('3', 1))) {
        $v = New-Scenario "outside-$($case[0])"
        $copy = New-Copy (Join-Path $v.CIW_T_STATE 'repo') $installerName
        $t = [IO.File]::ReadAllText($copy)
        $hook = ":sandboxed`r`nif defined CIW_OUTSIDE exit /b 1`r`n"
        if (-not $t.Contains($hook)) { throw 'The installer copy has no :sandboxed check to stand in for.' }
        [IO.File]::WriteAllText($copy, $t.Replace($hook, $hook + "exit /b 0`r`n"), [Text.Encoding]::ASCII)
        $v.CIW_T_RUN_TASK = '1'; $v.CIW_T_INSTALL_RC = $case[0]
        $out = Invoke-Copy $copy '' $v
        $ok = ($script:LastRc -eq $case[1]) -and ($out -match 'installing through Task Scheduler') -and
            ($(if ($case[1] -eq 0) { $out.Contains('OK   CI Widget installed') -and (Get-UpdateCfg $v) } else { $out.Contains('Self-test failed') -and -not (Get-UpdateCfg $v) })) -and
            -not (Test-Path -LiteralPath (Join-Path $v.CIW_T_STATE 'repo\windows\bin\install-outside.rc'))
        CheckRun "TC-209 installer: a sandboxed run exits with the outside run's code (self-test $($case[0]): want $($case[1]), got $script:LastRc)" $ok $out $v
    }
    # TC-156: a build that fails everywhere leaves the installed widget as it was.
    $v = New-Scenario 'buildfail'
    $copy = New-Copy (Join-Path $v.CIW_T_STATE 'repo') $installerName
    $exe = Join-Path $v.LOCALAPPDATA 'Programs\CI Widget\CIWidget.exe'
    Set-Old $exe
    $v.CIW_T_BUILD = 'fail'
    $out = Invoke-Copy $copy '' $v
    $ok = ($out -match 'Your installed widget was left as it was') -and (Test-Old $exe) -and -not ((Get-Log $v) -match '^ciwidget\|.*\|--install')
    CheckRun 'TC-156 installer: a failed build leaves the installed widget as it was' $ok $out $v
    CheckRun "TC-206 installer: a failed build exits non-zero (got $script:LastRc) and turns on no release check" (($script:LastRc -ne 0) -and -not (Get-UpdateCfg $v)) $out $v

    # TC-208: the uninstaller turns the release check off: through the updater's own copy when there is one (its
    # folder goes), else with schtasks /Delete on the task's name.
    $uninstallerName = 'Uninstall CI Widget (Windows).cmd'
    foreach ($case in 'registered', 'no-copy') {
        $v = New-Scenario "unreg-$case"
        $copy = New-Copy (Join-Path $v.CIW_T_STATE 'repo') $uninstallerName
        $state = Join-Path $v.SOLARITY_WIDGET_UPDATE_HOME 'ci-widget'
        if ($case -eq 'registered') {
            [IO.Directory]::CreateDirectory($state) | Out-Null
            Copy-Item -LiteralPath (Join-Path $win 'widget-release-update.ps1') -Destination (Join-Path $state 'widget-release-update.ps1')
            [IO.File]::WriteAllText((Join-Path $state 'config.json'), '{"widget":"CI Widget","version":"1.0.0"}')
        }
        $out = Invoke-Copy $copy '' $v
        $deleted = @(Get-Log $v) -match '^schtasks\|[^|]*\|/Delete\|/TN\|CI Widget release update\|/F'
        if ($case -eq 'registered') { $ok = -not (Test-Path -LiteralPath $state) -and ($deleted.Count -eq 0) }
        else { $ok = ($deleted.Count -eq 1) }
        $ok = $ok -and $out.Contains('CI Widget removed') -and ($out -notmatch 'WARN')
        CheckRun "TC-208 uninstaller: turns the release check off ($case)" $ok $out $v
    }

    # TC-170: --install registers the watchdog task through the schtasks it is given (a stub here), from an XML file
    # that runs "--watchdog"; a refused task is exit code 5; --uninstall deletes the task. The real exe runs from a
    # scratch copy with a scratch config folder and Startup folder.
    $v = New-Scenario 'watchdog'
    $wexe = Join-Path $v.CIW_T_STATE 'app\CIWidget.exe'
    [IO.Directory]::CreateDirectory((Split-Path $wexe)) | Out-Null
    Copy-Item -LiteralPath (Join-Path $win 'bin\CIWidget.exe') -Destination $wexe
    $whome = Join-Path $v.CIW_T_STATE 'home'
    $wstart = Join-Path $v.CIW_T_STATE 'Startup'
    $sch = Join-Path $stubs 'schtasks.exe'
    $savedEnv = @{}
    foreach ($k in @('CIW_T_ROOT', 'CIW_T_STATE', 'CIW_T_STUBS', 'CIWIDGET_HOME', 'CIW_T_SCHTASKS_RC')) { $savedEnv[$k] = [Environment]::GetEnvironmentVariable($k) }
    try {
        $env:CIW_T_ROOT = $v.CIW_T_ROOT; $env:CIW_T_STATE = $v.CIW_T_STATE; $env:CIW_T_STUBS = $stubs; $env:CIWIDGET_HOME = $whome
        [IO.Directory]::CreateDirectory($whome) | Out-Null
        [IO.File]::WriteAllText((Join-Path $whome 'exited-by-user'), 'x')
        $p = Start-Process -FilePath $wexe -ArgumentList '--install', '--startup', "`"$wstart`"", '--no-launch', '--schtasks', "`"$sch`"" -Wait -PassThru
        $log = @(Get-Log $v) -join "`n"
        $xmlPath = Join-Path $whome 'watchdog-task.xml'
        $xml = ''; if (Test-Path -LiteralPath $xmlPath) { $xml = [IO.File]::ReadAllText($xmlPath) }
        Check "TC-170 install: exit code 0 with the task created (got $($p.ExitCode))" ($p.ExitCode -eq 0)
        Check 'TC-170 install: schtasks /Create /F /TN "CI Widget watchdog" /XML <config>\watchdog-task.xml' ($log -match ('(?m)^schtasks\|[^|]*\|/Create\|/F\|/TN\|CI Widget watchdog\|/XML\|' + [regex]::Escape($xmlPath) + '\s*$'))
        Check 'TC-170 install: the task XML runs this exe with --watchdog every 5 min' (($xml -match '<Arguments>--watchdog</Arguments>') -and ($xml -match [regex]::Escape("<Command>$wexe</Command>")) -and ($xml -match '<Interval>PT5M</Interval>'))
        Check 'TC-170 install: a new install clears the "exited by user" marker' (-not (Test-Path -LiteralPath (Join-Path $whome 'exited-by-user')))
        $env:CIW_T_SCHTASKS_RC = '1'
        $p = Start-Process -FilePath $wexe -ArgumentList '--install', '--startup', "`"$wstart`"", '--no-launch', '--schtasks', "`"$sch`"" -Wait -PassThru
        Check "TC-170 install: a refused task is exit code 5 (got $($p.ExitCode))" ($p.ExitCode -eq 5)
        $env:CIW_T_SCHTASKS_RC = $null
        $p = Start-Process -FilePath $wexe -ArgumentList '--uninstall', '--startup', "`"$wstart`"", '--schtasks', "`"$sch`"" -Wait -PassThru
        Check "TC-170 uninstall: exit code 0 (got $($p.ExitCode))" ($p.ExitCode -eq 0)
        Check 'TC-170 uninstall: schtasks /Delete /F /TN "CI Widget watchdog"' ((@(Get-Log $v) -join "`n") -match '(?m)^schtasks\|[^|]*\|/Delete\|/F\|/TN\|CI Widget watchdog\s*$')
        # On a GitHub-hosted runner only (a throwaway machine), the generated XML must register for real.
        if ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted' -and $xml.Length -gt 0) {
            $tn = "CI Widget watchdog test $PID"
            $made = & schtasks.exe /Create /F /TN $tn /XML $xmlPath 2>&1 | Out-String
            $madeRc = $LASTEXITCODE
            & schtasks.exe /Delete /F /TN $tn 2>&1 | Out-Null
            Check "TC-170 CI: Task Scheduler accepts the watchdog task XML ($($made.Trim()))" ($madeRc -eq 0)
        }
    } finally {
        foreach ($k in $savedEnv.Keys) { [Environment]::SetEnvironmentVariable($k, $savedEnv[$k]) }
    }
} finally {
    Remove-Item -LiteralPath $tbox -Recurse -Force -ErrorAction SilentlyContinue
}
# TC-157: tools\package.ps1 makes the release zip, its SHA256SUMS.txt and release notes; the zip holds what the
# installer builds from, and its build.cmd compiles a working exe. A tag that is not the widget version is refused.
$pbox = Join-Path ([IO.Path]::GetTempPath()) "ciwidget-pkg-$PID"
try {
    $pkg = Join-Path $root 'tools\package.ps1'
    $pout = & powershell -NoProfile -ExecutionPolicy Bypass -File $pkg -OutDir (Join-Path $pbox 'dist') 2>&1 | Out-String
    $zipPath = Join-Path $pbox 'dist\ci-widget-windows.zip'
    $sumLine = ''
    if (Test-Path -LiteralPath (Join-Path $pbox 'dist\SHA256SUMS.txt')) { $sumLine = [IO.File]::ReadAllText((Join-Path $pbox 'dist\SHA256SUMS.txt')) }
    $hashOk = (Test-Path -LiteralPath $zipPath) -and ($sumLine -eq ((Get-FileHash -LiteralPath $zipPath).Hash.ToLowerInvariant() + '  ci-widget-windows.zip' + "`n"))
    Check 'TC-157 package: SHA256SUMS.txt holds the zip hash' $hashOk
    $notes = ''
    if (Test-Path -LiteralPath (Join-Path $pbox 'dist\release-notes.md')) { $notes = [IO.File]::ReadAllText((Join-Path $pbox 'dist\release-notes.md')) }
    Check 'TC-157 package: release notes hold the newest release and the Get-FileHash line' (($notes -match 'Get-FileHash') -and ($notes -notmatch '(?m)^## '))
    $x = Join-Path $pbox 'x'
    if (Test-Path -LiteralPath $zipPath) { Add-Type -AssemblyName System.IO.Compression.FileSystem; [IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $x) }
    $need = @('Install CI Widget (Windows).cmd', 'Uninstall CI Widget (Windows).cmd', 'README.md', 'LICENSE', 'CHANGELOG.md', 'windows\build.cmd', 'windows\app.manifest', 'windows\widget-release-update.ps1')
    $need += @(Get-ChildItem -LiteralPath (Join-Path $win 'src') -Filter *.cs | ForEach-Object { 'windows\src\' + $_.Name })
    $missing = @($need | Where-Object { -not (Test-Path -LiteralPath (Join-Path $x $_)) })
    Check "TC-157 package: the zip holds the installer, uninstaller, README and every source file (missing: $($missing -join ', '))" ($missing.Count -eq 0)
    $readme = ''
    if (Test-Path -LiteralPath (Join-Path $x 'README.md')) { $readme = [IO.File]::ReadAllText((Join-Path $x 'README.md')) }
    Check 'TC-157 package: the README in the zip points its images at the release on GitHub' ($readme -match 'raw\.githubusercontent\.com/Solarity-AI/github-actions-monitor-widget/v[0-9.]+/docs/img/')
    Check 'TC-280 package: the README in the zip loads the Solarity AI logo from the release (src and srcset), never a docs/assets path the zip lacks' (($readme -match 'src="https://raw\.githubusercontent\.com/[^"]+/docs/assets/solarity-ai-logo') -and ($readme -notmatch '(src|srcset)="docs/'))
    $bx = Join-Path $x 'windows\bin\CIWidget.exe'
    if (Test-Path -LiteralPath (Join-Path $x 'windows\build.cmd')) { & $env:ComSpec /d /c "call `"$(Join-Path $x 'windows\build.cmd')`" `"$bx`"" | Out-Null }
    Check 'TC-157 package: build.cmd from the zip compiles CIWidget.exe' (Test-Path -LiteralPath $bx)
    $bad = & powershell -NoProfile -ExecutionPolicy Bypass -File $pkg -Version '0.0.0' -OutDir (Join-Path $pbox 'bad') 2>&1 | Out-String
    Check 'TC-157 package: a tag that is not the widget version is refused' (($LASTEXITCODE -ne 0) -and ($bad -match 'does not match'))
} finally {
    Remove-Item -LiteralPath $pbox -Recurse -Force -ErrorAction SilentlyContinue
}
# TC-205: the hourly release check (windows\widget-release-update.ps1) against a fake release on disk: register, up to
# date, a newer release, a bad checksum, never a downgrade, unregister. No network and no Task Scheduler change.
$wout = & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'widget-release-update-test.ps1') -Script (Join-Path $win 'widget-release-update.ps1') 2>&1 | Out-String
$wrc = $LASTEXITCODE
Check "TC-205 widget-release-update-test.ps1 passes ($(([regex]::Matches($wout, '(?m)^PASS ')).Count) checks)" ($wrc -eq 0)
if ($wrc -ne 0) { Write-Host ('    ' + (($wout.Trim() -split "`r?`n") -join "`n    ")) }
# TC-211: the card opens on a click only (owner request 2026-12-06): the hover check never shows or hides it.
$appSrc = Get-Content -Raw (Join-Path $win 'src\App.cs')
$hoverBody = [regex]::Match($appSrc, '(?s)void HoverLogic\(\)\s*\{.*?\n        \}').Value
Check 'TC-211 click only: hovering a pill never opens or closes the card' (($hoverBody.Length -gt 0) -and ($hoverBody -notmatch 'ShowCard|HideQuiet'))
# TC-274: gh signed out with no gh_user names the next step (Linux and macOS test it through readToken).
$ghSrc = Get-Content -Raw (Join-Path $win 'src\GitHub.cs')
Check 'TC-274 gh signed out with no gh_user names the next step' ($ghSrc.Contains('"gh is not signed in: run gh auth login"'))
# TC-275: the user's files (config.json, settings.ini, alerts.txt, history.txt) are written only through Config.WriteAtomic,
# so a crash or a reader mid-write never sees half a file. Logs and marker files may still be written directly.
$torn = @(Get-ChildItem -LiteralPath (Join-Path $win 'src') -Filter '*.cs' | Where-Object { $_.Name -ne 'TestModes.cs' } |
    Select-String -Pattern 'File\.(WriteAllText|WriteAllBytes|AppendAllText)\(\s*(Config\.)?FilePath\b' | ForEach-Object { $_.Filename + ':' + $_.LineNumber })
Check "TC-275 the user's files are written only through Config.WriteAtomic (found: $($torn -join ', '))" ($torn.Count -eq 0)
# TC-276: a failed uninstaller start tells the user how to run it by hand.
Check 'TC-276 a failed uninstaller start names the next step' ($appSrc -match 'could not be started \(" \+ ex\.Message \+ "\)\. Run it yourself')
Write-Host ""
if ($fails -eq 0) { Write-Host "scripts-test: all passed" } else { Write-Host "scripts-test: $fails failed" }
exit $fails
