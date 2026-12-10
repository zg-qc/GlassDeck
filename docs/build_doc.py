# -*- coding: utf-8 -*-
"""生成《GlassDeck 使用说明》.docx"""
import os
from docx import Document
from docx.shared import Pt, Cm, RGBColor, Emu
from docx.enum.text import WD_ALIGN_PARAGRAPH, WD_LINE_SPACING
from docx.enum.section import WD_SECTION
from docx.enum.table import WD_TABLE_ALIGNMENT
from docx.enum.text import WD_BREAK
from docx.oxml.ns import qn
from docx.oxml import OxmlElement

OUT = r"D:\GlassDeck\docs\GlassDeck-使用说明.docx"
FIG_FLOW = r"D:\GlassDeck\docs\fig-flow.png"
FIG_UI = r"D:\GlassDeck\docs\fig-ui.png"
BLACK = (0, 0, 0)
GRAY = (0x59, 0x59, 0x59)

doc = Document()

# ---------- 页面与样式 ----------
sec = doc.sections[0]
sec.page_width = Cm(21)
sec.page_height = Cm(29.7)
for side in ('top_margin', 'bottom_margin', 'left_margin', 'right_margin'):
    setattr(sec, side, Cm(2.5))


def style_font(style, cn, en, size, bold=False, color=BLACK):
    style.font.name = en
    style.font.size = Pt(size)
    style.font.bold = bold
    style.font.color.rgb = RGBColor(*color)
    rpr = style.element.get_or_add_rPr()
    rfonts = rpr.get_or_add_rFonts()
    rfonts.set(qn('w:eastAsia'), cn)
    rfonts.set(qn('w:ascii'), en)
    rfonts.set(qn('w:hAnsi'), en)


style_font(doc.styles['Normal'], '宋体', 'Times New Roman', 12)
pf = doc.styles['Normal'].paragraph_format
pf.line_spacing_rule = WD_LINE_SPACING.ONE_POINT_FIVE
pf.first_line_indent = Pt(24)
pf.space_before = Pt(0)
pf.space_after = Pt(0)
pf.alignment = WD_ALIGN_PARAGRAPH.JUSTIFY

for name, size in (('Heading 1', 16), ('Heading 2', 14), ('Heading 3', 12)):
    st = doc.styles[name]
    style_font(st, '黑体', 'Times New Roman', size, bold=True)
    f = st.paragraph_format
    f.first_line_indent = Pt(0)
    f.line_spacing_rule = WD_LINE_SPACING.ONE_POINT_FIVE
    f.keep_with_next = True
    f.space_before = Pt(14 if name == 'Heading 1' else (11 if name == 'Heading 2' else 9))
    f.space_after = Pt(6 if name == 'Heading 1' else (5 if name == 'Heading 2' else 4))

style_font(doc.styles['Title'], '黑体', 'Times New Roman', 18, bold=True)
doc.styles['Title'].paragraph_format.alignment = WD_ALIGN_PARAGRAPH.CENTER
doc.styles['Title'].paragraph_format.space_after = Pt(18)
doc.styles['Title'].paragraph_format.first_line_indent = Pt(0)

style_font(doc.styles['Subtitle'], '楷体', 'Times New Roman', 12)
doc.styles['Subtitle'].paragraph_format.alignment = WD_ALIGN_PARAGRAPH.CENTER
doc.styles['Subtitle'].paragraph_format.space_after = Pt(12)
doc.styles['Subtitle'].paragraph_format.first_line_indent = Pt(0)


def body(text, indent=True, align=WD_ALIGN_PARAGRAPH.JUSTIFY, size=12):
    p = doc.add_paragraph()
    p.alignment = align
    if not indent:
        p.paragraph_format.first_line_indent = Pt(0)
    r = p.add_run(text)
    r.font.size = Pt(size)
    r.font.name = 'Times New Roman'
    r._element.get_or_add_rPr().get_or_add_rFonts().set(qn('w:eastAsia'), '宋体')
    return p


def mono(text):
    p = doc.add_paragraph()
    p.paragraph_format.first_line_indent = Pt(0)
    p.paragraph_format.left_indent = Cm(0.6)
    p.paragraph_format.line_spacing_rule = WD_LINE_SPACING.SINGLE
    p.paragraph_format.space_before = Pt(4)
    p.paragraph_format.space_after = Pt(4)
    r = p.add_run(text)
    r.font.size = Pt(10.5)
    r.font.name = 'Consolas'
    r._element.get_or_add_rPr().get_or_add_rFonts().set(qn('w:eastAsia'), '宋体')
    return p


def h1(text):
    return doc.add_heading(text, level=1)


def h2(text):
    return doc.add_heading(text, level=2)


def caption(text, before=4, after=8):
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    p.paragraph_format.first_line_indent = Pt(0)
    p.paragraph_format.space_before = Pt(before)
    p.paragraph_format.space_after = Pt(after)
    p.paragraph_format.line_spacing_rule = WD_LINE_SPACING.SINGLE
    r = p.add_run(text)
    r.font.size = Pt(10.5)
    r.font.name = 'Times New Roman'
    r._element.get_or_add_rPr().get_or_add_rFonts().set(qn('w:eastAsia'), '宋体')
    return p


def figure(path, cap, width_cm=15.0):
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    p.paragraph_format.first_line_indent = Pt(0)
    p.paragraph_format.space_before = Pt(6)
    p.paragraph_format.space_after = Pt(0)
    p.paragraph_format.keep_with_next = True
    p.add_run().add_picture(path, width=Cm(width_cm))
    caption(cap)


def _shade(cell, hexfill):
    tcpr = cell._tc.get_or_add_tcPr()
    shd = OxmlElement('w:shd')
    shd.set(qn('w:val'), 'clear')
    shd.set(qn('w:fill'), hexfill)
    tcpr.append(shd)


