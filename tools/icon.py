from PIL import Image, ImageDraw
from pathlib import Path
from math import pi, cos, sin

root = Path(__file__).resolve().parent.parent
canvas = Image.new('RGBA', (1024, 1024))
d = ImageDraw.Draw(canvas)
for i in range(490):
    t = i / 490
    d.ellipse((22+i, 22+i, 1001-i, 1001-i), fill=(int(54+25*t), int(66+55*t), int(205+40*t)))
for angle, shade in [(194, '#ffffff'), (14, '#99fff1')]:
    d.arc((180,180,844,844),angle,angle+130,fill=shade,width=78)
    a=(angle+131)*pi/180
    x,y=512+293*cos(a),512+293*sin(a)
    d.polygon([(x-u*sin(a)+v*cos(a),y+u*cos(a)+v*sin(a)) for u,v in [(-24,118),(-24,-118),(119,0)]],fill=shade)
star = [(512+cos(i*pi/5-pi/2)*r,512+sin(i*pi/5-pi/2)*r) for i,r in enumerate([166,88]*5)]
d.polygon(star,fill='#273884')
for x,y in star[::2]:
    d.ellipse((x-12,y-12,x+12,y+12),fill='#273884')
d.ellipse((455,455,569,569), fill='#86adff')
android=root/'android/Resources/drawable/berry.png'
pc=root/'desktop/berry.ico'
for path in (android,pc): path.parent.mkdir(exist_ok=True,parents=True)
canvas.resize((256,256), Image.Resampling.LANCZOS).save(android)
canvas.save(pc, sizes=[(s,s) for s in (16,24,32,48,64,128,256)])
