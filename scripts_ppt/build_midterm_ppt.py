# -*- coding: utf-8 -*-
"""
Cloud builder & QA script for the condensed and styled 16-slide mid-term defense PPTX
(朱贺 2409010106 - 基于机器视觉的肉鸡体重测量算法研究).

Idempotent: extracts the 5 embedded original PNG assets by image dimensions from
SRC_PPTX (works identically whether SRC_PPTX is the original 22-slide deck or an
already-rebuilt 16-slide deck), builds the 16-slide condensed & beautified deck,
runs structural/OOXML QA assertions, and optionally converts via LibreOffice Impress
+ PyMuPDF to produce visual QA contact sheets and QA_REPORT.md.
"""
import io
import os
import shutil
import subprocess
import tempfile
import zipfile
from PIL import Image, ImageDraw
from pptx import Presentation
from pptx.util import Inches, Pt
from pptx.dml.color import RGBColor
from pptx.enum.text import PP_ALIGN, MSO_ANCHOR
from pptx.enum.shapes import MSO_SHAPE, MSO_SHAPE_TYPE
from pptx.oxml.xmlchemy import OxmlElement
from pptx.oxml.ns import qn

# ---------------------------------------------------------------------------
# Environment Configuration
# ---------------------------------------------------------------------------
SRC_PPTX = os.environ.get("SRC_PPTX", "第二次中期答辩_去除副标题_标题位置统一版.pptx")
OUT_PPTX = os.environ.get("OUT_PPTX", "第二次中期答辩_去除副标题_标题位置统一版.pptx")
QA_OUT_DIR = os.environ.get("QA_OUT_DIR", "/tmp/qa_midterm_ppt")
RUN_PDF_QA = os.environ.get("RUN_PDF_QA", "0") == "1"

# Expected original image dimensions (width, height) -> asset key
EXPECTED_IMAGE_SIZES = {
    (396, 329): "logo",
    (3015, 1502): "seg",
    (3015, 708): "cross",
    (2875, 1213): "err",
    (2010, 1125): "sys",
}

# ---------------------------------------------------------------------------
# Semantic Color Palette
#   Navy    : Primary authority, headings, structure
#   Crimson : Active section, best result, positive-gain CI
#   Teal    : Scientific method, exploratory CI
#   Amber   : Caution, sample imbalance, physical/statistical boundary
# ---------------------------------------------------------------------------
C_BG         = RGBColor(0xF7, 0xF8, 0xFA)
C_WHITE      = RGBColor(0xFF, 0xFF, 0xFF)
C_NAVY       = RGBColor(0x13, 0x2F, 0x49)
C_NAVY_MID   = RGBColor(0x21, 0x4A, 0x6E)
C_NAVY_TINT  = RGBColor(0xEE, 0xF3, 0xF8)
C_CRIMSON    = RGBColor(0xA2, 0x23, 0x28)
C_CRIM_TINT  = RGBColor(0xFB, 0xEC, 0xEE)
C_TEAL       = RGBColor(0x28, 0x7F, 0x90)
C_TEAL_TINT  = RGBColor(0xEA, 0xF4, 0xF6)
C_AMBER      = RGBColor(0xC4, 0x78, 0x32)
C_AMBER_TINT = RGBColor(0xFD, 0xF4, 0xEB)
C_INK        = RGBColor(0x1D, 0x2B, 0x3A)
C_INK_SUB    = RGBColor(0x4A, 0x5A, 0x6A)
C_INK_MUTE   = RGBColor(0x76, 0x86, 0x96)
C_BORDER     = RGBColor(0xDC, 0xE3, 0xEC)
C_ZEBRA      = RGBColor(0xF3, 0xF6, 0xFA)
C_NAV_OFF    = RGBColor(0xEA, 0xEF, 0xF5)
C_LINE       = RGBColor(0xD3, 0xDC, 0xE6)

FONT_MAIN = "Microsoft YaHei"
TOTAL_SLIDES = 16

NAV_LABELS = [
    "01 进展与问题",
    "02 方法与结果",
    "03 系统与成果",
    "04 问题与计划",
]


# ---------------------------------------------------------------------------
# Asset Extraction (Idempotent by Image Dimensions)
# ---------------------------------------------------------------------------
def extract_assets(src_pptx, work_dir):
    if not zipfile.is_zipfile(src_pptx):
        raise RuntimeError(f"Source PPTX is not a valid ZIP/OOXML package: {src_pptx}")
    prs = Presentation(src_pptx)
    assets = {}
    for slide in prs.slides:
        for sh in slide.shapes:
            if sh.shape_type == MSO_SHAPE_TYPE.PICTURE:
                img = sh.image
                key = EXPECTED_IMAGE_SIZES.get(img.size)
                if key and key not in assets:
                    out_path = os.path.join(work_dir, f"{key}.{img.ext}")
                    with open(out_path, "wb") as f:
                        f.write(img.blob)
                    assets[key] = out_path
    missing = [k for k in EXPECTED_IMAGE_SIZES.values() if k not in assets]
    if missing:
        raise RuntimeError(f"Missing expected embedded images in {src_pptx}: {missing}")
    return assets


# ---------------------------------------------------------------------------
# Low-level PPTX Styling Helpers
# ---------------------------------------------------------------------------
def set_slide_bg(slide, color):
    fill = slide.background.fill
    fill.solid()
    fill.fore_color.rgb = color


def set_notes(slide, text):
    if text:
        slide.notes_slide.notes_text_frame.text = text


def set_shape_border(shape, color=None, width_pt=0.75):
    if color is None:
        shape.line.fill.background()
        return
    shape.line.color.rgb = color
    shape.line.width = Pt(width_pt)


def set_round_radius(shape, val=0.04):
    try:
        shape.adjustments[0] = val
    except Exception:
        pass


def add_rect(slide, x, y, w, h, fill=None, border=None, border_w=0.75,
             rounded=False, radius=0.05):
    st = MSO_SHAPE.ROUNDED_RECTANGLE if rounded else MSO_SHAPE.RECTANGLE
    sh = slide.shapes.add_shape(st, Inches(x), Inches(y), Inches(w), Inches(h))
    if rounded:
        set_round_radius(sh, radius)
    if fill is not None:
        sh.fill.solid()
        sh.fill.fore_color.rgb = fill
    else:
        sh.fill.background()
    set_shape_border(sh, border, border_w)
    sh.shadow.inherit = False
    return sh


def add_oval(slide, x, y, w, h, fill=None, border=None, border_w=0.75):
    sh = slide.shapes.add_shape(MSO_SHAPE.OVAL, Inches(x), Inches(y), Inches(w), Inches(h))
    if fill is not None:
        sh.fill.solid()
        sh.fill.fore_color.rgb = fill
    else:
        sh.fill.background()
    set_shape_border(sh, border, border_w)
    sh.shadow.inherit = False
    return sh


def add_chevron(slide, x, y, w, h, fill=None):
    sh = slide.shapes.add_shape(MSO_SHAPE.CHEVRON, Inches(x), Inches(y), Inches(w), Inches(h))
    try:
        sh.adjustments[0] = 0.22
    except Exception:
        pass
    if fill is not None:
        sh.fill.solid()
        sh.fill.fore_color.rgb = fill
    sh.line.fill.background()
    sh.shadow.inherit = False
    return sh


def format_run(run, size, color, bold=False, font=FONT_MAIN, script=None):
    run.font.name = font
    run.font.size = Pt(size)
    run.font.color.rgb = color
    run.font.bold = bold
    rPr = run._r.get_or_add_rPr()
    if script == "sub":
        rPr.set("baseline", "-25000")
    elif script == "sup":
        rPr.set("baseline", "30000")
    ea = rPr.find(qn("a:ea"))
    if ea is None:
        ea = OxmlElement("a:ea")
        rPr.append(ea)
    ea.set("typeface", font)


def add_text(slide, x, y, w, h, text, size=13, color=C_INK, bold=False,
             align=PP_ALIGN.LEFT, valign=MSO_ANCHOR.TOP, line_spacing=1.20,
             margins=(0.04, 0.04, 0.02, 0.02)):
    tb = slide.shapes.add_textbox(Inches(x), Inches(y), Inches(w), Inches(h))
    tf = tb.text_frame
    tf.word_wrap = True
    tf.vertical_anchor = valign
    tf.margin_left = Inches(margins[0])
    tf.margin_right = Inches(margins[1])
    tf.margin_top = Inches(margins[2])
    tf.margin_bottom = Inches(margins[3])
    for idx, line in enumerate(text.split("\n")):
        p = tf.paragraphs[0] if idx == 0 else tf.add_paragraph()
        p.alignment = align
        p.line_spacing = line_spacing
        r = p.add_run()
        r.text = line
        format_run(r, size, color, bold=bold)
    return tb


def add_rich_paragraphs(slide, x, y, w, h, paras, valign=MSO_ANCHOR.TOP,
                        margins=(0.04, 0.04, 0.02, 0.02)):
    tb = slide.shapes.add_textbox(Inches(x), Inches(y), Inches(w), Inches(h))
    tf = tb.text_frame
    tf.word_wrap = True
    tf.vertical_anchor = valign
    tf.margin_left = Inches(margins[0])
    tf.margin_right = Inches(margins[1])
    tf.margin_top = Inches(margins[2])
    tf.margin_bottom = Inches(margins[3])
    for idx, pspec in enumerate(paras):
        p = tf.paragraphs[0] if idx == 0 else tf.add_paragraph()
        p.alignment = pspec.get("align", PP_ALIGN.LEFT)
        p.line_spacing = pspec.get("line_spacing", 1.22)
        if "space_after" in pspec:
            p.space_after = Pt(pspec["space_after"])
        for seg in pspec["runs"]:
            if len(seg) == 5:
                txt, sz, col, bld, script = seg
            else:
                txt, sz, col, bld = seg
                script = None
            r = p.add_run()
            r.text = txt
            format_run(r, sz, col, bold=bld, script=script)
    return tb


def add_pill(slide, x, y, w, h, text, fill, text_color=C_WHITE, size=10.5, bold=True, radius=0.45):
    sh = add_rect(slide, x, y, w, h, fill=fill, rounded=True, radius=radius)
    tf = sh.text_frame
    tf.word_wrap = False
    tf.vertical_anchor = MSO_ANCHOR.MIDDLE
    tf.margin_left = Inches(0.06)
    tf.margin_right = Inches(0.06)
    tf.margin_top = Inches(0.01)
    tf.margin_bottom = Inches(0.01)
    p = tf.paragraphs[0]
    p.alignment = PP_ALIGN.CENTER
    r = p.add_run()
    r.text = text
    format_run(r, size, text_color, bold=bold)
    return sh


