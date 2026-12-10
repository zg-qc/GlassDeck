# -*- coding: utf-8 -*-
"""生成使用说明文档用的示意图（不包含用户桌面内容，便于公开分发）。"""
from PIL import Image, ImageDraw, ImageFont
import os
import math

FONT = r"C:\Windows\Fonts\msyh.ttc"
FONT_BOLD = r"C:\Windows\Fonts\msyhbd.ttc"
OUT = r"D:\GlassDeck\docs"


def f(size, bold=False):
    return ImageFont.truetype(FONT_BOLD if bold else FONT, size)


BG = (14, 18, 24)
CARD = (30, 37, 46)
CARD2 = (24, 30, 38)
ACCENT = (143, 227, 255)
TEXT = (236, 242, 248)
MUTED = (160, 174, 188)
BORDER = (60, 72, 86)


def rounded(draw, box, r, fill=None, outline=None, width=1):
    draw.rounded_rectangle(box, radius=r, fill=fill, outline=outline, width=width)


def center_text(draw, box, text, font, fill=TEXT, spacing=6):
    x0, y0, x1, y1 = box
    lines = text.split("\n")
    hs = [draw.textbbox((0, 0), ln, font=font)[3] for ln in lines]
    total = sum(hs) + spacing * (len(lines) - 1)
    y = (y0 + y1) / 2 - total / 2
    for ln, h in zip(lines, hs):
        w = draw.textbbox((0, 0), ln, font=font)[2]
        draw.text(((x0 + x1) / 2 - w / 2, y), ln, font=font, fill=fill)
        y += h + spacing


def arrow(draw, x1, y1, x2, y2, color=ACCENT, w=3):
    draw.line((x1, y1, x2, y2), fill=color, width=w)
    ang = math.atan2(y2 - y1, x2 - x1)
    L = 12
    a1 = ang + math.radians(150)
    a2 = ang - math.radians(150)
    draw.polygon([(x2, y2),
                  (x2 + L * math.cos(a1), y2 + L * math.sin(a1)),
                  (x2 + L * math.cos(a2), y2 + L * math.sin(a2))], fill=color)


def draw_grid_glyph(d, box, color=ACCENT, r=3, gap=9):
    x0, y0, x1, y1 = box
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    for i in (-1, 0, 1):
        for j in (-1, 0, 1):
            x, y = cx + i * gap, cy + j * gap
            d.ellipse((x - r, y - r, x + r, y + r), fill=color)


def draw_gear_glyph(d, box, color=ACCENT, r=9):
    x0, y0, x1, y1 = box
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    d.ellipse((cx - r, cy - r, cx + r, cy + r), outline=color, width=3)
    d.ellipse((cx - 3, cy - 3, cx + 3, cy + 3), fill=color)
    for k in range(8):
        a = k * math.pi / 4
        d.line((cx + (r + 2) * math.cos(a), cy + (r + 2) * math.sin(a),
                cx + (r + 6) * math.cos(a), cy + (r + 6) * math.sin(a)), fill=color, width=3)


def draw_dots_glyph(d, box, color=TEXT, r=2, gap=8):
    x0, y0, x1, y1 = box
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    for i in (-1, 0, 1):
        d.ellipse((cx + i * gap - r, cy - r, cx + i * gap + r, cy + r), fill=color)


def draw_close_glyph(d, box, color=TEXT):
    x0, y0, x1, y1 = box
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    s = 5
    d.line((cx - s, cy - s, cx + s, cy + s), fill=color, width=2)
    d.line((cx - s, cy + s, cx + s, cy - s), fill=color, width=2)


