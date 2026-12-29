# SPGraphics 1.2 third-party notices

The [repository license](../LICENSE) covers the original code. The following components retain their respective terms. Keep the relevant notices with any redistributed copies.

## Included with the Unity project

- **FidelityFX Super Resolution 1.0.** The [two shader headers and license](SPGraphicsMod/Assets/ViewDistance/Graphics/Reconstruction/FSR/) match [GPUOpen-Effects/FidelityFX-FSR at a21ffb8](https://github.com/GPUOpen-Effects/FidelityFX-FSR/tree/a21ffb8f6c13233ba336352bdff293894c706575). The [combined MIT notices](SPGraphicsMod/FidelityFX-FSR-NOTICES.txt) cover Advanced Micro Devices, Inc. and the Michal Drobot attribution in `ffx_a.h`. The standalone build copies this file alongside the mod.
- **Vanilla Enhanced.** The pack contains the project's own scene definitions and two generated material textures. The mod looks up stock objects and materials in the running game. The source tree contains no extracted SimplePlanes models, game assemblies or decompiled game sources.

## Supplied locally

- **SimplePlanes 1 ModTools.** Obtain the official package from your installation. It is required only for the Unity build. Keep the imported Jundroo files local. SimplePlanes and its assets belong to their respective owners.
- **Unity.** Unity packages and built-in shader includes resolve through the editor. The optional native plug-in uses Unity's Native Plugin API headers from the editor. See the [Unity Companion License and copyright notice](Native/Licenses/Unity-Companion-License.txt) and [Unity's terms](https://unity.com/legal/licenses/unity-companion-license).
- **FidelityFX SDK 1.1.4.** The optional bridge uses the [FidelityFX API headers](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/tree/v1.1.4/ffx-api/include/ffx_api) during compilation. The [SDK license](Native/Licenses/FidelityFX.txt) applies to those portions. The [Windows release ZIP](https://github.com/Segrene/SP1-Segrds-Mod/releases/download/spgraphics-v1.2/SPGraphics-1.2-win64.zip) includes the signed AMD runtime and notices. Supply the runtime locally for source builds.
- **DLSS.** The managed mod uses Unity's NVIDIA API and contains interop declarations for optional backends. The native source here builds the public FSR-only plug-in. NVIDIA SDK code, static libraries, Unity player plug-ins and GPU vendor runtimes are excluded. Consult the respective suppliers' terms before redistributing any external components.

For the launcher's optional artwork, see [SPLauncher resources](../SPLauncher/README.md).
