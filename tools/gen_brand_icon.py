# -*- coding: utf-8 -*-
"""生成 GlassDeck 品牌图标：多尺寸 .ico + PNG + 托盘单色版。
纯程序化绘制，无外部素材，可反复重跑。
"""
import os
from PIL import Image, ImageDraw, ImageFilter

OUT_DIR = r"D:\GlassDeck\assets\brand"
S = 1024  # 母版尺寸


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(len(a)))


def vertical_gradient(w, top, bottom, h=None):
    h = h or w
    img = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    span = max(1, h - 1)
    for y in range(h):
        d.line([(0, y), (w, y)], fill=lerp(top, bottom, y / span))
    return img


def rounded_mask(size, radius):
    m = Image.new("L", (size, size), 0)
    ImageDraw.Draw(m).rounded_rectangle([0, 0, size - 1, size - 1], radius=radius, fill=255)
    return m


def rounded_mask_rect(w, h, radius):
    m = Image.new("L", (w, h), 0)
    ImageDraw.Draw(m).rounded_rectangle([0, 0, w - 1, h - 1], radius=radius, fill=255)
    return m


def build_master():
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

    # 底板：深色玻璃圆角方
    plate = vertical_gradient(S, (28, 35, 46, 255), (11, 15, 21, 255))
    img.paste(plate, (0, 0), rounded_mask(S, 210))

    d = ImageDraw.Draw(img)
    d.rounded_rectangle([6, 6, S - 7, S - 7], radius=205, outline=(255, 255, 255, 30), width=3)

    # 顶部一道柔和高光，模拟玻璃厚边
    gloss = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(gloss).rounded_rectangle([46, 34, S - 46, 286], radius=104,
                                            fill=(255, 255, 255, 34))
    img.alpha_composite(gloss.filter(ImageFilter.GaussianBlur(30)))

    # 中间的玻璃坞（横向胶囊）
    bar = (128, 404, 896, 612)
    bw, bh = bar[2] - bar[0], bar[3] - bar[1]

    # 坞下方的柔和投影，让胶囊"浮"起来
    sh = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(sh).rounded_rectangle([bar[0] + 18, bar[3] - 24, bar[2] - 18, bar[3] + 34],
                                         radius=100, fill=(0, 0, 0, 90))
    img.alpha_composite(sh.filter(ImageFilter.GaussianBlur(26)))

    barimg = vertical_gradient(bw, (54, 68, 86, 244), (24, 32, 44, 244), bh)
    gloss = Image.new("RGBA", (bw, bh), (0, 0, 0, 0))
    ImageDraw.Draw(gloss).rounded_rectangle([16, 10, bw - 16, 58], radius=22,
                                            fill=(255, 255, 255, 46))
    barimg.alpha_composite(gloss.filter(ImageFilter.GaussianBlur(9)))
    img.paste(barimg, (bar[0], bar[1]), rounded_mask_rect(bw, bh, 104))

    bd = ImageDraw.Draw(img)
    bd.rounded_rectangle(bar, radius=104, outline=(255, 255, 255, 68), width=3)

    # 坞里的四个圆角图标块
    tile = 104
    gap = 24
    total = tile * 4 + gap * 3
    start = bar[0] + (bar[2] - bar[0] - total) // 2
    tint = [(125, 211, 252), (196, 233, 255), (56, 189, 248), (150, 199, 255)]
    for i, color in enumerate(tint):
        x = start + i * (tile + gap)
        y = bar[1] + (bar[3] - bar[1] - tile) // 2
        pane = vertical_gradient(tile, (*color, 244), (*color, 132))
        img.paste(pane, (x, y), rounded_mask(tile, 24))
        ImageDraw.Draw(img).rounded_rectangle([x, y, x + tile - 1, y + tile - 1],
                                              radius=24, outline=(255, 255, 255, 70), width=2)

    return img


def main():
    os.makedirs(OUT_DIR, exist_ok=True)
    master = build_master()

    sizes = [16, 24, 32, 48, 64, 128, 256, 512]
    pngs = {}
    for s in sizes:
        pngs[s] = master.resize((s, s), Image.LANCZOS)
        pngs[s].save(os.path.join(OUT_DIR, f"GlassDeck-{s}.png"))

    master.save(os.path.join(OUT_DIR, "GlassDeck-1024.png"))

    # 主 .ico（多尺寸）
    ico_path = r"D:\GlassDeck\src\GlassDeck.App\Assets\GlassDeck.ico"
    os.makedirs(os.path.dirname(ico_path), exist_ok=True)
    pngs[256].save(ico_path, format="ICO",
                   sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])

    # 托盘单色版（白线），给托盘/深色背景用
    mono = Image.new("RGBA", (256, 256), (0, 0, 0, 0))
    md = ImageDraw.Draw(mono)
    for x0, y0, x1, y1 in [(58, 86, 96, 196), (110, 62, 148, 210), (162, 86, 200, 196)]:
        md.rounded_rectangle([x0, y0, x1, y1], radius=12, fill=(255, 255, 255, 255))
    mono.save(os.path.join(OUT_DIR, "GlassDeck-tray.png"))

    print("brand icons ->", OUT_DIR)
    print("app icon    ->", ico_path)


if __name__ == "__main__":
    main()
