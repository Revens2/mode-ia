# Mode IA

Bascule Windows en **mode agents IA** avec `Ctrl+Alt+O` (ou `Ctrl+Shift+O`) :
- mise en veille désactivée (secteur + batterie),
- fermeture du capot = **ne rien faire**,
- un second appui rétablit le comportement normal (veille 30/15 min, capot = veille),
- popup de confirmation à chaque bascule.

Laisse tes agents IA travailler capot fermé.

## Fichiers

| Fichier | Rôle |
|---|---|
| `ModeIA_Hotkey.ahk` | Hotkey AutoHotkey v2 (`Ctrl+Alt+O`, `Ctrl+Shift+O`) |
| `ToggleLidLauncher.vbs` | Lanceur silencieux (sans fenêtre) |
| `ToggleLidAction.ps1` | Bascule `powercfg` + popup WPF |
| `Install.ps1` | Installation (copie + raccourci de démarrage) |

## Prérequis

- Windows 10/11
- [AutoHotkey v2](https://www.autohotkey.com/)

## Installation

```powershell
.\Install.ps1
```

Le script copie les fichiers dans `%USERPROFILE%`, crée le raccourci de démarrage
`ModeIA_Hotkey.lnk` et lance le hotkey aussitôt.

## Désinstallation

1. Quitte AutoHotkey (icône zone de notification).
2. Supprime `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\ModeIA_Hotkey.lnk`.
3. Supprime `ModeIA_Hotkey.ahk`, `ToggleLidLauncher.vbs`, `ToggleLidAction.ps1` de `%USERPROFILE%`.
4. Rétablis la veille normale : `powercfg /change standby-timeout-ac 30` et
   `powercfg /change standby-timeout-dc 15`.

## Licence

MIT — voir `LICENSE`.
