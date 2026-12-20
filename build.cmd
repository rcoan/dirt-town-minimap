@echo off
rem Builds DirtTownMinimap.exe with the C# compiler that ships with Windows.
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ ^
  /out:"%~dp0DirtTownMinimap.exe" /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "%~dp0Minimap.cs"
