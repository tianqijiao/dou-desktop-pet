[CmdletBinding()]
param(
    [string]$OutputPath = (Join-Path $PSScriptRoot 'DouDesktopPet.exe')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The .NET Framework 4 C# compiler was not found.'
}

$references = Split-Path -Parent $compiler
$referenceRoot = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFilesX86)
if ($referenceRoot) {
    $net40 = Join-Path $referenceRoot 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.0'
    if (Test-Path -LiteralPath (Join-Path $net40 'System.Web.Extensions.dll') -PathType Leaf) {
        $references = $net40
    }
}

$exe = [IO.Path]::GetFullPath($OutputPath)
if (-not (Test-Path -LiteralPath (Split-Path -Parent $exe) -PathType Container)) {
    throw 'The output directory does not exist. Choose an existing directory with -OutputPath.'
}
$compilerArgs = @(
    '/nologo', '/noconfig', '/nostdlib+', '/langversion:5', '/target:winexe',
    '/platform:anycpu', '/optimize+', '/warnaserror+', '/codepage:65001',
    ('/out:' + $exe), ('/win32manifest:' + (Join-Path $PSScriptRoot 'app.manifest'))
)
$iconPath = Join-Path $PSScriptRoot 'dou.ico'
if (Test-Path -LiteralPath $iconPath -PathType Leaf) {
    $compilerArgs += '/win32icon:' + $iconPath
}
$trayIconPath = Join-Path $PSScriptRoot 'tray-bow.png'
if (Test-Path -LiteralPath $trayIconPath -PathType Leaf) {
    $compilerArgs += '/resource:' + $trayIconPath + ',DouDesktopPet.tray-bow.png'
}
foreach ($assembly in 'mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Web.Extensions', 'System.Windows.Forms') {
    $compilerArgs += '/reference:' + (Join-Path $references "$assembly.dll")
}
foreach ($file in 'Program.cs', 'PetStatus.cs', 'PetDialogue.cs', 'PetArtwork.cs', 'MotionPack.cs', 'MotionSelfTest.cs',
    'PetPreferences.cs', 'PetLayout.cs', 'PetWindow.cs', 'LayeredSurface.cs') {
    $compilerArgs += Join-Path $PSScriptRoot $file
}

& $compiler @compilerArgs
if ($LASTEXITCODE -ne 0) {
    throw "C# compilation failed with exit code $LASTEXITCODE."
}
Write-Output $exe
