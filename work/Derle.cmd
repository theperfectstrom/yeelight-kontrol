@echo off
rem Yeelight Color5 paneli: testleri derleyip calistirir, gecerse work\Yeelight-Color5.exe uretir.
rem outputs\ altina kopyalama elle yapilir (calisan panel kapatilmali).
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set SOURCES=YeelightPanel.cs ControlPanel.cs MusicMode.cs ScreenMode.cs
set REFS=-r:System.Web.Extensions.dll -r:System.Security.dll
set TESTEXE=%TEMP%\YeelightTests.exe

"%CSC%" -nologo -codepage:65001 -target:exe -main:YeelightTests %REFS% -out:"%TESTEXE%" %SOURCES% YeelightTests.cs || exit /b 1
"%TESTEXE%" || exit /b 1
"%CSC%" -nologo -codepage:65001 -target:winexe -optimize+ -win32icon:Bulb.ico %REFS% -out:Yeelight-Color5.exe %SOURCES% || exit /b 1
echo Derlendi: %CD%\Yeelight-Color5.exe
