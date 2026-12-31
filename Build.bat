@echo off
setlocal
set "THERMAL_GAME=%~1"
if not defined THERMAL_GAME set "THERMAL_GAME=%NUCLEAR_OPTION_DIR%"
if not defined THERMAL_GAME for /f "tokens=2,*" %%A in ('reg query "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 2168680" /v InstallLocation 2^>nul') do if /i "%%A"=="REG_SZ" set "THERMAL_GAME=%%B"
if not exist "%THERMAL_GAME%\NuclearOption_Data\Managed\Assembly-CSharp.dll" (
    echo Pass the Nuclear Option installation path as the first argument.
    exit /b 1
)
set "ENGINE=%THERMAL_GAME%\NuclearOption_Data\Managed"
set "OUT=%~dp0Release"
dotnet build "%~dp0Release\source\TV.csproj" -c Release -o "%OUT%" "-p:GameDir=%THERMAL_GAME%" -p:Unity6=true
