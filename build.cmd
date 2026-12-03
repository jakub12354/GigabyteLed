@echo off
rem Buduje oba programy do tego folderu:
rem   GigabyteLed.exe        - proces w tle (csc.exe z .NET Framework 4, wbudowany w Windows)
rem   GigabyteLedConfig.exe  - konfigurator (do zbudowania .NET 8 SDK, do uruchomienia .NET 8 Desktop Runtime)
setlocal
set "ROOT=%~dp0"

rem zatrzymaj proces w tle i konfigurator, żeby można było nadpisać pliki
if exist "%ROOT%GigabyteLed.exe" "%ROOT%GigabyteLed.exe" stop
taskkill /im GigabyteLedConfig.exe >nul 2>&1
ping -n 3 127.0.0.1 >nul

echo [1/2] GigabyteLed.exe
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /target:winexe /platform:x64 /out:"%ROOT%GigabyteLed.exe" /r:System.Windows.Forms.dll /r:System.Management.dll "%ROOT%src\GigabyteLed.cs" "%ROOT%src\LedCore.cs" "%ROOT%src\Hardware.cs" || exit /b 1

echo [2/2] GigabyteLedConfig.exe
dotnet publish "%ROOT%src\Configurator\GigabyteLedConfig.csproj" -c Release -o "%ROOT%." --nologo -v quiet || exit /b 1

echo Gotowe.
