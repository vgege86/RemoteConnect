; Instalador de Windows, solo para el usuario actual: no pide permisos de administrador.
; makensis -DVERSION=1.2.3 -DSOURCE=<carpeta publicada> -DOUTPUT=<instalador.exe> RemoteConnect.nsi
Unicode true
!include MUI2.nsh

!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\RemoteConnect"

Name "RemoteConnect"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\RemoteConnect"
InstallDirRegKey HKCU "${UNINSTALL_KEY}" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "RemoteConnect"
VIAddVersionKey "FileDescription" "Instalador de RemoteConnect"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "Copyright (C) 2026-2027 vgege86. Licencia GPLv3"

!define MUI_ICON "..\..\src\RemoteConnect\Assets\icon.ico"
!define MUI_UNICON "..\..\src\RemoteConnect\Assets\icon.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\RemoteConnect.exe"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Spanish"

; Windows no deja escribir en un ejecutable abierto. No se cierra a la fuerza: puede haber sesiones en marcha.
!macro WaitUntilClosed
  retry:
    IfFileExists "$INSTDIR\RemoteConnect.exe" 0 closed
    ClearErrors
    FileOpen $0 "$INSTDIR\RemoteConnect.exe" a
    IfErrors 0 release
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "RemoteConnect está abierto. Ciérralo y pulsa Reintentar." /SD IDCANCEL IDRETRY retry
    SetErrorLevel 2
    Quit
  release:
    FileClose $0
  closed:
!macroend

Section
  !insertmacro WaitUntilClosed
  SetOutPath "$INSTDIR"
  File "/oname=RemoteConnect.exe" "${SOURCE}\RemoteConnect.exe"
  File "${SOURCE}\THIRD-PARTY-NOTICES.txt"
  File "/oname=LICENSE.txt" "..\..\LICENSE"
  WriteUninstaller "$INSTDIR\uninstall.exe"
  CreateShortcut "$SMPROGRAMS\RemoteConnect.lnk" "$INSTDIR\RemoteConnect.exe"

  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "RemoteConnect"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\RemoteConnect.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  SectionGetSize 0 $0
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" $0
SectionEnd

; Las conexiones están en %APPDATA%\RemoteConnect y se conservan.
Section "Uninstall"
  !insertmacro WaitUntilClosed
  Delete "$INSTDIR\RemoteConnect.exe"
  Delete "$INSTDIR\LICENSE.txt"
  Delete "$INSTDIR\THIRD-PARTY-NOTICES.txt"
  Delete "$INSTDIR\uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\RemoteConnect.lnk"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
SectionEnd
