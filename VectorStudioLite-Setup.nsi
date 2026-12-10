; ============================================================================
; Vector Studio Lite v3.1 — NSIS (Nullsoft) Installer Script
; 100% Free & Open-Source Forever (zlib/BSD license, zero revenue cap)
;
; Place this file inside VectorStudioLite_v3.1\
; (right next to publish-shippable.bat and LICENSE).
; ============================================================================

Unicode True
ManifestDPIAware true
ManifestSupportedOS Win10

!define APP_NAME "Vector Studio Lite"
!define APP_VERSION "3.1.1"
!define APP_PUBLISHER "Vector XYZ"
!define APP_URL "https://github.com/OS0DEVELOPER"
!define APP_EXE "Merge Video & Screen Recorder Lite.exe"
!define SOURCE_DIR "Release-Ship"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\VectorStudioLite"
!define MUI_ICON "Assets\app.ico"
!define MUI_UNICON "Assets\app.ico"

; Pre-compile safety guards so you never accidentally ship an empty installer
!if /FileExists "${SOURCE_DIR}\${APP_EXE}"
!else
  !error "Release-Ship\VectorStudioLite.exe not found! Run publish-shippable.bat first."
!endif

!if /FileExists "${SOURCE_DIR}\Engine\ffmpeg.exe"
!else
  !warning "Release-Ship\Engine\ffmpeg.exe not found! End users need ffmpeg.exe inside Engine\."
!endif

; Automatically create Installer-Output\ before writing Setup.exe
!system 'if not exist "Installer-Output" mkdir "Installer-Output"'

; Modern UI & System Helpers
!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
!include "FileFunc.nsh"

; Installer Metadata & Compression
Name "${APP_NAME} ${APP_VERSION}"
OutFile "Installer-Output\VectorStudioLite-v${APP_VERSION}-Win64-Setup.exe"
BrandingText "${APP_PUBLISHER}"

; Solid LZMA compression for compact .NET 8 + FFmpeg downloads
SetCompressor /SOLID lzma
SetCompressorDictSize 64

; Per-user install (no UAC admin popup needed — same model as VS Code / Discord)
; To install system-wide instead, change to `admin`, `$PROGRAMFILES64\${APP_NAME}`, and `HKLM` below.
RequestExecutionLevel user
InstallDir "$LOCALAPPDATA\Programs\${APP_NAME}"
InstallDirRegKey HKCU "${UNINST_KEY}" "InstallLocation"

; Optional: Uncomment once you add a custom icon file at Assets\app.ico
; !define MUI_ICON "Assets\app.ico"
; !define MUI_UNICON "Assets\app.ico"

; Modern UI Configuration
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Launch ${APP_NAME}"
!define MUI_FINISHPAGE_LINK "Visit Project on GitHub"
!define MUI_FINISHPAGE_LINK_LOCATION "${APP_URL}"

; Installer Pages
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "LICENSE"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

; Uninstaller Pages
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH

!insertmacro MUI_LANGUAGE "English"

; ============================================================================
; Pre-Install Hardware & OS Verification (64-bit + Windows 10 19041+ for WGC)
; ============================================================================
Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_OK|MB_ICONSTOP "${APP_NAME} requires a 64-bit version of Windows."
    Abort
  ${EndIf}

  ${IfNot} ${AtLeastBuild} 19041
    MessageBox MB_OK|MB_ICONSTOP "${APP_NAME} requires Windows 10 (version 2004 / build 19041) or Windows 11 for Isolated Window Capture (WGC)."
    Abort
  ${EndIf}
FunctionEnd

; ============================================================================
; Install Sections
; ============================================================================
Section "${APP_NAME} (Required)" SecCore
  SectionIn RO

  SetOutPath "$INSTDIR"

  ; Copy all published .NET 8 DLLs, NAudio DLLs, VectorStudioLite.exe, and Engine\ffmpeg.exe
  File /r "${SOURCE_DIR}\*.*"

  ; Create Uninstaller
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; Start Menu Shortcuts (WorkingDir = $INSTDIR because SetOutPath is $INSTDIR)
  CreateDirectory "$SMPROGRAMS\${APP_NAME}"
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk" "$INSTDIR\Uninstall.exe"

  ; Register in Windows Settings > Apps & Features (Add/Remove Programs)
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${APP_NAME}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "Publisher" "${APP_PUBLISHER}"
  WriteRegStr HKCU "${UNINST_KEY}" "URLInfoAbout" "${APP_URL}"
  WriteRegStr HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE}"
  WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1

  ; Calculate installed folder size for Apps & Features
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${UNINST_KEY}" "EstimatedSize" "$0"
SectionEnd

Section "Desktop Shortcut" SecDesktop
  SetOutPath "$INSTDIR"
  CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
SectionEnd

; Component Descriptions
!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecCore} "Installs ${APP_NAME}, the .NET 8 runtime, WASAPI audio engine, and bundled video engine."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "Creates a shortcut to ${APP_NAME} on your Desktop."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; ============================================================================
; Uninstaller
; ============================================================================
Function un.onInit
  ; Safety guard: verify we are uninstalling an actual Vector Studio Lite folder
  IfFileExists "$INSTDIR\${APP_EXE}" +3
    MessageBox MB_OK|MB_ICONSTOP "Uninstaller could not verify ${APP_EXE} in $INSTDIR. Aborting to protect your files."
    Abort
FunctionEnd

Section "Uninstall"
  ; Remove shortcuts
  Delete "$DESKTOP\${APP_NAME}.lnk"
  RMDir /r "$SMPROGRAMS\${APP_NAME}"

  ; Remove app files & uninstaller
  RMDir /r "$INSTDIR"

  ; Remove Apps & Features registry key
  DeleteRegKey HKCU "${UNINST_KEY}"

  ; Optionally remove saved settings without touching recorded videos
  IfFileExists "$APPDATA\VectorStudioLite\*.*" 0 done_settings
    MessageBox MB_YESNO|MB_ICONQUESTION "Do you also want to delete your saved ${APP_NAME} settings?$\r$\n(Your recorded videos will NOT be deleted.)" IDNO done_settings
    RMDir /r "$APPDATA\VectorStudioLite"
  done_settings:
SectionEnd