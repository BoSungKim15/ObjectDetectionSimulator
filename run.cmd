@echo off
rem ODS: build, then start the device emulator (console) and the WPF client.
setlocal
cd /d "%~dp0"

echo [1/3] Building (Release)...
dotnet build -c Release --nologo -v q
if errorlevel 1 goto :error

echo [2/3] Starting device emulator on 127.0.0.1:5000 ...
start "ODS Device Emulator" "src\ODS.DeviceEmulator\bin\Release\net10.0\ODS.DeviceEmulator.exe"
timeout /t 1 /nobreak >nul

echo [3/3] Starting client...
start "" "src\ODS.Client\bin\Release\net10.0-windows\ODS.Client.exe"

echo Done. In the client, click Connect, then Start.
exit /b 0

:error
echo Build failed. Check that the .NET 10 SDK is installed: dotnet --list-sdks
pause
exit /b 1
