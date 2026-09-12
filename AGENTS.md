# AGENTS.md — mode-ia

Petit utilitaire Windows : hotkey `Ctrl+Alt+O` qui bascule le mode IA
(anti-veille + capot fermé inactif) via `powercfg`.

## Conventions

- Aucun chemin utilisateur en dur : `%USERPROFILE%` / `$HOME` / `A_UserHome` uniquement.
- Fichiers installés dans `%USERPROFILE%`, démarrage via raccourci `Startup\ModeIA_Hotkey.lnk`.
- Tester sans basculer l'état : lire le timeout via
  `powercfg /q SCHEME_CURRENT 238c9fa8-0aad-41ed-83f4-97be242c8f20 29f6c1db-86da-48c5-9fdb-f2b67b1f44da`.
