@echo off
setlocal DisableDelayedExpansion

set "APP_DIR=%~dp0"
set "SCRIPT_PATH=%APP_DIR%src\UI\EasyCdMp3.ps1"

if not exist "%SCRIPT_PATH%" (
    echo [ERROR] Application script was not found:
    echo   "%SCRIPT_PATH%"
    echo Please extract all files from the ZIP archive before starting.
    pause
    exit /b 1
)

set "PS_EXE=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%PS_EXE%" (
    set "PS_EXE=powershell.exe"
)

"%PS_EXE%" -NoProfile -ExecutionPolicy Bypass -STA -WindowStyle Hidden -File "%SCRIPT_PATH%"
set "PS_EXIT=%ERRORLEVEL%"

if not "%PS_EXIT%"=="0" (
    echo [ERROR] EasyCdMp3 exited with error code %PS_EXIT%.
    echo Please check the logs folder for technical details.
    pause
    exit /b %PS_EXIT%
)

exit /b 0
