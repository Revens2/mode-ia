#Requires AutoHotkey v2.0
; Mode IA - bascule le mode (anti-veille + capot ferme inactif).
; Raccourcis : Ctrl+Alt+O et Ctrl+Shift+O
; Installe via Install.ps1 (copie ce fichier dans %USERPROFILE%).
ToggleModeIA() {
    Run('wscript.exe "' . A_UserHome . '\ToggleLidLauncher.vbs"', , "Hide")
}
^!o::ToggleModeIA()   ; Ctrl+Alt+O
^+o::ToggleModeIA()   ; Ctrl+Shift+O
