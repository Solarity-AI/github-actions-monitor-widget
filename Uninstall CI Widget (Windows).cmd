@echo off
rem SPDX-FileCopyrightText: 2026 Solarity AI LLC <https://solarityai.com>
rem SPDX-License-Identifier: LicenseRef-Solarity-AI-Use
rem Removes CI Widget: its watchdog task, its daily release check, its Startup shortcut and its program folder. Your config
rem (%USERPROFILE%\.ci-widget) stays, so a reinstall keeps it; delete that folder by hand to remove it too. No admin.
setlocal
set "APPDIR=%LOCALAPPDATA%\Programs\CI Widget"
echo Removing CI Widget...
rem The watchdog task goes first, so it cannot start the widget again; the exe's --uninstall removes it too.
schtasks /Delete /F /TN "CI Widget watchdog" >nul 2>&1
taskkill /IM CIWidget.exe /F >nul 2>&1
set "EXE=%APPDIR%\CIWidget.exe"
if exist "%EXE%" goto run
set "EXE=%~dp0windows\bin\CIWidget.exe"
if exist "%EXE%" goto run
goto manual
:run
start "" /wait "%EXE%" --uninstall
if "%errorlevel%"=="0" goto files
:manual
del "%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\CI Widget.lnk" >nul 2>&1
:files
if exist "%APPDIR%" rmdir /s /q "%APPDIR%"
if exist "%~dp0windows\bin\CIWidget.exe" del "%~dp0windows\bin\CIWidget.exe" >nul 2>&1
rem The daily release check goes last, in 1 line: its -Unregister deletes the updater's folder, and after a daily update
rem this script can run from inside it (a widget built into windows\bin there), where cmd could not read another line.
rem The installed copy has no updater next to it: the updater's own copy removes its task and folder; without that
rem copy, schtasks removes the task. A failure only warns. (goto) ends the script without reading the file again.
if defined SOLARITY_WIDGET_UPDATE_HOME set "WRU=%SOLARITY_WIDGET_UPDATE_HOME%"
set "WRU=%WRU%\ci-widget\widget-release-update.ps1"
(if exist "%WRU%" ("%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%WRU%" -Unregister -Widget "CI Widget" >nul 2>&1 || schtasks /Delete /TN "CI Widget release update" /F >nul 2>&1 || echo WARN The daily release check could not be removed: delete the task "CI Widget release update" in Task Scheduler.) else (schtasks /Delete /TN "CI Widget release update" /F >nul 2>&1)) & echo OK   CI Widget removed. Your config in "%USERPROFILE%\.ci-widget" was kept. & pause & (goto) 2>nul & exit /b 0