def fig_install_flow():
    W, H = 1600, 900
    im = Image.new("RGB", (W, H), BG)
    d = ImageDraw.Draw(im)
    d.text((80, 52), "GlassDeck 安装与升级流程", font=f(44, True), fill=TEXT)
    d.text((82, 118), "两种场景：第一次安装（上方）；已经在用，收到新版本（下方）", font=f(22), fill=MUTED)

    steps_a = [
        ("1", "打开 GitHub Releases", "github.com/zg-qc/GlassDeck\n点 Releases → 最新版本"),
        ("2", "下载安装包", "GlassDeck-Setup-x.y.z.exe\n约 2 MB，推荐"),
        ("3", "运行中文安装向导", "下一步 → 许可协议 →\n安装位置 → 安装"),
        ("4", "检查 .NET 8 运行时", "缺运行时会弹窗提示，\n并可打开官方下载页"),
        ("5", "完成并启动", "首次启动显示 Dock，\n托盘常驻"),
    ]
    steps_b = [
        ("1", "点「检查更新」", "… 菜单 / 设置 / 托盘\n三处入口等价"),
        ("2", "确认并下载", "显示新版本与体积，\n带下载进度条"),
        ("3", "校验与替换", "sha256 校验通过后\n退出程序，更新器接管"),
        ("4", "自动重启新版本", "失败自动回滚，\n并提示该怎么做"),
    ]

    d.text((80, 178), "第一次安装", font=f(26, True), fill=ACCENT)
    x, y = 80, 220
    w, h, gap = 268, 170, 34
    for i, (num, title, desc) in enumerate(steps_a):
        rounded(d, (x, y, x + w, y + h), 16, CARD, BORDER, 1)
        d.ellipse((x + 16, y + 16, x + 52, y + 52), fill=(38, 66, 82), outline=ACCENT, width=1)
        center_text(d, (x + 16, y + 16, x + 52, y + 52), num, f(18, True), ACCENT)
        center_text(d, (x + 60, y + 16, x + w - 12, y + 56), title, f(19, True), TEXT)
        center_text(d, (x + 14, y + 70, x + w - 14, y + h - 10), desc, f(16), MUTED, 4)
        if i < len(steps_a) - 1:
            arrow(d, x + w + 4, y + h / 2, x + w + gap - 6, y + h / 2)
        x += w + gap

    d.text((80, 452), "已经在用：版本升级", font=f(26, True), fill=ACCENT)
    x, y = 80, 494
    for i, (num, title, desc) in enumerate(steps_b):
        rounded(d, (x, y, x + w, y + h), 16, CARD2, BORDER, 1)
        d.ellipse((x + 16, y + 16, x + 52, y + 52), fill=(38, 66, 82), outline=ACCENT, width=1)
        center_text(d, (x + 16, y + 16, x + 52, y + 52), num, f(18, True), ACCENT)
        center_text(d, (x + 60, y + 16, x + w - 12, y + 56), title, f(19, True), TEXT)
        center_text(d, (x + 14, y + 70, x + w - 14, y + h - 10), desc, f(16), MUTED, 4)
        if i < len(steps_b) - 1:
            arrow(d, x + w + 4, y + h / 2, x + w + gap - 6, y + h / 2)
        x += w + gap

    rounded(d, (80, 744, 1520, 838), 14, (26, 34, 44), BORDER, 1)
    d.text((104, 760), "要点", font=f(20, True), fill=ACCENT)
    d.text((168, 762),
           "安装包是框架依赖小包，需要 .NET 8 桌面运行时；绿色包解压即用，但同样需要该运行时。配置与图标缓存不在程序目录，覆盖升级不会丢。",
           font=f(16), fill=MUTED)
    d.text((168, 794),
           "升级过程中 GlassDeck 会短暂退出，更新器替换文件后自动重启；替换失败会自动回滚到旧版本，并给出中文处理建议。",
           font=f(16), fill=MUTED)

    im.save(os.path.join(OUT, "fig-flow.png"))


