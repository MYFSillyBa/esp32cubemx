Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "nsDialogs.nsh"
Name "SECubemx"
!ifndef OUTPUT
!define OUTPUT "..\dist\ESP32CubeMX-Setup.exe"
!endif
!ifndef PUBLISH
!define PUBLISH "..\dist\app"
!endif
!ifndef APP_ICON
!define APP_ICON "..\src\ESP32CubeMX.Desktop\Assets\app.ico"
!endif
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\ESP32CubeMX"
InstallDirRegKey HKCU "Software\ESP32CubeMX" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
Var UpdatePid
Var CreateDesktopLink
Var DesktopLinkCheckbox
!ifndef PRODUCT_VERSION
!define PRODUCT_VERSION "1.4.5"
!endif
!ifndef PRODUCT_VERSION_FULL
!define PRODUCT_VERSION_FULL "1.4.5.0"
!endif
!define SHORTCUT_ICON "ESP32CubeMX-${PRODUCT_VERSION}.ico"
VIProductVersion "${PRODUCT_VERSION_FULL}"
VIAddVersionKey "ProductName" "SECubemx"
VIAddVersionKey "CompanyName" "MYFSillyBa"
VIAddVersionKey "FileDescription" "SECubemx Setup"
VIAddVersionKey "ProductVersion" "${PRODUCT_VERSION}"
VIAddVersionKey "FileVersion" "${PRODUCT_VERSION}"
VIAddVersionKey "LegalCopyright" "Copyright (C) 2026 MYFSillyBa"
!define MUI_ABORTWARNING
!define MUI_ICON "${APP_ICON}"
!define MUI_UNICON "${APP_ICON}"
!define MUI_FINISHPAGE_RUN "$INSTDIR\ESP32CubeMX.exe"
!define MUI_FINISHPAGE_RUN_TEXT "安装完成后打开 SECubemx"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
Page custom DesktopLinkPage DesktopLinkPageLeave
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"

Function .onInit
  SetShellVarContext current
  StrCpy $CreateDesktopLink ${BST_CHECKED}
  ClearErrors
  ReadRegDWORD $0 HKCU "Software\ESP32CubeMX" "DesktopShortcut"
  IfErrors shortcut_preference_done
  StrCmp $0 0 0 shortcut_preference_done
    StrCpy $CreateDesktopLink ${BST_UNCHECKED}
  shortcut_preference_done:
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/UPDATEPID=" $UpdatePid
  IfErrors no_update
  StrCmp $UpdatePid "" no_update
  IfFileExists "$INSTDIR\ESP32CubeMX.exe" refresh_existing_shortcut bad_update
  refresh_existing_shortcut:
    IfFileExists "$DESKTOP\SECubemx.lnk" found_desktop_shortcut
    IfFileExists "$DESKTOP\ESP32CubeMX.lnk" found_desktop_shortcut end_init
  found_desktop_shortcut:
    StrCpy $CreateDesktopLink ${BST_CHECKED}
    Goto end_init
  bad_update:
    MessageBox MB_OK|MB_ICONSTOP "现有安装目录无效。" /SD IDOK
    Abort
  no_update:
    StrCpy $UpdatePid ""
  end_init:
FunctionEnd

Function DesktopLinkPage
  !insertmacro MUI_HEADER_TEXT "快捷方式" "请选择是否在桌面创建 SECubemx 快捷方式。"
  nsDialogs::Create 1018
  Pop $0
  StrCmp $0 error 0 +2
    Abort
  ${NSD_CreateCheckbox} 0 10u 100% 14u "创建桌面快捷方式"
  Pop $DesktopLinkCheckbox
  ${NSD_SetState} $DesktopLinkCheckbox $CreateDesktopLink
  nsDialogs::Show
FunctionEnd

Function DesktopLinkPageLeave
  ${NSD_GetState} $DesktopLinkCheckbox $CreateDesktopLink
FunctionEnd

Section "SECubemx"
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
  ; A version-specific icon path bypasses stale Explorer image cache entries on upgrades.
  File /oname=${SHORTCUT_ICON} "${APP_ICON}"
  WriteRegStr HKCU "Software\ESP32CubeMX" "InstallDir" "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ESP32CubeMX" "DisplayName" "SECubemx"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ESP32CubeMX" "DisplayVersion" "${PRODUCT_VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ESP32CubeMX" "DisplayIcon" "$INSTDIR\${SHORTCUT_ICON}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ESP32CubeMX" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ESP32CubeMX" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  CreateDirectory "$SMPROGRAMS\SECubemx"
  ClearErrors
  CreateShortcut "$SMPROGRAMS\SECubemx\SECubemx.lnk" "$INSTDIR\ESP32CubeMX.exe" "" "$INSTDIR\${SHORTCUT_ICON}" 0
  IfErrors startmenu_done
  ; Only remove the known legacy application shortcut after its replacement succeeds.
  Delete "$SMPROGRAMS\ESP32CubeMX\ESP32CubeMX.lnk"
  RMDir "$SMPROGRAMS\ESP32CubeMX"
  System::Call 'shell32::SHChangeNotify(i 0x00002000, i 5, w "$SMPROGRAMS\SECubemx\SECubemx.lnk", p 0)'
  startmenu_done:
  StrCmp $CreateDesktopLink ${BST_CHECKED} create_desktop skip_desktop
  create_desktop:
    ClearErrors
    CreateShortcut "$DESKTOP\SECubemx.lnk" "$INSTDIR\ESP32CubeMX.exe" "" "$INSTDIR\${SHORTCUT_ICON}" 0
    IfErrors desktop_keep_preference
    Delete "$DESKTOP\ESP32CubeMX.lnk"
    System::Call 'shell32::SHChangeNotify(i 0x00002000, i 5, w "$DESKTOP\SECubemx.lnk", p 0)'
  desktop_keep_preference:
    WriteRegDWORD HKCU "Software\ESP32CubeMX" "DesktopShortcut" 1
    Goto desktop_done
  skip_desktop:
    Delete "$DESKTOP\SECubemx.lnk"
    Delete "$DESKTOP\ESP32CubeMX.lnk"
    WriteRegDWORD HKCU "Software\ESP32CubeMX" "DesktopShortcut" 0
  desktop_done:
  StrCmp $UpdatePid "" done
  Exec '"$INSTDIR\ESP32CubeMX.exe"'
  done:
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  Delete "$DESKTOP\SECubemx.lnk"
  Delete "$DESKTOP\ESP32CubeMX.lnk"
  Delete "$SMPROGRAMS\SECubemx\SECubemx.lnk"
  RMDir "$SMPROGRAMS\SECubemx"
  Delete "$SMPROGRAMS\ESP32CubeMX\ESP32CubeMX.lnk"
  RMDir "$SMPROGRAMS\ESP32CubeMX"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ESP32CubeMX"
  DeleteRegKey HKCU "Software\ESP32CubeMX"
  RMDir /r "$INSTDIR"
SectionEnd
