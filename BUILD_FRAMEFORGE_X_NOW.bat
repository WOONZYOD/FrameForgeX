@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"
echo ================================================
echo          FRAMEFORGE X - WINDOWS BUILD
echo ================================================
echo.
where powershell.exe >nul 2>nul
if errorlevel 1 (
  echo ERROR: Windows PowerShell was not found.
  pause
  exit /b 1
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build.ps1"
set "BUILD_EXIT=%ERRORLEVEL%"
echo.
if not "%BUILD_EXIT%"=="0" (
  echo BUILD FAILED. Read the log in the build-logs folder.
  pause
  exit /b %BUILD_EXIT%
)
echo BUILD SUCCEEDED.
echo EXE: %~dp0dist\FrameForgeX.exe
pause
exit /b 0