def fig_ui_map():
    W, H = 1600, 900
    im = Image.new("RGB", (W, H), BG)
    d = ImageDraw.Draw(im)
    d.text((80, 50), "GlassDeck 界面构成", font=f(44, True), fill=TEXT)
    d.text((82, 116), "桌面常驻的是底部 Dock；应用面板从 Dock 左侧入口、托盘或快捷键环节打开", font=f(21), fill=MUTED)

    panel = (120, 190, 950, 690)
    rounded(d, panel, 22, (18, 23, 30), (70, 84, 98), 2)

    rounded(d, (146, 212, 670, 262), 10, (34, 41, 51), BORDER, 1)
    d.text((166, 222), "搜索应用、文件夹…", font=f(18), fill=(130, 143, 158))

    # 固定 / 更多 / 关闭
    bx = 690
    for kind in ("pin", "more", "close"):
        rounded(d, (bx, 212, bx + 70, 262), 10, (34, 41, 51), BORDER, 1)
        cx, cy = bx + 35, 237
        if kind == "pin":
            d.arc((cx - 7, cy - 7, cx + 7, cy + 7), 130, 400, fill=TEXT, width=2)
            d.line((cx, cy + 6, cx, cy + 10), fill=TEXT, width=2)
        elif kind == "more":
            draw_dots_glyph(d, (bx, 212, bx + 70, 262), TEXT, 2, 8)
        else:
            draw_close_glyph(d, (bx, 212, bx + 70, 262), TEXT)
        bx += 82

    chips = ["全部 89", "系统工具", "工具 53", "游戏 29", "美食家 5"]
    cx = 148
    for i, c in enumerate(chips):
        wdt = 44 + len(c) * 13
        fill = (37, 74, 92) if i == 0 else (32, 39, 49)
        rounded(d, (cx, 282, cx + wdt, 322), 9, fill, BORDER, 1)
        d.text((cx + 12, 291), c, font=f(17), fill=ACCENT if i == 0 else (190, 202, 214))
        cx += wdt + 12

    gx, gy = 160, 348
    for r in range(3):
        for col in range(6):
            x0 = gx + col * 122
            y0 = gy + r * 100
            rounded(d, (x0, y0, x0 + 92, y0 + 78), 12, (30, 37, 47), (52, 63, 76), 1)
            d.ellipse((x0 + 28, y0 + 16, x0 + 64, y0 + 52), fill=(58, 76, 96))
            d.text((x0 + 22, y0 + 58), "应用", font=f(13), fill=(150, 162, 176))

    rounded(d, (146, 636, 924, 674), 10, (30, 37, 47), BORDER, 1)
    d.text((158, 645), "图标  —●—  48 px", font=f(15), fill=(190, 202, 214))
    d.text((470, 645), "89 项", font=f(15), fill=(150, 162, 176))
    d.text((700, 645), "透明度 28%  —●", font=f(15), fill=(190, 202, 214))

    dock = (120, 760, 980, 846)
    rounded(d, dock, 42, (22, 28, 36), (70, 84, 98), 2)
    rounded(d, (142, 776, 212, 832), 16, (38, 52, 66), BORDER, 1)
    draw_grid_glyph(d, (142, 776, 212, 832), ACCENT)
    dx = 232
    for _ in range(5):
        rounded(d, (dx, 772, dx + 64, 836), 16, (44, 52, 64), (58, 70, 84), 1)
        d.ellipse((dx + 18, 788, dx + 46, 816), fill=(90, 112, 136))
        dx += 82
    gear_box = (dx + 26, 776, dx + 96, 832)
    rounded(d, gear_box, 16, (38, 52, 66), BORDER, 1)
    draw_gear_glyph(d, gear_box, ACCENT)

    def badge(num, x, y):
        d.ellipse((x - 13, y - 13, x + 13, y + 13), fill=(46, 96, 118), outline=ACCENT, width=1)
        w = d.textbbox((0, 0), num, font=f(15, True))[2]
        d.text((x - w / 2, y - 11), num, font=f(15, True), fill=TEXT)

    def legend(num, y, text):
        d.ellipse((1002, y - 2, 1028, y + 24), fill=(46, 96, 118), outline=ACCENT, width=1)
        w = d.textbbox((0, 0), num, font=f(15, True))[2]
        d.text((1015 - w / 2, y + 2), num, font=f(15, True), fill=TEXT)
        d.text((1040, y), text, font=f(17), fill=TEXT)

    badge("1", 646, 237)
    badge("2", 830, 296)
    badge("3", 160, 342)
    badge("4", 520, 470)
    badge("5", 900, 652)
    badge("6", 216, 838)
    badge("7", 946, 838)

    legend("1", 214, "搜索框：输入即筛，按名称匹配")
    legend("2", 284, "三种操作：固定面板 / 更多菜单 / 关闭")
    legend("3", 354, "分类标签：按分组规则自动归档，也可手动")
    legend("4", 424, "图标区：单击启动；可拖动排序、拖到分类归类")
    legend("5", 494, "底栏：图标大小、应用计数、背景透明度")
    legend("6", 564, "Dock：左侧是面板入口，右侧是设置入口")
    legend("7", 634, "托盘：显示/隐藏 Dock、刷新、自启、检查更新、退出")

    im.save(os.path.join(OUT, "fig-ui.png"))


if __name__ == "__main__":
    os.makedirs(OUT, exist_ok=True)
    fig_install_flow()
    fig_ui_map()
    print("figures done")
