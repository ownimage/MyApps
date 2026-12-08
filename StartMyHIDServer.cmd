@echo off
setlocal
set "PCROOT=%~dp0MyHID\PCServer"
set "PCSERVER=%PCROOT%\out\PCServer.exe"
findstr /x /i /c:"out-next" "%PCROOT%\build-output.txt" >nul 2>nul && set "PCSERVER=%PCROOT%\out-next\PCServer.exe"
if exist "%PCSERVER%" (
  start "" "%PCSERVER%"
  exit /b 0
)
echo Build MyHID PCServer from the repository root first:
echo powershell -ExecutionPolicy Bypass -File MyHID\PCServer\build.ps1
exit /b 1
