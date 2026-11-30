@echo off
setlocal

REM ==================== Default Config ====================
REM Edit DEFAULT_OUTPUT_DIR below, or pass output path as 1st argument:
REM   pack-nupkg.bat "E:\BuffaloPackage"
set "DEFAULT_OUTPUT_DIR=E:\BuffaloPackage"
set "BUILD_CONFIG=Release"
REM ========================================================

set "TARGET_DIR=%~1"
if "%TARGET_DIR%"=="" set "TARGET_DIR=%DEFAULT_OUTPUT_DIR%"

set "CONFIG=%~2"
if "%CONFIG%"=="" set "CONFIG=%BUILD_CONFIG%"

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0pack-nupkg.ps1" -OutputDir "%TARGET_DIR%" -Configuration "%CONFIG%"
set "EXIT_CODE=%ERRORLEVEL%"

if not "%EXIT_CODE%"=="0" (
    echo.
    echo [ERROR] Pack failed with exit code: %EXIT_CODE%
    exit /b %EXIT_CODE%
)

endlocal
