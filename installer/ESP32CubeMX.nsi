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
!define PRODUCT_VERSION "1.4.8"
!endif
!ifndef PRODUCT_VERSION_FULL
!define PRODUCT_VERSION_FULL "1.4.8.0"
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
    ; Respect a previously recorded opt-out even if an unrelated old link exists.
    ; Fresh/legacy installs without a saved preference default to the checked choice.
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
  ; Preserve the independent preview installation even if selected manually.
  IfFileExists "$INSTDIR\SECubemx-NativePreview.marker" 0 stable_directory_ready
    MessageBox MB_OK|MB_ICONSTOP "This folder belongs to a separate SECubemx installation. Choose the SECubemx installation directory for this version." /SD IDOK
    SetErrorLevel 1
    Abort
  stable_directory_ready:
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
  ; The same executable writes ShellLinks and declares the native taskbar identity.
  StrCpy $2 "install-no-desktop"
  StrCmp $CreateDesktopLink ${BST_CHECKED} 0 +2
    StrCpy $2 "install-desktop"
  ClearErrors
  ExecWait '"$INSTDIR\ESP32CubeMX.exe" --maintain-shortcuts "$DESKTOP" "$SMPROGRAMS" "$2"' $1
  IfErrors shortcut_failure
  StrCmp $1 0 shortcut_success
  shortcut_failure:
    DetailPrint "SECubemx: a shortcut could not be registered; existing unrelated shortcuts were preserved."
    MessageBox MB_OK|MB_ICONEXCLAMATION "Could not register a SECubemx shortcut. Other applications' shortcuts have not been replaced." /SD IDOK
    SetErrorLevel 1
    Goto desktop_done
  shortcut_success:
    StrCmp $CreateDesktopLink ${BST_CHECKED} 0 +3
      WriteRegDWORD HKCU "Software\ESP32CubeMX" "DesktopShortcut" 1
      Goto desktop_done
    WriteRegDWORD HKCU "Software\ESP32CubeMX" "DesktopShortcut" 0
  desktop_done:
  StrCmp $UpdatePid "" done
  Exec '"$INSTDIR\ESP32CubeMX.exe"'
  done:
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  ; Match the target before removing a link. Never edit the user's taskbar pins.
  ExecWait '"$INSTDIR\ESP32CubeMX.exe" --maintain-shortcuts "$DESKTOP" "$SMPROGRAMS" "uninstall"' $0
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ESP32CubeMX"
  DeleteRegKey HKCU "Software\ESP32CubeMX"
  RMDir /r "$INSTDIR"
SectionEnd