def table(data, widths, aligns=None, header=True, size=10.5):
    rows, cols = len(data), len(data[0])
    t = doc.add_table(rows=rows, cols=cols)
    t.style = 'Table Grid'
    t.alignment = WD_TABLE_ALIGNMENT.CENTER
    t.autofit = False
    for i, w in enumerate(widths):
        t.columns[i].width = Cm(w)
    for r in range(rows):
        tr = t.rows[r]._tr
        trpr = tr.get_or_add_trPr()
        trpr.append(OxmlElement('w:cantSplit'))
        if header and r == 0:
            trpr.append(OxmlElement('w:tblHeader'))
        for c in range(cols):
            cell = t.cell(r, c)
            cell.width = Cm(widths[c])
            if r == 0 and header:
                _shade(cell, 'D9D9D9')
            p = cell.paragraphs[0]
            p.paragraph_format.first_line_indent = Pt(0)
            p.paragraph_format.left_indent = Pt(0)
            p.paragraph_format.right_indent = Pt(0)
            p.paragraph_format.space_before = Pt(2)
            p.paragraph_format.space_after = Pt(2)
            p.paragraph_format.line_spacing_rule = WD_LINE_SPACING.SINGLE
            al = WD_ALIGN_PARAGRAPH.CENTER
            if aligns and r > 0:
                al = {'l': WD_ALIGN_PARAGRAPH.LEFT, 'c': WD_ALIGN_PARAGRAPH.CENTER,
                      'r': WD_ALIGN_PARAGRAPH.RIGHT}[aligns[c]]
            elif aligns and r == 0:
                al = WD_ALIGN_PARAGRAPH.CENTER
            p.alignment = al
            run = p.add_run(str(data[r][c]))
            run.font.size = Pt(size)
            run.font.name = 'Times New Roman'
            run._element.get_or_add_rPr().get_or_add_rFonts().set(qn('w:eastAsia'), '宋体')
            if r == 0 and header:
                run.font.bold = True
    # 表后空行（小间距）
    p = doc.add_paragraph()
    p.paragraph_format.first_line_indent = Pt(0)
    p.paragraph_format.space_before = Pt(0)
    p.paragraph_format.space_after = Pt(0)
    p.paragraph_format.line_spacing = Pt(6)
    return t


def field(paragraph, instr, placeholder):
    """插入复杂域（TOC / PAGE）"""
    r1 = paragraph.add_run()
    fc = OxmlElement('w:fldChar')
    fc.set(qn('w:fldCharType'), 'begin')
    r1._r.append(fc)

    r2 = paragraph.add_run()
    it = OxmlElement('w:instrText')
    it.set(qn('xml:space'), 'preserve')
    it.text = instr
    r2._r.append(it)

    r3 = paragraph.add_run()
    sep = OxmlElement('w:fldChar')
    sep.set(qn('w:fldCharType'), 'separate')
    r3._r.append(sep)

    if placeholder:
        r4 = paragraph.add_run(placeholder)
        r4.font.size = Pt(10.5)
        r4.font.name = 'Times New Roman'
        r4._element.get_or_add_rPr().get_or_add_rFonts().set(qn('w:eastAsia'), '宋体')

    r5 = paragraph.add_run()
    end = OxmlElement('w:fldChar')
    end.set(qn('w:fldCharType'), 'end')
    r5._r.append(end)


# ---------- 封面 ----------
for _ in range(4):
    p = doc.add_paragraph()
    p.paragraph_format.space_after = Pt(0)

tp = doc.add_paragraph(style='Title')
tp.add_run('GlassDeck 使用说明')

sp = doc.add_paragraph(style='Subtitle')
sp.add_run('Windows 桌面玻璃坞：安装、使用、更新与故障处理')

for _ in range(3):
    doc.add_paragraph()

info = doc.add_paragraph()
info.alignment = WD_ALIGN_PARAGRAPH.CENTER
info.paragraph_format.first_line_indent = Pt(0)
r = info.add_run('适用版本：v1.0.5\n项目地址：github.com/zg-qc/GlassDeck\n文档日期：2026 年 11 月')
r.font.size = Pt(11)
r.font.name = 'Times New Roman'
r._element.get_or_add_rPr().get_or_add_rFonts().set(qn('w:eastAsia'), '楷体')
r.font.color.rgb = RGBColor(*GRAY)
info.paragraph_format.line_spacing = Pt(22)

# ---------- 目录页 ----------
doc.add_section(WD_SECTION.NEW_PAGE)
sec2 = doc.sections[-1]
head = doc.add_paragraph()
head.paragraph_format.first_line_indent = Pt(0)
head.paragraph_format.space_before = Pt(0)
head.paragraph_format.space_after = Pt(14)
rh = head.add_run('目录')
rh.font.size = Pt(16)
rh.font.bold = True
rh.font.name = 'Times New Roman'
rh._element.get_or_add_rPr().get_or_add_rFonts().set(qn('w:eastAsia'), '黑体')

toc_p = doc.add_paragraph()
toc_p.paragraph_format.first_line_indent = Pt(0)
toc_p.paragraph_format.line_spacing = Pt(20)
field(toc_p, 'TOC \\o "1-2" \\h \\z \\u', '目录将在打开文档时自动生成。若此处为空，请右键选择“更新域”。')

# 让 Word 打开时自动更新目录
settings = doc.settings.element
upd = OxmlElement('w:updateFields')
upd.set(qn('w:val'), 'true')
settings.append(upd)

# ---------- 正文 ----------
doc.add_section(WD_SECTION.NEW_PAGE)
sec3 = doc.sections[-1]
sec3.footer.is_linked_to_previous = False
fp = sec3.footer.paragraphs[0]
fp.alignment = WD_ALIGN_PARAGRAPH.CENTER
fp.paragraph_format.first_line_indent = Pt(0)
field(fp, 'PAGE', '')
pg = OxmlElement('w:pgNumType')
pg.set(qn('w:start'), '1')
sec3._sectPr.append(pg)

sec2.footer.is_linked_to_previous = False
sec.footer.is_linked_to_previous = False