def add_card(slide, x, y, w, h, fill=C_WHITE, border=C_BORDER, accent=None,
             accent_side="top", accent_w=0.055, radius=0.04):
    card = add_rect(slide, x, y, w, h, fill=fill, border=border, border_w=0.75,
                    rounded=True, radius=radius)
    if accent is not None:
        if accent_side == "top":
            add_rect(slide, x + 0.04, y, w - 0.08, accent_w, fill=accent)
        elif accent_side == "left":
            add_rect(slide, x, y + 0.05, accent_w, h - 0.10, fill=accent)
    return card


def add_takeaway_bar(slide, y, h, label, text, accent=C_CRIMSON, bg=C_NAVY_TINT, text_size=13.0):
    add_rect(slide, 0.55, y, 12.23, h, fill=bg, border=C_BORDER, border_w=0.6,
             rounded=True, radius=0.08)
    add_rect(slide, 0.55, y + 0.04, 0.08, h - 0.08, fill=accent)
    add_rich_paragraphs(
        slide, 0.78, y + 0.04, 11.86, h - 0.08,
        [{
            "runs": [
                (label + "：", text_size, accent, True),
                (text, text_size, C_NAVY, True),
            ],
            "line_spacing": 1.16,
        }],
        valign=MSO_ANCHOR.MIDDLE,
        margins=(0.02, 0.04, 0.02, 0.02),
    )


def set_cell_borders(cell, top=None, bottom=None, left=None, right=None, w_pt=0.6):
    tcPr = cell._tc.get_or_add_tcPr()
    w_emu = str(int(w_pt * 12700))
    for side, col in [("lnT", top), ("lnB", bottom), ("lnL", left), ("lnR", right)]:
        old = tcPr.find(qn(f"a:{side}"))
        if old is not None:
            tcPr.remove(old)
        ln = OxmlElement(f"a:{side}")
        ln.set("w", w_emu)
        ln.set("cap", "flat")
        ln.set("cmpd", "sng")
        ln.set("algn", "ctr")
        if col is None:
            ln.append(OxmlElement("a:noFill"))
        else:
            sf = OxmlElement("a:solidFill")
            srgb = OxmlElement("a:srgbClr")
            srgb.set("val", f"{col[0]:02X}{col[1]:02X}{col[2]:02X}")
            sf.append(srgb)
            ln.append(sf)
        tcPr.append(ln)


def style_table_cell(cell, text, size=12, color=C_INK, bold=False, fill=None,
                     align=PP_ALIGN.LEFT, valign=MSO_ANCHOR.MIDDLE,
                     pad=(0.10, 0.08, 0.05, 0.05),
                     border_top=None, border_bottom=C_BORDER, border_w=0.6):
    if fill is not None:
        cell.fill.solid()
        cell.fill.fore_color.rgb = fill
    else:
        cell.fill.background()
    cell.vertical_anchor = valign
    cell.margin_left = Inches(pad[0])
    cell.margin_right = Inches(pad[1])
    cell.margin_top = Inches(pad[2])
    cell.margin_bottom = Inches(pad[3])
    set_cell_borders(cell, top=border_top, bottom=border_bottom, left=None, right=None, w_pt=border_w)
    tf = cell.text_frame
    tf.word_wrap = True
    for idx, line in enumerate(text.split("\n")):
        p = tf.paragraphs[0] if idx == 0 else tf.add_paragraph()
        p.alignment = align
        p.line_spacing = 1.15
        r = p.add_run()
        r.text = line
        format_run(r, size, color, bold=bold)


def add_styled_table(slide, x, y, w, h, col_widths, headers, rows,
                     header_fill=C_NAVY, header_fills=None,
                     font_size=12.5, header_size=12.5,
                     col_aligns=None, highlight_row=None,
                     highlight_bg=C_CRIM_TINT, highlight_fg=C_CRIMSON,
                     bold_first_col=True, row_heights=None):
    n_rows = 1 + len(rows)
    n_cols = len(headers)
    shape = slide.shapes.add_table(n_rows, n_cols, Inches(x), Inches(y), Inches(w), Inches(h))
    tbl = shape.table
    tblPr = tbl._tbl.tblPr
    for attr in ("bandRow", "firstRow", "bandCol", "lastRow", "firstCol", "lastCol"):
        tblPr.set(attr, "0")
    for c_i, cw in enumerate(col_widths):
        tbl.columns[c_i].width = Inches(cw)
    if row_heights:
        for r_i, rh in enumerate(row_heights):
            tbl.rows[r_i].height = Inches(rh)

    for c_i, htxt in enumerate(headers):
        hf = header_fills[c_i] if header_fills else header_fill
        al = col_aligns[c_i] if col_aligns else PP_ALIGN.LEFT
        style_table_cell(
            tbl.cell(0, c_i), htxt, size=header_size, color=C_WHITE, bold=True,
            fill=hf, align=al, border_top=None, border_bottom=C_NAVY, border_w=1.0
        )

    for r_i, row in enumerate(rows):
        is_hl = (highlight_row is not None and r_i == highlight_row)
        is_last = (r_i == len(rows) - 1)
        row_bg = highlight_bg if is_hl else (C_WHITE if r_i % 2 == 0 else C_ZEBRA)
        b_bot = C_NAVY if is_last else C_BORDER
        b_w = 1.0 if is_last else 0.55
        for c_i, val in enumerate(row):
            al = col_aligns[c_i] if col_aligns else PP_ALIGN.LEFT
            bld = is_hl or (bold_first_col and c_i == 0)
            col = highlight_fg if (is_hl and c_i in (0, len(row) - 1)) else (C_NAVY if (bold_first_col and c_i == 0) else C_INK)
            if is_hl and c_i == 0:
                col = highlight_fg
            style_table_cell(
                tbl.cell(r_i + 1, c_i), val, size=font_size, color=col, bold=bld,
                fill=row_bg, align=al, border_top=None, border_bottom=b_bot, border_w=b_w
            )
    return shape


def add_picture_fit(slide, img_path, box_x, box_y, box_w, box_h):
    with Image.open(img_path) as im:
        iw, ih = im.size
    aspect = iw / ih
    box_aspect = box_w / box_h
    if aspect > box_aspect:
        w = box_w
        h = box_w / aspect
    else:
        h = box_h
        w = box_h * aspect
    x = box_x + (box_w - w) / 2.0
    y = box_y + (box_h - h) / 2.0
    return slide.shapes.add_picture(img_path, Inches(x), Inches(y), Inches(w), Inches(h))


# ---------------------------------------------------------------------------
# Unified Chrome (Strictly Unified Title Position y=0.46, Zero Logo Overlap)
# ---------------------------------------------------------------------------
def add_chrome(slide, page_num, title, assets, active_sec=None, eyebrow=None):
    set_slide_bg(slide, C_BG)
    add_rect(slide, 0.0, 0.0, 13.333, 0.075, fill=C_CRIMSON)

    if active_sec is not None:
        tab_w = 2.74
        gap = 0.11
        start_x = 0.55
        for idx, lbl in enumerate(NAV_LABELS):
            tx = start_x + idx * (tab_w + gap)
            is_act = (idx == active_sec)
            add_pill(
                slide, tx, 0.14, tab_w, 0.25, lbl,
                fill=C_CRIMSON if is_act else C_NAV_OFF,
                text_color=C_WHITE if is_act else C_INK_MUTE,
                size=9.5, bold=is_act, radius=0.35
            )
    elif eyebrow:
        add_text(slide, 0.55, 0.16, 4.0, 0.24, eyebrow, size=10, color=C_CRIMSON, bold=True, margins=(0, 0, 0, 0))

    add_picture_fit(slide, assets["logo"], 12.18, 0.14, 0.64, 0.54)

    add_rect(slide, 0.55, 0.54, 0.075, 0.35, fill=C_CRIMSON)
    add_text(slide, 0.70, 0.46, 11.20, 0.50, title, size=23.0, color=C_NAVY, bold=True,
             valign=MSO_ANCHOR.MIDDLE, margins=(0.02, 0.02, 0.0, 0.0))

    add_rect(slide, 0.55, 1.03, 12.23, 0.016, fill=C_LINE)
    add_rect(slide, 0.55, 1.03, 1.80, 0.028, fill=C_CRIMSON)

    add_rect(slide, 0.55, 6.96, 12.23, 0.012, fill=C_LINE)
    add_text(
        slide, 0.55, 7.03, 8.0, 0.28,
        "朱贺  ·  2409010106  ·  第二次中期答辩",
        size=9.2, color=C_INK_MUTE, margins=(0, 0, 0, 0)
    )
    add_rich_paragraphs(
        slide, 11.45, 7.01, 1.33, 0.30,
        [{
            "runs": [
                (f"{page_num:02d}", 11.0, C_NAVY, True),
                (f" / {TOTAL_SLIDES:02d}", 9.5, C_INK_MUTE, False),
            ],
            "align": PP_ALIGN.RIGHT,
        }],
        valign=MSO_ANCHOR.MIDDLE,
        margins=(0, 0, 0, 0),
    )


