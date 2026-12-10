@echo off
setlocal
cd /d "%~dp0"

call publish-shippable.bat
if errorlevel 1 exit /b 1

powershell -NoProfile -Command "$st = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe' | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName; $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Select-Object -First 1; if ($st -and $cert) { & $st sign /fd SHA256 /sha1 $cert.Thumbprint /tr http://timestamp.digicert.com /td SHA256 'Release-Ship\Merge Video & Screen Recorder Lite.exe' }"

"C:\Program Files (x86)\NSIS\makensis.exe" VectorStudioLite-Setup.nsi
if errorlevel 1 exit /b 1

powershell -NoProfile -Command "$st = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe' | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName; $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Select-Object -First 1; if ($st -and $cert) { Get-ChildItem 'Installer-Output\*.exe','*Setup*.exe' -ErrorAction SilentlyContinue | ForEach-Object { & $st sign /fd SHA256 /sha1 $cert.Thumbprint /tr http://timestamp.digicert.com /td SHA256 $_.FullName } }"

echo.
echo Build, code signing, and NSIS installer generation complete!
pause