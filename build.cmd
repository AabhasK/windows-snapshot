@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "OUT=%LOCALAPPDATA%\WindowSnapshot"
set "REFS=/r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:Microsoft.CSharp.dll /r:System.Core.dll"

if not exist "%CSC%" (
  echo Could not find the C# compiler that comes with Windows: %CSC%
  pause
  exit /b 1
)
if not exist "%OUT%" mkdir "%OUT%"

taskkill /im WindowSnapshot.exe /f >nul 2>&1
timeout /t 1 /nobreak >nul 2>&1

"%CSC%" /nologo /optimize+ /target:winexe /platform:x64 /win32manifest:app.manifest %REFS% /out:"%OUT%\WindowSnapshot.exe" WindowSnapshot.cs
if errorlevel 1 (
  echo Build failed.
  pause
  exit /b 1
)

xcopy /e /i /y extension "%OUT%\extension" >nul
echo Built %OUT%\WindowSnapshot.exe
start "" "%OUT%\WindowSnapshot.exe"
