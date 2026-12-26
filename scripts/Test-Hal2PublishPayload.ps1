[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$PublishRoot)
$ErrorActionPreference='Stop'
# Check the published tree, not the checkout: a bad MSBuild copy rule must fail
# the installer build even when the source data catalog itself passes its tests.
$source=Join-Path (Split-Path -Parent $PSScriptRoot) 'data\stm32-hal2'
$payload=(Resolve-Path -LiteralPath $PublishRoot).Path
$data=Join-Path $payload 'data\stm32-hal2'
foreach($doc in @('README.md','source-manifest.json')){
    $from=Join-Path $source $doc; $to=Join-Path $data $doc
    if((Get-FileHash -Algorithm SHA256 -LiteralPath $from).Hash -ne (Get-FileHash -Algorithm SHA256 -LiteralPath $to).Hash){throw "Packaged HAL2 provenance differs: $doc"}
}
$manifest=Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $source 'source-manifest.json') | ConvertFrom-Json
$expected=@('stm32c5xx-dfp','stm32g5xx-dfp','stm32h7pxx-dfp')
$actual=@($manifest.PSObject.Properties.Name)
if(Compare-Object $expected $actual){throw 'HAL2 family manifest and supported families differ'}
$n=0
foreach($family in $expected){
    $set=$manifest.$family
    $keys=@($set.sha256.PSObject.Properties.Name)
    if(($keys -notcontains 'LICENSE.md') -or (@($keys | Where-Object {$_ -like '*.pdsc'}).Count -ne 1) -or (@($keys | Where-Object {$_ -like 'Descriptors/*'}).Count -eq 0)){throw "Incomplete device pack manifest: $family"}
    $familyPath=[IO.Path]::GetFullPath((Join-Path $data $family)) + [IO.Path]::DirectorySeparatorChar
    foreach($entry in $set.sha256.PSObject.Properties){
        $path=[IO.Path]::GetFullPath((Join-Path $familyPath $entry.Name))
        if(-not $path.StartsWith($familyPath,[StringComparison]::OrdinalIgnoreCase)){throw "Invalid manifest path: $($entry.Name)"}
        if((Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash -ne $entry.Value){throw "Corrupt packaged device data: $family/$($entry.Name)"}
        $n++
    }
}
$runtime=@(Get-ChildItem -Recurse -File -LiteralPath $payload | Where-Object {$_.Extension -in '.jar','.jmod' -or $_.Name -in 'java.exe','javaw.exe','jvm.dll','STM32CubeMX.exe','STM32CubeMX2.exe'})
if($runtime.Count){throw "Unexpected external engine in published tree: $($runtime[0].Name)"}
Write-Output "HAL2 payload verified: $($expected.Count) packs, $n upstream files with SHA-256 and licenses; no bundled Java/CubeMX runtime."
