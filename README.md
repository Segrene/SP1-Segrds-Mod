# SP1-Segrds-Mod

Independent mods for **SimplePlanes 1** on PC. This repository includes seven Unity mod projects, the optional FSR bridge and the Windows launcher.

[**Project page**](https://segrene.github.io/SP1-Segrds-Mod/) · [**SPGraphics 1.0**](https://github.com/Segrene/SP1-Segrds-Mod/releases/tag/spgraphics-v1.0) · [**All releases**](https://github.com/Segrene/SP1-Segrds-Mod/releases) · [**SimplePlanes 2 mods**](https://github.com/Segrene/SP2-Segrds-Mod)

> **AI disclosure** — These mods contain AI-generated code, and AI helped write the documentation. Bugs and inaccuracies may remain; please report issues on [GitHub Issues](https://github.com/Segrene/SP1-Segrds-Mod/issues).

## SPGraphics 1.0 · Windows x64

[**Download SPGraphics 1.0**](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/spgraphics-v1.0/SPGraphics-1.0-win64.zip) · [Optional SPLauncher 0.3](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/spgraphics-v1.0/SPLauncher-0.3-win64.zip) · [Setup and recovery](https://github.com/Segrene/SP1-Segrds-Mod/releases/tag/spgraphics-v1.0)

[**SPGraphics 1.0 source and build**](SPGraphics/) · [FSR bridge](SPGraphics/Native/) · [SPLauncher 0.3](SPLauncher/) · [Third-party notices](SPGraphics/THIRD_PARTY.md)

[![The tail fin, green stripe and red light reflected in the glossy wing of a jet above the coast.](docs/images/spgraphics-1.0-rt.png)](docs/images/spgraphics-1.0-rt.png)

*Captured in SimplePlanes 1 at 3840 × 2160 with polished paint and DX12 ray-traced reflections.*

SPGraphics extends view distance and updates lighting and materials in flight. Vanilla Enhanced is included. Close the game and copy both files from the ZIP's `Mods` folder to `%USERPROFILE%\AppData\LocalLow\Jundroo\SimplePlanes\Mods\`. Enable **SPGraphics**, disable **ViewDistance** and restart.

**Ray tracing is off by default.** Choose **DX12 → Launch game** in SPLauncher or add `-force-d3d12` to Steam launch options. With a DXR-capable GPU, open **F8 → SPGraphics** in flight. Enable **Lighting → Prefer hardware rays (DX12)** and **Reflections → Opaque RT reflections**.

Tested on one RTX 3090 system. Other systems may experience graphics issues or crashes. To switch back, remove the launch flag or use `-force-d3d11`. Use the launcher's regular launch button. Its optional benchmark expects an older internal version number.

## Other mods

| Mod | Version | Scope | Links | Summary |
| --- | --- | --- | --- | --- |
| **WutheringWinds** | 1.1 | Weather | [Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3858273899) · [Download](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/v2026.12.20/WutheringWinds.spmod) | Fly through layered clouds, local rain and thunderheads with wind shear, turbulence and adjustable lightning effects. |
| **WutheringTides** | 1.1 | Ocean | [Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3858274015) · [Download](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/v2026.12.20/WutheringTides.spmod) | GPU waves, whitecaps, moving ship decks and optional wave buoyancy. Auto mode follows WutheringWinds. |
| **AceCamera** | 1.6 | Flight | [Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3856019838) · [Download](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/v2026.12.20/AceCamera.spmod) | Start flights in Ace Camera and skip selected views when cycling manually. Includes optional cockpit and aircraft camera motion, customizable chase profiles, dynamic FOV and Target Hold. |
| **FlightHUD** | 1.23 | Flight | [Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3841894894) · [Download](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/v2026.12.20/FlightHUD.spmod) | Pair with WutheringWinds for storm cells, wind and lightning alerts on the HUD and weather radar on the minimap and World Map. Optionally hide dynamic FT labels while the HUD is visible. Includes route guidance, flight instruments and combat displays. |
| **RefModel** | 3.5 | Designer | [Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3841843951) · [Download](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/v2026.12.20/RefModel.spmod) | 3D wireframe reference viewer (`.obj`, `.gltf`, `.glb`) with world/cockpit anchoring, edge-angle filtering, fuselage frames, wing ribs, and centerline profile. |
| **ViewDistance** | 1.12 | Global | [Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3841350603) · [Download](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/v2026.12.20/ViewDistance.spmod) | F9 keeps the desktop controls visible. Press Insert to hide or restore them. Adjust island loading, camera range, fog, sea surface, terrain detail and LOD. |

## Install the six mods above

Subscribe on **Steam Workshop** or get the [Windows and macOS bundles](https://github.com/Segrene/SP1-Segrds-Mod/releases/tag/v2026.12.20). Place the downloaded `.spmod` files in this folder.

```text
%USERPROFILE%\AppData\LocalLow\Jundroo\SimplePlanes\Mods\
```

Then enable them from the in-game **Mods** menu and restart SimplePlanes.

## PC VR

FlightHUD, AceCamera, ViewDistance, WutheringWinds and WutheringTides now support desktop and PC VR in the same downloads. Update all five if you use them together. For the separate **SimplePlanes VR** PC game, place the files in `%USERPROFILE%\AppData\LocalLow\Jundroo\SimplePlanes VR\Mods\` and enable them there.

- **Kneeboard** — Grab the tablet with either hand or drag the top bar. Tap the percentage to resize it. **DOCK** returns it to your seat. After **HIDE**, press **B** in flight and select **MOD TABLET** above the radial menu.
- **Settings** — Select a mod from the list. **LIST** returns to your previous position. The right keys scroll the list or settings. **DAY**, **NIGHT** and **BRT + / −** adjust tablet brightness across all pages.
- **FlightHUD** — In flight, use **MAP** for the moving map, **WORLD** to edit a route and **MOD** for settings. Tap empty ground to add a waypoint, drag a marker to move it or switch to **PAN** to browse without adding points. For precise placement, center the crosshair and use **+ CTR** or **MOVE**. Adjust headset HUD distance and field of view in the FlightHUD menu.

**Flashing lights** — With WutheringWinds, lightning can briefly distort route markers and cause false **STALL** and **PULL UP** indications on desktop and in VR. The planned route stays intact.

## Weather and ocean

Open **WW** in flight to choose one of 16 weather presets. Try **Calm** for a light breeze or **Tempest** for severe storms. Thunderstorms can produce flashes, damage and brief instrument failures. Use **WT** to select the sea state or tune ship motion and buoyancy. Both mods work independently. With both enabled, choose **Auto** and **Link WutheringWinds weather** in WT to synchronize the sea with the weather.

**Insert** hides or restores the buttons and open windows for WutheringWinds, WutheringTides, FlightHUD, AceCamera and ViewDistance. These controls stay visible when **F9** hides the stock interface.

## FlightHUD and WutheringWinds

With both mods enabled, use **Weather radar (WXR)** on the minimap or **WXR** on the World Map to see storm cells and wind. A countdown shows when you are approaching a cell. Lightning can trigger warnings, distort the display and temporarily knock out individual instruments, depending on your WutheringWinds settings.

To avoid overlapping cockpit displays, open **HUD**, select **First person** or **Third person**, and turn on **Hide aircraft FT labels with HUD**. While the HUD is visible, dynamic Funky Trees labels on your aircraft disappear automatically. They return when you hide the HUD. This option is off by default for each view and works without WutheringWinds.

## AceCamera startup and view cycling

Open **CAM** and expand **View cycle & first person**. Turn on **Start flights in Ace Camera** to override the initial view without changing the game's saved default. In flight, select **Skip** beside the views you want to omit from manual next and previous cycling. The game can still switch to those views automatically. Use **Ace first person on cockpit** for the cockpit or **Ace FP** on individual aircraft cameras.

## AceCamera Target Hold

Keep holding **N** or leave Toggle on to watch a destroyed target for 3 seconds. If the wreck disappears, the camera holds its last direction. Set **CAM → Target Hold (Padlock) → After kill** per profile from 0 (off) to 10 seconds. Release Hold, turn off Toggle or cycle targets to end the delay early.

## Settings and Removal

Each mod writes its configuration file under `%USERPROFILE%\AppData\LocalLow\Jundroo\SimplePlanes\`:

- `SPGraphics\graphics.json` and `SPGraphics\spgraphics.cfg`
- `WutheringWinds\wutheringwinds.cfg`
- `WutheringTides\wutheringtides.cfg`
- `AceCamera\acecamera.cfg`
- `FlightHUD\flighthud.cfg`
- `RefModels\refmodel.cfg`
- `ViewDistance\viewdistance.cfg`

To remove a mod, disable it in the in-game **Mods** menu and delete its `.spmod` (and `.spmod-info`) file from the `Mods\` folder. Optionally delete its settings folder above.

## Build from source

For **SPGraphics 1.0**, follow the [Windows build instructions](SPGraphics/README.md). The project includes Vanilla Enhanced. The [FSR 3.1 bridge](SPGraphics/Native/README.md) and [SPLauncher 0.3](SPLauncher/README.md) build separately. The original release tag predates the source publication. Use this checkout for the source.

### Other Unity mods

The instructions below apply to WutheringWinds, WutheringTides, AceCamera, FlightHUD, RefModel and ViewDistance.

Proprietary SimplePlanes ModTools assemblies (`Assets/Jundroo/`) are **not** included in this repository. Before building, prepare the following:

1. **SimplePlanes 1 (PC / Steam)** — to obtain the official `SimplePlanes ModTools` `.unitypackage` from the game's `ModTools` folder.
2. **Unity 2022.3.9f1** — exact editor version required by SimplePlanes ModTools (newer major versions such as Unity 6 produce incompatible AssetBundles).
3. **Mac Build Support (Mono)** *(optional)* — install this Unity Hub module only if you want to run `BuildWorkshopMod` (Steam Workshop packages bundle both Windows x64 and macOS). Windows-only builds (`BuildMod`) do not require it.

### Build Steps

1. Clone this repository to a short path on Windows (for example, `C:\SP1-Segrds-Mod`) to avoid Windows 260-character path limits inside Unity's `Library/PackageCache`.
2. Open the target mod project in **Unity 2022.3.9f1** (for example, `AceCamera/AceCameraMod`).
3. Import the official ModTools package via **Assets → Import Package → Custom Package...** so `Assets/Jundroo/ModTools/` is populated locally (this folder is gitignored).
4. Build the `.spmod` using Unity batch mode (or the SimplePlanes Mod Builder window inside the Unity Editor):

```powershell
# Windows-only build -> <ModProject>\Build\<ModName>.spmod
unity run "WutheringWinds\WutheringWindsMod" --editor-version 2022.3.9f1 -- -executeMethod WutheringWindsBatch.BuildMod
unity run "WutheringTides\WutheringTidesMod" --editor-version 2022.3.9f1 -- -executeMethod WutheringTidesBatch.BuildMod
unity run "AceCamera\AceCameraMod"       --editor-version 2022.3.9f1 -- -executeMethod AceCameraBatch.BuildMod
unity run "FlightHUD\FlightHudMod"       --editor-version 2022.3.9f1 -- -executeMethod FlightHudBatch.SetupAndBuild
unity run "RefModel\RefModelMod"         --editor-version 2022.3.9f1 -- -executeMethod RefModelBatch.BuildMod
unity run "ViewDistance\ViewDistanceMod" --editor-version 2022.3.9f1 -- -executeMethod ViewDistanceBatch.BuildMod
```

To build Steam Workshop packages (Windows + macOS, identical to the Workshop release; close SimplePlanes first, output goes to `%USERPROFILE%\AppData\LocalLow\Jundroo\SimplePlanes\Mods\`):

```powershell
unity run "WutheringWinds\WutheringWindsMod" --editor-version 2022.3.9f1 -- -executeMethod WutheringWindsBatch.BuildWorkshopMod
unity run "WutheringTides\WutheringTidesMod" --editor-version 2022.3.9f1 -- -executeMethod WutheringTidesBatch.BuildWorkshopMod
unity run "AceCamera\AceCameraMod"       --editor-version 2022.3.9f1 -- -executeMethod AceCameraBatch.BuildWorkshopMod
unity run "FlightHUD\FlightHudMod"       --editor-version 2022.3.9f1 -- -executeMethod FlightHudBatch.BuildWorkshopMod
unity run "RefModel\RefModelMod"         --editor-version 2022.3.9f1 -- -executeMethod RefModelBatch.BuildWorkshopMod
unity run "ViewDistance\ViewDistanceMod" --editor-version 2022.3.9f1 -- -executeMethod ViewDistanceBatch.BuildWorkshopMod
```

*(If you run Unity directly without the `unity` CLI wrapper, invoke `Unity.exe -batchmode -quit -projectPath "<project>" -executeMethod <Method>`.)*

## Editor Unit Tests

```powershell
unity run "WutheringWinds\WutheringWindsMod" --editor-version 2022.3.9f1 -- -executeMethod WutheringWindsTests.RunAll
unity run "WutheringTides\WutheringTidesMod" --editor-version 2022.3.9f1 -- -executeMethod WutheringTidesTests.RunAll
unity run "AceCamera\AceCameraMod"       --editor-version 2022.3.9f1 -- -executeMethod AceCameraTests.RunAll
unity run "FlightHUD\FlightHudMod"       --editor-version 2022.3.9f1 -- -executeMethod FlightHudTests.RunAll
unity run "RefModel\RefModelMod"         --editor-version 2022.3.9f1 -- -executeMethod RefModelGeometryTest.Run
unity run "ViewDistance\ViewDistanceMod" --editor-version 2022.3.9f1 -- -executeMethod ViewDistanceTests.RunAll
```

## License

Original code is released under the [MIT License](LICENSE). See the [third-party notices](SPGraphics/THIRD_PARTY.md) for external components. These unofficial mods are independent of Jundroo, LLC. SimplePlanes game files and Jundroo ModTools binaries are not included. The RefModel preview image features the Supermarine Spitfire LF Mk IXc model by `mgg8` on Sketchfab (CC0 1.0).
