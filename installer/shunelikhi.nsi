; ShuneLikhi installer (NSIS) — per-user install, no admin required.
; Build (from repo root, after publishing publish/ShuneLikhi.exe):
;   makensis installer/shunelikhi.nsi
; Settings, API keys and history live in %LOCALAPPDATA%\ShuneLikhi and are
; never touched by install/upgrade. The uninstaller asks before removing them.

Unicode True
!include "MUI2.nsh"
!include "LogicLib.nsh"

!define APPNAME "ShuneLikhi"
!define APPVERSION "2.5.2"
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
SetCompressor zlib
BrandingText "Made by Sami"
ShowInstDetails show
ShowUninstDetails show

VIProductVersion "2.5.2.0"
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


; v2.5.2 upgrade fix: close the running app AND its own WebView2 child
; processes (matched by path under $INSTDIR\WebView2Runtime only, so
; the user's Edge browser / other apps are never touched) and wait
; until runtime DLLs are unlocked. Works for any install dir (D:\...).
; Settings/key/history in %LOCALAPPDATA%\ShuneLikhi are never touched.
!macro CloseRunningApp UN
Function ${UN}CloseRunningApp
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "close-running.ps1"
  retryClose:
    nsExec::ExecToLog 'powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\close-running.ps1" -InstallDir "$INSTDIR"'
    Pop $0
    StrCmp $0 "0" closeDone
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION \
      "ShuneLikhi এখনো চলছে, তাই পুরনো ফাইল বদলানো যাচ্ছে না।$\r$\nTray থেকে ShuneLikhi বন্ধ করে Retry চাপুন।$\r$\n$\r$\nShuneLikhi is still running, so its files cannot be replaced yet.$\r$\nPlease close ShuneLikhi from the system tray, then click Retry." \
      IDRETRY retryClose
    Abort
  closeDone:
FunctionEnd
!macroend
!insertmacro CloseRunningApp ""
!insertmacro CloseRunningApp "un."

Function .onInit
  ; Closing the running copy happens in SecMain, after the install
  ; directory is known (it may be D:\ShuneLikhi etc.).
FunctionEnd

Section "${APPNAME} (required)" SecMain
  SectionIn RO
  Call CloseRunningApp
  SetOutPath "$INSTDIR"
  File "..\publish\${APPNAME}.exe"
  ; Bundled WebView2 Fixed Version runtime (v2.5): the UI is HTML/CSS/JS
  ; rendered by WebView2, exactly like the approved preview. Bundling the
  ; runtime means it works on any Windows laptop, installed runtime or not.
  ; This makes Setup large (~450 MB) — Sami approved the size for a
  ; bug-free UI. Settings/key/history in %LOCALAPPDATA%\ShuneLikhi are
  ; never touched, so upgrading over a broken older copy is safe.
  SetOutPath "$INSTDIR\WebView2Runtime"
  File /r "..\webview2-runtime\extracted\Microsoft.WebView2.FixedVersionRuntime.159.0.4402.78.x64\*.*"
  SetOutPath "$INSTDIR"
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
  ; Estimated size in KB (app ~70 MB + bundled WebView2 runtime ~940 MB)
  WriteRegDWORD HKCU "${UNINSTKEY}" "EstimatedSize" 1010000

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
FunctionEnd

Section "Uninstall"
  Call un.CloseRunningApp
  RMDir /r "$INSTDIR\WebView2Runtime"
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