# 1 概述
h1('1 概述')
h2('1.1 这是什么')
body('GlassDeck 是一款常驻 Windows 桌面的“玻璃坞”工具。它把平时散落在桌面和开始菜单里的应用集中到一条悬浮在屏幕边缘的 Dock 上，再由 Dock 打开一个应用面板，用来查找、启动和整理这些图标。程序由主程序 GlassDeck.exe、独立更新器 GlassDeck.Updater.exe 和安装脚本三部分组成，界面、提示和安装向导均为简体中文。')
body('与常见的实时模糊效果不同，GlassDeck 的毛玻璃是“静态快照”：启动或更换壁纸时截取一次背景并缓存，之后直接复用。因此空闲时几乎不占用 CPU 与显卡资源，适合长期挂在桌面上。程序以单实例方式运行，重复双击只会唤起已有窗口，不会出现两条 Dock。')

h2('1.2 主要功能')
body('核心能力见表 1。')
caption('表 1  主要功能')
table([
    ['功能', '说明'],
    ['悬浮 Dock', '贴在屏幕边缘的图标栏，单击图标即启动程序；可拖动、贴边吸附、隐藏'],
    ['应用面板', '集中展示桌面应用，支持固定常驻、框选和多种排序方式'],
    ['即时搜索', '在面板顶部输入关键字即可过滤图标，按名称匹配'],
    ['自动分组', '按内置规则把应用归入分类，也可手动移动、重命名或新建分组'],
    ['外观调节', '图标大小、显示数量上限、背景透明度、位置固定与一键居中'],
    ['全局快捷键', '一键隐藏/显示桌面图标和任务栏，可自定义，也可一键清除'],
    ['托盘常驻', '显示/隐藏 Dock、刷新应用列表、开机自启、设置、检查更新、退出'],
    ['自动更新', '检查版本、下载、SHA-256 校验、替换文件，失败自动回滚'],
], widths=[3.2, 12.8], aligns=['c', 'l'])

h2('1.3 系统要求')
body('操作系统：Windows 10（1903 及以上）或 Windows 11，64 位。运行时：.NET 8 桌面运行时（Microsoft.WindowsDesktop.App 8.x）。安装包和绿色包都是“框架依赖”形式，体积只有几 MB，因此运行时需要单独安装一次。')
body('磁盘占用约 20 MB（程序本体约 5 MB，其余是图标缓存与更新缓存）；内存占用随图标数量增长，一般在几十 MB 量级。默认按当前用户安装，不需要管理员权限。')

h2('1.4 名词约定')
body('Dock：贴在屏幕边缘的那条图标栏。应用面板：从 Dock 左端九点按钮打开的窗口，也叫“主界面”。分组：面板顶部的分类标签，每个标签带应用数量。数据目录：保存布局、分组、日志和图标缓存的位置，与程序目录分开，因此覆盖安装不会丢配置。更新源：一个目录或 https 地址，里面放着 update.json 和更新包。绿色包：不需要安装、解压即用的 zip 版本。')

# 2 安装
h1('2 从 GitHub 下载并安装')
h2('2.1 找到 Releases 页面')
body('用浏览器打开 https://github.com/zg-qc/GlassDeck，在仓库首页右侧点击 Releases；也可以直接访问 https://github.com/zg-qc/GlassDeck/releases/latest。页面顶部是当前最新版本，下方 Assets 区域列出三个文件：GlassDeck-Setup-版本号.exe、GlassDeck-版本号.zip 和 update.json。前两个供用户下载；update.json 是程序检查更新用的清单，不需要手动下载。')
body('如果页面打开很慢或图片不显示，属于网络访问 GitHub 的问题，与软件本身无关，可换时段、换网络或使用代理。下载得到的文件应完整、可双击；若浏览器提示“不常见的下载”，选择保留即可。')
figure(FIG_FLOW, '图 1  安装与升级流程')

h2('2.2 安装包与绿色包怎么选')
body('两种包内容相同，区别只在安装方式，见表 2。')
caption('表 2  两种发布包的对比')
table([
    ['项目', '安装包（Setup .exe）', '绿色包（.zip）'],
    ['体积', '约 2.18 MB', '约 0.33 MB'],
    ['安装方式', '中文向导，写入当前用户目录并注册卸载项', '解压到任意目录，双击 GlassDeck.exe'],
    ['管理员权限', '默认不需要；选“为所有用户安装”时需要', '不需要'],
    ['升级方式', '程序内检查更新，或再次运行新安装包覆盖', '程序内检查更新，或解压覆盖旧目录'],
    ['卸载', '设置 → 应用 → 卸载，可选是否删除数据', '直接删除所在目录'],
    ['适合场景', '绝大多数用户，日常长期使用', '便携、放 U 盘、不想写注册表'],
], widths=[2.6, 6.9, 6.5], aligns=['c', 'l', 'l'])
body('日常使用建议选安装包：它会建立开始菜单项和卸载入口，升级时的文件清理也更彻底。绿色包适合放在移动硬盘里随身携带，但要注意解压到有写入权限的目录，不要放在 C 盘根目录或 Program Files 下，否则自动更新会因目录不可写而失败。')

h2('2.3 使用安装向导')
body('双击安装包后进入中文向导，各页面对应操作见表 3。')
caption('表 3  安装向导各步骤')
table([
    ['步骤', '界面标题', '你要做的'],
    ['1', '欢迎安装 GlassDeck', '点“下一步”。此页说明默认装到当前用户目录，无需管理员权限'],
    ['2', '许可协议', '选中“我同意此协议”，再点“下一步”'],
    ['3', '选择安装位置', '默认是当前用户目录下的 Programs\\GlassDeck，一般直接“下一步”'],
    ['4', '选择附加任务', '按需勾选“创建桌面快捷方式”和“开机自动启动”，然后“下一步”'],
    ['5', '准备安装', '确认安装位置后点“安装”'],
    ['6', '正在安装', '等待进度条走完；此步会清理旧版本残留的组件文件，属正常覆盖'],
    ['7', '完成', '可勾选立即启动，点“完成”'],
], widths=[1.4, 4.0, 10.6], aligns=['c', 'l', 'l'])
body('如果在欢迎页之后弹出“选择安装程序安装模式”的对话框，可选“仅为我安装（推荐）”或“为所有用户安装”。后者需要管理员权限，装到公共目录；之后程序内的自动更新可能因为目录不可写而失败，非多用户共用一台电脑时不必选它。')
body('“开机自动启动”会写入当前用户的启动项，登录后延迟约 20 秒加载，并等待系统空闲，避免和杀毒、同步盘等程序争抢开机资源。安装完成后也可以随时在托盘菜单里勾选或取消。')

