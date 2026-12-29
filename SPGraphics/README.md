# SPGraphics 1.2 for SimplePlanes 1

[Windows x64 release and installation](https://github.com/Segrene/SP1-Segrds-Mod/releases/tag/spgraphics-v1.2) · [Optional FSR bridge](Native/) · [SPLauncher 0.4](../SPLauncher/) · [Third-party notices](THIRD_PARTY.md)

This is the source for the standalone release, including Vanilla Enhanced. No other mod is required. The historical `ViewDistance` folder and class names are part of the project. The build registers **SPGraphics 1.2**. Disable the separate ViewDistance mod before playing.

The desktop mod includes flight post-processing, a designer preview and path-traced stills. The optional WutheringWinds 1.13 and WutheringTides 1.18 integrations add atmosphere and water to supported photos. Install each mod separately. No other project's sources or assemblies are required to compile SPGraphics.

## Build on Windows

Use a short checkout path, Unity **2022.3.9f1** with Windows build support, and the original SimplePlanes 1 ModTools. Allow Unity to restore the packages listed in `Packages/manifest.json`. Close the game. Run these commands in PowerShell at the repository root.

1. Import the official tools from your own installation. Adjust the path to your Steam library. This optional Python 3 helper uses only the standard library, checks the package hash and writes into a clean project's ignored `Assets/Jundroo` folder. Run it once per checkout.

   ```powershell
   $game = 'C:\Program Files (x86)\Steam\steamapps\common\SimplePlanes'
   python .\SPGraphics\import_modtools.py "$game\ModTools\SimplePlanes_ModTools.unitypackage"
   ```

   If you already have the official tools, you can copy the matching `Assets/Jundroo` folder and its `.meta` file from an existing local project instead. The separate ModTools assets package is unnecessary.

2. Run the batch build. It runs the editor checks, validates the asset pack and generates the scene before packaging the Windows mod.

   ```powershell
   unity run ".\SPGraphics\SPGraphicsMod" --editor-version 2022.3.9f1 -- -executeMethod ViewDistanceBatch.BuildStandalone
   ```

   With the Unity editor executable directly, use the following equivalent command and check the exit code.

   ```powershell
   $editor = 'C:\Program Files\Unity\Hub\Editor\2022.3.9f1\Editor\Unity.exe'
   $project = (Resolve-Path .\SPGraphics\SPGraphicsMod).Path
   & $editor -batchmode -quit -projectPath $project -executeMethod ViewDistanceBatch.BuildStandalone -logFile - | Out-Host
   if ($LASTEXITCODE) { throw "Unity failed with exit code $LASTEXITCODE" }
   ```

3. Look in `SPGraphics/SPGraphicsMod/Build` for `SPGraphics.spmod`, `SPGraphics.spmod-info` and `FidelityFX-FSR-NOTICES.txt`. Keep the notices with redistributed builds. The build leaves your game installation alone. Follow the release instructions to install the two mod files. ModTools writes a new build ID and timestamp on each run.

## Build checks

`ViewDistanceBatch.BuildStandalone` checks for Linear colour space and ModTools, then runs `ViewDistanceTests.RunAll` before creating the mod. To run the checks alone, use `-executeMethod ViewDistanceTests.RunAll` with the same project. Look for `[ViewDistanceTests]` in the Unity log. These checks do not measure frame rates or verify GPU support in flight.

## Project map

| Location | Contents |
| --- | --- |
| [Editor](SPGraphicsMod/Assets/Editor/) | Batch builder and editor checks |
| [ViewDistance](SPGraphicsMod/Assets/ViewDistance/) | Entry point, distance controls, desktop UI and VR tablet |
| [Graphics](SPGraphicsMod/Assets/ViewDistance/Graphics/) | Lighting, scene handling, DXR, glass and surface reflections |
| [Photography](SPGraphicsMod/Assets/ViewDistance/Graphics/PathPhoto.cs) | Still capture, accumulation and PNG output |
| [Designer preview](SPGraphicsMod/Assets/ViewDistance/Graphics/DesignerPreview.cs) | Aircraft preview and studio lighting |
| [Flight effects](SPGraphicsMod/Assets/ViewDistance/Graphics/FlightFilm.cs) | Bloom, lens flare, colour grading and grain |
| [Vanilla Enhanced](SPGraphicsMod/Assets/ViewDistance/Graphics/VanillaEnhanced/) | Stock-scene and studio definitions and two original textures |
| [Reconstruction](SPGraphicsMod/Assets/ViewDistance/Graphics/Reconstruction/) | Upscaling, FSR 1 shaders and the managed plug-in interface |
| [Native](Native/) | Optional Windows x64 FSR 3.1 bridge |

The base mod builds without AMD or NVIDIA SDK installations. Native output, FSR 1 and opaque RT reflections work without the optional FSR 3.1 bridge. Unity handles DLSS Super Resolution on supported systems. The release excludes the Ray Reconstruction bridge. See the [release notes](https://github.com/Segrene/SP1-Segrds-Mod/releases/tag/spgraphics-v1.2) for runtime requirements and known limitations.
