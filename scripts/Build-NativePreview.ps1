param([string]$Makensis)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$out=Join-Path $root 'dist\v1.4.7-preview.3'
$app=Join-Path $out ('app-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Force -Path $app
$project=Join-Path $root 'src\ESP32CubeMX.Desktop\ESP32CubeMX.Desktop.csproj'
$setup=Join-Path $out 'SECubemx-NativePreview-Setup.exe'
if(!$Makensis){$Makensis=(Get-Command makensis.exe -ErrorAction SilentlyContinue).Source}
if(!$Makensis -or !(Test-Path -LiteralPath $Makensis)){throw 'Provide installed makensis.exe via -Makensis.'}
# Unique publish directory preserves previous build artifacts and any actual installation.
dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $app
if($LASTEXITCODE){throw 'Publish failed'}
& $Makensis /INPUTCHARSET UTF8 "/DPUBLISH=$app" "/DOUTPUT=$setup" /DPRODUCT_VERSION=1.4.7-preview.3 /DPRODUCT_VERSION_FULL=1.4.7.0 "/DAPP_ICON=$root\src\ESP32CubeMX.Desktop\Assets\app.ico" "$root\installer\SECubemxNativePreview.nsi"
if($LASTEXITCODE -or !(Test-Path -LiteralPath $setup)){throw 'Preview installer failed'}
$sha=(Get-FileHash -LiteralPath $setup).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$setup.sha256","$sha  SECubemx-NativePreview-Setup.exe`n",[Text.UTF8Encoding]::new($false))
Write-Output "PUBLISH=$app"
Get-Item -LiteralPath $setup | Select FullName,Length
Get-FileHash -LiteralPath $setup
