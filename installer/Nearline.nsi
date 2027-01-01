Unicode true
RequestExecutionLevel user
ManifestDPIAware true
ManifestSupportedOS Win10
SetCompressor /FINAL lzma
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"

!ifndef VERSION
  !define VERSION "1.9.1"
!endif
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Nearline"
!define LEGACY_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\{6EBA1C38-984D-448C-A6AB-CA3387650686}_is1"
Name "Nearline ${VERSION}"
OutFile "${SETUP_EXE}"
InstallDir "$LOCALAPPDATA\Programs\Nearline"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Nearline"
VIAddVersionKey "FileDescription" "Nearline Windows Setup"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${VERSION}.0"
VIAddVersionKey "LegalCopyright" "Nearline contributors"
!define MUI_ICON "${SOURCE_DIR}\Nearline.Desktop\Nearline.ico"
!define MUI_UNICON "${SOURCE_DIR}\Nearline.Desktop\Nearline.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\Nearline.exe"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Nearline requires 64-bit Windows."
    Abort
  ${EndIf}
  SetRegView 64
  System::Call 'kernel32::OpenMutexW(i 0x100000,i 0,w "Local\Nearline-Desktop-1")p.r0'
  ${If} $0 P<> 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_ICONSTOP "Close Nearline, then run this setup again." /SD IDOK
    SetErrorLevel 5
    Abort
  ${EndIf}
FunctionEnd

Section "Nearline"
  SetShellVarContext current
  SetRegView 64
  ReadRegStr $0 HKCU "${LEGACY_KEY}" "InstallLocation"
  ${If} $0 == "$INSTDIR\"
  ${OrIf} $0 == "$INSTDIR"
    IfFileExists "$INSTDIR\unins000.exe" 0 LegacyDone
    ExecWait '"$INSTDIR\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART' $1
    ${If} $1 != 0
      MessageBox MB_ICONSTOP "Nearline could not finish replacing the earlier version. Close Nearline and try again." /SD IDOK
      SetErrorLevel 6
      Quit
    ${EndIf}
  ${EndIf}
  LegacyDone:
  SetOutPath "$INSTDIR"
  File "/oname=Nearline.exe" "${APP_EXE}"
  WriteUninstaller "$INSTDIR\Uninstall Nearline.exe"
  CreateShortcut "$SMPROGRAMS\Nearline.lnk" "$INSTDIR\Nearline.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "Nearline"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "Nearline"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\Nearline.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall Nearline.exe"'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  SetOutPath "$INSTDIR\Extras"
  File "${SOURCE_DIR}\installer\Extras\Dokan_x64.msi"
  SetOutPath "$INSTDIR\Licenses"
  File "/oname=Nearline-MIT.txt" "${SOURCE_DIR}\LICENSE"
  File "${SOURCE_DIR}\installer\Licenses\*"
  SetOutPath "$INSTDIR"
SectionEnd

Function un.onInit
  System::Call 'kernel32::OpenMutexW(i 0x100000,i 0,w "Local\Nearline-Desktop-1")p.r0'
  ${If} $0 P<> 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_ICONSTOP "Close Nearline before uninstalling. Stop any active Windows edit share from the Drives page first." /SD IDOK
    Abort
  ${EndIf}
FunctionEnd

Section "Uninstall"
  SetShellVarContext current
  SetRegView 64
  Delete "$SMPROGRAMS\Nearline.lnk"
  Delete "$INSTDIR\Nearline.exe"
  Delete "$INSTDIR\Uninstall Nearline.exe"
  Delete "$INSTDIR\Extras\Dokan_x64.msi"
  RMDir "$INSTDIR\Extras"
  Delete "$INSTDIR\Licenses\Nearline-MIT.txt"
  Delete "$INSTDIR\Licenses\Components.txt"
  Delete "$INSTDIR\Licenses\Dokan-LGPL.txt"
  Delete "$INSTDIR\Licenses\Dokan-MIT.txt"
  Delete "$INSTDIR\Licenses\DokanNet.txt"
  Delete "$INSTDIR\Licenses\GPL-3.0.txt"
  Delete "$INSTDIR\Licenses\LTRData.txt"
  RMDir "$INSTDIR\Licenses"
  RMDir "$INSTDIR"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
SectionEnd
