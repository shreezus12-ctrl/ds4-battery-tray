@echo off
rem Builds DS4Battery.exe with the C# compiler that is part of Windows.
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /target:winexe /platform:x64 /out:"%~dp0DS4Battery.exe" "%~dp0DS4Battery.cs"
