Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"
Name "ESP32CubeMX"
!ifndef OUTPUT
!define OUTPUT "..\dist\ESP32CubeMX-Setup.exe"
!endif
!ifndef PUBLISH
!define PUBLISH "..\dist\app"
!endif
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\ESP32CubeMX"
InstallDirRegKey HKCU "Software\ESP32CubeMX" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
Var UpdatePid
!define MUI_ABORTWARNING
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"

Function .onInit
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/UPDATEPID=" $UpdatePid
  IfErrors no_update
  StrCmp $UpdatePid "" no_update
  IfFileExists "$INSTDIR\ESP32CubeMX.exe" end_init bad_update
  bad_update:
    MessageBox MB_OK|MB_ICONSTOP "现有安装目录无效。" /SD IDOK
    Abort
  no_update:
    StrCpy $UpdatePid ""
  end_init:
FunctionEnd

Section "ESP32CubeMX"
  StrCmp $UpdatePid "" install_files
  System::Call 'kernel32::OpenProcess(i 0x00100000, i 0, i $UpdatePid)p.r1'
  StrCmp $1 0 install_files
  System::Call 'kernel32::WaitForSingleObject(p r1, i 30000)i.r2'
  System::Call 'kernel32::CloseHandle(p r1)'
  StrCmp $2 258 0 install_files
    MessageBox MB_OK|MB_ICONSTOP "程序仍在运行，请退出后重试。" /SD IDOK
    Abort
  install_files:
  SetOutPath "$INSTDIR"
  File /r "${PUBLISH}\*.*"
  WriteRegStr HKCU "Software\ESP32CubeMX" "InstallDir" "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ESP32CubeMX" "DisplayName" "ESP32CubeMX"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ESP32CubeMX" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  CreateDirectory "$SMPROGRAMS\ESP32CubeMX"
  CreateShortcut "$SMPROGRAMS\ESP32CubeMX\ESP32CubeMX.lnk" "$INSTDIR\ESP32CubeMX.exe"
  StrCmp $UpdatePid "" done
  Exec '"$INSTDIR\ESP32CubeMX.exe"'
  done:
SectionEnd

Section "Uninstall"
  Delete "$SMPROGRAMS\ESP32CubeMX\ESP32CubeMX.lnk"
  RMDir "$SMPROGRAMS\ESP32CubeMX"
  Delete "$INSTDIR\Uninstall.exe"
  Delete "$INSTDIR\ESP32CubeMX.exe"
  Delete "$INSTDIR\ESP32CubeMX*.dll"
  Delete "$INSTDIR\ESP32CubeMX*.json"
  Delete "$INSTDIR\ESP32CubeMX*.pdb"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ESP32CubeMX"
  DeleteRegKey HKCU "Software\ESP32CubeMX"
SectionEnd