h2('2.4 缺少 .NET 8 桌面运行时')
body('安装向导在复制文件前会检查系统中是否存在 8.x 版的桌面运行时（会依次查看系统目录、Program Files 和当前用户目录下的 dotnet 安装位置）。缺失时会弹出中文提示，并提供打开官方下载页的操作。下载地址是 https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe，双击安装、装完重新运行 GlassDeck 即可，之前的配置不会丢。')
body('绿色包没有这层检测：缺运行时时双击会看到系统的“.NET 运行时缺失”提示框，按上面的地址装一次运行时再启动即可。若系统里装的是 .NET 8 SDK，通常已包含桌面运行时，不必重复安装。')

h2('2.5 校验安装包')
body('每个 Release 都附带 SHA256SUMS.txt，记录各文件的 SHA-256。下载后可在 PowerShell 中核对：')
mono('Get-FileHash .\\GlassDeck-Setup-1.0.5.exe -Algorithm SHA256')
body('把输出的哈希值与 SHA256SUMS.txt 中对应行比对（大小写不敏感）。v1.0.5 的实测值见表 4，仅作示例；今后请以当次 Release 附带的清单为准。哈希不一致说明下载损坏或被替换，不要运行，重新下载。')
caption('表 4  v1.0.5 发布文件的实测值')
table([
    ['文件', '大小（字节）', 'SHA-256'],
    ['GlassDeck-Setup-1.0.5.exe', '2,287,352', '6c226e1c4d6196cddf18f84517737e057b5737fc479d58ff219d969ec7b880ff'],
    ['GlassDeck-1.0.5.zip', '343,122', '38ade717c5ef8b9a9af0c5a2552e6ba315c1ba57547094eb3a824ab281f0f8cf'],
], widths=[5.3, 3.0, 7.7], aligns=['l', 'r', 'l'], size=9.5)

h2('2.6 卸载与重装')
body('打开“设置 → 应用 → 已安装的应用”（Windows 11）或“控制面板 → 程序和功能”（Windows 10），找到 GlassDeck 点卸载；也可以直接运行安装目录下的 unins000.exe。卸载过程会询问“是否同时删除配置、图标缓存和日志”：选“否”保留数据目录，重装后布局和分组自动恢复；选“是”则连同数据一起删除。卸载不会删除你下载的安装包，也不会影响其它程序。')
body('重装前不必手动清目录：安装脚本会先删除旧版本的组件文件和语言资源目录，再写入新文件。只有在怀疑目录被手工改动过时，才建议先卸载再安装。')

# 3 日常使用
h1('3 日常使用')
h2('3.1 第一次启动')
body('双击桌面快捷方式或开始菜单中的 GlassDeck。首次启动会扫描桌面上的应用快捷方式并生成图标缓存，Dock 出现在屏幕底部中央，托盘区出现 GlassDeck 图标（Windows 11 可能收在“^”折叠区里，拖出来即可常显）。面板不会自动弹出，点 Dock 左端的九点方格按钮才会打开。')
body('如果安装时勾选了开机自启，之后每次登录会延迟约 20 秒出现 Dock，这属于正常的“让路”设计，不是启动失败。')

h2('3.2 Dock')
body('Dock 是一条圆角悬浮栏，从左到右依次是：面板入口（九点方格）、已固定的应用图标、设置入口（齿轮）。各部分作用见图 2。单击图标启动对应程序，单击九点方格打开应用面板，单击齿轮打开设置。')
body('按住空白处拖动可以移动 Dock，靠近屏幕边缘会自动吸附；在设置里打开“位置固定”后就拖不动了。图标较多、总宽度超过屏幕 90% 时，Dock 会自动等比缩小图标，保证不越过屏幕边界。右键 Dock 图标可“从 Dock 移除”或“打开文件所在位置”；右键 Dock 空白处可打开设置、隐藏 Dock 或退出 GlassDeck。双击托盘图标也能显示或隐藏 Dock。')
figure(FIG_UI, '图 2  界面构成')

h2('3.3 应用面板')
body('面板是无边框的半透明窗口：顶部从左到右是搜索框、固定（图钉）、更多（三个点）、关闭；下方是分类标签和图标区；底栏显示图标大小、应用数量与背景透明度。')
body('点图钉可以把面板固定在当前位置，固定后位置会被记住，下次打开不再回到默认位置；未固定时按默认位置打开。在图标区空白处按住左键拖动可以框选多个图标，随后可批量拖动或右键操作。')
body('“更多”菜单包含四项：重新识别桌面应用、新建分组…、检查更新、设置。点“检查更新”不会关闭面板，弹出的确认框位于屏幕正中，而不是贴在面板旁边，便于在副屏或面板被移开后仍能看清。')
body('底栏的三个控件即时生效：图标 40–72 px、当前应用数量、背景透明度 10%–90%。调整结果自动保存，下次打开保持。')

h2('3.4 搜索与分类')
body('在搜索框输入关键字，图标区即时过滤，按应用名称匹配，不区分大小写；清空输入后恢复显示全部。分类标签第一项是“全部”，其后是各分组名与数量，点击标签只显示该组。')
body('分组由两部分决定：一是程序内置的分组规则（仓库中的 data\\AppGroups.tsv），二是你手动“移入分组”的结果，手动结果优先。对某个图标选择“恢复自动判定”可以撤销手动归类，让它重新按规则归组。')

