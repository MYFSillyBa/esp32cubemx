"""Generate the SECubemx raster icon and matching Windows ICO from the editable SVG design.
Python 3 + Pillow. This developer-only tool is not required to run or install the app.
"""
from pathlib import Path
from PIL import Image, ImageDraw
from io import BytesIO
import struct

ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "src" / "ESP32CubeMX.Desktop" / "Assets"
SIZES = (16, 24, 32, 48, 64, 128, 256)
SCALE = 4
WIDTH = 256 * SCALE
STOPS = [(0.0, (23,101,232)), (.52, (12,146,199)), (1.0, (17,155,105))]

def gradient(t):
    (a, c0), (b, c1) = (STOPS[0], STOPS[1]) if t <= STOPS[1][0] else (STOPS[1], STOPS[2])
    f = (t - a) / (b - a)
    return tuple(round(x + (y - x) * f) for x, y in zip(c0, c1)) + (255,)

def bezier(p, c1, c2, q):
    return [
        tuple((1-t)**3*p[i] + 3*(1-t)**2*t*c1[i] + 3*(1-t)*t*t*c2[i] + t**3*q[i] for i in (0,1))
        for t in (j/48 for j in range(1,49))
    ]

def render():
    img=Image.new("RGBA",(WIDTH,WIDTH))
    # A diagonal gradient with explicitly declared color stops, same as app.svg.
    lookup=[gradient(i/(2*(WIDTH-1))) for i in range(2*WIDTH-1)]
    img.putdata([lookup[x+y] for y in range(WIDTH) for x in range(WIDTH)])
    mask=Image.new("L",(WIDTH,WIDTH))
    ImageDraw.Draw(mask).rounded_rectangle((0,0,WIDTH-1,WIDTH-1),radius=56*SCALE,fill=255)
    img.putalpha(mask)
    draw=ImageDraw.Draw(img)
    s=[(118,78),(82,78)]
    s+=bezier(s[-1],(66,78),(56,88),(56,103))
    s+=bezier(s[-1],(56,118),(66,126),(82,126))
    s.append((97,126))
    s+=bezier(s[-1],(113,126),(123,136),(123,151))
    s+=bezier(s[-1],(123,166),(112,178),(97,178))
    s.append((55,178))
    stroke=20*SCALE
    def line(points):
        scaled=[tuple(round(v*SCALE) for v in p) for p in points]
        draw.line(scaled,fill=(255,255,255,255),width=stroke,joint="curve")
        r=stroke/2
        for x,y in (scaled[0],scaled[-1]):
            draw.ellipse((round(x-r),round(y-r),round(x+r),round(y+r)),fill=(255,255,255,255))
    line(s)
    line([(203,78),(154,78),(154,178),(203,178)])
    line([(154,126),(195,126)])
    return img.resize((256,256), Image.Resampling.LANCZOS)

def main():
    icon=render()
    icon.save(ASSETS / "app.png",format="PNG",optimize=True)
    # Include the same 32-bit PNG representation at every previously provided icon size.
    frames=[]
    for size in SIZES:
        image=icon.resize((size,size),Image.Resampling.LANCZOS) if size!=256 else icon
        buf=BytesIO();image.save(buf,format="PNG",optimize=True)
        frames.append((size,buf.getvalue()))
    offset=6+16*len(frames)
    records=[]
    for size, data in frames:
        records.append(struct.pack("<BBBBHHII",size%256,size%256,0,0,1,32,len(data),offset))
        offset+=len(data)
    (ASSETS/"app.ico").write_bytes(struct.pack("<HHH",0,1,len(frames))+b"".join(records)+b"".join(data for _,data in frames))
    with Image.open(ASSETS/"app.ico") as ico:
        assert ico.ico.sizes()=={(s,s) for s in SIZES}
        for size, payload in frames:
            assert ico.ico.getimage((size,size)).convert("RGBA").tobytes()==Image.open(BytesIO(payload)).convert("RGBA").tobytes()
    print("SECubemx app.png and app.ico:", SIZES, "verified.")

if __name__=="__main__":
    main()
