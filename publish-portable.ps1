[CmdletBinding()]
param(
    [string] $DataDirectory = (Join-Path $PSScriptRoot 'OverlayApp'),
    [string] $VcRuntimeDirectory
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'OverlayApp/OverlayApp.csproj'
$data = (Resolve-Path -LiteralPath $DataDirectory).Path
$dictionary = Join-Path $data 'jitendex.zip'
if (!(Test-Path -LiteralPath $dictionary -PathType Leaf)) {
    throw 'Supply a data directory containing the original Jitendex archive as jitendex.zip.'
}

if (!$VcRuntimeDirectory) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Redist.14.Latest -property installationPath
        if ($installation) {
            $crt = Get-ChildItem -Path (Join-Path $installation 'VC/Redist/MSVC/*/x64/Microsoft.VC*.CRT') -Directory |
                Select-Object -Last 1
            if ($crt) { $VcRuntimeDirectory = $crt.FullName }
        }
    }
}
if (!$VcRuntimeDirectory) {
    throw 'Supply -VcRuntimeDirectory pointing to the Visual Studio x64 redistributable CRT directory.'
}
$runtimeFiles = @('msvcp140.dll', 'msvcp140_1.dll', 'vcruntime140.dll', 'vcruntime140_1.dll')
foreach ($name in $runtimeFiles) {
    if (!(Test-Path -LiteralPath (Join-Path $VcRuntimeDirectory $name) -PathType Leaf)) {
        throw "The x64 redistributable directory is missing $name."
    }
}

$release = New-Item -Path (Join-Path $PSScriptRoot ('OverlayApp/bin/Portable-' + [guid]::NewGuid().ToString('N'))) -ItemType Directory
$stage = Join-Path $release.FullName 'VNTextMiner'
$intermediate = (Join-Path $PSScriptRoot 'OverlayApp/obj/Portable') + '/'
$publishArguments = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-o', $stage,
    '-p:PortableRelease=true', "-p:MSBuildProjectExtensionsPath=$intermediate", '-p:DebugType=None')
dotnet @publishArguments
if ($LASTEXITCODE -ne 0) { throw 'Portable publish failed.' }

Copy-Item -LiteralPath $dictionary -Destination $stage -Force
foreach ($name in @('jlpt.zip', 'jlpt-overrides.csv')) {
    $source = Join-Path $data $name
    if (Test-Path -LiteralPath $source -PathType Leaf) { Copy-Item -LiteralPath $source -Destination $stage -Force }
}
$ipadic = Join-Path $data 'dic/ipadic'
if (Test-Path -LiteralPath (Join-Path $ipadic 'COPYING') -PathType Leaf) {
    $dic = New-Item -Path (Join-Path $stage 'dic') -ItemType Directory -Force
    Copy-Item -LiteralPath $ipadic -Destination $dic.FullName -Recurse -Force
}
foreach ($name in $runtimeFiles) {
    Copy-Item -LiteralPath (Join-Path $VcRuntimeDirectory $name) -Destination $stage
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination (Join-Path $stage 'VNTextMiner-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $stage

$zip = Join-Path $release.FullName 'VNTextMiner-win-x64.zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
Write-Output $zip
