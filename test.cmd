@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "REFS=/r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:Microsoft.CSharp.dll /r:System.Core.dll"

"%CSC%" /nologo /platform:x64 %REFS% /main:WindowSnapshot.Tests /out:"%TEMP%\WindowSnapshotTests.exe" WindowSnapshot.cs Tests.cs
if errorlevel 1 exit /b 1
"%TEMP%\WindowSnapshotTests.exe"
