Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "nsDialogs.nsh"
Name "SECubemx Native Preview"
!ifndef OUTPUT
!define OUTPUT "..\dist\SECubemx-NativePreview-Setup.exe"
!endif
!ifndef PUBLISH
!define PUBLISH "..\dist\app"
!endif
!ifndef APP_ICON
!define APP_ICON "..\src\ESP32CubeMX.Desktop\Assets\app.ico"
!endif
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\SECubemxNativePreview"
InstallDirRegKey HKCU "Software\SECubemxNativePreview" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
Var UpdatePid
Var CreateDesktopLink
Var DesktopLinkCheckbox
!ifndef PRODUCT_VERSION
!define PRODUCT_VERSION "1.4.7-preview.4"
!endif
!ifndef PRODUCT_VERSION_FULL
!define PRODUCT_VERSION_FULL "1.4.7.0"
!endif
!define SHORTCUT_ICON "ESP32CubeMX-1.4.7.ico"
VIProductVersion "${PRODUCT_VERSION_FULL}"
VIAddVersionKey "ProductName" "SECubemx Native Preview"
VIAddVersionKey "CompanyName" "MYFSillyBa"
VIAddVersionKey "FileDescription" "SECubemx Native Preview Setup"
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
  ReadRegDWORD $0 HKCU "Software\SECubemxNativePreview" "DesktopShortcut"
  IfErrors shortcut_preference_done
  StrCmp $0 0 0 shortcut_preference_done
    StrCpy $CreateDesktopLink ${BST_UNCHECKED}
  shortcut_preference_done:
  StrCpy $UpdatePid ""
FunctionEnd

Function DesktopLinkPage
  !insertmacro MUI_HEADER_TEXT "快捷方式" "请选择是否在桌面创建 SECubemx 原生预览版快捷方式。"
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

Section "SECubemx Native Preview"
  ; A preview may use only a dedicated empty directory, or an existing preview marker.
  ; Reject the stable location even if the user attempts to point the installer there.
  ReadRegStr $0 HKCU "Software\ESP32CubeMX" "InstallDir"
  StrCmp $0 "$INSTDIR" unsafe_directory 0
  IfFileExists "$INSTDIR\SECubemx-NativePreview.marker" preview_directory_ready
  IfFileExists "$INSTDIR\*.*" unsafe_directory preview_directory_ready
  unsafe_directory:
    MessageBox MB_OK|MB_ICONSTOP "Select a separate empty directory for this preview; the stable installation will not be replaced." /SD IDOK
    SetErrorLevel 2
    Abort
  preview_directory_ready:
  SetOutPath "$INSTDIR"
  File /r "${PUBLISH}\*.*"
  FileOpen $3 "$INSTDIR\SECubemx-NativePreview.marker" w
  FileWrite $3 "SECubemx Native Preview"
  FileClose $3
  ; A version-specific icon path bypasses stale Explorer image cache entries on upgrades.
  File /oname=${SHORTCUT_ICON} "${APP_ICON}"
  WriteRegStr HKCU "Software\SECubemxNativePreview" "InstallDir" "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SECubemxNativePreview" "DisplayName" "SECubemx Native Preview"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SECubemxNativePreview" "DisplayVersion" "${PRODUCT_VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SECubemxNativePreview" "DisplayIcon" "$INSTDIR\${SHORTCUT_ICON}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SECubemxNativePreview" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SECubemxNativePreview" "UninstallString" '"$INSTDIR\Uninstall.exe"'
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
      WriteRegDWORD HKCU "Software\SECubemxNativePreview" "DesktopShortcut" 1
      Goto desktop_done
    WriteRegDWORD HKCU "Software\SECubemxNativePreview" "DesktopShortcut" 0
  desktop_done:
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  ReadRegStr $0 HKCU "Software\SECubemxNativePreview" "InstallDir"
  StrCmp $0 "$INSTDIR" 0 safe_abort
  IfFileExists "$INSTDIR\SECubemx-NativePreview.marker" 0 safe_abort
  ; Match the target before removing a link. Never edit the user's taskbar pins.
  ExecWait '"$INSTDIR\ESP32CubeMX.exe" --maintain-shortcuts "$DESKTOP" "$SMPROGRAMS" "uninstall"' $0
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SECubemxNativePreview"
  DeleteRegKey HKCU "Software\SECubemxNativePreview"
  RMDir /r "$INSTDIR"
  Goto un_done
  safe_abort:
    SetErrorLevel 2
    Abort
  un_done:
SectionEnd
