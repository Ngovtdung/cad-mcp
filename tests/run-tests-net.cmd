@echo off
setlocal
rem Run tests\HistoryTests.cs on .NET 10 and .NET 8 (run-tests.cmd only runs net46). Never touches AutoCAD. Spec: docs\spec-332-history-net.md 3.4
rem Dev SDK: C:\Autodesk\tools\dotnet (the dotnet on PATH has no SDK). Non-zero exit code = failures.
set DN=C:\Autodesk\tools\dotnet\dotnet.exe
set OUT=%~dp0net\bin\Release
"%DN%" build "%~dp0net\HistNet.csproj" -c Release -nologo || exit /b 1
echo == net10.0-windows
"%DN%" "%OUT%\net10.0-windows\HistNet.dll" || exit /b 1
rem net8 code on runtime 10: the dev machine only has runtime 10.0.x (no 8.0). Roll-forward Major applies to this command only
echo == net8.0-windows (net8 code on runtime 10)
set DOTNET_ROLL_FORWARD=Major
"%DN%" "%OUT%\net8.0-windows\HistNet.dll" || exit /b 1
