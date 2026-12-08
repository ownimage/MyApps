@echo off
setlocal
set "PCROOT=%~dp0MyHID\PCServer"
set "PCSERVER=%PCROOT%\out\PCServer.exe"
if exist "%PCSERVER%" (
  start "" "%PCSERVER%"
  exit /b 0
)
echo Build MyHID PCServer from the repository root first:
echo powershell -ExecutionPolicy Bypass -File MyHID\PCServer\build.ps1
exit /b 1
