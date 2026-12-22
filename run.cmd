@echo off
rem Builds Modern IIS, starts the server in its own window and opens the manager.
cd /d "%~dp0"
dotnet build src\Karen -c Release -v quiet --nologo || exit /b 1
dotnet build src\Rath -c Release -v quiet --nologo || exit /b 1
start "Modern IIS server - close this window or press Ctrl+C to stop" src\Karen\bin\Release\net10.0\ModernIIS.Karen.exe
start "" src\Rath\bin\Release\net10.0\ModernIIS.Rath.exe
