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
| `ModeIA_Refroidissement.cs` | Gardien thermique capot fermé (compilé à l'installation) |
| `Install-Refroidissement.ps1` | Compile le gardien et crée sa tâche planifiée |
| `Install.ps1` | Installation (copie + raccourci de démarrage) |

## Gardien thermique

Capot fermé sous charge, le PC (Vivobook X1505ZA) surchauffe : le firmware lève une
alerte thermique, `AsusOptimization.exe` demande l'hibernation (System, Kernel-Power 187),
puis le PC se coupe net (Kernel-Power 41 au redémarrage). Constaté les 11, 14, 18 et
25/12/2026.

Mode IA actif **et** capot fermé, le gardien coupe le boost CPU, puis plafonne la fréquence
à 70 % puis 45 % si la température atteint 82 °C (45 % directement à 90 °C). Capot ouvert ou
mode IA coupé : réglages normaux (boost 2, max 100 %).

- Tâche planifiée : `ModeIA-Refroidissement` (ouverture de session + chaque activation).
- Journal : `%LOCALAPPDATA%\ModeIA\refroidissement.log` (température toutes les 2 min capot fermé).
- Retrait : `Unregister-ScheduledTask ModeIA-Refroidissement`, puis supprimer `%LOCALAPPDATA%\ModeIA`.

## Mode noir (touche 9 du pavé numérique)

Rester **3 secondes** sur le 9 du pavé numérique : écran noir (luminosité 0), mode IA activé,
Discord lancé et ses notifications Windows réactivées, haut-parleurs du portable par défaut à
100 % (Discord aussi ; jamais dans un casque). Un récapitulatif reste 6 s à l'écran.
N'importe quelle autre touche, le pavé tactile ou la souris : son, sortie audio, luminosité et
mode IA reviennent comme avant. Un appui court tape toujours « 9 ».

Non vérifiable par le programme : le statut « Ne pas déranger » choisi dans Discord.

Voyants : le mode noir éteint aussi le rétroéclairage du clavier, les voyants micro et caméra,
le verrouillage majuscules (`ModeNoir_Voyants.cs`, pilote ATKACPI) et, sur l'ASUS X1505ZA,
les voyants d'alimentation et de charge. Ces deux-là demandent une installation une fois, **en
administrateur** :

```powershell
.\Install-VoyantsEC.ps1            # éteints pendant le mode noir seulement
.\Install-VoyantsEC.ps1 -Toujours  # éteints en permanence
.\Install-VoyantsEC.ps1 -Retirer
```

Avec `-Toujours`, le service `ModeIAVoyants` démarre avec Windows, coupe ces deux voyants,
revérifie toutes les 5 s et recopie le niveau du clavier demandé (Fn, G-Helper, mode noir) : en
mode manuel, le contrôleur ne le suit plus seul. Entre l'appui sur le bouton et le démarrage de
Windows, c'est le contrôleur qui décide : le voyant d'alimentation peut s'allumer. PC éteint : à
vérifier à l'œil. Plus aucun voyant ne signale alors la charge, la batterie faible ni la mise en
marche.

La DSDT n'a aucune commande pour eux : `VoyantsEC.exe` parle au contrôleur embarqué (ITE) par
le pilote signé PawnIO, avec des commandes retrouvées dans le firmware du BIOS 314 (mode
manuel `DD 83 FF`, broches `E1`). Rien n'est modifié de façon durable : « on » rend la main au
contrôleur. Vérifié le 2026-12-29, chargeur branché : tout s'éteint puis revient ; la régulation
du ventilateur continue. Après une mise à jour du BIOS, revérifier avant de s'y fier. Résultat
de la dernière action : `C:\Program Files\ModeIA\voyants.log`.

- Fichiers : `ModeNoir.cs`, `ModeNoir_Son.cs`, `ModeNoir_Voyants.cs`, installation par
  `Install-ModeNoir.ps1` ; voyants alimentation et charge : `VoyantsEC.cs`,
  `Install-VoyantsEC.ps1`.
- Tâche planifiée : `ModeIA-ModeNoir`. Journal : `%LOCALAPPDATA%\ModeIA\modenoir.log`.
- Essais : `ModeNoir.exe --test-injecte` accepte les frappes simulées.
- Retrait : `Unregister-ScheduledTask ModeIA-ModeNoir`, puis arrêter `ModeNoir.exe`.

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
