"""Maintainer: reproduce exact-SKU GPIO target table against the pinned ST DFPs.
New rows are candidates, not supported firmware, until the generation checks
perform an actual configuration/export/build for each order code.
"""
import argparse, hashlib, json, xml.etree.ElementTree as E
from pathlib import Path

def target_rows(root):
    manifest=json.loads((root/'source-manifest.json').read_text('utf-8'))
    result=[]
    for fam,sku in [('c5','STM32C531CBT6'),('g5','STM32G553CBT6'),('h7p','STM32H7P4VGT6')]:
        name='stm32'+fam+'xx-dfp';d=root/name
        file,=d.glob('*.pdsc');raw=file.read_bytes()
        # Refuse unexpected, modified source data.
        expected=manifest[name]['sha256']
        assert hashlib.sha256(raw).hexdigest()==expected[file.name]
        p=E.fromstring(raw);db={}
        def visit(el,ctx):
            ctx={k:dict(v) for k,v in ctx.items()}
            for e in el:
                if e.tag in ('compile','memory','processor'):
                    ctx.setdefault(e.tag,{})[e.get('name',e.get('Pname',''))]=dict(e.attrib)
            env=el.find("environment[@name='STM32Cube']")
            if env is not None:
                for q in env.findall('.//descriptor'):ctx.setdefault('descriptors',{})[q.get('schemaType')]=dict(q.attrib)
                for q in env.findall('.//extra-attribute'):ctx.setdefault('attrs',{})[q.get('name')]=q.get('value')
                for q in env.findall('.//engine'):ctx.setdefault('engines',{})[q.get('name')]=dict(q.attrib)
            if el.tag=='variant':db[el.get('Dvariant')]=ctx
            for e in el:
                if e.tag in ('devices','family','subFamily','device','variant'):visit(e,ctx)
        visit(p,{})
        def profile(t):
            return [t.get(k) for k in ('compile','memory','processor','engines')]+[t['descriptors'][k] for k in ('peripherals','clock')]
        template=db[sku];base=profile(template)
        for order,c in sorted(db.items()):
            if profile(c)!=base:continue
            pin=c['descriptors']['pinout']['path'];pb=(d/pin).read_bytes()
            if hashlib.sha256(pb).hexdigest()!=expected[pin]:raise ValueError(pin)
            props=json.loads(pb)['characteristics']
            basepin=template['descriptors']['pinout']['path']
            if props['die_name']!=json.loads((d/basepin).read_bytes())['characteristics']['die_name']:continue
            row=dict(order=order,ppn=c['attrs']['PPN'],package=props['package_name'],die=props['die_name'],
                     pack=p.findtext('name'),version=p.find('./releases/release').get('version'),template=sku)
            result.append(row)
    return result
if __name__=='__main__':
    ap=argparse.ArgumentParser(description=__doc__);ap.add_argument('catalog',type=Path);ap.add_argument('new_file',type=Path)
    args=ap.parse_args();rows=target_rows(args.catalog)
    with args.new_file.open('x',encoding='utf8',newline='\n') as f: f.write(json.dumps(rows,indent=2,sort_keys=True)+'\n')
    print('Candidate orders',len(rows),'PPNs',len({row['ppn'] for row in rows}))