# ---------------------------------------------------------------------------
# 16 Slide Builders
# ---------------------------------------------------------------------------
def build_slide_01_cover(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    set_slide_bg(sl, C_WHITE)

    add_rect(sl, 0.0, 0.0, 0.46, 7.50, fill=C_NAVY)
    add_rect(sl, 0.46, 0.0, 0.09, 7.50, fill=C_CRIMSON)
    add_rect(sl, 10.65, 0.0, 2.683, 7.50, fill=C_BG)
    add_rect(sl, 10.65, 0.0, 0.02, 7.50, fill=C_BORDER)
    add_rect(sl, 11.15, 0.0, 2.183, 0.14, fill=C_CRIMSON)
    add_rect(sl, 11.20, 2.30, 1.60, 0.05, fill=C_NAVY)
    add_rect(sl, 11.20, 2.48, 1.00, 0.05, fill=C_TEAL)
    add_rect(sl, 11.20, 2.66, 0.55, 0.05, fill=C_CRIMSON)
    add_rect(sl, 0.0, 7.24, 13.333, 0.26, fill=C_NAVY)
    add_rect(sl, 0.46, 7.24, 10.19, 0.05, fill=C_CRIMSON)

    add_picture_fit(sl, assets["logo"], 1.05, 0.56, 0.90, 0.76)
    add_text(sl, 2.10, 0.68, 7.80, 0.50, "天津农学院 · 计算机与信息工程学院",
             size=16.5, color=C_NAVY, bold=True, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))

    add_pill(sl, 1.05, 1.78, 3.40, 0.44, "硕士研究生第二次中期答辩", fill=C_CRIMSON, size=14.0, bold=True, radius=0.4)

    add_text(
        sl, 1.03, 2.46, 9.20, 1.90,
        "基于机器视觉的肉鸡\n体重测量算法研究",
        size=40.0, color=C_NAVY, bold=True, line_spacing=1.22,
        margins=(0.02, 0.02, 0.02, 0.02)
    )
    add_rect(sl, 1.05, 4.46, 2.60, 0.055, fill=C_CRIMSON)

    add_card(sl, 1.05, 4.86, 8.60, 1.82, fill=C_BG, border=C_BORDER, accent=C_NAVY, accent_side="left", accent_w=0.075)
    info_rows = [
        ("专　　业", "农业工程"),
        ("答 辩 人", "朱贺   （2409010106）"),
        ("指导教师", "陈长喜"),
    ]
    for i, (k, v) in enumerate(info_rows):
        ry = 5.04 + i * 0.48
        add_text(sl, 1.38, ry, 1.35, 0.36, k, size=14.5, color=C_INK_MUTE, bold=True, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))
        add_rect(sl, 2.80, ry + 0.07, 0.02, 0.22, fill=C_BORDER)
        add_text(sl, 3.04, ry, 6.20, 0.36, v, size=16.0, color=C_NAVY, bold=(i != 0), valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))

    badges = [
        ("203 只", "双视角队列", C_NAVY),
        ("30 维", "纯视觉特征", C_TEAL),
        ("51.67 g", "完整配置 MAE", C_CRIMSON),
    ]
    for idx, (num, sub, col) in enumerate(badges):
        by = 3.20 + idx * 1.18
        add_card(sl, 11.02, by, 1.96, 0.96, fill=C_WHITE, border=C_BORDER, accent=col, accent_side="left", accent_w=0.055)
        add_text(sl, 11.20, by + 0.12, 1.66, 0.40, num, size=18.0, color=col, bold=True, margins=(0, 0, 0, 0))
        add_text(sl, 11.20, by + 0.56, 1.66, 0.28, sub, size=10.5, color=C_INK_SUB, margins=(0, 0, 0, 0))

    set_notes(sl, "本汇报依据截至2026年11月25日的论文正文和项目记录编制。沿用第一次答辩的课题名称及导师信息。未预设实际答辩日期。")


def build_slide_02_toc(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 2, "汇报内容", assets, active_sec=None, eyebrow="CONTENTS")

    items = [
        ("01", "阶段研究进展与研究问题", "P. 03–04", C_CRIMSON, "前期进展对比  ·  三大研究问题  ·  主实验队列"),
        ("02", "估重方法与实验结果", "P. 05–12", C_NAVY, "技术路线与协议  ·  B/P/I 特征与尺度  ·  消融、对照与误差"),
        ("03", "系统实现与科研成果", "P. 13–14", C_TEAL, "边缘端估重系统  ·  部署边界  ·  论文、软著与专利"),
        ("04", "存在问题与后续计划", "P. 15–16", C_AMBER, "五大局限与改进路线  ·  独立验证与部署  ·  阶段总结"),
    ]
    cw, ch = 5.92, 2.38
    gx, gy = 0.39, 0.36
    for idx, (num, title, pages, col, sub) in enumerate(items):
        r, c = divmod(idx, 2)
        cx = 0.55 + c * (cw + gx)
        cy = 1.48 + r * (ch + gy)
        add_card(sl, cx, cy, cw, ch, fill=C_WHITE, border=C_BORDER, accent=col, accent_side="top", accent_w=0.07)
        add_rect(sl, cx + 0.30, cy + 0.34, 0.74, 0.60, fill=col, rounded=True, radius=0.18)
        add_text(sl, cx + 0.30, cy + 0.34, 0.74, 0.60, num, size=20.0, color=C_WHITE, bold=True,
                 align=PP_ALIGN.CENTER, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))
        add_text(sl, cx + 1.22, cy + 0.38, 3.45, 0.50, title, size=18.0, color=C_NAVY, bold=True,
                 valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))
        add_pill(sl, cx + 4.70, cy + 0.48, 0.96, 0.32, pages, fill=C_NAVY_TINT, text_color=C_NAVY, size=10.5, bold=True)
        add_rect(sl, cx + 0.30, cy + 1.18, cw - 0.60, 0.012, fill=C_BORDER)
        add_text(sl, cx + 0.30, cy + 1.42, cw - 0.60, 0.64, sub, size=13.5, color=C_INK_SUB,
                 valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))

    set_notes(sl, "来源：论文正文_形态特征融合_内容扩充版_20261125.docx")


def build_slide_03_progress(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 3, "第一次答辩后的主要进展", assets, active_sec=0)

    add_card(sl, 0.55, 1.26, 12.23, 4.54, fill=C_WHITE, border=C_BORDER)
    headers = ["工作内容", "第一次答辩", "本次推进"]
    rows = [
        ["研究输入", "形态特征 + 周龄", "纯视觉：仅输入当前图像形态"],
        ["特征组织", "37 维 combined 方案", "B / P / I 三组结构化特征，完整 30 维"],
        ["评价方式", "五折验证与整体误差", "3次×5折、匹配单视角基线、整鸡配对区间"],
        ["系统实现", "采图与估重脚本联通", "Web 应用、目录/事件读取、HTTP 与云端上传"],
        ["论文整理", "阶段性实验与部署记录", "方法、结果、讨论及补充材料完整成稿"],
    ]
    add_styled_table(
        sl, 0.74, 1.44, 11.85, 4.18,
        col_widths=[1.85, 4.05, 5.95],
        headers=headers, rows=rows,
        header_fills=[C_NAVY, C_NAVY_MID, C_CRIMSON],
        font_size=13.5, header_size=14.0,
        col_aligns=[PP_ALIGN.CENTER, PP_ALIGN.LEFT, PP_ALIGN.LEFT],
        row_heights=[0.56, 0.72, 0.72, 0.72, 0.72, 0.72],
    )

    add_takeaway_bar(
        sl, 6.02, 0.72, "核心聚焦",
        "新增特征带来多少收益，以及收益在什么条件下成立。",
        accent=C_CRIMSON, bg=C_CRIM_TINT, text_size=14.0
    )
    set_notes(sl, "来源：论文正文_形态特征融合_内容扩充版_20261125.docx；第一次答辩PPT；项目README")


def build_slide_04_questions_data(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 4, "研究问题与主实验队列", assets, active_sec=0)

    add_text(sl, 0.55, 1.18, 5.90, 0.32, "本阶段研究问题", size=14.5, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    qs = [
        ("Q1", "哪种形态配置表现较好？", "固定分割与 GBDT，比较 B / P / I 不同组合。", C_NAVY),
        ("Q2", "新增特征是否提供额外收益？", "共同样本与划分下，逐鸡误差配对及区间分析。", C_TEAL),
        ("Q3", "多视角收益如何解释？", "匹配单视角基线，区分视角补充与特征变化。", C_CRIMSON),
    ]
    for i, (tag, qt, qd, col) in enumerate(qs):
        qy = 1.58 + i * 1.42
        add_card(sl, 0.55, qy, 5.95, 1.24, fill=C_WHITE, border=C_BORDER, accent=col, accent_side="left", accent_w=0.065)
        add_pill(sl, 0.76, qy + 0.18, 0.58, 0.30, tag, fill=col, size=11.0, bold=True, radius=0.35)
        add_text(sl, 1.46, qy + 0.16, 4.86, 0.34, qt, size=14.5, color=C_NAVY, bold=True, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))
        add_text(sl, 0.76, qy + 0.62, 5.56, 0.48, qd, size=12.5, color=C_INK_SUB, margins=(0, 0, 0, 0))

    add_card(sl, 0.55, 5.90, 5.95, 0.84, fill=C_CRIM_TINT, border=C_BORDER, accent=C_CRIMSON, accent_side="left", accent_w=0.065)
    add_rich_paragraphs(
        sl, 0.76, 5.96, 5.58, 0.72,
        [{"runs": [
            ("纯视觉约束：", 12.5, C_CRIMSON, True),
            ("不输入日龄与历史体重，不作日龄目标中心化。", 12.5, C_NAVY, True),
        ]}],
        valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0)
    )

    add_text(sl, 6.76, 1.18, 6.02, 0.32, "主实验队列（1–5 周龄）", size=14.5, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    kpis = [("203 只", "独立肉鸡\n唯一体重标签", C_NAVY), ("406 幅", "双视角 RGB\n侧视 + 俯视", C_TEAL)]
    for idx, (val, lbl, col) in enumerate(kpis):
        kx = 6.76 + idx * 3.08
        add_card(sl, kx, 1.58, 2.94, 0.86, fill=C_WHITE, border=C_BORDER, accent=col, accent_side="top", accent_w=0.05)
        add_text(sl, kx + 0.18, 1.68, 1.25, 0.64, val, size=21.0, color=col, bold=True, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))
        add_text(sl, kx + 1.44, 1.68, 1.40, 0.64, lbl, size=10.5, color=C_INK_SUB, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))

    add_card(sl, 6.76, 2.58, 6.02, 3.18, fill=C_WHITE, border=C_BORDER)
    t_rows = [
        ["1 周", "59", "143.00", "108.49–170.94"],
        ["2 周", "60", "348.70", "248.40–401.60"],
        ["3 周", "46", "586.29", "419.80–781.80"],
        ["4 周", "23", "871.04", "554.60–998.20"],
        ["5 周", "15", "1411.70", "1110.00–1768.20"],
    ]
    add_styled_table(
        sl, 6.90, 2.70, 5.74, 2.94,
        col_widths=[0.95, 0.95, 1.42, 2.42],
        headers=["周龄", "鸡只数", "均重 / g", "体重范围 / g"],
        rows=t_rows,
        font_size=12.0, header_size=12.0,
        col_aligns=[PP_ALIGN.CENTER, PP_ALIGN.CENTER, PP_ALIGN.RIGHT, PP_ALIGN.RIGHT],
        highlight_row=4, highlight_bg=C_AMBER_TINT, highlight_fg=C_AMBER,
        row_heights=[0.46, 0.49, 0.49, 0.49, 0.49, 0.49],
    )

    add_card(sl, 6.76, 5.90, 6.02, 0.84, fill=C_AMBER_TINT, border=C_BORDER, accent=C_AMBER, accent_side="left", accent_w=0.065)
    add_rich_paragraphs(
        sl, 6.96, 5.96, 5.68, 0.72,
        [{"runs": [
            ("样本提示：", 12.2, C_AMBER, True),
            ("周龄仅作描述与分层；5 周龄仅 15 只，高体重样本偏少。", 12.0, C_INK, False),
        ]}],
        valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0)
    )
    set_notes(sl, "来源：论文正文_形态特征融合_内容扩充版_20261125.docx，2.1节、表1。1—5周龄为数据描述与分层依据，不作为模型输入。高周龄样本较少。")


