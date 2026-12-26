"""Maintainer tool: collect verified, licensed source blobs used by a real ARM GCC
GPIO build. Never bundles a binary, compiler, Java engine, standard library or
local paths. Does not fetch dependencies. Requires official package git trees
and a previously built Ninja proof in the layout documented in --help.
"""
from pathlib import Path
import argparse, hashlib, json, re, subprocess, zipfile
PROFILES = [('STM32C531CBTx','stm32c5xx','stm32c531xb_flash'),('STM32G553CBTx','stm32g5xx','stm32g553xb_flash'),('STM32H7P4VGTx','stm32h7pxx','stm32h7p4xg_flash')]
def git(root,*cmd):
    return subprocess.check_output(['git','-C',str(root),*cmd])
def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('sdk',type=Path,help='local stm32*xx-drivers plus cmsis-core checkouts')
    ap.add_argument('dfp',type=Path,help='local stm32*xx-dfp checkouts')
    ap.add_argument('proof',type=Path,help='previous Ninja build under <PPN>/build for each exact profile')
    ap.add_argument('output',type=Path,help='new or empty bundled resource folder')
    args=ap.parse_args()
    if args.output.exists() and any(args.output.iterdir()): raise ValueError('Output must be empty')
    args.output.mkdir(parents=True,exist_ok=True)
    for ppn,fam,ld in PROFILES:
        packages={'DFP':(args.dfp/(fam+'-dfp')).resolve(),'HAL2':(args.sdk/(fam+'-drivers')).resolve(),'CMSIS':(args.sdk/'cmsis-core').resolve()}
        inv={}
        data={}
        tags={}
        remotes={}
        for k,root in packages.items():
            remotes[k]=git(root,'remote','get-url','origin').decode().strip()
            if not re.fullmatch(r'https://github\.com/STMicroelectronics/[\w.-]+(?:\.git)?/?',remotes[k],re.I): raise ValueError('Unexpected repository '+k)
            tags[k]=git(root,'rev-parse','HEAD').decode().strip()
        def add(k,src,dest=None,transform=None):
            key=dest or 'Vendor/'+k+'/'+src
            if key in data: return
            b=git(packages[k],'show','HEAD:'+src)
            inv[key]={'component':k,'source':src,'upstreamSha256':hashlib.sha256(b).hexdigest()}
            if transform:
                b=transform(b)
                inv[key]['modified']='SECubemx: disabled unrelated HAL modules'
            data[key]=b
        for k,root in packages.items():
            for f in list(root.glob('LICENSE*')) + list(root.glob('NOTICE*')):
                if f.is_file(): add(k,f.name)
        assert all(any(x.startswith('Vendor/'+k+'/LICENSE') for x in data) for k in packages)
        assert all(b'BSD-3-Clause' in data['Vendor/'+k+'/LICENSE.md'] for k in ('DFP','HAL2'))
        assert b'Apache License' in data['Vendor/CMSIS/LICENSE.md']
        lines=subprocess.check_output(['ninja','-C',str(args.proof/ppn/'build'),'-t','deps'],text=True).splitlines()
        for line in lines:
            if not line.startswith('    '): continue
            p=Path(line.strip()).resolve()
            for k,source in packages.items():
                if p.is_relative_to(source):
                    rel=p.relative_to(source).as_posix()
                    if p.suffix.lower() not in ('.c','.h'): raise ValueError(rel)
                    add(k,rel)
        for k,src,dest in [('DFP','Source/Templates/gcc/linker/'+ld+'.ld', None),('DFP','Include/Templates/stm32_external_env.h','Core/Inc/stm32_external_env.h'),('HAL2','templates/common/stm32_assert.h','Core/Inc/stm32_assert.h')]: add(k,src,dest)
        def configure(b):
            return re.sub(rb'(#define\s+USE_HAL_([A-Z0-9_]+)_MODULE\s+)1U',lambda m:m[0] if m[2] in (b'RCC',b'CORTEX',b'FLASH',b'PWR',b'GPIO') else m[1]+b'0U',b)
        add('HAL2','templates/common/'+fam+'_hal_conf.h','Core/Inc/'+fam+'_hal_conf.h',configure)
        if len(data)<35: raise ValueError('Ninja proof lacks source closure for '+ppn)
        data['Vendor/source-manifest.json']=json.dumps(dict(profile=ppn,upstream=remotes,commits=tags,files=inv),indent=2,sort_keys=True).encode()
        with zipfile.ZipFile(args.output/(ppn+'.zip'),'x') as z:
            for k,b in sorted(data.items()):
                i=zipfile.ZipInfo(k,(2020,1,1,0,0,0)); i.compress_type=zipfile.ZIP_DEFLATED
                z.writestr(i,b,compresslevel=9)
        print(ppn,len(data),sum(map(len,data.values())),(args.output/(ppn+'.zip')).stat().st_size)
if __name__=='__main__': main()
