# Resolve the VC tools before touching the requested output.
function Initialize-SPGCompiler {
    $where=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
    if(!(Test-Path -LiteralPath $where -PathType Leaf)){throw 'Install Visual Studio with the C++ x64 tools'}
    $vs=& $where -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($vs) -or
       !(Test-Path -LiteralPath "$vs/Common7/Tools/Microsoft.VisualStudio.DevShell.dll" -PathType Leaf)){
        throw 'A Visual Studio installation with the C++ x64 tools was not found'
    }
    Import-Module "$vs/Common7/Tools/Microsoft.VisualStudio.DevShell.dll"
    Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64'
    if(!(Get-Command cl.exe -CommandType Application -ErrorAction SilentlyContinue)){throw 'cl.exe unavailable'}
}