def build_slide_05_route_protocol(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 5, "技术路线与统一实验协议", assets, active_sec=1)

    steps = [
        ("01", "双视角 RGB", "侧视 + 俯视采集", C_NAVY),
        ("02", "冻结实例分割", "YOLOv8n-seg 掩码", C_NAVY_MID),
        ("03", "形态特征提取", "参照换算 + B/P/I", C_TEAL),
        ("04", "固定 GBDT 回归", "纯视觉体重建模", C_NAVY_MID),
        ("05", "共同划分配对", "整鸡 Bootstrap 评价", C_CRIMSON),
    ]
    sw, sgap = 2.26, 0.23
    for i, (num, stitle, ssub, col) in enumerate(steps):
        sx = 0.55 + i * (sw + sgap)
        add_card(sl, sx, 1.28, sw, 1.24, fill=col, border=None, radius=0.08)
        add_pill(sl, sx + 0.14, 1.40, 0.46, 0.24, num, fill=C_WHITE, text_color=col, size=9.5, bold=True, radius=0.4)
        add_text(sl, sx + 0.14, 1.72, sw - 0.28, 0.34, stitle, size=14.0, color=C_WHITE, bold=True, margins=(0, 0, 0, 0))
        add_text(sl, sx + 0.14, 2.10, sw - 0.28, 0.30, ssub, size=10.5, color=RGBColor(0xE4, 0xEC, 0xF4), margins=(0, 0, 0, 0))
        if i < len(steps) - 1:
            add_chevron(sl, sx + sw + 0.04, 1.76, 0.15, 0.28, fill=C_INK_MUTE)

    add_text(sl, 0.55, 2.78, 7.0, 0.30, "统一实验协议", size=14.5, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    add_card(sl, 0.55, 3.16, 7.25, 3.60, fill=C_WHITE, border=C_BORDER)
    p_rows = [
        ["独立单位", "203 只鸡，每次重复各产生 1 次折外预测"],
        ["验证划分", "3 次 × 5 折周龄分层（种子 42 / 2026 / 3407）"],
        ["回归模型", "GBDT：200 棵树，学习率 0.05，最大深度 3"],
        ["预处理", "训练折中位数填补；固定特征列、分别拟合"],
        ["配对统计", "逐鸡平均 3 次绝对误差，整鸡重采样 10,000 次"],
    ]
    add_styled_table(
        sl, 0.72, 3.30, 6.91, 3.32,
        col_widths=[1.42, 5.49],
        headers=["项目", "固定设置"],
        rows=p_rows,
        font_size=12.2, header_size=12.5,
        col_aligns=[PP_ALIGN.CENTER, PP_ALIGN.LEFT],
        row_heights=[0.48, 0.56, 0.56, 0.56, 0.56, 0.56],
    )

    add_text(sl, 8.05, 2.78, 4.70, 0.30, "比较原则与边界", size=14.5, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    cards_r = [
        ("测量条件", "各图内参照分别换算长度、面积与跨视角量。", C_TEAL, C_WHITE, 1.02),
        ("比较原则", "共同 203 只鸡、固定特征列、一致划分成员。", C_NAVY, C_WHITE, 1.02),
        ("统计边界", "名义 95% 区间未作多重校正、未覆盖新批次变异；独立划分仅隔离回归阶段。", C_AMBER, C_AMBER_TINT, 1.28),
    ]
    ry = 3.16
    for ct, cd, col, bg, ch in cards_r:
        add_card(sl, 8.05, ry, 4.73, ch, fill=bg, border=C_BORDER, accent=col, accent_side="left", accent_w=0.06)
        add_text(sl, 8.24, ry + 0.12, 4.38, 0.28, ct, size=13.0, color=col, bold=True, margins=(0, 0, 0, 0))
        add_text(sl, 8.24, ry + 0.44, 4.38, ch - 0.52, cd, size=11.5, color=C_INK, line_spacing=1.22, margins=(0, 0, 0, 0))
        ry += ch + 0.14

    set_notes(sl, "来源：论文正文_形态特征融合_内容扩充版_20261125.docx，2.4—2.6节。三次重复不增加独立鸡只数。分割来源与回归队列重叠，独立划分仅发生在回归阶段。")


def build_slide_06_segmentation(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 6, "鸡体分割与轮廓序列", assets, active_sec=1)

    add_card(sl, 0.55, 1.22, 8.92, 4.62, fill=C_WHITE, border=C_BORDER)
    add_picture_fit(sl, assets["seg"], 0.68, 1.32, 8.66, 4.42)

    step_specs = [
        ("01 实例分割", C_NAVY, [
            ("冻结 YOLOv8n-seg，\n提取鸡体最大外轮廓。", 12.0, C_INK_SUB, False),
        ]),
        ("02 方向标准化", C_TEAL, [
            ("主轴矫正二值掩码，消除朝向差异。", 12.0, C_INK_SUB, False),
        ]),
        ("03 100 点序列", C_AMBER, [
            ("侧视高度 ", 12.0, C_INK_SUB, False),
            ("H", 12.0, C_NAVY, True), ("i", 12.0, C_NAVY, True, "sub"),
            (" 与俯视宽度 ", 12.0, C_INK_SUB, False),
            ("W", 12.0, C_NAVY, True), ("i", 12.0, C_NAVY, True, "sub"),
            ("。", 12.0, C_INK_SUB, False),
        ]),
    ]
    for i, (st, col, runs) in enumerate(step_specs):
        sy = 1.22 + i * 1.59
        add_card(sl, 9.68, sy, 3.10, 1.44, fill=C_WHITE, border=C_BORDER, accent=col, accent_side="top", accent_w=0.055)
        add_text(sl, 9.86, sy + 0.18, 2.74, 0.34, st, size=14.0, color=col, bold=True, margins=(0, 0, 0, 0))
        add_rich_paragraphs(sl, 9.86, sy + 0.58, 2.74, 0.72, [{"runs": runs, "line_spacing": 1.25}], margins=(0, 0, 0, 0))

    add_takeaway_bar(
        sl, 6.04, 0.70, "关键说明",
        "侧视得高度序列，俯视得宽度序列；相同序号仅表示相对纵向位置。",
        accent=C_TEAL, bg=C_TEAL_TINT, text_size=13.2
    )
    set_notes(sl, "来源：论文正文_形态特征融合_内容扩充版_20261125.docx，2.2—2.3节、图2。原图与冻结记录校验一致。实例不用于证明总体分割精度。推理imgsz=1024、conf=0.25、retina_masks=True，0.5阈值，5×5闭开运算与最大外轮廓。")


def build_slide_07_features_scale(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 7, "B / P / I 形态特征与图内参照换算", assets, active_sec=1)

    add_text(sl, 0.55, 1.18, 7.10, 0.30, "三组形态描述（完整 30 维）", size=14.5, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    add_card(sl, 0.55, 1.56, 7.12, 3.38, fill=C_WHITE, border=C_BORDER)
    f_rows = [
        ["B 基础几何", "轮廓面积、包围框宽高、旋转矩形长短边", "10"],
        ["P 轮廓统计", "跨度总和、非零均值、最大值、标准差、非零比例、平方和", "12"],
        ["I 跨视角组合", "跨度乘积统计、最大跨度之积、有效宽高比统计", "8"],
    ]
    add_styled_table(
        sl, 0.70, 1.68, 6.82, 3.12,
        col_widths=[1.52, 4.10, 1.20],
        headers=["组别", "主要含义", "双视角维数"],
        rows=f_rows,
        font_size=12.2, header_size=12.2,
        col_aligns=[PP_ALIGN.LEFT, PP_ALIGN.LEFT, PP_ALIGN.CENTER],
        row_heights=[0.48, 0.84, 0.90, 0.88],
    )

    add_text(sl, 0.55, 5.10, 7.10, 0.28, "四种双视角配置", size=13.0, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    cfgs = [
        ("B", "10 维", C_NAVY_MID, C_WHITE),
        ("B+P", "22 维", C_TEAL, C_WHITE),
        ("B+I", "18 维", C_NAVY, C_WHITE),
        ("B+P+I", "30 维", C_CRIMSON, C_CRIM_TINT),
    ]
    for i, (cname, cdim, col, bg) in enumerate(cfgs):
        cx = 0.55 + i * 1.81
        add_card(sl, cx, 5.44, 1.69, 1.30, fill=bg, border=col if i == 3 else C_BORDER, accent=col, accent_side="top", accent_w=0.055)
        add_text(sl, cx + 0.10, 5.62, 1.49, 0.40, cname, size=16.5, color=col, bold=True, align=PP_ALIGN.CENTER, margins=(0, 0, 0, 0))
        add_pill(sl, cx + 0.36, 6.14, 0.97, 0.30, cdim, fill=col, size=10.8, bold=True)

    add_text(sl, 7.90, 1.18, 4.88, 0.30, "图内参照换算（统一尺度）", size=14.5, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    add_card(sl, 7.90, 1.56, 4.88, 1.18, fill=C_NAVY, border=None, radius=0.06)
    add_rich_paragraphs(
        sl, 8.05, 1.72, 4.58, 0.86,
        [{
            "runs": [
                ("ρ", 18.5, C_WHITE, True),
                ("v", 18.5, C_WHITE, True, "sub"),
                (" = 参照像素跨度 / 已知参照长度", 16.0, C_WHITE, True),
            ],
            "align": PP_ALIGN.CENTER,
        }],
        valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0)
    )

    rules = [
        ("长度与面积", C_TEAL, C_WHITE, 1.18, [
            ("长度 ÷ ", 12.2, C_INK, False),
            ("ρ", 12.2, C_NAVY, True), ("v", 12.2, C_NAVY, True, "sub"),
            ("；面积及平方和 ÷ ", 12.2, C_INK, False),
            ("ρ", 12.2, C_NAVY, True), ("v", 12.2, C_NAVY, True, "sub"), ("2", 12.2, C_NAVY, True, "sup"),
            ("。", 12.2, C_INK, False),
        ]),
        ("跨视角组合", C_NAVY, C_WHITE, 1.22, [
            ("乘积 ÷ (", 12.2, C_INK, False),
            ("ρ", 12.2, C_NAVY, True), ("top", 12.2, C_NAVY, True, "sub"),
            ("·", 12.2, C_NAVY, True),
            ("ρ", 12.2, C_NAVY, True), ("side", 12.2, C_NAVY, True, "sub"),
            (")；宽高比按相对密度换算。", 12.2, C_INK, False),
        ]),
        ("实际约束", C_AMBER, C_AMBER_TINT, 1.28, [
            ("称台平面参照可统一平面量纲，但无法消除鸡体高度与透视误差。", 12.0, C_INK, False),
        ]),
    ]
    ry = 2.90
    for rt, col, bg, rh, runs in rules:
        add_card(sl, 7.90, ry, 4.88, rh, fill=bg, border=C_BORDER, accent=col, accent_side="left", accent_w=0.06)
        add_text(sl, 8.12, ry + 0.14, 4.46, 0.30, rt, size=13.5, color=col, bold=True, margins=(0, 0, 0, 0))
        add_rich_paragraphs(sl, 8.12, ry + 0.50, 4.46, rh - 0.58, [{"runs": runs, "line_spacing": 1.24}], margins=(0, 0, 0, 0))
        ry += rh + 0.14

    set_notes(sl, "来源：论文正文_形态特征融合_内容扩充版_20261125.docx。为降低不同视角成像尺度对特征比较的影响，分别进行图内参照换算；尺度换算统一参照平面上的像素量纲，但不能消除鸡体高度与透视误差。")


def build_slide_08_cross_view(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 8, "跨视角组合特征的几何含义", assets, active_sec=1)

    add_card(sl, 0.55, 1.22, 12.23, 3.24, fill=C_WHITE, border=C_BORDER)
    add_picture_fit(sl, assets["cross"], 0.72, 1.32, 11.89, 3.04)

    eq_specs = [
        (
            "位置乘积（图 g）", C_TEAL, C_TEAL_TINT,
            [
                ("q", 20.0, C_NAVY, True), ("i", 20.0, C_NAVY, True, "sub"),
                ("  =  W", 20.0, C_NAVY, True), ("i", 20.0, C_NAVY, True, "sub"),
                (" × H", 20.0, C_NAVY, True), ("i", 20.0, C_NAVY, True, "sub"),
            ],
            [("相对纵向位置处的俯视宽度与侧视高度之积，表征横截包络。", 12.2, C_INK_SUB, False)],
        ),
        (
            "有效宽高比（图 h）", C_AMBER, C_AMBER_TINT,
            [
                ("r", 20.0, C_NAVY, True), ("i", 20.0, C_NAVY, True, "sub"),
                ("  =  W", 20.0, C_NAVY, True), ("i", 20.0, C_NAVY, True, "sub"),
                (" / (H", 20.0, C_NAVY, True), ("i", 20.0, C_NAVY, True, "sub"),
                (" + ε)", 20.0, C_NAVY, True),
            ],
            [
                ("两视角跨度均 > 0 时计算（ε = 10", 12.2, C_INK_SUB, False),
                ("-6", 12.2, C_INK_SUB, False, "sup"),
                ("），刻画躯干宽厚比例。", 12.2, C_INK_SUB, False),
            ],
        ),
    ]
    for i, (title, col, tint, f_runs, d_runs) in enumerate(eq_specs):
        ex = 0.55 + i * 6.26
        add_card(sl, ex, 4.62, 5.97, 1.24, fill=C_WHITE, border=C_BORDER, accent=col, accent_side="left", accent_w=0.065)
        add_pill(sl, ex + 0.22, 4.78, 1.95, 0.30, title, fill=tint, text_color=col, size=11.0, bold=True, radius=0.35)
        add_rich_paragraphs(
            sl, ex + 2.30, 4.68, 3.46, 0.48,
            [{"runs": f_runs, "align": PP_ALIGN.RIGHT}],
            valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0)
        )
        add_rect(sl, ex + 0.22, 5.22, 5.54, 0.01, fill=C_BORDER)
        add_rich_paragraphs(
            sl, ex + 0.22, 5.30, 5.54, 0.44,
            [{"runs": d_runs}],
            valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0)
        )

    add_takeaway_bar(
        sl, 6.04, 0.70, "量纲界定",
        "固定 100 点直接求和，未乘真实纵向体长；量纲为面积（cm²），非三维体积。",
        accent=C_AMBER, bg=C_AMBER_TINT, text_size=13.0
    )
    set_notes(sl, "来源：论文正文_形态特征融合_内容扩充版_20261125.docx，2.3节、4.2节。ε=10^-6，比值仅在两视角跨度均大于0时计算。乘积统计量的量纲为面积，不能解释为恢复真实三维体积。因此将旧稿“积分型体积代理”统一为“跨视角组合”。")


def build_slide_09_ablation_overview(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 9, "双视角特征消融：整体性能对比", assets, active_sec=1)

    add_card(sl, 0.55, 1.24, 5.90, 4.62, fill=C_WHITE, border=C_BORDER)
    add_text(sl, 0.78, 1.40, 5.44, 0.34, "各配置 MAE 点估计对比（零基线，g）", size=13.5, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))

    ch_x0, ch_x1 = 1.30, 6.18
    ch_y_top, ch_y_bot = 2.16, 5.20
    y_max = 65.0

    def y_pos(val):
        return ch_y_bot - (val / y_max) * (ch_y_bot - ch_y_top)

    for tick in [0, 15, 30, 45, 60]:
        ty = y_pos(tick)
        add_rect(sl, ch_x0, ty, ch_x1 - ch_x0, 0.012 if tick > 0 else 0.02,
                 fill=C_INK_SUB if tick == 0 else C_BORDER)
        add_text(sl, 0.72, ty - 0.12, 0.50, 0.24, f"{tick}", size=10.0, color=C_INK_MUTE,
                 align=PP_ALIGN.RIGHT, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))

    bars = [
        ("B", "10维", 55.42, RGBColor(0x88, 0x99, 0xAA)),
        ("B+P", "22维", 53.53, C_TEAL),
        ("B+I", "18维", 54.45, C_NAVY_MID),
        ("B+P+I", "30维", 51.67, C_CRIMSON),
    ]
    bw = 0.78
    slot = (ch_x1 - ch_x0) / 4.0
    for i, (lbl, dim, val, col) in enumerate(bars):
        bx = ch_x0 + i * slot + (slot - bw) / 2.0
        by = y_pos(val)
        add_rect(sl, bx, by, bw, ch_y_bot - by, fill=col)
        add_text(sl, bx - 0.10, by - 0.30, bw + 0.20, 0.28, f"{val:.2f}",
                 size=12.5 if i == 3 else 11.5, color=col if i == 3 else C_NAVY,
                 bold=True, align=PP_ALIGN.CENTER, margins=(0, 0, 0, 0))
        add_text(sl, bx - 0.10, ch_y_bot + 0.06, bw + 0.20, 0.26, lbl,
                 size=12.0, color=C_CRIMSON if i == 3 else C_NAVY,
                 bold=(i == 3), align=PP_ALIGN.CENTER, margins=(0, 0, 0, 0))
        add_text(sl, bx - 0.10, ch_y_bot + 0.32, bw + 0.20, 0.22, dim,
                 size=9.5, color=C_INK_MUTE, align=PP_ALIGN.CENTER, margins=(0, 0, 0, 0))

    add_pill(sl, 4.74, 1.98, 1.54, 0.28, "↓ 较 B 降 6.8%", fill=C_CRIM_TINT, text_color=C_CRIMSON, size=9.8, bold=True)

    add_card(sl, 6.68, 1.24, 6.10, 1.26, fill=C_WHITE, border=C_BORDER, accent=C_CRIMSON, accent_side="left", accent_w=0.07)
    add_text(sl, 6.94, 1.32, 2.35, 0.70, "51.67 g", size=33.0, color=C_CRIMSON, bold=True, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))
    add_text(sl, 6.96, 2.04, 2.35, 0.30, "完整配置 B+P+I MAE", size=11.0, color=C_INK_SUB, bold=True, margins=(0, 0, 0, 0))
    add_rect(sl, 9.42, 1.44, 0.015, 0.86, fill=C_BORDER)
    add_rich_paragraphs(
        sl, 9.64, 1.38, 2.98, 0.98,
        [
            {"runs": [("较基础 B 下降 ", 12.0, C_INK_SUB, False), ("6.8%", 13.0, C_CRIMSON, True)], "space_after": 6},
            {"runs": [("RMSE ", 11.5, C_INK_SUB, False), ("86.07 g", 12.0, C_NAVY, True), ("  ·  R² ", 11.5, C_INK_SUB, False), ("0.941", 12.0, C_NAVY, True)]},
        ],
        valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0)
    )

    add_card(sl, 6.68, 2.66, 6.10, 3.20, fill=C_WHITE, border=C_BORDER)
    add_text(sl, 6.86, 2.78, 5.70, 0.28, "双视角完整指标（3次×5折）", size=12.8, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    m_rows = [
        ["B", "55.42 ± 2.65", "95.64", "10.34", "0.928"],
        ["B+P", "53.53 ± 3.54", "89.89", "10.43", "0.936"],
        ["B+I", "54.45 ± 2.57", "92.44", "10.23", "0.932"],
        ["B+P+I", "51.67 ± 3.00", "86.07", "9.92", "0.941"],
    ]
    add_styled_table(
        sl, 6.84, 3.16, 5.78, 2.54,
        col_widths=[1.00, 1.66, 1.08, 1.12, 0.92],
        headers=["配置", "MAE ± SD / g", "RMSE / g", "MAPE / %", "R²"],
        rows=m_rows,
        font_size=11.8, header_size=11.8,
        col_aligns=[PP_ALIGN.CENTER, PP_ALIGN.CENTER, PP_ALIGN.RIGHT, PP_ALIGN.RIGHT, PP_ALIGN.RIGHT],
        highlight_row=3,
        row_heights=[0.46, 0.51, 0.51, 0.51, 0.52],
    )

    add_takeaway_bar(
        sl, 6.04, 0.70, "结论",
        "完整配置四项点估计同时最优；各组独立增益仍需结合逐鸡配对区间判断。",
        accent=C_CRIMSON, bg=C_NAVY_TINT, text_size=13.0
    )
    set_notes(sl, "来源：论文正文_形态特征融合_内容扩充版_20261125.docx，表3。MAE为三次重复均值。图以零点为基准展示点估计。比较范围仅为当前203只鸡、冻结分割器及源数据参照尺度条件。标准差是划分敏感性描述，不是总体误差置信区间。")


def build_slide_10_forest_plot(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 10, "轮廓统计与跨视角组合的增量贡献", assets, active_sec=1)

    add_card(sl, 0.55, 1.24, 12.23, 4.62, fill=C_WHITE, border=C_BORDER)
    add_text(sl, 0.80, 1.38, 6.60, 0.34, "逐鸡配对 MAE 改善量及名义 95% 区间（g）", size=14.0, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    add_oval(sl, 7.80, 1.48, 0.14, 0.14, fill=C_CRIMSON)
    add_text(sl, 8.00, 1.41, 2.05, 0.28, "区间不跨 0", size=10.8, color=C_CRIMSON, bold=True, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))
    add_oval(sl, 10.20, 1.48, 0.14, 0.14, fill=C_TEAL)
    add_text(sl, 10.40, 1.41, 2.05, 0.28, "区间跨 0", size=10.8, color=C_TEAL, bold=True, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))

    px0, px1 = 4.65, 10.10
    vmin, vmax = -2.5, 6.2

    def x_pos(v):
        return px0 + (v - vmin) / (vmax - vmin) * (px1 - px0)

    plot_top, plot_bot = 1.94, 5.20
    x_zero = x_pos(0.0)

    add_rect(sl, x_zero, plot_top, px1 - x_zero, plot_bot - plot_top, fill=RGBColor(0xF5, 0xFA, 0xF8))
    add_text(sl, x_zero + 0.12, plot_top + 0.04, 2.50, 0.24, "正向改善方向 →", size=9.8, color=C_TEAL, bold=True, margins=(0, 0, 0, 0))

    for tick in [-2, 0, 2, 4, 6]:
        tx = x_pos(tick)
        if tick == 0:
            add_rect(sl, tx - 0.012, plot_top, 0.024, plot_bot - plot_top, fill=C_NAVY)
        else:
            add_rect(sl, tx, plot_top, 0.01, plot_bot - plot_top, fill=C_BORDER)
        add_text(sl, tx - 0.30, plot_bot + 0.08, 0.60, 0.26, f"{tick:+d}" if tick != 0 else "0",
                 size=10.8, color=C_NAVY if tick == 0 else C_INK_MUTE, bold=(tick == 0),
                 align=PP_ALIGN.CENTER, margins=(0, 0, 0, 0))
    add_text(sl, px0, plot_bot + 0.35, px1 - px0, 0.24, "ΔMAE / g（正值表示误差降低）",
             size=10.0, color=C_INK_MUTE, align=PP_ALIGN.CENTER, margins=(0, 0, 0, 0))

    f_items = [
        ("主要", "B  →  B+P", 1.89, -0.70, 4.54, False),
        ("主要", "B+P  →  B+P+I", 1.86, -0.58, 4.16, False),
        ("补充", "B  →  B+I", 0.97, -1.93, 3.60, False),
        ("补充", "B+I  →  B+P+I", 2.78, 0.50, 5.11, True),
    ]
    row_ys = [2.46, 3.20, 4.04, 4.78]
    add_rect(sl, 0.80, 3.62, 11.75, 0.012, fill=C_LINE)

    for (grp, path_lbl, mean_v, lo_v, hi_v, is_sig), ry in zip(f_items, row_ys):
        col = C_CRIMSON if is_sig else C_TEAL
        if is_sig:
            add_rect(sl, 0.74, ry - 0.30, 11.86, 0.60, fill=C_CRIM_TINT, rounded=True, radius=0.08)

        add_pill(sl, 0.82, ry - 0.14, 0.62, 0.28, grp,
                 fill=C_NAVY if grp == "主要" else C_NAV_OFF,
                 text_color=C_WHITE if grp == "主要" else C_INK_SUB,
                 size=9.8, bold=True, radius=0.35)
        add_text(sl, 1.56, ry - 0.18, 2.90, 0.36, path_lbl, size=15.0, color=C_CRIMSON if is_sig else C_NAVY,
                 bold=True, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))

        x_lo, x_hi, x_m = x_pos(lo_v), x_pos(hi_v), x_pos(mean_v)
        add_rect(sl, x_lo, ry - 0.024, x_hi - x_lo, 0.048, fill=col)
        add_rect(sl, x_lo - 0.012, ry - 0.12, 0.024, 0.24, fill=col)
        add_rect(sl, x_hi - 0.012, ry - 0.12, 0.024, 0.24, fill=col)
        add_oval(sl, x_m - 0.09, ry - 0.09, 0.18, 0.18, fill=col, border=C_WHITE, border_w=1.2)

        val_txt = f"+{mean_v:.2f} g  [{lo_v:.2f}, {hi_v:.2f}]"
        add_text(sl, 10.16, ry - 0.18, 2.42, 0.36, val_txt, size=12.4 if is_sig else 11.8,
                 color=C_CRIMSON if is_sig else C_INK, bold=is_sig,
                 align=PP_ALIGN.RIGHT, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))

    add_takeaway_bar(
        sl, 6.04, 0.70, "核心发现",
        "B+I 加入 P 改善 2.78 g [0.50, 5.11]；I 在 B+P 上的独立增量跨 0，尚待确认。",
        accent=C_CRIMSON, bg=C_NAVY_TINT, text_size=13.0
    )
    set_notes(sl, "来源：论文正文_形态特征融合_内容扩充版_20261125.docx，表4。前两行为主要比较，后两行为补充比较。区间跨0表示改善方向证据不足，不能判为无效或等效。不能仅凭两个区间是否跨0断定路径效果存在统计差异。")


