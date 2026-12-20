// Imports factual hardware metadata from ESP-IDF and the Espressif KiCad library.
// Usage: node scripts/Import-HardwareDatabase.mjs <idf-soc-directory> <newer-soc-directory> <kicad-directory>
import fs from 'node:fs';
import path from 'node:path';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';

const [idf, newer, kicad] = process.argv.slice(2);
if (!idf || !newer || !kicad) throw new Error('Specify the two SoC directories and the KiCad library.');
const output = path.resolve('src/ESP32CubeMX.Core/Database');
fs.mkdirSync(output, { recursive: true });
const targets = ['esp32','esp32s2','esp32s3','esp32c2','esp32c3','esp32c5','esp32c6','esp32c61','esp32h2','esp32p4','esp32h4','esp32h21','esp32s31'];
const socs = {};
for (const target of targets) {
    const updated = ['esp32h4','esp32h21','esp32s31'].includes(target);
    const root = path.join(updated ? newer : idf, target, 'include/soc');
    const hashes = {};
    function read(name) {
        let filename = path.join(root, name);
        if(!fs.existsSync(filename))filename=path.join(root,'../../register/soc',name);
        if(!fs.existsSync(filename))filename=path.join(root,'../../',name);
        if (!fs.existsSync(filename)) return '';
        const content = fs.readFileSync(filename, 'utf8');
        hashes[name] = createHash('sha256').update(content).digest('hex');
        return content.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/[^\n]*/g, '');
    }
    function defines(content) {
        return Object.fromEntries([...content.matchAll(/^\s*#define\s+(\w+)\s+([^\r\n]+)$/gm)].map(m => [m[1], m[2].trim()]));
    }
    const raw = defines(read('soc_caps.h'));
    if (!raw.SOC_GPIO_PIN_COUNT) throw new Error(`Missing GPIO capabilities for ${target}`);
    const caps = Object.fromEntries(Object.entries(raw).filter(([k,v]) => /^SOC_/.test(k) && /^\(?\s*(?:\d+|0x[\da-f]+)[UL]*\s*\)?$/i.test(v)).map(([k,v]) => [k, Number(v.replace(/[()UL\s]/gi, ''))]));
    const count = caps.SOC_GPIO_PIN_COUNT;
    function bits(expression, inherited = []) {
        return [...new Set([...inherited, ...[...expression.matchAll(/\bBIT(\d+)\b/g)].map(m => Number(m[1]))])];
    }
    const invalid = bits(raw.SOC_GPIO_VALID_GPIO_MASK ?? '');
    // Only inverted BIT masks exclude pins in these official SoC headers. Exact range comes from PIN_COUNT.
    const noOutput = bits(raw.SOC_GPIO_VALID_OUTPUT_GPIO_MASK ?? '', invalid);
    const pins = Array.from({length: count}, (_, n) => n).filter(n => !invalid.includes(n));
    const adc = [...read('adc_channel.h').matchAll(/^\s*#define\s+ADC(\d+)_CHANNEL_(\d+)_GPIO_NUM\s+\(?\s*(\d+)/gm)]
        .map(m => ({unit: Number(m[1]), channel: Number(m[2]), gpio: Number(m[3])})).filter(a => pins.includes(a.gpio));
    const touch = [...read('touch_sensor_channel.h').matchAll(/^\s*#define\s+TOUCH_PAD_NUM(\d+)_GPIO_NUM\s+\(?\s*(\d+)/gm)]
        .map(m=>({channel:Number(m[1]),gpio:Number(m[2])})).filter(a=>pins.includes(a.gpio)&&!(target==='esp32p4'&&a.channel===14));
    const rtcPins = [...read('rtc_io_channel.h').matchAll(/^\s*#define\s+RTCIO_CHANNEL_\d+_GPIO_NUM\s+\(?\s*(\d+)/gm)].map(m=>Number(m[1])).filter(n=>pins.includes(n));
    const deepMask = raw.SOC_GPIO_DEEP_SLEEP_WAKE_VALID_GPIO_MASK ?? raw.SOC_GPIO_HP_PERIPH_PD_WAKEUP_VALID_GPIO_MASK ?? '';
    const deepWakePins = pins.filter(n=>bits(deepMask).includes(n) || [...deepMask.matchAll(/0x[0-9a-f]+/gi)].some(m=>(BigInt(m[0]) & (1n<<BigInt(n)))!==0n));
    const matrix = Object.fromEntries(Object.entries(defines(read('gpio_sig_map.h'))).filter(([k,v]) => /_(IN|OUT)_IDX$/.test(k) && /^\d+$/.test(v)).map(([k,v]) => [k, Number(v)]));
    const clockHeader=read('clk_tree_defs.h');
    const clockSources = [...new Set([...clockHeader.matchAll(/\bSOC_MOD_CLK_([A-Z0-9_]+)\b/g)].map(m => m[1]))].sort();
    const clockDefinitions={UART:'UART_SCLK_',I2C:'I2C_CLK_SRC_',GPTimer:'GPTIMER_CLK_SRC_',LEDC:'LEDC_(?:AUTO|USE_[A-Z0-9_]+)_CLK',RMTTX:'RMT_CLK_SRC_',RMTRX:'RMT_CLK_SRC_',MCPWM:'MCPWM_TIMER_CLK_SRC_',SDM:'SDM_CLK_SRC_',PARLIO:'PARLIO_CLK_SRC_',I2S:'I2S_CLK_SRC_',Temperature:'TEMPERATURE_SENSOR_CLK_SRC_',LCD:'LCD_CLK_SRC_',Camera:'CAM_CLK_SRC_',AnalogComparator:'ANA_CMPR_CLK_SRC_',ISP:'ISP_CLK_SRC_'};
    const peripheralClocks=Object.fromEntries(Object.entries(clockDefinitions).map(([kind,prefix])=>[kind,[...new Set([...clockHeader.matchAll(new RegExp(`\\b(${prefix}[A-Z0-9_]*)\\b`,'g'))].map(m=>m[1]).filter(s=>!s.endsWith('_MAX')&&!s.endsWith('_INVALID')))].sort()]).filter(([,values])=>values.length));
    const fixedSignals={};
    for(const m of read('ana_cmpr_pins.h').matchAll(/^\s*#define\s+ANA_CMPR(\d+)_(SRC|EXT_REF)_GPIO\s+(\d+)/gm))fixedSignals[`AnalogComparator${m[1]}_${m[2]==='SRC'?'IN':'REF'}`]=[Number(m[3])];
    for(const m of read('sdio_slave_pins.h').matchAll(/^\s*#define\s+SDIO_SLAVE_SLOT(\d+)_IOMUX_PIN_NUM_(CLK|CMD|D[0-3])\s+(\d+)/gm))if(Number(m[1])===(target==='esp32'?1:0))fixedSignals[`SDIO0_${m[2]}`]=[Number(m[3])];
    const emac=read('emac_periph.c');
    for(const [alias,signal] of Object.entries({clki:'REFCLK',tx_en:'TXEN',txd0:'TXD0',txd1:'TXD1',crs_dv:'CRSDV',rxd0:'RXD0',rxd1:'RXD1'})) {
        const declaration=new RegExp(`(?:emac_rmii_iomux_|emac_rmii_mii_iomux_)${alias}\\[\\]\\s*=\\s*\\{([\\s\\S]*?)\\n\\};`);
        const block=emac.match(declaration)?.[1]??'';
        const gpios=[...block.matchAll(/\.gpio_num\s*=\s*(\d+)/g)].map(m=>Number(m[1]));
        if(gpios.length)fixedSignals[`Ethernet0_${signal}`]=gpios;
    }
    const ioMux = Object.fromEntries(Object.entries(defines(read('io_mux_reg.h'))).filter(([k]) => /^FUNC_/.test(k)));
    socs[target] = {source: updated ? 'v6.1.1' : 'v5.5.4', hashes, caps, pins, inputOnly: pins.filter(n => noOutput.includes(n)), adc,touch,rtcPins,deepWakePins,matrix,clockSources,peripheralClocks,ioMux,fixedSignals};
}
fs.writeFileSync(path.join(output, 'soc.json'), JSON.stringify(socs, null, 2) + '\n');

// A small S-expression reader is sufficient for KiCad symbols and footprints.
function parse(text) {
    const tokens = text.match(/"(?:\\.|[^"\\])*"|[^\s()"]+|[()]/g) ?? [];
    const stack = []; let root;
    for (const token of tokens) {
        if (token === '(') { const list = []; if (stack.length) stack.at(-1).push(list); else root = list; stack.push(list); }
        else if (token === ')') stack.pop();
        else stack.at(-1).push(token.startsWith('"') ? token.slice(1,-1).replace(/\\"/g,'"') : token);
    }
    return root;
}
const children = (node, type) => node.filter(x => Array.isArray(x) && x[0] === type);
const child = (node, type) => children(node,type)[0];
const property = (node, name) => children(node,'property').find(p => p[1] === name)?.[2] ?? '';
const symbols = children(parse(fs.readFileSync(path.join(kicad,'symbols/Espressif.kicad_sym'),'utf8')),'symbol');
const symbolByName = new Map(symbols.map(s => [s[1],s]));
function symbolPins(symbol) {
    const inherited = child(symbol, 'extends');
    if (inherited) return symbolPins(symbolByName.get(inherited[1]));
    return children(symbol,'symbol').flatMap(s=>children(s,'pin')).map(p=>({name:child(p,'name')[1], number:Number(child(p,'number')[1]), type:p[1]}));
}
const packages = [];
for (const symbol of symbols) {
    const name = symbol[1];
    const normalized = name.toLowerCase().replaceAll('-', '');
    const target = [...targets].sort((a,b)=>b.length-a.length).find(t=>normalized.startsWith(t)) ?? (normalized.startsWith('esp8684')?'esp32c2':normalized.startsWith('esp8685')?'esp32c3':null);
    if (!target || !/^ESP32|^ESP868[45]/i.test(name)) continue;
    const footprint = property(symbol,'Footprint').split(':').at(-1);
    const filename = path.join(kicad,'footprints/Espressif.pretty',footprint+'.kicad_mod');
    if (!fs.existsSync(filename)) continue;
    const fp = parse(fs.readFileSync(filename,'utf8'));
    const fab = children(fp,'fp_line').filter(l=>child(l,'layer')?.[1]==='F.Fab').flatMap(l=>[child(l,'start'),child(l,'end')]);
    for(const rectangle of children(fp,'fp_rect').filter(l=>child(l,'layer')?.[1]==='F.Fab')) fab.push(child(rectangle,'start'),child(rectangle,'end'));
    for(const polygon of children(fp,'fp_poly').filter(l=>child(l,'layer')?.[1]==='F.Fab')) fab.push(...children(child(polygon,'pts'),'xy'));
    if(!fab.length)fab.push(...children(fp,'fp_line').filter(l=>child(l,'layer')?.[1]==='Eco2.User').flatMap(l=>[child(l,'start'),child(l,'end')]));
    if (!fab.length) continue;
    const minX=Math.min(...fab.map(p=>Number(p[1]))), maxX=Math.max(...fab.map(p=>Number(p[1]))), minY=Math.min(...fab.map(p=>Number(p[2]))), maxY=Math.max(...fab.map(p=>Number(p[2])));
    const width=maxX-minX,height=maxY-minY;
    if(width<=0||height<=0) continue;
    const padByNumber = new Map(), landsByNumber=new Map();
    for(const pad of children(fp,'pad')) {
        if(!/^\d+$/.test(pad[1]) || !child(pad,'at') || !child(pad,'size')) continue;
        const at=child(pad,'at'),size=child(pad,'size'),layers=child(pad,'layers');
        if(!layers?.includes('F.Cu')&&!layers?.includes('*.Cu'))continue;
        const rotate=Math.abs(Number(at[3]??0))%180===90;
        const land={xmm:Number(at[1])-minX,ymm:Number(at[2])-minY,widthMm:Number(size[rotate?2:1]),heightMm:Number(size[rotate?1:2])};
        const n=Number(pad[1]);
        if(!landsByNumber.has(n))landsByNumber.set(n,[]);
        if(!landsByNumber.get(n).some(p=>p.xmm===land.xmm&&p.ymm===land.ymm&&p.widthMm===land.widthMm&&p.heightMm===land.heightMm))landsByNumber.get(n).push(land);
        if(!padByNumber.has(n)||land.widthMm*land.heightMm>padByNumber.get(n).widthMm*padByNumber.get(n).heightMm)padByNumber.set(n,land);
    }
    const sip=/PICO|SIP/i.test(name)&&!/MINI/i.test(name);
    const module=/WROOM|WROVER|MINI|SOLO/i.test(name);
    const pads=[];
    for(const pin of symbolPins(symbol)){
        const land=padByNumber.get(pin.number); if(!land)continue;
        const match=pin.name.match(/(?:^|[^A-Z0-9])(?:GPIO|IO)(\d+)(?:$|[^0-9])/i);
        const alias=Object.keys(socs[target].ioMux).map(k=>k.match(/^FUNC_(.+)_GPIO(\d+)(?:_0)?$/)).filter(m=>m&&m[1]===pin.name);
        const possible=[...new Set(alias.map(m=>Number(m[2])))];
        const candidate=match?Number(match[1]):possible.length===1?possible[0]:null;
        const gpio=candidate!==null&&socs[target].pins.includes(candidate)?candidate:null;
        const category=pin.type==='power_in'||/^(GND|VDD|3V3|VBAT)/.test(pin.name)?'Power':/^(NC|N\.C\.)$/.test(pin.name)?'NC':gpio!==null?'GPIO':/^(ANT|LNA)/.test(pin.name)?'RF':/^(CHIP|EN$)/.test(pin.name)?'Enable':'Dedicated';
        const distances=[Math.abs(land.xmm),Math.abs(height-land.ymm),Math.abs(width-land.xmm),Math.abs(land.ymm)];
        const side=Math.min(...distances)<Math.min(width,height)*.11?distances.indexOf(Math.min(...distances)):5;
        if(!pads.some(p=>p.number===pin.number))pads.push({number:pin.number,name:pin.name,gpio,category,side,order:0,land,lands:landsByNumber.get(pin.number)});
    }
    if(!pads.length || pads.length<padByNumber.size*.8)continue;
    // A footprint can contain electrical pads omitted or stacked in the schematic symbol.
    for(const [number,land] of padByNumber)if(!pads.some(p=>p.number===number)){
        const distances=[Math.abs(land.xmm),Math.abs(height-land.ymm),Math.abs(width-land.xmm),Math.abs(land.ymm)];
        const side=Math.min(...distances)<Math.min(width,height)*.11?distances.indexOf(Math.min(...distances)):5;
        pads.push({number,name:'未注明',gpio:null,category:'Unknown',side,order:0,land,lands:landsByNumber.get(number)});
    }
    const sideCounts=[0,0,0,0];
    for(let side=0;side<4;side++){
        const list=pads.filter(p=>p.side===side).sort((a,b)=>side===0?a.land.ymm-b.land.ymm:side===1?a.land.xmm-b.land.xmm:side===2?b.land.ymm-a.land.ymm:b.land.xmm-a.land.xmm);
        sideCounts[side]=list.length;list.forEach((p,i)=>p.order=i);
    }
    const pitch= Math.min(...[0,1,2,3].flatMap(side=>{const list=pads.filter(p=>p.side===side).sort((a,b)=>a.order-b.order);return list.slice(1).map((p,i)=>Math.abs((side%2?p.land.xmm:p.land.ymm)-(side%2?list[i].land.xmm:list[i].land.ymm))).filter(v=>v>.1)}));
    packages.push({id:'ki-'+name.toLowerCase().replaceAll(/[^a-z0-9]+/g,'-'),target,name,packageType:module?'Module':sip?'SiP':footprint.split('_')[0],sideCounts,pins:pads.sort((a,b)=>a.number-b.number),importedGeometry:{widthMm:width,heightMm:height,pitchMm:Number.isFinite(pitch)?pitch:1,landLengthMm:0,landWidthMm:0,insetMm:0,exposedPadMm:0,antennaMm:0,firstSidePinMm:0},documentation:property(symbol,'Datasheet'),source:footprint});
}
const revision=execFileSync('git',['-C',kicad,'rev-parse','HEAD'],{encoding:'utf8'}).trim();
fs.writeFileSync(path.join(output,'packages.json'), JSON.stringify(packages,null,2)+'\n');
fs.writeFileSync(path.join(output,'sources.json'),JSON.stringify({idf:'https://github.com/espressif/esp-idf',kicad:'https://github.com/espressif/kicad-libraries',revision,variants:'https://www.espressif.com/en/products/socs/',previewFootprints:['https://www.espressif.com/sites/default/files/chips-dxf/ESP32-H4_Footprint_0.asc','https://www.espressif.com/sites/default/files/chips-dxf/ESP32-H21_Footprint_0.asc'],license:'KiCad library data: CC-BY-SA-4.0 with KiCad electronic design exception; ESP-IDF: Apache-2.0 or MIT (see source headers).'},null,2)+'\n');
console.log(`${Object.keys(socs).length} SoCs, ${packages.length} footprint/symbol pairs`);
