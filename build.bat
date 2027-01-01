@echo off
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /codepage:65001 /target:winexe /optimize+ /win32icon:refresher.ico /win32manifest:app.manifest /resource:fonts\figtree-text.ttf,figtree-text.ttf /resource:fonts\figtree-bold.ttf,figtree-bold.ttf /out:Refresher.exe /r:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.ServiceProcess.dll Refresher.cs
if errorlevel 1 (echo Gagal membuat aplikasi.) else (echo Selesai: Refresher.exe)
pause