h2('3.5 拖动、排序与分组')
body('图标可以直接拖动：在 Dock 上拖动可调整顺序；在面板里拖动可改变排列，也可以拖到顶部的分类标签上完成归类。所有拖动结果即时保存，不需要额外点“保存”。')
body('各个位置的右键菜单见表 5。删除分组只删标签，不会删除应用；删除图标只是从面板中移除该图标，不会卸载程序；从 Dock 移除也只是取消固定，桌面上的原快捷方式仍在。')
caption('表 5  右键菜单一览')
table([
    ['位置', '菜单项', '作用'],
    ['Dock 图标', '从 Dock 移除', '取消固定，桌面上的原快捷方式仍然保留'],
    ['Dock 图标', '打开文件所在位置', '在资源管理器中定位该快捷方式或程序'],
    ['Dock 空白处', '设置 / 隐藏 Dock / 退出 GlassDeck', '打开设置、暂时收起 Dock、结束程序'],
    ['面板图标', '打开文件所在位置', '在资源管理器中定位该快捷方式或程序'],
    ['面板图标', '移入分组…', '子菜单含“选择目标分组”“新建分组…”“恢复自动判定”'],
    ['面板图标', '删除图标', '从面板中移除该图标，不会卸载程序'],
    ['分类标签', '左移一位 / 右移一位', '调整分组在标签栏中的顺序'],
    ['分类标签', '重命名分组 / 删除分组', '改名或删除标签，组内图标回到自动判定'],
    ['面板空白处', '取消选择 / 重新识别桌面应用 / 设置', '多选时取消选择，或重新扫描应用、打开设置'],
    ['托盘图标', '显示/隐藏 Dock 等六项', '见 3.6 节'],
], widths=[3.0, 5.6, 7.4], aligns=['c', 'l', 'l'])

h2('3.6 托盘与开机自启')
body('托盘菜单包含：显示/隐藏 Dock、刷新应用列表、开机自启（带勾选状态）、设置、检查更新、退出 GlassDeck。')
body('勾选“开机自启”会写入当前用户的注册表启动项，命令行为 GlassDeck --startup；该模式会降低启动优先级并延迟约 20 秒加载，等系统空闲后再出现 Dock。取消勾选即删除该启动项，不影响已经运行的实例。')
body('“刷新应用列表”等同于面板里的“重新识别桌面应用”，用于在安装或卸载软件后同步图标。“退出 GlassDeck”会结束程序并移除 Dock 与托盘图标，已保存的布局不受影响。')

h2('3.7 全局快捷键')
body('默认提供两个全局快捷键：Ctrl+Alt+D 隐藏/显示桌面图标，Ctrl+Alt+T 隐藏/显示任务栏。它们对整台电脑有效，GlassDeck 不在前台也能用，适合演示、录屏或临时看清壁纸。设置 → 快捷键页可以重新录制或一键清除；清除后该快捷键停用。')

# 4 设置
h1('4 设置项详解')
h2('4.1 打开设置')
body('四个入口等价：Dock 右端的齿轮、托盘菜单“设置”、面板“更多”菜单里的“设置”、命令行参数 --settings。设置窗是一个 460×820 的半透明窗口，顶部有“外观”和“快捷键”两个页签，底部固定显示操作提示和“恢复默认”“完成”两个按钮。')

h2('4.2 外观页')
body('外观页分三块：主界面、底部栏、更新。主界面指应用面板，底部栏指 Dock，两组参数互不影响，具体见表 6 和表 7。')
caption('表 6  主界面（应用面板）设置')
table([
    ['设置项', '取值范围', '说明'],
    ['背景透明度', '10%–90%', '数值越大越不透明；越高越容易看清文字，越低越通透'],
    ['位置固定', '开 / 关', '开启后窗口拖不动，防止误拖；随时可在这里解锁'],
    ['主界面居中', '按钮', '把面板移到当前屏幕中央，适合面板被拖到屏幕外时找回'],
], widths=[4.0, 3.4, 8.6], aligns=['l', 'c', 'l'])
caption('表 7  底部栏（Dock）设置')
table([
    ['设置项', '取值范围', '说明'],
    ['图标大小', '26–96 px', '默认 48 px 左右；屏幕分辨率高时可适当调大'],
    ['最多显示图标', '8–30 个', '超出后不再固定新图标，已在栏内的不受影响'],
    ['背景透明度', '0%–100%', '0 为完全透明，100 为完全不透明'],
    ['位置固定', '开 / 关', '开启后 Dock 拖不动，避免误触移位'],
    ['底部栏居中', '按钮', '把 Dock 移回当前屏幕底部中央'],
], widths=[4.0, 3.4, 8.6], aligns=['l', 'c', 'l'])
body('所有滑块都是拖动即时生效并自动保存，窗口底部有一行固定提示说明这一点。调整图标大小或透明度时不必关闭窗口预览，满意后点“完成”。“恢复默认”只还原当前页的项，不会删除分组和布局。')

h2('4.3 快捷键页')
body('每个快捷键右侧是一个按键框。点一下该框，然后直接按组合键，松开即保存并生效；想换一个就再按一次。窗口下方会显示当前的注册状态，若组合键已被其它程序占用，会在这里给出提示，换一个组合即可。点“清除这两个快捷键”会同时停用两项，之后可以随时重新录制。')
body('快捷键保存在数据目录的配置文件中，重装程序后仍保留；恢复默认会回到 Ctrl+Alt+D 和 Ctrl+Alt+T。')

h2('4.4 更新卡片')
body('更新卡片有三项，见表 8。')
caption('表 8  更新设置')
table([
    ['设置项', '默认值', '说明'],
    ['更新源', 'https://github.com/zg-qc/GlassDeck/releases/latest/download',
     '可填本地目录或 UNC 路径，用于内网分发；填错或留空会导致检查更新失败并给出提示'],
    ['启动时自动检查更新', '关闭', '开启后每次启动只查一次清单，不轮询、不常驻请求'],
    ['立即检查更新', '按钮', '手动触发一次检查，行为与其它两个入口一致'],
], widths=[4.0, 5.6, 6.4], aligns=['l', 'l', 'l'])
body('默认的更新源是 GitHub 的固定地址，永远指向最新 Release，因此正常情况下不需要修改。只有在自建分发渠道或被网络拦截时才需要换成别的地址。修改后立即写入配置，下一次检查即按新地址执行。')

