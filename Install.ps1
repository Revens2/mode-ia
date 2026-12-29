#Requires -Version 5.1
# Installe Mode IA :
# 1. copie les 3 fichiers dans $HOME
# 2. cree le raccourci de demarrage (AutoHotkey + ModeIA_Hotkey.ahk)
# 3. lance le hotkey immediatement
# 4. installe le gardien thermique (Install-Refroidissement.ps1)
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$dest = $HOME

foreach ($f in @('ModeIA_Hotkey.ahk', 'ToggleLidLauncher.vbs', 'ToggleLidAction.ps1')) {
    Copy-Item (Join-Path $src $f) (Join-Path $dest $f) -Force
}

& (Join-Path $src 'Install-Refroidissement.ps1')
& (Join-Path $src 'Install-ModeNoir.ps1')

$ahk = Join-Path $env:LOCALAPPDATA 'Programs\AutoHotkey\v2\AutoHotkey64.exe'
if (-not (Test-Path $ahk)) {
    throw 'AutoHotkey v2 introuvable. Installe-le depuis https://www.autohotkey.com/ puis relance Install.ps1.'
}

$startup = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Startup\ModeIA_Hotkey.lnk'
$shell = New-Object -ComObject WScript.Shell
$sc = $shell.CreateShortcut($startup)
$sc.TargetPath = $ahk
$sc.Arguments = '"' + (Join-Path $dest 'ModeIA_Hotkey.ahk') + '"'
$sc.WorkingDirectory = $dest
$sc.Save()

Start-Process $ahk -ArgumentList ('"' + (Join-Path $dest 'ModeIA_Hotkey.ahk') + '"')
Write-Output 'Mode IA installe. Teste avec Ctrl+Alt+O.'
