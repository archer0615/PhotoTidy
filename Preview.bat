@echo off
setlocal DisableDelayedExpansion
cd /d "%~dp0"
chcp 65001 >nul

set "DOTNET_EXE=%ProgramFiles%\dotnet\dotnet.exe"
if not exist "%DOTNET_EXE%" set "DOTNET_EXE=dotnet"
"%DOTNET_EXE%" --version >nul 2>&1
if errorlevel 1 (
    echo .NET SDK was not found. Install .NET 10 SDK first.
    goto :error
)

echo PhotoTidy read-only preview
echo Enter paths without surrounding quotation marks, or pass source and output as arguments.
echo.
if not "%~1"=="" (
    set "INPUT=%~1"
    set "OUTPUT=%~2"
    set "EXIFTOOL=%~3"
    goto :run
)
set /p "INPUT=Source folder: "
if not defined INPUT goto :missing
set /p "OUTPUT=Planned output folder (nothing will be created): "
if not defined OUTPUT goto :missing
set /p "EXIFTOOL=ExifTool executable path (Enter if available on PATH): "
echo.

:run
if not defined INPUT goto :missing
if not defined OUTPUT goto :missing
if defined EXIFTOOL (
    "%DOTNET_EXE%" run --project "%~dp0src\PhotoTidy.Cli\PhotoTidy.Cli.csproj" -- --input "%INPUT%" --output "%OUTPUT%" --exiftool "%EXIFTOOL%"
) else (
    "%DOTNET_EXE%" run --project "%~dp0src\PhotoTidy.Cli\PhotoTidy.Cli.csproj" -- --input "%INPUT%" --output "%OUTPUT%"
)
set "RESULT=%ERRORLEVEL%"
echo.
if "%RESULT%"=="0" echo Preview completed without review warnings.
if "%RESULT%"=="1" echo Preview needs review or scan was incomplete. Check warnings above.
if "%RESULT%"=="2" echo Preview failed. Check the error above.
echo Exit code: %RESULT%
echo No media files were copied or changed by PhotoTidy.
if "%~1"=="" pause
exit /b %RESULT%

:missing
echo Both source and planned output folders are required.
:error
if "%~1"=="" pause
exit /b 2
