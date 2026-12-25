param([Parameter(Mandatory=$true)][string]$Publish,[Parameter(Mandatory=$true)][string]$Makensis)
$ErrorActionPreference='Stop'
$root=(Resolve-Path '.').Path
$publish=(Resolve-Path -LiteralPath $Publish).Path
$id=[Guid]::NewGuid().ToString('N')
$version=([xml](Get-Content -LiteralPath "$root\src\ESP32CubeMX.Desktop\ESP32CubeMX.Desktop.csproj" -Raw)).Project.PropertyGroup.Version
if($version -notmatch '^(\d+\.\d+\.\d+)-preview\.\d+$'){throw "Refusing non-preview version: $version"}
$fileVersion=$Matches[1]+'.0'
$base=Join-Path $root "dist\v$version\qa-isolated-$id"
$null=New-Item -ItemType Directory -Path $base
$stable=Join-Path $base 'stable-existing';$preview=Join-Path $base 'preview-only';$desk=Join-Path $base 'Desktop';$programs=Join-Path $base 'Programs'
$null=New-Item -ItemType Directory -Path $stable,$desk,$programs
$stableReg="Software\MYFSillyBa\StablePreviewQA-$id";$previewReg="Software\MYFSillyBa\NativePreviewQA-$id";$unreg="$previewReg-Uninstall"
$null=New-Item -Path "HKCU:\$stableReg";Set-ItemProperty -LiteralPath "HKCU:\$stableReg" -Name InstallDir -Value $stable
[IO.File]::WriteAllText("$stable\stable-sentinel.txt","DO NOT OVERWRITE")
$sentinel=(Get-FileHash "$stable\stable-sentinel.txt").Hash
$w=New-Object -ComObject WScript.Shell;$shell=New-Object -ComObject Shell.Application
$l=$w.CreateShortcut("$desk\SECubemx.lnk");$l.TargetPath="$env:WINDIR\System32\notepad.exe";$l.Save();$linkHash=(Get-FileHash "$desk\SECubemx.lnk").Hash
$actualDesktop=Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'SECubemx.lnk'
$actualHash=if(Test-Path -LiteralPath $actualDesktop){(Get-FileHash $actualDesktop).Hash}else{$null}
$actualStable=(Get-ItemProperty 'HKCU:\Software\ESP32CubeMX' -ErrorAction SilentlyContinue).InstallDir
$actualExe=if($actualStable){Join-Path $actualStable 'ESP32CubeMX.exe'}else{$null}
$actualExeHash=if($actualExe -and (Test-Path $actualExe)){(Get-FileHash $actualExe).Hash}else{$null}
try{
    $source=[IO.File]::ReadAllText("$root\installer\SECubemxNativePreview.nsi")
    $source=$source.Replace('$DESKTOP',$desk).Replace('$SMPROGRAMS',$programs).Replace('$LOCALAPPDATA\Programs\SECubemxNativePreview',$preview).Replace('Software\SECubemxNativePreview',$previewReg).Replace('Software\ESP32CubeMX',$stableReg).Replace('Software\Microsoft\Windows\CurrentVersion\Uninstall\SECubemxNativePreview',$unreg)
    if($source.Contains('$DESKTOP') -or $source.Contains('$SMPROGRAMS') -or $source.Contains('HKCU "Software\ESP32CubeMX"') -or $source.Contains('HKCU "Software\SECubemxNativePreview"') -or $source.Contains('CurrentVersion\Uninstall\SECubemxNativePreview')){throw 'QA contains live destinations'}
    [IO.File]::WriteAllText("$base\isolated.nsi",$source,[Text.UTF8Encoding]::new($false))
    $qaInstaller="$base\QA-only.exe"
    & $Makensis /INPUTCHARSET UTF8 "/DPUBLISH=$publish" "/DOUTPUT=$qaInstaller" "/DPRODUCT_VERSION=$version" "/DPRODUCT_VERSION_FULL=$fileVersion" "/DAPP_ICON=$root\src\ESP32CubeMX.Desktop\Assets\app.ico" "$base\isolated.nsi" > "$base\nsis-build.log"
    if($LASTEXITCODE){Get-Content "$base\nsis-build.log" -Tail 10;throw 'Isolated installer build failed'}
    $script:count=0
    function Check($ok,$label){if(!$ok){throw "FAIL: $label"};$script:count++;Write-Output "PASS $label"}
    $p=Start-Process $qaInstaller -ArgumentList @('/S',"/D=$stable") -WindowStyle Hidden -Wait -PassThru
    Check ($p.ExitCode -ne 0) 'explicit stable directory blocked'
    Check ((Get-FileHash "$stable\stable-sentinel.txt").Hash -ceq $sentinel) 'stable fixture bytes unchanged'
    Check (!(Test-Path "$stable\ESP32CubeMX.exe")) 'no preview files in stable fixture'
    $p=Start-Process $qaInstaller -ArgumentList @('/S',"/D=$preview") -WindowStyle Hidden -PassThru -Wait
    Check ($p.ExitCode -eq 0) "separate preview installation returned $($p.ExitCode)"
    Check ((Get-ItemPropertyValue "HKCU:\$previewReg" InstallDir) -ceq $preview) 'preview registry isolated'
    Check ((Get-ItemPropertyValue "HKCU:\$unreg" DisplayName) -ceq 'SECubemx Native Preview') 'preview uninstall visible name'
    Check (Test-Path -LiteralPath "$preview\SECubemx-NativePreview.marker") 'preview marker exists'
    Check ((Get-Item "$preview\ESP32CubeMX.exe").VersionInfo.ProductName -ceq 'SECubemx Native Preview') 'preview binary product identity'
    foreach($p in "$desk\SECubemx Native Preview.lnk","$programs\SECubemx Native Preview\SECubemx Native Preview.lnk"){
        $l=$w.CreateShortcut($p);Check ($l.TargetPath -ceq "$preview\ESP32CubeMX.exe") 'preview shortcut target'
        $obj=$shell.NameSpace((Split-Path $p)).ParseName((Split-Path -Leaf $p));Check ($obj.ExtendedProperty('System.AppUserModel.ID') -ceq 'MYFSillyBa.SECubemx.NativePreview') 'preview shell AppID'
    }
    Check ((Get-FileHash "$desk\SECubemx.lnk").Hash -ceq $linkHash) 'existing stable shortcut left untouched'
    Check ((Get-ItemPropertyValue "HKCU:\$stableReg" InstallDir) -ceq $stable) 'stable registry left unchanged'
    if($actualHash){Check ((Get-FileHash $actualDesktop).Hash -ceq $actualHash) 'real stable desktop shortcut unchanged'}
    if($actualExeHash){Check ((Get-FileHash $actualExe).Hash -ceq $actualExeHash) 'real stable executable unchanged'}
    $profile=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$preview\ESP32CubeMX.Core.dll"))
    Check ($profile.GetType('ESP32CubeMX.Core.Stm32CubeMxEngine') -eq $null) 'no legacy engine type in published binary'
    $identity=$profile.GetType('ESP32CubeMX.Core.ProductIdentity');Check ($identity.GetProperty('DataDirectoryName') -eq $null -and $identity.GetField('DataDirectoryName').GetRawConstantValue() -ceq 'SECubemxNativePreview') 'preview settings root isolated'
    Check ([bool]$identity.GetProperty('IsNativePreview').GetValue($null)) 'preview runtime update guard identity'
    Write-Output "$script:count isolated-preview assertions passed. No installed stable or preview application was overwritten; QA directory=$base"
}finally{
    foreach($k in $stableReg,$previewReg,$unreg){if($k -match '^Software\\MYFSillyBa\\(?:StablePreviewQA|NativePreviewQA)-[0-9a-f]{32}(?:-Uninstall)?$' -and (Test-Path "HKCU:\$k")){Remove-Item -LiteralPath "HKCU:\$k"}}
}
