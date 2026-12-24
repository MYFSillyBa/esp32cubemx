param([Parameter(Mandatory=$true)][string]$Exe, [switch]$WindowProbe)
$ErrorActionPreference = 'Stop'
$Exe=(Resolve-Path -LiteralPath $Exe).Path
if([IO.Path]::GetFileName($Exe) -ne 'ESP32CubeMX.exe'){throw 'Expected the application EXE'}
$preview=(Get-Item $Exe).VersionInfo.ProductName -eq 'SECubemx Native Preview'
$product=if($preview){'SECubemx Native Preview'}else{'SECubemx'}
$legacyName=if($preview){'SECubemx Native Preview Legacy'}else{'ESP32CubeMX'}
$appId=if($preview){'MYFSillyBa.SECubemx.NativePreview'}else{'MYFSillyBa.SECubemx'}
$root=Join-Path ([IO.Path]::GetTempPath()) ('SECubemx-shell-'+[guid]::NewGuid().ToString('N'))
$desktop=Join-Path $root 'Desktop Directory'; $programs=Join-Path $root 'Start Menu'
$null=New-Item -ItemType Directory -Path $desktop,$programs
$w=New-Object -ComObject WScript.Shell; $shell=New-Object -ComObject Shell.Application
$n=0
function Assert($value,$label){ if(!$value){throw "FAIL: $label"}; $script:n++; Write-Output "PASS: $label" }
function Link($path,$target,[string]$arguments=''){
    $null=New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path)
    $l=$w.CreateShortcut($path);$l.TargetPath=$target;$l.Arguments=$arguments;$l.Description='old';$l.Save()
}
function Run([string]$Mode,[int]$Expected=0){
    $log=Join-Path $root 'helper-stderr.txt'
    $p=Start-Process -RedirectStandardError $log -FilePath $Exe -ArgumentList @('--maintain-shortcuts',('"{0}"' -f $desktop),('"{0}"' -f $programs),$Mode) -WindowStyle Hidden -Wait -PassThru
    if($p.ExitCode -ne $Expected){Get-Content $log}
    Assert ($p.ExitCode -eq $Expected) "$Mode exit=$($p.ExitCode) expected=$Expected"
}
function CheckLink($path){
    Assert (Test-Path -LiteralPath $path) "link exists: $path"
    $l=$w.CreateShortcut($path)
    Assert ($l.TargetPath -eq $Exe -and !$l.Arguments) 'target and no extra args'
    $icon=($l.IconLocation -replace ',0$','')
    Assert (Test-Path -LiteralPath $icon -PathType Leaf) 'icon path resolves'
    Assert ((Get-FileHash -LiteralPath $icon).Hash -eq (Get-FileHash -LiteralPath (Join-Path (Split-Path $Exe) 'SECubemx-shell.ico')).Hash) 'actual icon bytes equal SE source'
    $f=$shell.NameSpace((Split-Path $path));$item=$f.ParseName((Split-Path -Leaf $path))
    Assert ($item.ExtendedProperty('System.AppUserModel.ID') -ceq $appId) 'persisted shortcut AppUserModelID'
}
$legacy=Join-Path $desktop ($legacyName+'.lnk');$modern=Join-Path $desktop ($product+'.lnk')
$om=Join-Path (Join-Path $programs $legacyName) ($legacyName+'.lnk');$mm=Join-Path (Join-Path $programs $product) ($product+'.lnk')
Link $legacy $Exe; Link $om $Exe; Run 'install-desktop'; CheckLink $modern; CheckLink $mm
Assert (!(Test-Path $legacy) -and !(Test-Path $om)) 'owned legacy names migrated'
$l=$w.CreateShortcut($modern);$l.HotKey='CTRL+ALT+S';$l.Save();Run 'install-desktop'; CheckLink $modern
Assert ($w.CreateShortcut($modern).HotKey -match 'S') 'modern shortcut retains hotkey on repeat install'
Link $legacy $Exe '--user-specific';$custom=(Get-FileHash $legacy).Hash
Run 'install-no-desktop';Assert (!(Test-Path $modern)) 'opt-out removes only our standard shortcut'
Assert ((Get-FileHash $legacy).Hash -eq $custom) 'user-parameterized shortcut not overwritten'
$foreign=Join-Path $env:WINDIR 'System32\notepad.exe';Link $modern $foreign;$other=(Get-FileHash $modern).Hash
Run 'install-desktop' 1;Assert ((Get-FileHash $modern).Hash -eq $other) 'same-name foreign target survives collision'
Run 'uninstall';Assert ((Get-FileHash $modern).Hash -eq $other) 'uninstall preserves foreign shortcut'
Assert ((Get-FileHash $legacy).Hash -eq $custom) 'uninstall preserves custom args'
Assert (!(Test-Path $mm)) 'uninstall removed only owned menu link'
$desktop=Join-Path $root 'Fresh empty no desktop';$null=New-Item -ItemType Directory -Path $desktop
Run 'install-no-desktop'; CheckLink $mm
Assert (@(Get-ChildItem -LiteralPath $desktop -File).Count -eq 0) 'fresh opt-out creates no desktop shortcut'
if($preview){$stable=Join-Path $desktop 'SECubemx.lnk';Link $stable $foreign;$stableHash=(Get-FileHash $stable).Hash}
Run 'install-desktop';$modern=Join-Path $desktop ($product+'.lnk');CheckLink $modern
if($preview){Assert ((Get-FileHash $stable).Hash -eq $stableHash) "stable identity link unchanged by preview"}
if($WindowProbe){
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class SEProbe{
[StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct SHFI{public IntPtr icon; public int index; public uint attrs;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string display;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)]public string type;}
[DllImport("shell32",CharSet=CharSet.Unicode)]static extern IntPtr SHGetFileInfoW(string path,uint attrs,out SHFI info,uint len,uint flags);
public static IntPtr LinkedIcon(string path,bool small){SHFI i;return SHGetFileInfoW(path,0,out i,(uint)Marshal.SizeOf(typeof(SHFI)),0x100u|(small?1u:0u))==IntPtr.Zero?IntPtr.Zero:i.icon;}
[DllImport("user32")]public static extern bool DestroyIcon(IntPtr icon);
[DllImport("user32")] public static extern IntPtr SendMessageTimeoutW(IntPtr h,uint msg,IntPtr wp,IntPtr lp,uint flags,uint timeout,out IntPtr result);
[DllImport("shell32")] static extern int SHGetPropertyStoreForWindow(IntPtr hwnd,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out IStore store);
[StructLayout(LayoutKind.Sequential)] struct Key{public Guid f; public uint id;}
[StructLayout(LayoutKind.Explicit,Size=24)] struct V{[FieldOffset(0)] public ushort t;[FieldOffset(8)] public IntPtr p;}
[ComImport,Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IStore{void GetCount(out uint n);void GetAt(uint n,out Key k);void GetValue(ref Key k,out V v);}
[DllImport("ole32")] static extern int PropVariantClear(ref V v);
public static string Property(IntPtr hwnd,uint id){var g=typeof(IStore).GUID;IStore s;
Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(hwnd,ref g,out s));try{var k=new Key{f=new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"),id=id};V v;s.GetValue(ref k,out v);try{return v.t==31?Marshal.PtrToStringUni(v.p):"";}finally{PropVariantClear(ref v);}}finally{Marshal.FinalReleaseComObject(s);}}
}
"@
    Add-Type -AssemblyName System.Drawing
    function CheckMark([IntPtr]$Handle,[string]$Source) {
        Assert ($Handle -ne [IntPtr]::Zero) "$Source has icon"
        $borrowed=[Drawing.Icon]::FromHandle($Handle);$bmp=$borrowed.ToBitmap()
        try {
            $bluegreen=0;$yellow=0;$ink=0
            for($y=0;$y -lt $bmp.Height;$y++){for($x=0;$x -lt $bmp.Width;$x++){
                $c=$bmp.GetPixel($x,$y);if($c.A -lt 128){continue}
                if($c.B -gt ($c.R+35) -and $c.G -gt ($c.R+35)){$bluegreen++}
                if($c.R -gt 190 -and $c.G -gt 130 -and $c.B -lt 125){$yellow++}
                if($c.R -gt 215 -and $c.G -gt 215 -and $c.B -gt 215){$ink++}
            }}
            $pixels=$bmp.Width*$bmp.Height
            Assert ($bluegreen -gt $pixels*0.32 -and $yellow -lt $pixels*0.02 -and $ink -gt $pixels*0.03) "$Source SE pixel signature: blue-green=$bluegreen white=$ink yellow=$yellow"
        }finally{$bmp.Dispose();$borrowed.Dispose()}
    }
    foreach($path in @($mm,$modern)){foreach($small in @($true,$false)){$h=[SEProbe]::LinkedIcon($path,$small);try{CheckMark $h "Shell shortcut small=$small"}finally{if($h -ne [IntPtr]::Zero){$null=[SEProbe]::DestroyIcon($h)}}}}
    # Activate the generated shortcut via ShellExecute; close only this isolated test process.
    $p=Start-Process -FilePath $modern -WindowStyle Hidden -PassThru
    if(!$p){throw 'ShellExecute did not supply the launched process'}
    try{
        for($i=0;$i -lt 100;$i++){Start-Sleep -Milliseconds 125;$p.Refresh();if($p.HasExited){throw 'Test process exited prematurely'};if($p.MainWindowTitle -ceq $product -and $p.MainWindowHandle -ne [IntPtr]::Zero){break}}
        Assert ($p.Path -ieq $Exe -and $p.MainWindowTitle -ceq $product) 'real shortcut launches correct isolated main window'
        Assert ([SEProbe]::Property($p.MainWindowHandle,5) -ceq $appId) 'native HWND and shortcut identity match'
        Assert (([SEProbe]::Property($p.MainWindowHandle,3)) -match '\.ico,0$') 'native HWND relaunch icon path defined'
        Assert ([SEProbe]::Property($p.MainWindowHandle,4) -ceq $product) 'native taskbar relaunch title'
        Assert ([SEProbe]::Property($p.MainWindowHandle,2) -ceq ('"{0}"' -f $Exe)) 'native taskbar relaunch command'
        foreach($size in 0,1){$v=[IntPtr]::Zero;$ok=[SEProbe]::SendMessageTimeoutW($p.MainWindowHandle,0x7f,[IntPtr]$size,[IntPtr]::Zero,2,1000,[ref]$v);Assert ($ok -ne [IntPtr]::Zero -and $v -ne [IntPtr]::Zero) "WM_GETICON size=$size nonempty"; CheckMark $v "native HWND size=$size"}
    }finally{ if(!$p.HasExited -and $p.Path -ieq $Exe){$null=$p.CloseMainWindow();$null=$p.WaitForExit(5000)} }
}
Write-Output "$n shell assertions passed. Isolated directory: $root"