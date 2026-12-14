# Draws assets/MetricLens.ico and assets/logo-256.png: python3 tools/make-logo.py assets   (needs Pillow)
# MetricLens logo: a lens over two compared graph lines (blue A, orange B) with a cursor line through both.
import sys, math
from PIL import Image, ImageDraw, ImageFilter

BLUE=(51,140,237); ORANGE=(231,102,36); TEXT=(236,236,240)

def lerp(a,b,t): return tuple(int(a[i]+(b[i]-a[i])*t) for i in range(len(a)))

def render(size):
    S = 8                       # supersampling
    W = size*S
    small = size <= 24
    img = Image.new("RGBA",(W,W),(0,0,0,0))
    # background: rounded square with a vertical gradient
    bg = Image.new("RGBA",(W,W),(0,0,0,0))
    grad = Image.new("RGBA",(W,W))
    gd = ImageDraw.Draw(grad)
    top, bot = (40,46,64), (16,18,26)
    for y in range(W):
        gd.line([(0,y),(W,y)], fill=lerp(top,bot,y/W)+(255,))
    mask = Image.new("L",(W,W),0)
    r = int(W*0.22)
    m = int(W*0.03) if not small else 0
    ImageDraw.Draw(mask).rounded_rectangle([m,m,W-1-m,W-1-m], radius=r, fill=255)
    bg.paste(grad,(0,0),mask)
    ImageDraw.Draw(bg).rounded_rectangle([m,m,W-1-m,W-1-m], radius=r, outline=(70,78,100,255), width=max(S, int(W*0.012)))
    img.alpha_composite(bg)

    # lens geometry
    cx, cy = W*0.44, W*0.44
    R = W*(0.30 if not small else 0.33)
    ring = W*(0.06 if not small else 0.085)

    # graph lines, clipped to the lens
    lines = Image.new("RGBA",(W,W),(0,0,0,0))
    ld = ImageDraw.Draw(lines)
    lw = int(W*(0.038 if not small else 0.07))
    def curve(points):
        return [(cx-R+p[0]*2*R, cy+R*0.55-p[1]*R*1.2) for p in points]
    a = [(0.0,0.30),(0.16,0.52),(0.32,0.40),(0.50,0.86),(0.66,0.70),(0.82,1.02),(1.0,0.94)]
    b = [(0.0,0.02),(0.16,0.14),(0.32,0.30),(0.50,0.24),(0.66,0.50),(0.82,0.40),(1.0,0.66)]
    if small:
        a = [(0.0,0.15),(0.35,0.35),(0.6,0.75),(1.0,0.70)]
        b = [(0.0,0.0),(0.35,0.45),(0.6,0.40),(1.0,0.95)]
    ld.line(curve(b), fill=ORANGE+(255,), width=lw, joint="curve")
    ld.line(curve(a), fill=BLUE+(255,), width=lw, joint="curve")
    # cursor line with dots where it meets the lines
    curx = cx + R*0.0
    if not small:
        ld.line([(curx, cy-R), (curx, cy+R)], fill=TEXT+(230,), width=max(S, int(W*0.014)))
        def y_at(pts, x):
            cp = curve(pts)
            for (x1,y1),(x2,y2) in zip(cp, cp[1:]):
                if x1 <= x <= x2: return y1+(y2-y1)*(x-x1)/(x2-x1)
            return cp[-1][1]
        for pts,col in ((a,BLUE),(b,ORANGE)):
            yy = y_at(pts, curx); d = W*0.04
            ld.ellipse([curx-d,yy-d,curx+d,yy+d], fill=col+(255,), outline=(20,22,30,255), width=int(W*0.014))
    clip = Image.new("L",(W,W),0)
    ImageDraw.Draw(clip).ellipse([cx-R,cy-R,cx+R,cy+R], fill=255)
    lens_glass = Image.new("RGBA",(W,W),(0,0,0,0))
    ImageDraw.Draw(lens_glass).ellipse([cx-R,cy-R,cx+R,cy+R], fill=(10,12,18,200))
    img.alpha_composite(lens_glass)
    lines.putalpha(Image.composite(lines.getchannel("A"), Image.new("L",(W,W),0), clip))
    img.alpha_composite(lines)

    # handle and ring
    hd = ImageDraw.Draw(img)
    ang = math.radians(45)
    hx0, hy0 = cx + (R+ring*0.3)*math.cos(ang), cy + (R+ring*0.3)*math.sin(ang)
    hlen = W*(0.24 if not small else 0.22)
    hx1, hy1 = hx0 + hlen*math.cos(ang), hy0 + hlen*math.sin(ang)
    hw = int(W*(0.11 if not small else 0.14))
    hd.line([(hx0,hy0),(hx1,hy1)], fill=TEXT+(255,), width=hw)
    hd.ellipse([hx1-hw/2,hy1-hw/2,hx1+hw/2,hy1+hw/2], fill=TEXT+(255,))
    hd.ellipse([cx-R-ring/2,cy-R-ring/2,cx+R+ring/2,cy+R+ring/2], outline=TEXT+(255,), width=int(ring))
    return img.resize((size,size), Image.LANCZOS)

out = sys.argv[1]
sizes = [16,20,24,32,40,48,64,128,256]
imgs = {s: render(s) for s in sizes}
imgs[256].save(out+"/logo-256.png")
render(1024).save(out+"/logo-1024.png")
imgs[256].save(out+"/MetricLens.ico", sizes=[(s,s) for s in sizes], append_images=[imgs[s] for s in sizes if s != 256])
# preview sheet
sheet = Image.new("RGBA",(256+20+128+20+64+20+48+20+32+20+16+20, 276),(27,27,31,255))
x=10
for s in [256,128,64,48,32,16]:
    sheet.alpha_composite(imgs[s] if s in imgs else render(s),(x, (276-s)//2)); x+=s+20
sheet.save(out+"/preview.png")
print("ok")
