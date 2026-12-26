EN : 
# Deezer Mini Player

Ultra-lightweight desktop mini-player to control **Deezer Desktop** on Windows (.NET 8 + Avalonia UI), with a future macOS port planned.

- **Version**: `0.1`
- **Developer**: `Andypoguito`

## Features
- Real-time media controls via Windows SMTC (prioritizes the `Deezer` session).
- Dedicated volume control strictly for the `Deezer` process via WASAPI (`NAudio.Wasapi`).
- Automatic synced lyrics via **LRCLIB** (with smooth auto-scrolling).
- HD `1000×1000` album art and organic Apple Music-style mesh background (floating-point rendering + anti-banding dithering, smooth GPU transitions).
- **Resizable Windowed** and **Fullscreen** modes (`F11` / double-click), plus an **Always on Top** option (`Ctrl+T`).
- Built-in update system (via GitHub Releases or a local `.exe` file) and clean, zero-trace uninstallation.

## Building the Windows Installer (`DeezerMiniPlayer-Setup.exe`)

```powershell
powershell -ExecutionPolicy Bypass -File .\build-installer.ps1
```

The standalone executable is generated in dist\DeezerMiniPlayer-Setup.exe.

This application was developed in part with Gemini.


-------------------------------------
FR : 
# Deezer Mini Player

Mini-lecteur desktop ultra-léger pour contrôler **Deezer Desktop** sous Windows (.NET 8 + Avalonia UI), avec futur portage prévu macOS.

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

Cette application à été developpée en partie grâce à Gemini  
