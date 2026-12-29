# SPLauncher 0.4

An optional Windows x64 launcher for SimplePlanes 1. [Download SPLauncher 0.4](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/spgraphics-v1.2/SPLauncher-0.4-win64.zip) or build it with the .NET 9 SDK on Windows. Running it requires the .NET 9 Desktop Runtime. The game and Unity editor are unnecessary for the build and offline checks.

## Prepare the two WPF resources

Version 0.4 reuses the same two resources as 0.3. For the build helper, download the [original 0.3 ZIP](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/spgraphics-v1.0/SPLauncher-0.3-win64.zip). It checks that archive's exact hash and layout. Run these commands at the repository root, adjusting the download path.

```powershell
python .\SPLauncher\restore_art.py "$HOME\Downloads\SPLauncher-0.3-win64.zip"
.\SPLauncher\Build.ps1 -Test
```

The Python 3 helper checks the archive and reads the original JPEG and icon as data. It never runs the downloaded executable. It checks each resource hash before writing the file and preserves any different local copy. The resources remain outside version control. The flight photograph is an in-game capture. The repository's MIT license applies to the launcher code and does not grant rights to the game imagery or branding.

You can also supply your own `SPLauncher/Assets/Flight.jpg` (16:9) and `SPLauncher/Assets/Launcher.ico` and skip the helper. For a build without tests, run `.\SPLauncher\Build.ps1`.

## Output

`SPLauncher/Build/SPLauncher.exe` is a framework-dependent single-file build. The optional checks use synthetic files under `SPLauncher/bin/Checks/Temp`. They leave installed mods and saved aircraft alone.

Select **DX11** or **DX12** and choose **Launch game**. The optional comparison now recognizes SPGraphics 1.x releases. Enable one copy and disable ViewDistance before comparing. The launcher keeps its original embedded update manifest. Download the [current graphics, weather and ocean packages](https://github.com/Segrene/SP1-Segrds-Mod/releases/tag/spgraphics-v1.2) separately.