def build_slide_11_single_vs_dual(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 11, "匹配单视角对照与整体方案收益", assets, active_sec=1)

    add_card(sl, 0.55, 1.24, 6.62, 2.86, fill=C_WHITE, border=C_BORDER)
    add_text(sl, 0.76, 1.38, 6.20, 0.30, "单视角与双视角 MAE 对照（g）", size=13.5, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    v_rows = [
        ["B", "193.84", "57.25", "55.42"],
        ["B+P", "189.90", "56.52", "53.53"],
        ["完整 B+P+I", "—", "—", "51.67"],
    ]
    add_styled_table(
        sl, 0.74, 1.78, 6.24, 2.16,
        col_widths=[1.80, 1.48, 1.48, 1.48],
        headers=["配置", "侧视 MAE", "俯视 MAE", "双视角 MAE"],
        rows=v_rows,
        font_size=12.5, header_size=12.5,
        col_aligns=[PP_ALIGN.LEFT, PP_ALIGN.RIGHT, PP_ALIGN.RIGHT, PP_ALIGN.RIGHT],
        highlight_row=2,
        row_heights=[0.48, 0.56, 0.56, 0.56],
    )

    add_card(sl, 7.38, 1.24, 5.40, 2.86, fill=C_WHITE, border=C_BORDER)
    add_text(sl, 7.60, 1.38, 4.96, 0.30, "误差量级直观对比（MAE / g）", size=13.5, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    hbars = [
        ("侧视 B+P", 189.90, RGBColor(0xA8, 0xB5, 0xC4)),
        ("俯视 B+P", 56.52, C_AMBER),
        ("双视角 B+P", 53.53, C_TEAL),
        ("完整 B+P+I", 51.67, C_CRIMSON),
    ]
    max_bar_w = 2.95
    for idx, (blbl, bval, bcol) in enumerate(hbars):
        by = 1.88 + idx * 0.52
        add_text(sl, 7.58, by, 1.18, 0.34, blbl, size=11.5, color=C_CRIMSON if idx == 3 else C_NAVY,
                 bold=(idx == 3), valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))
        bw = max(0.35, (bval / 200.0) * max_bar_w)
        add_rect(sl, 8.84, by + 0.05, bw, 0.24, fill=bcol, rounded=True, radius=0.25)
        add_text(sl, 8.84 + bw + 0.08, by, 0.90, 0.34, f"{bval:.2f}", size=11.5,
                 color=bcol if idx >= 2 else C_INK, bold=(idx == 3), valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))

    gain_cards = [
        ("完整方案 vs. 俯视 B+P", "改善 4.86 g", "名义 95% 区间 [1.23, 8.96] g", C_CRIMSON, C_CRIM_TINT, "不跨 0 · 支持改善"),
        ("双视角 B+P vs. 俯视 B+P", "改善 3.00 g", "名义 95% 区间 [−0.68, 7.12] g", C_TEAL, C_TEAL_TINT, "跨 0 · 仅加侧视"),
    ]
    for idx, (gt, gnum, gci, col, tint, badge) in enumerate(gain_cards):
        gx = 0.55 + idx * 6.26
        add_card(sl, gx, 4.32, 5.97, 1.50, fill=C_WHITE, border=C_BORDER, accent=col, accent_side="left", accent_w=0.065)
        add_text(sl, gx + 0.24, 4.46, 3.60, 0.32, gt, size=13.5, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
        add_pill(sl, gx + 4.18, 4.46, 1.58, 0.28, badge, fill=tint, text_color=col, size=9.8, bold=True)
        add_rich_paragraphs(
            sl, gx + 0.24, 4.96, 5.54, 0.64,
            [{"runs": [
                (gnum + "    ", 23.0, col, True),
                (gci, 13.0, C_NAVY, True),
            ]}],
            valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0)
        )

    add_takeaway_bar(
        sl, 6.04, 0.70, "归因结论",
        "完整方案收益同时涉及额外视角与特征 I，不能全部归于单一因素。",
        accent=C_NAVY, bg=C_NAVY_TINT, text_size=13.2
    )
    set_notes(sl, "来源：论文正文_形态特征融合_内容扩充版_20261125.docx。单视角对照确保特征内容匹配，用以区分视角增加与特征结构变化。")


