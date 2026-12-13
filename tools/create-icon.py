from PIL import Image, ImageDraw
from pathlib import Path

size = 768
scale = size / 96
image = Image.new("RGBA", (size, size))
draw = ImageDraw.Draw(image)
def box(coords):
    return tuple(round(value * scale) for value in coords)

draw.rounded_rectangle(box((3, 3, 93, 93)), radius=round(22 * scale), fill="#A8F2D2", outline="#85D9B4", width=round(1.5 * scale))
ink = "#153E34"
width = 6
for arrow in [[(21, 34), (74, 34), (62, 22)], [(74, 34), (62, 46)], [(75, 62), (22, 62), (34, 74)], [(22, 62), (34, 50)]]:
    points = [(round(x * scale), round(y * scale)) for x, y in arrow]
    draw.line(points, fill=ink, width=round(width * scale), joint="curve")
    for x, y in arrow:
        draw.ellipse(box((x-width/2, y-width/2, x+width/2, y+width/2)), fill=ink)

output = Path(__file__).resolve().parents[1] / "Nearline.Desktop" / "Nearline.ico"
image.resize((256,256), Image.Resampling.LANCZOS).save(output, sizes=[(16,16),(24,24),(32,32),(48,48),(64,64),(128,128),(256,256)])
