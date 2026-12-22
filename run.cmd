@echo off
rem Builds Modern IIS and opens the manager. The manager starts the server in the background, where it stays
rem until you choose Stop. Run this again after an update; "run.cmd build" does the same without opening anything.
cd /d "%~dp0"
dotnet build src\Karen -c Release -v quiet --nologo || goto failed
dotnet build src\Rath -c Release -v quiet --nologo || goto failed
rem The sites are only away while the files are replaced, not during the build.
if exist app\server\ModernIIS.Karen.exe app\server\ModernIIS.Karen.exe --stop || goto failed
dotnet publish src\Karen -c Release --no-build -v quiet --nologo -o app\server || goto failed
dotnet publish src\Rath -c Release --no-build -v quiet --nologo -o app\manager || goto failed
if not "%~1"=="build" start "" app\manager\ModernIIS.Rath.exe
exit /b 0

:failed
echo.
echo Modern IIS was not updated. If a file is in use, close the manager and any "Modern IIS server" window, and try again.
if not "%~1"=="build" pause
exit /b 1
