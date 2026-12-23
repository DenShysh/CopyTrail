Unicode true
!include "MUI2.nsh"

; The app was called PasteL up to 1.4.133 and Pasteboard before 1.3.2. The installer removes those installs;
; their history moves to %LOCALAPPDATA%\CopyTrail by itself when CopyTrail starts.
!define TITLE    "CopyTrail"
!define APP      "CopyTrail"
!define VERSION  "1.4.233"
!define EXE      "CopyTrail.exe"
!define UNINSTALL "Software\Microsoft\Windows\CurrentVersion\Uninstall"
!define UNINST   "${UNINSTALL}\CopyTrail"
!define RUNKEY   "Software\Microsoft\Windows\CurrentVersion\Run"

Name "${TITLE}"
OutFile "CopyTrail-Setup-${VERSION}.exe"
InstallDir "$LOCALAPPDATA\Programs\${APP}"
InstallDirRegKey HKCU "${UNINST}" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma
BrandingText "${TITLE} ${VERSION}"

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${TITLE}"
VIAddVersionKey "FileDescription" "${TITLE} Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "${TITLE}"

!define MUI_ICON "..\app.ico"
!define MUI_UNICON "..\app.ico"
!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_NODESC
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "$(RunText)"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
; English first = fallback; Ukrainian Windows gets Ukrainian automatically
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "Ukrainian"

LangString RunText ${LANG_ENGLISH} "Run CopyTrail"
LangString RunText ${LANG_UKRAINIAN} "Запустити CopyTrail"
LangString SecAuto ${LANG_ENGLISH} "Start with Windows"
LangString SecAuto ${LANG_UKRAINIAN} "Запускати разом з Windows"
LangString SecDesk ${LANG_ENGLISH} "Desktop shortcut"
LangString SecDesk ${LANG_UKRAINIAN} "Ярлик на робочому столі"
LangString DelHist ${LANG_ENGLISH} "Also delete the clipboard history (%LOCALAPPDATA%\CopyTrail)?"
LangString DelHist ${LANG_UKRAINIAN} "Видалити також історію буфера (%LOCALAPPDATA%\CopyTrail)?"

Function .onInit
  ; close a running copy so the exe can be replaced (history is kept)
  nsExec::Exec 'taskkill /im ${EXE} /f'
  nsExec::Exec 'taskkill /im PasteL.exe /f'
  nsExec::Exec 'taskkill /im Pasteboard.exe /f'
  Sleep 500
FunctionEnd

; Removes an install under an earlier name: files, shortcuts, autostart and uninstall entries (never the history).
!macro RemoveOld NAME
  ReadRegStr $0 HKCU "${UNINSTALL}\${NAME}" "InstallLocation"
  StrCmp $0 "" 0 +2
    StrCpy $0 "$LOCALAPPDATA\Programs\${NAME}"
  IfFileExists "$0\${NAME}.exe" 0 +7
    Delete "$0\${NAME}.exe"
    Delete "$0\${NAME}.exe.config"
    Delete "$0\${NAME}.update.exe"
    Delete "$0\Pasteboard.update.exe"
    Delete "$0\Uninstall.exe"
    RMDir "$0"
  Delete "$SMPROGRAMS\${NAME}.lnk"
  IfFileExists "$DESKTOP\${NAME}.lnk" 0 +3
    Delete "$DESKTOP\${NAME}.lnk"
    StrCpy $1 "desktop"
  DeleteRegValue HKCU "${RUNKEY}" "${NAME}"
  DeleteRegKey HKCU "${UNINSTALL}\${NAME}"
!macroend

Section "CopyTrail" SecMain
  SectionIn RO
  StrCpy $1 ""
  IfFileExists "$DESKTOP\${TITLE}.lnk" 0 +2 ; may still point to PasteL.exe
    StrCpy $1 "desktop"
  !insertmacro RemoveOld "PasteL"
  !insertmacro RemoveOld "Pasteboard"

  SetOutPath "$INSTDIR"
  File "..\bin\Release\net48\${EXE}"
  File "..\bin\Release\net48\${EXE}.config"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  StrCmp $1 "desktop" 0 +2
    CreateShortcut "$DESKTOP\${TITLE}.lnk" "$INSTDIR\${EXE}"
  CreateShortcut "$SMPROGRAMS\${TITLE}.lnk" "$INSTDIR\${EXE}"

  WriteRegStr   HKCU "${UNINST}" "DisplayName" "${TITLE}"
  WriteRegStr   HKCU "${UNINST}" "DisplayVersion" "${VERSION}"
  WriteRegStr   HKCU "${UNINST}" "Publisher" "DenShy"
  WriteRegStr   HKCU "${UNINST}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr   HKCU "${UNINST}" "InstallLocation" "$INSTDIR"
  WriteRegStr   HKCU "${UNINST}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${UNINST}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST}" "NoRepair" 1
SectionEnd

Section "$(SecAuto)" SecAutostart
  WriteRegStr HKCU "${RUNKEY}" "${APP}" '"$INSTDIR\${EXE}"'
SectionEnd

Section /o "$(SecDesk)" SecDesktop
  CreateShortcut "$DESKTOP\${TITLE}.lnk" "$INSTDIR\${EXE}"
SectionEnd

Section "Uninstall"
  nsExec::Exec 'taskkill /im ${EXE} /f'
  Sleep 500
  Delete "$INSTDIR\${EXE}"
  Delete "$INSTDIR\${EXE}.config"
  Delete "$INSTDIR\${APP}.update.exe"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${TITLE}.lnk"
  Delete "$DESKTOP\${TITLE}.lnk"
  DeleteRegValue HKCU "${RUNKEY}" "${APP}"
  DeleteRegKey HKCU "${UNINST}"
  MessageBox MB_YESNO|MB_ICONQUESTION "$(DelHist)" /SD IDNO IDNO keep
    RMDir /r "$LOCALAPPDATA\${APP}"
  keep:
SectionEnd
