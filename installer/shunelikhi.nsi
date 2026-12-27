; ShuneLikhi installer (NSIS) — per-user install, no admin required.
; Build (from repo root, after publishing publish/ShuneLikhi.exe):
;   makensis installer/shunelikhi.nsi
; Settings, API keys and history live in %LOCALAPPDATA%\ShuneLikhi and are
; never touched by install/upgrade. The uninstaller asks before removing them.

Unicode True
!include "MUI2.nsh"
!include "LogicLib.nsh"

!define APPNAME "ShuneLikhi"
!define APPVERSION "2.4.0"
!define PUBLISHER "Sami"
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APPNAME}"
!define RUNKEY "Software\Microsoft\Windows\CurrentVersion\Run"

Name "${APPNAME}"
!ifndef OUTFILE
  !define OUTFILE "..\ShuneLikhi-Setup.exe"
!endif
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\${APPNAME}"
InstallDirRegKey HKCU "${UNINSTKEY}" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma
BrandingText "Made by Sami"
ShowInstDetails show
ShowUninstDetails show

VIProductVersion "2.4.0.0"
VIAddVersionKey "ProductName" "${APPNAME}"
VIAddVersionKey "FileDescription" "${APPNAME} Setup — Bangla and English voice typing"
VIAddVersionKey "FileVersion" "${APPVERSION}"
VIAddVersionKey "ProductVersion" "${APPVERSION}"
VIAddVersionKey "CompanyName" "${PUBLISHER}"
VIAddVersionKey "LegalCopyright" "Made by Sami. MIT License."

; Mix C lavender branding to match the app.
!define MUI_ICON "..\src\app.ico"
!define MUI_UNICON "..\src\app.ico"
!define MUI_BGCOLOR "F5F3FF"
!define MUI_TEXTCOLOR "2E1065"
!define MUI_WELCOMEFINISHPAGE_BITMAP_NOSTRETCH
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APPNAME}.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch ${APPNAME} now"
!define MUI_WELCOMEPAGE_TITLE "Welcome to ${APPNAME} Setup"
!define MUI_WELCOMEPAGE_TEXT "ShuneLikhi (শুনে লিখি) is free Bangla and English voice typing for Windows.$\r$\n$\r$\nHold Right Alt and speak Bangla, hold Right Ctrl and speak English — let go and the text appears at your cursor in any app, using your own free API key.$\r$\n$\r$\nThis setup installs for your user account only (no admin needed). Your settings, API keys and history are kept safe during upgrades.$\r$\n$\r$\nClick Next to continue."
!define MUI_FINISHPAGE_TITLE "${APPNAME} is ready"
!define MUI_FINISHPAGE_TEXT "ShuneLikhi has been installed.$\r$\n$\r$\nAuto-start is ON: ShuneLikhi will start by itself in the tray every time you turn on your laptop and log in — no need to open it by hand. To turn this off, open Settings -> General and untick 'Open at login (auto-start)'.$\r$\n$\r$\nFirst time? Open Settings, click 'Get a free key' next to Gemini API key, paste your key, Save, then Test key.$\r$\n$\r$\nThen hold Right Alt anywhere and speak Bangla. Made by Sami."

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH

!insertmacro MUI_LANGUAGE "English"

Function .onInit
  ; Close a running copy (portable or installed) so files can be replaced.
  ; Settings in %LOCALAPPDATA%\ShuneLikhi are not touched.
  nsExec::ExecToLog 'taskkill /IM ${APPNAME}.exe /F'
  Sleep 500
FunctionEnd

Section "${APPNAME} (required)" SecMain
  SectionIn RO
  SetOutPath "$INSTDIR"
  File "..\publish\${APPNAME}.exe"
  File "..\LICENSE"
  File "..\README.md"

  ; Start Menu shortcut
  CreateDirectory "$SMPROGRAMS\${APPNAME}"
  CreateShortcut "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk" "$INSTDIR\${APPNAME}.exe" "" "$INSTDIR\${APPNAME}.exe" 0
  CreateShortcut "$SMPROGRAMS\${APPNAME}\Uninstall ${APPNAME}.lnk" "$INSTDIR\Uninstall.exe" "" "$INSTDIR\Uninstall.exe" 0

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; Register in Windows Apps / Programs (per-user)
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayName" "${APPNAME}"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayVersion" "${APPVERSION}"
  WriteRegStr HKCU "${UNINSTKEY}" "Publisher" "${PUBLISHER}"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\${APPNAME}.exe"
  WriteRegStr HKCU "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTKEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoRepair" 1
  ; Estimated size in KB (app exe is about 72 MB)
  WriteRegDWORD HKCU "${UNINSTKEY}" "EstimatedSize" 73000

  ; Auto-start ON by default (v2.3): always write the per-user Run
  ; entry pointing at the installed exe with /tray (quiet tray start,
  ; no window), so ShuneLikhi starts by itself on the next login even
  ; before it is opened once. The user can turn it off any time in
  ; Settings -> General -> "Open at login (auto-start)"; the app
  ; re-syncs this entry to that setting on every launch. Settings,
  ; API keys and history in %LOCALAPPDATA%\ShuneLikhi are untouched.
  WriteRegStr HKCU "${RUNKEY}" "${APPNAME}" '"$INSTDIR\${APPNAME}.exe" /tray'
SectionEnd

Section "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\${APPNAME}.lnk" "$INSTDIR\${APPNAME}.exe" "" "$INSTDIR\${APPNAME}.exe" 0
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "The ShuneLikhi app (required). Installs for your user only, no admin needed."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "Put a ShuneLikhi shortcut on your Desktop."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Function un.onInit
  nsExec::ExecToLog 'taskkill /IM ${APPNAME}.exe /F'
  Sleep 500
FunctionEnd

Section "Uninstall"
  Delete "$INSTDIR\${APPNAME}.exe"
  Delete "$INSTDIR\LICENSE"
  Delete "$INSTDIR\README.md"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"

  Delete "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk"
  Delete "$SMPROGRAMS\${APPNAME}\Uninstall ${APPNAME}.lnk"
  RMDir "$SMPROGRAMS\${APPNAME}"
  Delete "$DESKTOP\${APPNAME}.lnk"

  DeleteRegKey HKCU "${UNINSTKEY}"
  DeleteRegValue HKCU "${RUNKEY}" "${APPNAME}"

  ; Settings, API keys and history: ask, default is to keep them.
  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON1 \
    "Keep your ShuneLikhi settings, API keys and history?$\r$\n$\r$\nYes = keep them (recommended; they will be there if you reinstall).$\r$\nNo = delete them from this PC." \
    IDYES keepSettings
  RMDir /r "$LOCALAPPDATA\${APPNAME}"
  keepSettings:
SectionEnd
