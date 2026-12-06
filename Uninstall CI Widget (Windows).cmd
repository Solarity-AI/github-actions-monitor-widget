@echo off
rem Removes CI Widget: its watchdog task, its daily release check, its Startup shortcut and its program folder. Your config
rem (%USERPROFILE%\.ci-widget) stays, so a reinstall keeps it; delete that folder by hand to remove it too. No admin.
setlocal
set "APPDIR=%LOCALAPPDATA%\Programs\CI Widget"
echo Removing CI Widget...
rem The watchdog task goes first, so it cannot start the widget again; the exe's --uninstall removes it too.
schtasks /Delete /F /TN "CI Widget watchdog" >nul 2>&1
taskkill /IM CIWidget.exe /F >nul 2>&1
rem The daily release check goes too, so it cannot install the widget again at 00:00. The installed copy of this script
rem has no updater next to it: the updater's own copy removes its task and folder; without that copy, schtasks removes
rem the task. A failure only warns.
set "WRU=%LOCALAPPDATA%\Solarity\widget-updates"
if defined SOLARITY_WIDGET_UPDATE_HOME set "WRU=%SOLARITY_WIDGET_UPDATE_HOME%"
set "WRU=%WRU%\ci-widget\widget-release-update.ps1"
if not exist "%WRU%" goto unregtask
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%WRU%" -Unregister -Widget "CI Widget" >nul 2>&1
if not errorlevel 1 goto unregdone
schtasks /Delete /TN "CI Widget release update" /F >nul 2>&1
if errorlevel 1 echo WARN The daily release check could not be removed: delete the task "CI Widget release update" in Task Scheduler.
goto unregdone
:unregtask
schtasks /Delete /TN "CI Widget release update" /F >nul 2>&1
:unregdone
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
echo OK   CI Widget removed. Your config in "%USERPROFILE%\.ci-widget" was kept.
pause