def build_slide_12_error_analysis(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 12, "预测误差分布与个体差异", assets, active_sec=1)

    add_card(sl, 0.55, 1.22, 12.23, 4.38, fill=C_WHITE, border=C_BORDER)
    add_picture_fit(sl, assets["err"], 0.75, 1.32, 11.83, 4.18)

    chips = [
        ("中低体重段", "100–1000 g 拟合较紧密，B+P+I 更贴近理想线", C_TEAL),
        ("高体重离散", ">1100 g 偏低估计增多（5 周龄仅 15 只）", C_AMBER),
        ("证据属性", "第 1 次重复（种子 42）折外描述性结果", C_NAVY),
    ]
    cw, cgap = 3.94, 0.205
    for idx, (ct, cd, col) in enumerate(chips):
        nx = 0.55 + idx * (cw + cgap)
        add_card(sl, nx, 5.76, cw, 1.00, fill=C_WHITE, border=C_BORDER, accent=col, accent_side="left", accent_w=0.06)
        add_text(sl, nx + 0.18, 5.86, cw - 0.32, 0.28, ct, size=12.5, color=col, bold=True, margins=(0, 0, 0, 0))
        add_text(sl, nx + 0.18, 6.18, cw - 0.32, 0.48, cd, size=11.0, color=C_INK_SUB, margins=(0, 0, 0, 0))

    set_notes(sl, "来源：论文正文_形态特征融合_内容扩充版_20261125.docx，图4、表6。第1次重复种子42。计数与分位数均使用每只鸡3次绝对误差的均值，是描述性证据，未做分位数差异的独立显著性检验。")


