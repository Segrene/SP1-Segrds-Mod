# SPGTemporal for FSR 3.1

Optional Windows x64 plug-in for the desktop DX12 path in SPGraphics 1.0. This is the FSR-only build used by the public add-on. It accepts the 256-byte packet from [TemporalBridge.cs](../SPGraphicsMod/Assets/ViewDistance/Graphics/Reconstruction/TemporalBridge.cs). The plug-in loads the signed FidelityFX runtime from its own directory.

## Build

Install the MSVC x64 C++ tools, a Windows SDK and Unity 2022.3.9f1. Use [AMD FidelityFX SDK v1.1.4](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/tree/v1.1.4). The `-FidelityFX` argument points to the directory containing `ffx-api/include/ffx_api`. No AMD runtime is needed to compile.

From the repository root in PowerShell, adjust the two paths to your local SDK and editor.

```powershell
.\SPGraphics\Native\Build.ps1 -FidelityFX 'C:\SDK\FidelityFX-SDK-1.1.4' -UnityHeaders 'C:\Program Files\Unity\Hub\Editor\2022.3.9f1\Editor\Data\PluginAPI'
```

The build writes `SPGraphics/Native/Build/SPGTemporal.dll` and a `Licenses` folder. Keep the notices with the DLL. Source builds calculate their own revision from the compiler, source and headers. The identifier in the player log can differ from the release.

## Run

Close the game. Back up any prior plug-in. Copy `SPGTemporal.dll` and the official [amd_fidelityfx_dx12.dll](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/blob/v1.1.4/PrebuiltSignedDLL/amd_fidelityfx_dx12.dll) to `SimplePlanes_Data\Plugins\x86_64` under the SimplePlanes installation. Verify the AMD signature. Leave game-owned files intact. Launch with `-force-d3d12` and check **F8 → SPGraphics → Output → World output** after choosing FSR 3.1.

For desktop DLSS SR, close the game and take this plug-in out of the game directory first. SPGraphics 1.0 gives a connected DX12 bridge priority. The public bridge does not implement DLSS RR or VR DLSS. See [third-party notices](../THIRD_PARTY.md).
