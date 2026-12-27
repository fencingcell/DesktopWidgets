@echo off
setlocal
set "EXE=%~dp0src\DesktopWidgets.App\bin\Release\net10.0-windows10.0.22621.0\DesktopWidgets.exe"
if exist "%EXE%" goto :run

echo Building DesktopWidgets Release...
dotnet build "%~dp0DesktopWidgets.sln" -c Release -m:1
if errorlevel 1 (
    echo Build failed.
    pause
    exit /b 1
)

:run
start "" "%EXE%"