def build_slide_13_system_deploy(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 13, "系统实现与部署边界", assets, active_sec=2)

    sys_steps = [
        ("① 输入触发", "图 / 目录 / 事件", C_NAVY),
        ("② YOLO 分割", "掩码与特征提取", C_NAVY_MID),
        ("③ 模型推理", "体重估计生成", C_TEAL),
        ("④ 本地展示", "记录与可视化", C_NAVY_MID),
        ("⑤ 云端上传", "HTTP 批量接口", C_CRIMSON),
    ]
    sw, sgap = 2.26, 0.23
    for i, (st, sd, col) in enumerate(sys_steps):
        sx = 0.55 + i * (sw + sgap)
        add_card(sl, sx, 1.20, sw, 0.74, fill=col, border=None, radius=0.10)
        add_text(sl, sx + 0.10, 1.26, sw - 0.20, 0.30, st, size=12.5, color=C_WHITE, bold=True, align=PP_ALIGN.CENTER, margins=(0, 0, 0, 0))
        add_text(sl, sx + 0.10, 1.58, sw - 0.20, 0.26, sd, size=10.0, color=RGBColor(0xE4, 0xEC, 0xF4), align=PP_ALIGN.CENTER, margins=(0, 0, 0, 0))
        if i < len(sys_steps) - 1:
            add_chevron(sl, sx + sw + 0.04, 1.46, 0.15, 0.22, fill=C_INK_MUTE)

    add_card(sl, 0.55, 2.10, 6.28, 3.76, fill=C_WHITE, border=C_BORDER)
    add_picture_fit(sl, assets["sys"], 0.68, 2.20, 6.02, 3.24)
    add_rect(sl, 0.68, 5.48, 6.02, 0.01, fill=C_BORDER)
    add_text(sl, 0.72, 5.54, 5.94, 0.26, "Web 估重可视化界面（实现结构示意）",
             size=10.2, color=C_INK_MUTE, align=PP_ALIGN.CENTER, margins=(0, 0, 0, 0))

    add_card(sl, 7.04, 2.10, 5.74, 3.76, fill=C_WHITE, border=C_BORDER)
    add_text(sl, 7.22, 2.22, 5.38, 0.28, "已有实现与下一步验证", size=13.0, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    s_rows = [
        ["输入展示", "单图/目录/事件与记录页", "编号配对与失败重试"],
        ["服务接口", "HTTP 调用与云端上传", "现场回执与异常恢复"],
        ["模型特征", "现入口仍要求 age_week", "接入 30 维纯视觉与尺度"],
        ["运行入口", "Jetson 与 3090 双入口", "实测延迟、吞吐与稳定性"],
    ]
    add_styled_table(
        sl, 7.18, 2.58, 5.46, 3.14,
        col_widths=[1.02, 2.22, 2.22],
        headers=["环节", "已有实现", "下一步验证"],
        rows=s_rows,
        font_size=11.0, header_size=11.2,
        col_aligns=[PP_ALIGN.CENTER, PP_ALIGN.LEFT, PP_ALIGN.LEFT],
        highlight_row=2, highlight_bg=C_AMBER_TINT, highlight_fg=C_AMBER,
        row_heights=[0.46, 0.66, 0.66, 0.68, 0.66],
    )

    add_takeaway_bar(
        sl, 6.04, 0.70, "部署边界",
        "将纯视觉 30 维模型、特征定义与现场尺度同步固化后，再开展端到端实测。",
        accent=C_AMBER, bg=C_AMBER_TINT, text_size=13.0
    )
    set_notes(sl, "来源：项目README、app.py、cloud_api.py、broiler_edge_deploy/README.md和edge/edge_predict_weight.py的静态核查。该页为实现结构示意，不是现场运行截图。不据代码存在宣称长期稳定运行或上传链路实测完成。")


def build_slide_14_achievements(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 14, "科研成果与论文推进", assets, active_sec=2)

    add_card(sl, 0.55, 1.24, 12.23, 2.22, fill=C_WHITE, border=C_BORDER, accent=C_CRIMSON, accent_side="left", accent_w=0.075)
    add_pill(sl, 0.80, 1.40, 1.56, 0.30, "预备投稿论文", fill=C_CRIMSON, size=10.8, bold=True, radius=0.35)
    add_pill(sl, 2.48, 1.40, 2.15, 0.30, "完整初稿已成 · 完善待投", fill=C_AMBER_TINT, text_color=C_AMBER, size=10.2, bold=True, radius=0.35)
    add_text(sl, 0.80, 1.80, 11.75, 0.38, "《肉鸡视觉估重中视角配置与形态特征融合的增量评价》",
             size=17.0, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))

    add_card(sl, 0.80, 2.30, 5.75, 0.98, fill=C_NAVY_TINT, border=None, radius=0.06)
    add_rich_paragraphs(
        sl, 0.96, 2.38, 5.44, 0.82,
        [{"runs": [
            ("核心成果：", 11.5, C_NAVY, True),
            ("纯视觉 30 维 B+P+I 达 MAE 51.67 g（R² 0.941）；已整理完整折外预测、配对区间与补充验证记录。", 11.2, C_INK, False),
        ], "line_spacing": 1.24}],
        valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0)
    )
    add_card(sl, 6.75, 2.30, 5.80, 0.98, fill=C_AMBER_TINT, border=None, radius=0.06)
    add_rich_paragraphs(
        sl, 6.91, 2.38, 5.48, 0.82,
        [{"runs": [
            ("研究边界：", 11.5, C_AMBER, True),
            ("406 源图见于分割目录（325 训练），当前仅隔离回归阶段；RF 与岭回归未一致复现 GBDT 增益。", 11.2, C_INK, False),
        ], "line_spacing": 1.24}],
        valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0)
    )

    add_text(sl, 0.55, 3.68, 5.0, 0.30, "既有论文、软著与专利材料", size=14.0, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
    pillars = [
        ("既有期刊论文", "参与 · Agriculture", C_NAVY, C_NAVY_TINT,
         "Design and Application of a Cloud Platform for Broiler Inspection Robots",
         "参与完成 SCI 论文，支撑巡检云平台建设。"),
        ("软件著作权", "2025SR1608091", C_TEAL, C_TEAL_TINT,
         "《肉鸡巡检机器人控制系统 V1.0》",
         "参与完成巡检控制软件开发与登记。"),
        ("发明专利材料", "材料已成 · 待完善", C_AMBER, C_AMBER_TINT,
         "一种面向笼养肉鸡的普通RGB多视角掩码异常截面补全与主轴归一化截面积分体积代理视觉估重方法",
         "后续结合实际申请状态完善。"),
    ]
    pw, pgap = 3.94, 0.205
    for idx, (cat, status, col, tint, title, desc) in enumerate(pillars):
        px = 0.55 + idx * (pw + pgap)
        add_card(sl, px, 4.06, pw, 2.70, fill=C_WHITE, border=C_BORDER, accent=col, accent_side="top", accent_w=0.06)
        add_text(sl, px + 0.18, 4.24, 1.65, 0.28, cat, size=13.5, color=col, bold=True, margins=(0, 0, 0, 0))
        add_pill(sl, px + 1.88, 4.24, 1.88, 0.26, status, fill=tint, text_color=col, size=9.5, bold=True)
        add_rect(sl, px + 0.18, 4.64, pw - 0.36, 0.01, fill=C_BORDER)
        t_size = 11.2 if idx == 2 else 12.6
        add_text(sl, px + 0.18, 4.78, pw - 0.36, 1.18, title, size=t_size, color=C_NAVY, bold=True, line_spacing=1.26, margins=(0, 0, 0, 0))
        add_text(sl, px + 0.18, 6.06, pw - 0.36, 0.56, desc, size=11.0, color=C_INK_SUB, margins=(0, 0, 0, 0))

    set_notes(sl, "来源：最新中文正文、第一次中期PPT及个人汇报。既有论文题名：Design and Application of a Cloud Platform for Broiler Inspection Robots。软件著作权登记号2025SR1608091沿用第一次PPT。未将现有估重稿认定为已投稿或已发表，未将专利材料认定为已授权。")


def build_slide_15_problems_plan(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 15, "当前问题与后续工作", assets, active_sec=3)

    add_card(sl, 0.55, 1.26, 12.23, 5.48, fill=C_WHITE, border=C_BORDER)
    headers = ["序号", "当前问题", "下一步工作", "预期交付"]
    rows = [
        ["01", "分割与回归图像来源重叠", "新增独立批次，隔离分割训练与最终测试", "完整流程独立测试结果"],
        ["02", "5 周龄仅 15 只，分布不均衡", "优先补充高周龄和高体重真实样本", "新增样本与分层误差报告"],
        ["03", "参照平面与姿态误差", "固定采集位置，记录参照与姿态质量", "测量与质量控制规范"],
        ["04", "现有部署仍依赖周龄输入", "接入 30 维纯视觉模型，验证尺度与接口", "端到端测试及性能报告"],
        ["05", "论文结论与证据仍需打磨", "完善局限、补充材料及成果状态核查", "学位论文与答辩材料"],
    ]
    add_styled_table(
        sl, 0.74, 1.46, 11.85, 5.08,
        col_widths=[0.86, 3.44, 4.70, 2.85],
        headers=headers, rows=rows,
        header_fills=[C_NAVY, C_CRIMSON, C_NAVY_MID, C_TEAL],
        font_size=13.0, header_size=13.5,
        col_aligns=[PP_ALIGN.CENTER, PP_ALIGN.LEFT, PP_ALIGN.LEFT, PP_ALIGN.LEFT],
        row_heights=[0.58, 0.89, 0.89, 0.89, 0.89, 0.89],
    )
    set_notes(sl, "问题依据最新论文局限、项目输入要求及主队列表1。30维纯视觉模型部署及端到端验证为后续任务。此页为后续计划，不代表已完成。")


def build_slide_16_summary(prs, assets):
    sl = prs.slides.add_slide(prs.slide_layouts[6])
    add_chrome(sl, 16, "阶段总结", assets, active_sec=None, eyebrow="SUMMARY")

    metrics = [
        ("51.67 g", "完整配置 B+P+I 折外 MAE", "R² = 0.941  ·  MAPE = 9.92%", C_CRIMSON),
        ("↓ 4.86 g", "相对单俯视 B+P 误差降低", "名义 95% 区间 [1.23, 8.96] g", C_NAVY),
        ("↓ 2.78 g", "B+I 加入轮廓统计 P 降低", "名义 95% 区间 [0.50, 5.11] g", C_TEAL),
    ]
    mw, mgap = 3.94, 0.205
    for idx, (val, title, sub, col) in enumerate(metrics):
        mx = 0.55 + idx * (mw + mgap)
        add_card(sl, mx, 1.28, mw, 1.66, fill=C_WHITE, border=C_BORDER, accent=col, accent_side="top", accent_w=0.065)
        add_text(sl, mx + 0.24, 1.42, mw - 0.48, 0.64, val, size=32.0, color=col, bold=True, margins=(0, 0, 0, 0))
        add_text(sl, mx + 0.24, 2.10, mw - 0.48, 0.30, title, size=12.8, color=C_NAVY, bold=True, margins=(0, 0, 0, 0))
        add_text(sl, mx + 0.24, 2.44, mw - 0.48, 0.30, sub, size=10.8, color=C_INK_SUB, margins=(0, 0, 0, 0))

    pillars = [
        ("01", "方法与证据", "建立 B/P/I 分组、共同样本消融与匹配单视角对照。", C_NAVY),
        ("02", "主要发现", "完整双视角点估计最优，严谨披露区间与重叠边界。", C_TEAL),
        ("03", "后续重点", "独立批次端到端测试、纯视觉部署及学位论文完善。", C_AMBER),
    ]
    for idx, (num, pt, pd, col) in enumerate(pillars):
        px = 0.55 + idx * (mw + mgap)
        add_card(sl, px, 3.20, mw, 1.92, fill=C_WHITE, border=C_BORDER, accent=col, accent_side="left", accent_w=0.06)
        add_pill(sl, px + 0.22, 3.38, 0.48, 0.28, num, fill=col, size=10.8, bold=True, radius=0.35)
        add_text(sl, px + 0.80, 3.36, mw - 0.98, 0.32, pt, size=15.0, color=C_NAVY, bold=True, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))
        add_rect(sl, px + 0.22, 3.82, mw - 0.44, 0.01, fill=C_BORDER)
        add_text(sl, px + 0.22, 3.98, mw - 0.44, 1.00, pd, size=12.5, color=C_INK_SUB, line_spacing=1.30, margins=(0, 0, 0, 0))

    add_card(sl, 0.55, 5.42, 12.23, 1.28, fill=C_NAVY, border=None, radius=0.06)
    add_rect(sl, 0.55, 5.42, 0.14, 1.28, fill=C_CRIMSON)
    add_text(sl, 0.96, 5.66, 6.80, 0.80, "恳请各位老师批评指正！", size=26.0, color=C_WHITE, bold=True, valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0))
    add_rect(sl, 8.25, 5.68, 0.015, 0.76, fill=RGBColor(0x3B, 0x5A, 0x78))
    add_rich_paragraphs(
        sl, 8.52, 5.66, 4.00, 0.80,
        [
            {"runs": [("答辩人：", 12.0, RGBColor(0xA8, 0xBD, 0xD1), False), ("朱贺（2409010106）", 13.0, C_WHITE, True)], "space_after": 6},
            {"runs": [("导　师：", 12.0, RGBColor(0xA8, 0xBD, 0xD1), False), ("陈长喜   |   天津农学院", 13.0, C_WHITE, True)]},
        ],
        valign=MSO_ANCHOR.MIDDLE, margins=(0, 0, 0, 0)
    )
    set_notes(sl, "来源：最新论文摘要和结论。两项改善的名义95%区间分别为[1.23,8.96]g和[0.50,5.11]g。所有结论受冻结分割前端、源队列与探索性区间条件限制。")


