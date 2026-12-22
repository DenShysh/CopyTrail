Unicode true
!include "MUI2.nsh"

; TITLE is what users see. APP and EXE are the technical names (folder, exe, autostart entry): they stay
; PasteL so an update replaces the existing install and keeps its history.
!define TITLE    "CopyTrail"
!define APP      "PasteL"
!define VERSION  "1.4.133"
!define EXE      "PasteL.exe"
!define UNINST   "Software\Microsoft\Windows\CurrentVersion\Uninstall\PasteL"
!define OLDUNINST "Software\Microsoft\Windows\CurrentVersion\Uninstall\Pasteboard"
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
LangString DelHist ${LANG_ENGLISH} "Also delete the clipboard history (%LOCALAPPDATA%\PasteL)?"
LangString DelHist ${LANG_UKRAINIAN} "Видалити також історію буфера (%LOCALAPPDATA%\PasteL)?"

Function .onInit
  ; close a running copy so the exe can be replaced (history in %LOCALAPPDATA%\PasteL is kept)
  nsExec::Exec 'taskkill /im ${EXE} /f'
  nsExec::Exec 'taskkill /im Pasteboard.exe /f'
  Sleep 500
FunctionEnd

Section "CopyTrail" SecMain
  SectionIn RO
  SetOutPath "$INSTDIR"
  File "..\bin\Release\net48\${EXE}"
  File "..\bin\Release\net48\${EXE}.config"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  Delete "$SMPROGRAMS\${APP}.lnk" ; shortcuts from before the rename
  IfFileExists "$DESKTOP\${APP}.lnk" 0 +3
    Delete "$DESKTOP\${APP}.lnk"
    CreateShortcut "$DESKTOP\${TITLE}.lnk" "$INSTDIR\${EXE}"
  CreateShortcut "$SMPROGRAMS\${TITLE}.lnk" "$INSTDIR\${EXE}"

  ; the app used to be called Pasteboard: remove that install (its history moves to
  ; %LOCALAPPDATA%\PasteL by itself on first start)
  Delete "$LOCALAPPDATA\Programs\Pasteboard\Pasteboard.exe"
  Delete "$LOCALAPPDATA\Programs\Pasteboard\Pasteboard.exe.config"
  Delete "$LOCALAPPDATA\Programs\Pasteboard\Pasteboard.update.exe"
  Delete "$LOCALAPPDATA\Programs\Pasteboard\Uninstall.exe"
  RMDir "$LOCALAPPDATA\Programs\Pasteboard"
  Delete "$SMPROGRAMS\Pasteboard.lnk"
  Delete "$DESKTOP\Pasteboard.lnk"
  DeleteRegValue HKCU "${RUNKEY}" "Pasteboard"
  DeleteRegKey HKCU "${OLDUNINST}"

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
  Delete "$INSTDIR\PasteL.update.exe"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${TITLE}.lnk"
  Delete "$DESKTOP\${TITLE}.lnk"
  DeleteRegValue HKCU "${RUNKEY}" "${APP}"
  DeleteRegKey HKCU "${UNINST}"
  MessageBox MB_YESNO|MB_ICONQUESTION "$(DelHist)" /SD IDNO IDNO keep
    RMDir /r "$LOCALAPPDATA\PasteL"
  keep:
SectionEnd
