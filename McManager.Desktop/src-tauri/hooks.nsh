; McManager installer hooks (Tauri NSIS).
; Uninstalling the app also stops and removes the background service that runs the servers.
; Worlds and backups stay in C:\ProgramData\McManager. Silent runs (an update replacing the old
; version) leave the service alone: the new app swaps in its newer service on first start.

!macro NSIS_HOOK_PREUNINSTALL
  ${IfNot} ${Silent}
    IfFileExists "$INSTDIR\host\mcmanager-host.exe" 0 +3
      DetailPrint "Stopping the McManager background service"
      ExecShellWait "runas" "$INSTDIR\host\mcmanager-host.exe" "uninstall" SW_HIDE
  ${EndIf}
!macroend

!macro NSIS_HOOK_POSTUNINSTALL
  ${IfNot} ${Silent}
    MessageBox MB_OK|MB_ICONINFORMATION "McManager is removed and your servers are stopped.$\r$\n$\r$\nYour worlds and backups are still in C:\ProgramData\McManager. Delete that folder if you don't need them."
  ${EndIf}
!macroend
