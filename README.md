# Deezer Mini Player

Mini-lecteur desktop ultra-léger pour contrôler **Deezer Desktop** sous Windows (.NET 8 + Avalonia UI), avec architecture découplée prête pour un futur portage macOS.

- **Version** : `0.1`
- **Développeur** : `Andypoguito`

## Fonctionnalités
- Contrôle média temps réel via Windows SMTC (priorité session `Deezer`).
- Contrôle du volume dédié uniquement au processus `Deezer` via WASAPI (`NAudio.Wasapi`).
- Paroles synchronisées automatiques via **LRCLIB** (avec auto-scroll fluide).
- Pochette HD `1000×1000` et arrière-plan Mesh organique Apple Music (calcul flottant + dithering anti-banding, transitions GPU fluides).
- Modes **Fenêtré redimensionnable** et **Plein écran** (`F11` / double-clic), option **Toujours au premier plan** (`Ctrl+T`).
- Système de mise à jour intégré (via GitHub Releases ou fichier `.exe` local) et désinstallation 100 % propre zéro-trace.

## Générer l'installeur Windows (`DeezerMiniPlayer-Setup.exe`)

```powershell
powershell -ExecutionPolicy Bypass -File .\build-installer.ps1
```

L'exécutable autonome est généré dans `dist\DeezerMiniPlayer-Setup.exe`.
