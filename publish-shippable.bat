@echo off
setlocal
echo ========================================================
echo   Vector Studio Lite v3.1 - Open-Source Release Builder
echo ========================================================

REM Close any running VectorStudioLite.exe instances so DLLs are not locked
taskkill /F /IM VectorStudioLite.exe >nul 2>&1

if not exist "Engine" mkdir Engine

if not exist "Engine\ffmpeg.exe" (
    echo Searching system PATH for ffmpeg.exe to bundle into Engine\...
    for /f "delims=" %%F in ('where ffmpeg.exe 2^>nul') do (
        copy "%%F" "Engine\ffmpeg.exe" >nul
        echo Bundled: %%F -^> Engine\ffmpeg.exe
        goto :check_ffprobe
    )
    echo [WARNING] ffmpeg.exe was not found in PATH or Engine\.
)

:check_ffprobe
if not exist "Engine\ffprobe.exe" (
    for /f "delims=" %%P in ('where ffprobe.exe 2^>nul') do (
        copy "%%P" "Engine\ffprobe.exe" >nul
        echo Bundled: %%P -^> Engine\ffprobe.exe
        goto :do_publish
    )
)

:do_publish
echo.
echo Publishing self-contained Windows x64 release with all .NET ^& NAudio DLLs...
dotnet publish -c Release -r win-x64 --self-contained true -o Release-Ship

if %ERRORLEVEL% NEQ 0 (
    echo [ERROR] Build failed.
    pause
    exit /b 1
)

copy /Y LICENSE Release-Ship\LICENSE >nul 2>&1
copy /Y THIRD_PARTY_NOTICES.md Release-Ship\THIRD_PARTY_NOTICES.md >nul 2>&1

echo.
echo ========================================================
echo   DONE! Ready-to-ship release is in: Release-Ship\
echo ========================================================
pause