# 5 更新
h1('5 检查更新与升级')
h2('5.1 三个入口')
body('面板“更多”菜单里的“检查更新”、设置 → 外观 → 更新 → “立即检查更新”、托盘菜单里的“检查更新”，三者行为完全一致，只是入口不同。任一入口都不会关闭面板或退出程序；有新版时先弹确认框，确认后才开始下载。')

h2('5.2 更新流程')
body('一次完整的更新分为七步，如图 1 所示（该图同时画出了首次安装的流程，便于对照）。')
body('第一步，读取清单。程序按更新源读取 update.json，得到版本号、包大小、SHA-256 和下载地址（可配置多个备用地址）。第二步，比较版本。清单版本高于当前版本时，弹出“发现新版本 x.y.z”，可选择“立即更新”或“稍后”。')
body('第三步，下载。进度窗口显示已下载/总大小和百分比，可以取消；取消后不改动任何文件，程序继续正常使用。第四步，校验与解包。先核对字节数与清单一致，再核对 SHA-256；通过后解包到数据目录的 update\\stage-版本号，并确认包内有 GlassDeck.exe、路径中不含 .. 等非法项。')
body('第五步，移交更新器。程序把解包结果复制到 update\\run，启动其中的 GlassDeck.Updater.exe，随后主程序退出。更新器是独立的 .NET Framework 程序，不依赖正在被替换的文件，因此能安全地覆盖主程序。')
body('第六步，替换。更新器先把旧文件备份到程序目录下的 .update-backup，再覆盖新文件，最后按 remove.txt 删除旧版本多出来的文件，避免安装目录越更越大；全部成功后把 journal 标记为完成。')
body('第七步，重启与回报。更新器重新启动 GlassDeck；主程序启动时读取 update-result.json，成功则提示一次新版本号，失败则显示原因和处理建议。')
body('任何一步失败，更新器都会用备份回滚到更新前的状态；如果更新器本身被强制结束，下次启动会检测到未完成的 journal 并自动回滚，所以不会留下“半个新版本”无法启动的情况。')

h2('5.3 失败提示与处理')
body('所有失败提示都是“现象 + 需要你做的”两段式：先说明发生了什么，再给出具体操作。常见情形见表 9，按最后一列处理即可；处理不了时，到 Releases 页下载安装包覆盖安装，配置不会丢。')
caption('表 9  更新失败的常见提示与处理')
table([
    ['提示关键字', '常见原因', '你需要做的'],
    ['连不上更新源 / 超时（15 秒）', '网络不通、代理未生效、GitHub 访问受限',
     '先用浏览器打开 Releases 页确认能访问；挂代理；或把更新源改成可访问的地址或本地目录'],
    ['更新源里没有 update.json（404）', '地址写错，或该 Release 没上传清单',
     '核对设置里的地址，改回 releases/latest/download；或手动下载安装包'],
    ['下载被拒绝：HTTP 4xx / 5xx', '地址变更、触发限流、需要登录', '稍后重试，换网络或代理；仍不行则手动下载'],
    ['下载的大小与清单不一致', '下载中断，或代理改写了内容', '重试；换网络；仍失败则手动下载覆盖安装'],
    ['SHA-256 校验失败', '包损坏或被篡改', '不要使用该包；重新下载；反复失败则手动下载并核对官网哈希'],
    ['更新包里没有 GlassDeck.exe', '包不完整', '程序已放弃安装且未改动原文件；从 Releases 重新下载'],
    ['更新包里含有非法路径', '包来源不可信', '放弃该包，只从官方 Releases 下载'],
    ['程序目录不可写', '装到了公共目录，当前账户无写权限', '以管理员身份运行一次；或重装为“仅为我安装”'],
    ['缺少 GlassDeck.Updater.exe', '从 bin 构建目录启动，或绿色包解压不完整',
     '改用安装包安装，或重新解压完整 zip；不要直接从 bin 目录运行'],
    ['文件被占用 / 更新器启动失败', '杀毒、预览或同步盘锁住了文件', '关闭相关程序，重启电脑后重试；把程序与数据目录加入信任列表'],
    ['磁盘空间不足', '数据目录所在盘空间不足', '清理 update 缓存；或用 GLASSDECK_DATA 指到空间充足的盘'],
    ['上次更新没有走完', '更新器被中断', '下次启动会自动回滚；按提示重启一次，仍异常则用安装包覆盖'],
], widths=[4.6, 5.2, 6.2], aligns=['l', 'l', 'l'], size=9.5)

h2('5.4 手动升级、降级与覆盖安装')
body('手动升级：下载新的 Setup 安装包直接运行，向导会覆盖安装并清理旧版残留；或下载 zip，退出 GlassDeck 后解压覆盖旧目录。两种方式都不会动数据目录，布局和分组保留。')
body('降级：运行旧版本安装包覆盖安装即可。若在“框架依赖包”和“自包含包”之间切换，建议先备份数据目录，再卸载后重装，避免两种包的文件混在一起。')
body('覆盖安装后第一次启动如果提示“上次更新没有走完”，说明旧版本升级被中断，程序会自动回滚，按提示重启一次即可；仍然异常时卸载后重装，并选择保留数据。')

# 6 数据
h1('6 数据、备份与迁移')
h2('6.1 数据目录在哪里')
body('数据目录按以下顺序确定：环境变量 GLASSDECK_DATA 指定的路径；若不存在则检查 D 盘，存在则用 D:\\GlassDeck\\userdata；否则用 %LOCALAPPDATA%\\GlassDeck。也就是说，本机有 D 盘时默认落在 D 盘，避免长期占用系统盘。')
body('要换位置，在“系统属性 → 高级 → 环境变量”里新建用户变量 GLASSDECK_DATA，指向目标目录，重启 GlassDeck 生效。目录可以放在移动硬盘或 NAS 上，但网络盘响应慢时启动会变慢。')

