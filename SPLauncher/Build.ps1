# Build the original framework-dependent Windows x64 launcher.
[CmdletBinding()]
param([switch]$Test)
$ErrorActionPreference='Stop'
$project=Join-Path $PSScriptRoot 'SPLauncher.csproj'
foreach($file in 'Flight.jpg','Launcher.ico'){
    if(!(Test-Path -LiteralPath "$PSScriptRoot/Assets/$file" -PathType Leaf)){
        throw "Missing Assets/$file. See README.md for restore_art.py or supply your own resources."
    }
}
if($Test){
    $bin=Join-Path $PSScriptRoot 'bin/Checks'
    dotnet build $project -c Release -p:LauncherTests=true --nologo -o $bin
    if($LASTEXITCODE){throw 'Test build failed'}
    $process=Start-Process -FilePath "$bin/SPLauncher.exe" -ArgumentList '--test' -WorkingDirectory $bin -WindowStyle Hidden -Wait -PassThru
    $report=Get-ChildItem "$bin/Temp/Launcher/*/check.txt" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if($report){Get-Content -LiteralPath $report.FullName -Tail 3}
    if($process.ExitCode -ne 0 -or !$report){throw 'Launcher checks failed'}
}
$destination=Join-Path $PSScriptRoot 'Build'
dotnet publish $project -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -o $destination --nologo
if($LASTEXITCODE){throw 'Publish failed'}
Get-FileHash -LiteralPath "$destination/SPLauncher.exe"