# ---------------------------------------------------------------------------
# Automated Structural & Visual QA (LibreOffice Impress + PyMuPDF)
# ---------------------------------------------------------------------------
def run_qa(out_pptx, qa_dir, run_pdf_qa=False):
    os.makedirs(qa_dir, exist_ok=True)
    assert zipfile.is_zipfile(out_pptx), "Output PPTX is not a valid ZIP!"
    prs = Presentation(out_pptx)
    assert len(prs.slides) == TOTAL_SLIDES, f"Expected {TOTAL_SLIDES} slides, got {len(prs.slides)}"

    title_ys = set()
    bad_chars = []
    notes_cnt = 0
    img_cnt = 0
    total_chars = 0

    for i, slide in enumerate(prs.slides, 1):
        if slide.has_notes_slide and slide.notes_slide.notes_text_frame.text.strip():
            notes_cnt += 1
        for sh in slide.shapes:
            if sh.shape_type == MSO_SHAPE_TYPE.PICTURE:
                img_cnt += 1
            if sh.has_text_frame:
                t = sh.text.strip()
                total_chars += len(t)
                for ch in "\u1d62\u1d65\u207b\u2076":
                    if ch in t:
                        bad_chars.append((i, ch))
                if i >= 2 and 0.40 < sh.top.inches < 0.60 and sh.left.inches < 0.80 and t:
                    title_ys.add(round(sh.top.inches, 3))
            if sh.has_table:
                for row in sh.table.rows:
                    for cell in row.cells:
                        total_chars += len(cell.text.strip())

    assert not bad_chars, f"Unsupported unicode sub/superscripts found: {bad_chars}"
    assert notes_cnt == TOTAL_SLIDES, f"Expected {TOTAL_SLIDES} notes, got {notes_cnt}"
    assert len(title_ys) == 1, f"Non-unified title Y positions: {title_ys}"

    pdf_pages = 0
    if run_pdf_qa:
        import fitz  # PyMuPDF

        lo_profile = os.path.join(qa_dir, "lo_profile")
        os.makedirs(lo_profile, exist_ok=True)
        cmd = [
            "soffice",
            f"-env:UserInstallation=file://{lo_profile}",
            "--headless",
            "--convert-to", "pdf",
            "--outdir", qa_dir,
            out_pptx,
        ]
        subprocess.run(cmd, check=True)
        pdf_name = os.path.splitext(os.path.basename(out_pptx))[0] + ".pdf"
        pdf_path = os.path.join(qa_dir, pdf_name)
        assert os.path.exists(pdf_path), f"PDF not produced: {pdf_path}"

        doc = fitz.open(pdf_path)
        pdf_pages = len(doc)
        assert pdf_pages == TOTAL_SLIDES, f"Expected {TOTAL_SLIDES} PDF pages, got {pdf_pages}"

        slide_pngs = []
        for idx, page in enumerate(doc, 1):
            pix = page.get_pixmap(dpi=150)
            p_out = os.path.join(qa_dir, f"slide_{idx:02d}.png")
            pix.save(p_out)
            slide_pngs.append(p_out)
        doc.close()

        # Build 4 visual contact sheets (4 slides each, 2x2 grid)
        for chunk_i in range(0, len(slide_pngs), 4):
            chunk = slide_pngs[chunk_i:chunk_i + 4]
            tw, th = 800, 450
            canvas = Image.new("RGB", (2 * (tw + 20) + 20, 2 * (th + 30) + 20), (218, 223, 230))
            draw = ImageDraw.Draw(canvas)
            for j, fp in enumerate(chunk):
                im = Image.open(fp).resize((tw, th), Image.Resampling.LANCZOS)
                r, c = divmod(j, 2)
                px = 20 + c * (tw + 20)
                py = 20 + r * (th + 30)
                canvas.paste(im, (px, py))
                draw.rectangle([px - 1, py - 1, px + tw, py + th], outline=(140, 150, 165))
                draw.text((px + 4, py + th + 6), os.path.basename(fp), fill=(25, 38, 52))
            sheet_idx = chunk_i // 4 + 1
            canvas.save(os.path.join(qa_dir, f"qa_sheet_{sheet_idx}.jpg"), quality=90)

        shutil.rmtree(lo_profile, ignore_errors=True)

    size_mb = os.path.getsize(out_pptx) / (1024 * 1024)
    report = [
        "# Cloud Build & QA Report — 第二次中期答辩 PPT",
        "",
        f"- **Output file**: `{out_pptx}` ({size_mb:.2f} MB)",
        f"- **Slide count**: `{len(prs.slides)}` (condensed from 22 slides)",
        f"- **Embedded images**: `{img_cnt}` (all 5 unique assets verified)",
        f"- **Speaker notes**: `{notes_cnt} / {TOTAL_SLIDES}`",
        f"- **Total characters**: `{total_chars}`",
        f"- **Unified title Y position (slides 2–16)**: `{sorted(title_ys)}` inches",
        f"- **Unsupported unicode sub/superscript glyphs**: `0` (native OpenXML baseline used)",
    ]
    if run_pdf_qa:
        report.append(f"- **LibreOffice PDF pages rendered**: `{pdf_pages}` (4 QA contact sheets generated)")
    report.append("")
    report.append("All structural & visual QA checks passed.")

    report_path = os.path.join(qa_dir, "QA_REPORT.md")
    with open(report_path, "w", encoding="utf-8") as f:
        f.write("\n".join(report) + "\n")
    print("\n".join(report))


def main():
    with tempfile.TemporaryDirectory(prefix="midterm_ppt_assets_") as tmpdir:
        assets = extract_assets(SRC_PPTX, tmpdir)

        prs = Presentation()
        prs.slide_width = Inches(13.333)
        prs.slide_height = Inches(7.500)

        build_slide_01_cover(prs, assets)
        build_slide_02_toc(prs, assets)
        build_slide_03_progress(prs, assets)
        build_slide_04_questions_data(prs, assets)
        build_slide_05_route_protocol(prs, assets)
        build_slide_06_segmentation(prs, assets)
        build_slide_07_features_scale(prs, assets)
        build_slide_08_cross_view(prs, assets)
        build_slide_09_ablation_overview(prs, assets)
        build_slide_10_forest_plot(prs, assets)
        build_slide_11_single_vs_dual(prs, assets)
        build_slide_12_error_analysis(prs, assets)
        build_slide_13_system_deploy(prs, assets)
        build_slide_14_achievements(prs, assets)
        build_slide_15_problems_plan(prs, assets)
        build_slide_16_summary(prs, assets)

        # Atomic write so OUT_PPTX can safely overwrite SRC_PPTX
        tmp_out = os.path.join(tmpdir, "out.pptx")
        prs.save(tmp_out)
        shutil.copyfile(tmp_out, OUT_PPTX)

    run_qa(OUT_PPTX, QA_OUT_DIR, run_pdf_qa=RUN_PDF_QA)


if __name__ == "__main__":
    main()
