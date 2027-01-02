; LiteCut NSIS 安装程序脚本（I-73，Alpha_v0.1.0）
; 由 scripts\make-package.ps1 调用；所有路径由 /D 定义传入。
Unicode true
!include "MUI2.nsh"
SetCompressor /SOLID lzma
SetCompressorDictSize 32

!ifndef VERSION
!define VERSION "Alpha_v0.9.6-01021644"
!endif
!ifndef OUT_FILE
!define OUT_FILE "dist\LiteCut-Alpha_v0.9.3-win-x64-setup.exe"
!endif
!ifndef PUBLISH_DIR
  !define PUBLISH_DIR ".tmp\publish"
!endif
!ifndef ICON_FILE
  !define ICON_FILE "src\LiteCut.App\Assets\litecut.ico"
!endif

Name "LiteCut ${VERSION}"
OutFile "${OUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\LiteCut"
InstallDirRegKey HKCU "Software\LiteCut" "InstallDir"
RequestExecutionLevel user
Icon "${ICON_FILE}"
VIProductVersion "0.1.0.0"
VIAddVersionKey "ProductName" "LiteCut"
VIAddVersionKey "FileDescription" "LiteCut ${VERSION} 安装程序"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "0.1.0.0"
VIAddVersionKey "LegalCopyright" "LiteCut"

!define MUI_ICON "${ICON_FILE}"
!define MUI_UNICON "${ICON_FILE}"
!define MUI_FINISHPAGE_RUN "$INSTDIR\LiteCut.exe"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"

Section "LiteCut" SecMain
  SetOutPath "$INSTDIR"
File /r /x Config "${PUBLISH_DIR}\*.*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  CreateDirectory "$SMPROGRAMS\LiteCut"
  CreateShortcut "$SMPROGRAMS\LiteCut\LiteCut.lnk" "$INSTDIR\LiteCut.exe"
  CreateShortcut "$SMPROGRAMS\LiteCut\Uninstall.lnk" "$INSTDIR\Uninstall.exe"
  CreateShortcut "$DESKTOP\LiteCut.lnk" "$INSTDIR\LiteCut.exe"

  WriteRegStr HKCU "Software\LiteCut" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteCut" "DisplayName" "LiteCut ${VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteCut" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteCut" "Publisher" "LiteCut"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteCut" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteCut" "DisplayIcon" "$INSTDIR\LiteCut.exe,0"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteCut" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteCut" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteCut" "NoRepair" 1
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\App Paths\LiteCut.exe" "" "$INSTDIR\LiteCut.exe"
SectionEnd

Section "Uninstall"
  Delete "$DESKTOP\LiteCut.lnk"
  Delete "$SMPROGRAMS\LiteCut\LiteCut.lnk"
  Delete "$SMPROGRAMS\LiteCut\Uninstall.lnk"
  RMDir "$SMPROGRAMS\LiteCut"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteCut"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\App Paths\LiteCut.exe"
  DeleteRegKey HKCU "Software\LiteCut"
  ; 正在运行的 LiteCut.exe 不能被删除，先结束它
  nsExec::Exec '"$SYSDIR\taskkill.exe" /F /IM LiteCut.exe'
  Delete "$INSTDIR\Uninstall.exe"
  RMDir /r "$INSTDIR"
SectionEnd
