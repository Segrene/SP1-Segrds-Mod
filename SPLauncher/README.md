# SPLauncher 0.3

An optional Windows x64 launcher for SimplePlanes 1. Build with the .NET 9 SDK on Windows. Running it requires the .NET 9 Desktop Runtime. The game and Unity editor are unnecessary for the build and offline checks.

## Prepare the two WPF resources

Use the [original 0.3 ZIP](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/spgraphics-v1.0/SPLauncher-0.3-win64.zip). Run these commands at the repository root, adjusting the download path.

```powershell
python .\SPLauncher\restore_art.py "$HOME\Downloads\SPLauncher-0.3-win64.zip"
.\SPLauncher\Build.ps1 -Test
```

The Python 3 helper checks the archive and reads the original JPEG and icon as data. It never runs the downloaded executable. It checks each resource hash before writing the file and preserves any different local copy. The resources remain outside version control. The flight photograph is an in-game capture. The repository's MIT license applies to the launcher code and does not grant rights to the game imagery or branding.

You can also supply your own `SPLauncher/Assets/Flight.jpg` (16:9) and `SPLauncher/Assets/Launcher.ico` and skip the helper. For a build without tests, run `.\SPLauncher\Build.ps1`.

## Output

`SPLauncher/Build/SPLauncher.exe` is a framework-dependent single-file build. The optional checks use synthetic files under `SPLauncher/bin/Checks/Temp`. They leave installed mods and saved aircraft alone.

Use **Launch game** with SPGraphics 1.0. The older comparison workflow expects an internal version number and can show a warning for 1.0. The project retains its original embedded update manifest.
