param([string]$Makensis)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\ESP32CubeMX.Desktop\ESP32CubeMX.Desktop.csproj'
$publish = Join-Path $root 'dist\app'
$output = Join-Path $root 'dist\ESP32CubeMX-Setup.exe'
$projectXml = [xml](Get-Content -Raw -LiteralPath $project)
$version = $projectXml.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part release version in the application project.' }
if (!$Makensis) {
    $command = Get-Command makensis.exe -ErrorAction SilentlyContinue
    if ($command) { $Makensis = $command.Source }
    else { $Makensis = $env:MAKENSIS }
}
if (!$Makensis -or !(Test-Path -LiteralPath $Makensis -PathType Leaf)) {
    throw 'Install NSIS or pass -Makensis with the path to makensis.exe.'
}
dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o $publish
if ($LASTEXITCODE -ne 0) { throw 'Publishing the application failed.' }
& $Makensis '/INPUTCHARSET' 'UTF8' "/DPUBLISH=$publish" "/DOUTPUT=$output" "/DPRODUCT_VERSION=$version" "/DPRODUCT_VERSION_FULL=$version.0" (Join-Path $root 'installer\ESP32CubeMX.nsi')
if ($LASTEXITCODE -ne 0 -or !(Test-Path $output)) { throw 'Installer build failed.' }
Get-Item -LiteralPath $output | Select-Object FullName,Length
Get-FileHash -LiteralPath $output -Algorithm SHA256