h2('6.2 目录内文件')
body('数据目录中的主要文件见表 10。除 layout.json 外，其余都可以在程序退出后安全删除，程序会按需重建。')
caption('表 10  数据目录内容')
table([
    ['文件或目录', '作用', '可否删除'],
    ['layout.json', '布局、分组、设置等主配置', '不建议；删了会恢复默认布局'],
    ['layout.json.last-good', '最近一次可正常加载的备份', '不建议'],
    ['layout.json.previous', '上一版配置，用于二级回滚', '不建议'],
    ['session.log', '运行日志，排障时看最后几十行', '可以，重启后重建'],
    ['icons-cache\\', '提取好的应用图标缓存', '可以，删后首次启动会重新生成'],
    ['update\\', '更新包、解包目录与更新器副本', '可以，程序启动时会自动清理'],
    ['update-result.json', '上次更新的结果，程序读取后即删除', '可以'],
], widths=[4.6, 8.4, 3.0], aligns=['l', 'l', 'l'])

h2('6.3 备份与恢复')
body('备份：托盘菜单退出 GlassDeck，把整个数据目录复制到别处即可，不需要关闭其它程序，也不涉及注册表。恢复：退出程序，把备份目录覆盖回原位置，再启动。')
body('如果 layout.json 损坏导致启动异常或图标全乱，可以先删除它，程序会尝试用 .last-good 或 .previous 恢复；两者也不可用时会重建默认布局，应用列表重新扫描。')

h2('6.4 换电脑与多份配置')
body('换电脑：在新机安装同版本程序，退出后把旧机数据目录复制到新机的同名路径，或设置 GLASSDECK_DATA 指过去再启动。图标缓存可以不带，程序会按新机的应用重新生成。')
body('想在“工作”“娱乐”两套布局之间切换，可以准备两个数据目录，用 GLASSDECK_DATA 指向不同目录后启动；切换前先退出程序，避免两个实例同时写配置。')

# 7 源码
h1('7 从源码构建（可选）')
h2('7.1 准备工具')
body('需要 .NET 8 SDK（含运行时）、Git（用于克隆仓库）、Inno Setup 6（仅打包安装包时需要）。仓库的发版脚本会在常见安装路径下自动查找 ISCC.exe，找不到时可用 -SkipInno 跳过安装包，只出 zip 和清单。')
body('本机没有安装 SDK 时，也可以只下载 Release 里的 zip 使用，普通用户不需要编译。')

h2('7.2 构建与运行')
body('克隆仓库并分别构建主程序和更新器：')
mono('git clone https://github.com/zg-qc/GlassDeck.git\ncd GlassDeck\ndotnet build src\\GlassDeck.App\\GlassDeck.App.csproj -c Release\ndotnet build src\\GlassDeck.Updater\\GlassDeck.Updater.csproj -c Release')
body('主程序输出在 src\\GlassDeck.App\\bin\\Release\\net8.0-windows\\，更新器输出在 src\\GlassDeck.Updater\\bin\\Release\\net48\\。直接运行 bin 目录里的 exe 只适合调试：那里没有打包阶段才拷入的更新器，点“检查更新”会提示缺少 GlassDeck.Updater.exe，这属于预期现象，不是故障。')

h2('7.3 打包安装包与更新清单')
body('在仓库根目录执行：')
mono('pwsh -File tools\\make-release.ps1 -Version 1.1.0')
body('脚本会把框架依赖包发布到 dist\\app，压缩成 GlassDeck-1.1.0.zip，生成 update.json 与 SHA256SUMS.txt，并调用 Inno Setup 生成 GlassDeck-Setup-1.1.0.exe。加 -SelfContained 可生成自带运行时的大包；安装目录结构发生大变化时加 -OldZip dist\\GlassDeck-旧版本.zip，脚本会生成 remove.txt 供更新器清理旧文件。')
body('升级安装包时务必使用递增的版本号，并在发布说明中写清变更；版本号解析以 update.json 的 version 字段为准，格式为数字加点的 x.y.z。')

h2('7.4 发布到你自己的仓库')
body('在 GitHub 仓库页面新建 Release，tag 用 v1.1.0，把 zip、Setup 和 update.json 三个资产上传，并勾选设为 Latest。程序默认的更新源指向 releases/latest/download，只要资产名保持一致，用户端无需任何改动即可收到更新。')
body('如果你 fork 了仓库自行发布，请把 src\\GlassDeck.App\\Models\\Settings.cs 中 UpdateSettings.Source 的默认值改成你自己的仓库地址；否则客户端仍会查到本项目的新版本，出现“更新到别人的包”的问题。')

# 8 FAQ
h1('8 常见问题')
h2('8.1 双击图标没有反应')
body('先看托盘区是否已有 GlassDeck 图标：程序是单实例运行，第二次双击只会唤起已有实例，不会新开一条 Dock。托盘也没有时，打开数据目录的 session.log 看最后几行，通常能直接看到异常原因；把最后几十行发给维护者即可定位。')
h2('8.2 图标缺失、白块或不是最新')
body('在面板“更多”菜单点“重新识别桌面应用”，或退出后删除数据目录下的 icons-cache 再启动，让程序重新提取图标。部分商店应用和绿色软件本身不提供可提取的图标，显示为通用图标属于正常现象；刚安装的软件需要刷新一次才会出现。')
h2('8.3 Dock 找不到了')
body('双击托盘图标切换显示；或右键托盘图标选“显示/隐藏 Dock”。如果 Dock 被拖到屏幕外，打开设置 → 外观 → 底部栏 → “底部栏居中”即可拉回当前屏幕中央。多显示器时，Dock 会留在它所在的屏幕上，换屏后同样用“居中”处理。')
h2('8.4 更新总是失败')
body('按表 9 逐条排查。最常见的是网络问题：GitHub 在国内访问不稳定时，下载会超时或被中断。可以先在浏览器直接打开 Releases 页，确认能访问再重试；仍不行就手动下载安装包覆盖安装。')
h2('8.5 杀毒软件报警')
body('程序没有购买代码签名证书，部分杀毒软件会对未签名的小体积 exe 给出“未知发布者”提示。核对 SHA-256 与 Release 清单一致后，可以选择信任或加入白名单；不放心时也可以按第 7 章从源码自行构建。')
h2('8.6 多显示器怎么摆放')
body('把 Dock 拖到目标屏幕边缘，松手吸附后到设置里打开“位置固定”。面板、设置窗和更新提示都会出现在其所属屏幕的中央；如果面板出现在错误的屏幕上，先用“主界面居中”把它拉回主屏，再拖到目标屏。')
h2('8.7 卸载会不会删掉我的配置')
body('卸载程序会询问“是否同时删除配置、图标缓存和日志”。选“否”则数据目录保留，重装后布局、分组和快捷键都还在；选“是”才会一并删除。数据目录不在程序安装目录下，所以直接删除程序文件夹不会带走配置。')
h2('8.8 能不能改语言或换主题')
body('当前版本界面仅简体中文，配色是固定的深色玻璃风格。可调的是背景透明度、图标大小与显示数量、Dock 位置和全局快捷键；暂不提供浅色主题和多语言切换。')

