# -*- coding: utf-8 -*-
"""生成大字时钟的图标（圆角渐变底 + 白色表盘），输出多尺寸 .ico"""
import os
import sys
from PIL import Image, ImageDraw, ImageFilter

OUT_DIR = os.path.dirname(os.path.abspath(__file__))
S = 1024  # 先在 1024 画布上绘制，再缩小，边缘更干净

def lerp(a, b, t):
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(3))

def make_icon():
    # 对角渐变底
    c1 = (37, 99, 235)    # #2563EB
    c2 = (124, 58, 237)   # #7C3AED
    c3 = (14, 165, 233)   # 左上角偏青蓝
    grad = Image.new("RGB", (S, S))
    px = grad.load()
    for y in range(S):
        for x in range(S):
            t = (x + y) / (2.0 * (S - 1))
            col = lerp(c3, c1, min(1.0, t * 1.6)) if t < 0.5 else lerp(c1, c2, (t - 0.5) * 2.0)
            px[x, y] = col
    # 高光
    glow = Image.new("L", (S, S), 0)
    gd = ImageDraw.Draw(glow)
    gd.ellipse((-S * 0.25, -S * 0.35, S * 0.75, S * 0.55), fill=90)
    glow = glow.filter(ImageFilter.GaussianBlur(S * 0.12))
    grad = Image.composite(Image.new("RGB", (S, S), (255, 255, 255)), grad, glow.point(lambda v: int(v * 0.22)))

    # 圆角矩形蒙版
    mask = Image.new("L", (S, S), 0)
    md = ImageDraw.Draw(mask)
    md.rounded_rectangle((0, 0, S - 1, S - 1), radius=int(S * 0.235), fill=255)

    base = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    base.paste(grad, (0, 0), mask)

    d = ImageDraw.Draw(base)

    cx, cy = S // 2, S // 2
    R = int(S * 0.30)
    ring_w = int(S * 0.062)
    # 表盘外圈
    d.ellipse((cx - R, cy - R, cx + R, cy + R), outline=(255, 255, 255, 245), width=ring_w)

    # 12/3/6/9 刻度
    tick_in = int(R * 0.76)
    for ang in (0, 90, 180, 270):
        import math
        a = math.radians(ang - 90)
        x1 = cx + tick_in * math.cos(a); y1 = cy + tick_in * math.sin(a)
        x2 = cx + (R - ring_w * 1.15) * math.cos(a); y2 = cy + (R - ring_w * 1.15) * math.sin(a)
        d.line((x1, y1, x2, y2), fill=(255, 255, 255, 235), width=int(S * 0.03))
        # 圆头
        rr = int(S * 0.015)
        for (xx, yy) in ((x1, y1), (x2, y2)):
            d.ellipse((xx - rr, yy - rr, xx + rr, yy + rr), fill=(255, 255, 255, 235))

    import math
    def hand(angle_deg, length, width, color, tail=0.0):
        a = math.radians(angle_deg - 90)
        x2 = cx + length * math.cos(a); y2 = cy + length * math.sin(a)
        x1 = cx - tail * math.cos(a); y1 = cy - tail * math.sin(a)
        d.line((x1, y1, x2, y2), fill=color, width=width)
        rr = width // 2
        d.ellipse((x2 - rr, y2 - rr, x2 + rr, y2 + rr), fill=color)
        if tail > 0:
            d.ellipse((x1 - rr, y1 - rr, x1 + rr, y1 + rr), fill=color)

    # 经典 10:10 造型
    hand(300, R * 0.50, int(S * 0.052), (255, 255, 255, 255), tail=R * 0.12)
    hand(60, R * 0.72, int(S * 0.042), (103, 232, 249, 255), tail=R * 0.14)

    # 中心轴
    r1 = int(S * 0.058); d.ellipse((cx - r1, cy - r1, cx + r1, cy + r1), fill=(255, 255, 255, 255))
    r2 = int(S * 0.024); d.ellipse((cx - r2, cy - r2, cx + r2, cy + r2), fill=(37, 99, 235, 255))

    # 外套圆角蒙版，保证边缘干净
    out = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    out.paste(base, (0, 0), mask)
    return out


def main():
    icon = make_icon()
    ico_path = os.path.join(OUT_DIR, "BigClock.ico")
    sizes = [16, 24, 32, 48, 64, 128, 256]
    # 先存最大图，再以 sizes 写出 ICO
    frames = [icon.resize((s, s), Image.LANCZOS) for s in (256, 128, 64, 48, 32, 24, 16)]
    frames[0].save(ico_path, format="ICO", sizes=[(s, s) for s in sizes], append_images=frames[1:])
    # 额外留一张 256 png 备用（快捷方式也可用 ico）
    icon.resize((256, 256), Image.LANCZOS).save(os.path.join(OUT_DIR, "icon-256.png"))
    print("icon saved:", ico_path)


if __name__ == "__main__":
    main()
