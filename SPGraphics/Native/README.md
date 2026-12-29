# SPGTemporal for FSR 3.1

Optional Windows x64 plug-in for desktop DX12 in SPGraphics 1.2. The [SPGraphics ZIP](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/spgraphics-v1.2/SPGraphics-1.2-win64.zip) includes the FSR-only build and the signed AMD runtime. Steam Workshop installs only the mod. This plug-in accepts the 256-byte packet from [TemporalBridge.cs](../SPGraphicsMod/Assets/ViewDistance/Graphics/Reconstruction/TemporalBridge.cs) and loads the FidelityFX runtime from its own directory.

## Build

Install the MSVC x64 C++ tools, a Windows SDK and Unity 2022.3.9f1. Use [AMD FidelityFX SDK v1.1.4](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/tree/v1.1.4). The `-FidelityFX` argument points to the directory containing `ffx-api/include/ffx_api`. No AMD runtime is needed to compile.

From the repository root in PowerShell, adjust the two paths to your local SDK and editor.

```powershell
.\SPGraphics\Native\Build.ps1 -FidelityFX 'C:\SDK\FidelityFX-SDK-1.1.4' -UnityHeaders 'C:\Program Files\Unity\Hub\Editor\2022.3.9f1\Editor\Data\PluginAPI'
```

The build writes `SPGraphics/Native/Build/SPGTemporal.dll` and a `Licenses` folder. Keep the notices with the DLL. Source builds calculate their own revision from the compiler, source and headers. The identifier in the player log can differ from the release.

## Run

Close the game. Back up any prior plug-in. Copy `SPGTemporal.dll` and the official [amd_fidelityfx_dx12.dll](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/blob/v1.1.4/PrebuiltSignedDLL/amd_fidelityfx_dx12.dll) to `SimplePlanes_Data\Plugins\x86_64` under the SimplePlanes installation. Verify the AMD signature. Leave game-owned files intact. Launch with `-force-d3d12` and check **F8 → SPGraphics → Output → World output** after choosing FSR 3.1.

The 1.2 plug-in reports its FSR capability to the mod. On supported systems, leave it installed when switching to Unity's desktop DLSS Super Resolution. The public bridge does not implement DLSS Ray Reconstruction or VR DLSS. See [third-party notices](../THIRD_PARTY.md).

To trace plug-in startup and shutdown, set `SPG_TEMPORAL_TRACE=1` in the environment of the game process before launch. The plug-in creates a unique `SPGTemporal-*.log` in the Windows temporary folder. Leave the variable unset for normal use.
