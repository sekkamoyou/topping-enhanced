@echo off
setlocal
set "MIXER=%~dp0app\src\ToppingEnhanced.App\bin\Release\net9.0-windows\ToppingEnhanced.App.exe"
if not exist "%MIXER%" (
  echo Build app\ToppingEnhanced.sln in Release first.
  pause
  exit /b 1
)
if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
start "" /D "%~dp0." "%MIXER%" %*
