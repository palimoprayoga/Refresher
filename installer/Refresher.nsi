; Refresher installer. Buat dengan: makensis Refresher.nsi
Unicode true
!define NAMA "Refresher"
!define VERSI "5.3.0"
!define KUNCI "Software\Microsoft\Windows\CurrentVersion\Uninstall\${NAMA}"

!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
!include "FileFunc.nsh"

Name "${NAMA}"
OutFile "RefresherSetup.exe"
InstallDir "$PROGRAMFILES64\${NAMA}"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
ManifestDPIAware true
ManifestSupportedOS Win10
BrandingText "${NAMA} ${VERSI}"

VIProductVersion "${VERSI}.0"
VIAddVersionKey "ProductName" "${NAMA}"
VIAddVersionKey "FileDescription" "${NAMA} Setup"
VIAddVersionKey "FileVersion" "${VERSI}"
VIAddVersionKey "ProductVersion" "${VERSI}"
VIAddVersionKey "LegalCopyright" ""

!define MUI_ICON "..\refresher.ico"
!define MUI_UNICON "..\refresher.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "Install ${NAMA} ${VERSI}"
!define MUI_WELCOMEPAGE_TEXT "${NAMA} clears temporary files, old update downloads and other leftovers from Windows.$\r$\n$\r$\nNothing is deleted during setup. You choose what to clean inside the app.$\r$\n$\r$\nClick Next to continue."
!define MUI_WELCOMEFINISHPAGE_BITMAP "samping.bmp"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "samping.bmp"
!define MUI_COMPONENTSPAGE_NODESC
!define MUI_FINISHPAGE_TITLE "${NAMA} is installed"
!define MUI_FINISHPAGE_TEXT "You can open it from the Start menu."
!define MUI_FINISHPAGE_RUN
!define MUI_FINISHPAGE_RUN_TEXT "Open ${NAMA} now"
!define MUI_FINISHPAGE_RUN_FUNCTION Buka

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

; Aplikasi yang sedang terbuka ditutup baik-baik, tidak dimatikan paksa.
!macro TUTUP_APLIKASI un
Function ${un}TutupAplikasi
  cek:
  FindWindow $0 "" "${NAMA}"
  StrCmp $0 0 selesai
  IfSilent batal
  MessageBox MB_OKCANCEL|MB_ICONINFORMATION "${NAMA} is open. Click OK to close it and continue." IDOK tutup
  batal:
  SetErrorLevel 2
  Abort
  tutup:
  SendMessage $0 ${WM_CLOSE} 0 0 /TIMEOUT=5000
  StrCpy $1 0
  tunggu:
  Sleep 500
  FindWindow $0 "" "${NAMA}"
  StrCmp $0 0 beres
  IntOp $1 $1 + 1
  IntCmp $1 20 cek tunggu cek
  beres:
  Sleep 700
  selesai:
FunctionEnd
!macroend
!insertmacro TUTUP_APLIKASI ""
!insertmacro TUTUP_APLIKASI "un."

Function .onInit
  ${IfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "${NAMA} needs Windows 10 or later." /SD IDOK
    Abort
  ${EndIf}
  ${If} ${RunningX64}
    SetRegView 64
  ${Else}
    StrCpy $INSTDIR "$PROGRAMFILES32\${NAMA}"
  ${EndIf}
  ; Pasang ulang di tempat yang sama kalau sudah pernah dipasang.
  ReadRegStr $0 HKLM "${KUNCI}" "InstallLocation"
  StrCmp $0 "" +2
  StrCpy $INSTDIR $0
FunctionEnd

Function un.onInit
  ${If} ${RunningX64}
    SetRegView 64
  ${EndIf}
FunctionEnd

Section "${NAMA} (required)"
  SectionIn RO
  Call TutupAplikasi
  SetShellVarContext all
  SetOutPath "$INSTDIR"
  File "..\Refresher.exe"
  File "/oname=Font license.txt" "..\fonts\OFL.txt"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\${NAMA}.lnk" "$INSTDIR\Refresher.exe"
  WriteRegStr HKLM "${KUNCI}" "DisplayName" "${NAMA}"
  WriteRegStr HKLM "${KUNCI}" "DisplayVersion" "${VERSI}"
  WriteRegStr HKLM "${KUNCI}" "DisplayIcon" "$INSTDIR\Refresher.exe"
  WriteRegStr HKLM "${KUNCI}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${KUNCI}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKLM "${KUNCI}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKLM "${KUNCI}" "NoModify" 1
  WriteRegDWORD HKLM "${KUNCI}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKLM "${KUNCI}" "EstimatedSize" "$0"
SectionEnd

Section "Desktop shortcut"
  SetShellVarContext all
  CreateShortcut "$DESKTOP\${NAMA}.lnk" "$INSTDIR\Refresher.exe"
SectionEnd

; Dibuka lewat Explorer supaya aplikasi tidak ikut berjalan sebagai administrator.
Function Buka
  Exec '"$WINDIR\explorer.exe" "$INSTDIR\Refresher.exe"'
FunctionEnd

Section "Uninstall"
  Call un.TutupAplikasi
  SetShellVarContext all
  ; Hanya file milik Refresher yang dihapus; isi lain di folder ini dibiarkan.
  Delete "$INSTDIR\Refresher.exe"
  Delete "$INSTDIR\Uninstall.exe"
  Delete "$INSTDIR\Font license.txt"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${NAMA}.lnk"
  Delete "$DESKTOP\${NAMA}.lnk"
  DeleteRegKey HKLM "${KUNCI}"
  DeleteRegKey HKCU "Software\${NAMA}"
  SetShellVarContext current
  Delete "$LOCALAPPDATA\${NAMA}\error.txt"
  RMDir "$LOCALAPPDATA\${NAMA}"
SectionEnd
