@echo off
setlocal EnableExtensions
title Emby External Launcher - Debug DEV
cd /d "%~dp0"

set "ROOT=%~dp0"
set "DEBUG_DIR=%ROOT%artifacts\debug"
set "LOG_DIR=%DEBUG_DIR%\logs"
set "BUILD_LOG=%LOG_DIR%\build.log"
set "EXE=%DEBUG_DIR%\EmbyLauncher.App.exe"
set "APP_PROJECT=%ROOT%src\EmbyLauncher.App\EmbyLauncher.App.csproj"

echo ============================================================
echo  Emby External Launcher - DEV build and launch
echo  Project : %ROOT%
echo  Output  : %DEBUG_DIR%
echo  Logs    : %LOG_DIR%
echo ============================================================
echo.

where dotnet >nul 2>nul
if errorlevel 1 (
    echo [ERROR] The .NET SDK ^(dotnet^) was not found on PATH.
    echo         Install the .NET 8 SDK or later and run this file again.
    goto :halt
)

if not exist "%LOG_DIR%" mkdir "%LOG_DIR%" >nul 2>nul
if not exist "%LOG_DIR%" (
    echo [ERROR] Could not create the log directory: %LOG_DIR%
    goto :halt
)

rem Never rebuild underneath a running instance: files would be locked.
tasklist /FI "IMAGENAME eq EmbyLauncher.App.exe" 2>nul | find /I "EmbyLauncher.App.exe" >nul
if not errorlevel 1 (
    echo [ERROR] The Debug application is still running.
    echo         Close Emby External Launcher and run this file again.
    goto :halt
)

rem Remove the previous Debug output, but keep the logs directory.
if exist "%DEBUG_DIR%" (
    for /d %%D in ("%DEBUG_DIR%\*") do (
        if /I not "%%~nxD"=="logs" rmdir /s /q "%%D" >nul 2>nul
    )
    for %%F in ("%DEBUG_DIR%\*") do del /q "%%F" >nul 2>nul
)

echo [%DATE% %TIME%] Debug build started>>"%BUILD_LOG%"
echo [BUILD] Publishing the latest source in Debug configuration...
dotnet publish "%APP_PROJECT%" -c Debug --nologo >"%BUILD_LOG%.tmp" 2>&1
set "BUILD_EXIT=%ERRORLEVEL%"
type "%BUILD_LOG%.tmp"
type "%BUILD_LOG%.tmp">>"%BUILD_LOG%"
del /q "%BUILD_LOG%.tmp" >nul 2>nul

if not "%BUILD_EXIT%"=="0" (
    echo [%DATE% %TIME%] BUILD FAILED ^(exit code %BUILD_EXIT%^)>>"%BUILD_LOG%"
    echo.
    echo [ERROR] Compilation failed. The Debug executable was NOT launched.
    echo         Review the errors above or %BUILD_LOG%
    goto :halt
)

if not exist "%EXE%" (
    echo [%DATE% %TIME%] BUILD FAILED ^(no executable produced^)>>"%BUILD_LOG%"
    echo.
    echo [ERROR] The build reported success but no executable was produced:
    echo         %EXE%
    goto :halt
)

echo [%DATE% %TIME%] BUILD OK - launching %EXE%>>"%BUILD_LOG%"
echo.
echo [RUN] Launching the freshly built Debug executable...
echo       %EXE%
echo.
start "" /wait "%EXE%"
set "APP_EXIT=%ERRORLEVEL%"

if not "%APP_EXIT%"=="0" (
    echo [%DATE% %TIME%] APPLICATION FAILED ^(exit code %APP_EXIT%^)>>"%BUILD_LOG%"
    echo.
    echo [ERROR] The application exited with code %APP_EXIT%.
    echo         Application logs: %LOG_DIR%\launcher.log
    goto :halt
)

echo [%DATE% %TIME%] Application closed normally>>"%BUILD_LOG%"
echo.
echo [OK] The application closed normally.
endlocal
exit /b 0

:halt
echo.
echo Press any key to close this window...
pause >nul
endlocal
exit /b 1