# 附录
p = doc.add_paragraph()
p.paragraph_format.first_line_indent = Pt(0)
p.paragraph_format.space_before = Pt(0)
p.add_run().add_break(WD_BREAK.PAGE)

hp = doc.add_paragraph()
hp.alignment = WD_ALIGN_PARAGRAPH.CENTER
hp.paragraph_format.first_line_indent = Pt(0)
hp.paragraph_format.space_after = Pt(10)
r = hp.add_run('附录 A  命令行参数')
r.font.size = Pt(16)
r.font.bold = True
r.font.name = 'Times New Roman'
r._element.get_or_add_rPr().get_or_add_rFonts().set(qn('w:eastAsia'), '黑体')

body('程序支持以下启动参数，供快捷方式和排障使用；普通用户通过图标启动即可，不必手动输入。')
caption('表 A.1  启动参数')
table([
    ['参数', '作用', '典型用途'],
    ['--startup', '开机自启模式：降低启动优先级并延迟约 20 秒', '由安装程序写入的启动项使用'],
    ['--panel', '启动后直接打开应用面板', '演示、快捷调试'],
    ['--settings', '启动后直接打开设置窗口', '演示、快捷调试'],
    ['--update-source <目录或 URL>', '本次运行临时覆盖更新源，不写入配置', '测试内网或私有更新源'],
    ['GLASSDECK_DATA（环境变量）', '指定数据目录', '便携使用、多套配置'],
], widths=[4.6, 7.4, 4.0], aligns=['l', 'l', 'l'])

p = doc.add_paragraph()
p.paragraph_format.first_line_indent = Pt(0)
p.add_run().add_break(WD_BREAK.PAGE)
hp = doc.add_paragraph()
hp.alignment = WD_ALIGN_PARAGRAPH.CENTER
hp.paragraph_format.first_line_indent = Pt(0)
hp.paragraph_format.space_after = Pt(10)
r = hp.add_run('附录 B  目录结构')
r.font.size = Pt(16)
r.font.bold = True
r.font.name = 'Times New Roman'
r._element.get_or_add_rPr().get_or_add_rFonts().set(qn('w:eastAsia'), '黑体')

body('安装目录与数据目录是分开的：前者随安装包替换，后者保存你的布局与设置。典型结构如下。')
mono('GlassDeck\\                     安装目录（默认 %LOCALAPPDATA%\\Programs\\GlassDeck）\n'
     '├─ GlassDeck.exe             主程序\n'
     '├─ GlassDeck.Updater.exe     独立更新器\n'
     '├─ *.dll                     运行时组件与资源\n'
     '├─ unins000.exe              卸载程序\n'
     '└─ .update-backup\\           更新过程中的临时备份，成功后自动清理\n'
     '\n'
     'D:\\GlassDeck\\userdata\\        数据目录（可用 GLASSDECK_DATA 改变）\n'
     '├─ layout.json               布局、分组、设置\n'
     '├─ layout.json.last-good     可正常加载的备份\n'
     '├─ layout.json.previous      上一版配置\n'
     '├─ session.log               运行日志\n'
     '├─ icons-cache\\              图标缓存\n'
     '├─ update\\                   更新包、解包目录、更新器副本\n'
     '└─ update-result.json        上次更新结果（读取后删除）')

p = doc.add_paragraph()
p.paragraph_format.first_line_indent = Pt(0)
p.add_run().add_break(WD_BREAK.PAGE)
hp = doc.add_paragraph()
hp.alignment = WD_ALIGN_PARAGRAPH.CENTER
hp.paragraph_format.first_line_indent = Pt(0)
hp.paragraph_format.space_after = Pt(10)
r = hp.add_run('附录 C  update.json 字段')
r.font.size = Pt(16)
r.font.bold = True
r.font.name = 'Times New Roman'
r._element.get_or_add_rPr().get_or_add_rFonts().set(qn('w:eastAsia'), '黑体')

body('update.json 是程序检查更新的唯一依据，由发版脚本生成。字段含义见表 C.1。')
caption('表 C.1  更新清单字段')
table([
    ['字段', '含义'],
    ['version', '新版本号，如 1.0.5；程序按它判断是否需要更新'],
    ['publishedAt', '发布时间，ISO 8601 格式，仅供展示与记录'],
    ['notes', '本次更新的说明文字，会显示在确认框里'],
    ['mandatory', '是否强制更新；当前版本固定为 false'],
    ['minimumVersion', '允许升级的最低版本，低于该版本的用户需先手动安装'],
    ['urls', '更新包下载地址数组，按顺序尝试，全部失败才报错'],
    ['size', '更新包字节数，下载后先核对它再校验哈希'],
    ['sha256', '更新包的 SHA-256，校验不通过则放弃安装'],
    ['files', '包内逐文件哈希，供发布方自查与人工核对'],
], widths=[4.0, 12.0], aligns=['l', 'l'])

body('手工核对时，可以用浏览器打开清单地址，确认 version、size、sha256 与下载到的文件一致；三者任一不符，都应重新下载，不要继续安装。')

doc.core_properties.title = 'GlassDeck 使用说明'
doc.core_properties.author = 'GlassDeck'
doc.core_properties.comments = '适用版本 v1.0.5'

doc.save(OUT)
print('saved', OUT, os.path.getsize(OUT))
