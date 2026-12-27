# Optional Windows x64 FSR 3.1 plug-in. Does not install files in the game.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$FidelityFX,
    [string]$UnityHeaders='C:/Program Files/Unity/Hub/Editor/2022.3.9f1/Editor/Data/PluginAPI'
)
$ErrorActionPreference='Stop'
$api=(Resolve-Path -LiteralPath "$FidelityFX/ffx-api/include/ffx_api").Path
$unity=(Resolve-Path -LiteralPath $UnityHeaders).Path
$out=Join-Path $PSScriptRoot 'Build'
. "$PSScriptRoot/Toolchain.ps1"
Initialize-SPGCompiler
[void][IO.Directory]::CreateDirectory($out)
# Distinguish source builds from the packaged bridge in the Unity player log.
$source=Join-Path $PSScriptRoot 'Temporal.cpp'
$items=@($source, $PSCommandPath, (Get-Command cl.exe -CommandType Application).Source)
$items+=@('IUnityInterface.h','IUnityGraphics.h','IUnityGraphicsD3D12.h') | ForEach-Object {Join-Path $unity $_}
$items+=@('ffx_api_loader.h','ffx_api.h','ffx_api_types.h','ffx_upscale.h','dx12/ffx_api_dx12.h') | ForEach-Object {Join-Path $api $_}
$digests=foreach($file in $items){(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash}
$hash=[Security.Cryptography.SHA256]::Create()
try {
    $raw=$hash.ComputeHash([Text.Encoding]::ASCII.GetBytes(($digests -join '')))
    $revision=[BitConverter]::ToString($raw).Replace('-','').Substring(0,16)
} finally {$hash.Dispose()}
& cl.exe /nologo "/DSPG_NATIVE_REVISION=0x${revision}ULL" /std:c++17 /O2 /EHsc /MT /LD "/I$unity" "/I$api" "/Fo:$out/Temporal.obj" "/Fe:$out/SPGTemporal.dll" $source d3d12.lib dxgi.lib dxguid.lib /link /Brepro "/IMPLIB:$out/SPGTemporal.lib"
if($LASTEXITCODE){throw 'FSR bridge build failed'}
Copy-Item -LiteralPath "$PSScriptRoot/Licenses" -Destination $out -Recurse -Force
Write-Output "FSR bridge revision $revision"
Get-FileHash -LiteralPath "$out/SPGTemporal.dll"
