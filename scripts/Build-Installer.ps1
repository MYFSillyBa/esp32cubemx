param([string]$Makensis)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\ESP32CubeMX.Desktop\ESP32CubeMX.Desktop.csproj'
$publish = $null
$output = $null
$icon = Join-Path $root 'src\ESP32CubeMX.Desktop\Assets\app.ico'
$projectXml = [xml](Get-Content -Raw -LiteralPath $project)
$version = $projectXml.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part release version in the application project.' }
if (!(Test-Path -LiteralPath $icon -PathType Leaf)) { throw 'Application icon is missing.' }
if (!$Makensis) {
    $command = Get-Command makensis.exe -ErrorAction SilentlyContinue
    if ($command) { $Makensis = $command.Source }
    else { $Makensis = $env:MAKENSIS }
}
if (!$Makensis -or !(Test-Path -LiteralPath $Makensis -PathType Leaf)) {
    throw 'Install NSIS or pass -Makensis with the path to makensis.exe.'
}
$outdir = Join-Path $root "dist\v$version"
$publish = Join-Path $outdir ("app-"+[Guid]::NewGuid().ToString("N"))
$output = Join-Path $outdir 'ESP32CubeMX-Setup.exe'
$null=New-Item -ItemType Directory -Force -Path $publish
dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $publish
if ($LASTEXITCODE -ne 0) { throw 'Publishing the application failed.' }
& (Join-Path $PSScriptRoot 'Test-Hal2PublishPayload.ps1') -PublishRoot $publish
& $Makensis '/INPUTCHARSET' 'UTF8' "/DPUBLISH=$publish" "/DOUTPUT=$output" "/DPRODUCT_VERSION=$version" "/DPRODUCT_VERSION_FULL=$version.0" "/DAPP_ICON=$icon" (Join-Path $root 'installer\ESP32CubeMX.nsi')
if ($LASTEXITCODE -ne 0 -or !(Test-Path $output)) { throw 'Installer build failed.' }
$sha=(Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$output.sha256","$sha  ESP32CubeMX-Setup.exe`n",[Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath (Join-Path $root 'plugins\release\esp32cubemx-connector_v0.2.0.eext') -Destination $outdir -Force
Write-Output "PUBLISH=$publish"
Get-Item -LiteralPath $output | Select-Object FullName,Length
Get-FileHash -LiteralPath $output -Algorithm SHA256
