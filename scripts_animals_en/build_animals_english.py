# -*- coding: utf-8 -*-
import os
import re
import io
import copy
import zipfile
import subprocess
from lxml import etree
from PIL import Image, ImageDraw, ImageFont

SRC_DOCX = os.environ.get("SRC_DOCX", "肉鸡视觉估重_引言扩充_33篇文献版(1).docx")
OUT_DOCX = os.environ.get("OUT_DOCX", "Broiler_Visual_Weight_Estimation_Animals_Manuscript_EN.docx")
OUT_REPORT = os.environ.get("OUT_REPORT", "Broiler_Visual_Weight_Estimation_Animals_EN_Submission_Checklist.md")
QA_OUT_DIR = os.environ.get("QA_OUT_DIR", "/tmp/qa_animals_en_out")

W_NS = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
M_NS = "http://schemas.openxmlformats.org/officeDocument/2006/math"
R_NS = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
A_NS = "http://schemas.openxmlformats.org/drawingml/2006/main"
XML_NS = "http://www.w3.org/XML/1998/namespace"

W = f"{{{W_NS}}}"
M = f"{{{M_NS}}}"
R = f"{{{R_NS}}}"
A = f"{{{A_NS}}}"
XML = f"{{{XML_NS}}}"

NSMAP = {"w": W_NS, "m": M_NS, "r": R_NS}


# ==================== FONT HELPERS FOR FIGURE LOCALIZATION ====================
def load_font(kind, size):
    candidates = {
        "sans_bold": [
            "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
        ],
        "sans": [
            "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
        ],
        "serif": [
            "/usr/share/fonts/truetype/liberation/LiberationSerif-Regular.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSerif.ttf",
        ],
        "serif_bold": [
            "/usr/share/fonts/truetype/liberation/LiberationSerif-Bold.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSerif-Bold.ttf",
        ],
    }
    for path in candidates[kind]:
        if os.path.exists(path):
            return ImageFont.truetype(path, size)
    raise RuntimeError(f"Could not find font for kind={kind}")


def draw_centered_text(draw, cx, cy, text, font, fill=(0, 0, 0)):
    bbox = draw.textbbox((0, 0), text, font=font)
    tw = bbox[2] - bbox[0]
    th = bbox[3] - bbox[1]
    x = int(round(cx - tw / 2 - bbox[0]))
    y = int(round(cy - th / 2 - bbox[1]))
    draw.text((x, y), text, font=font, fill=fill)


def paste_rotated_text(img, cx, cy, text, font, fill=(0, 0, 0), angle=90):
    dummy = Image.new("RGBA", (10, 10), (255, 255, 255, 0))
    dd = ImageDraw.Draw(dummy)
    bbox = dd.textbbox((0, 0), text, font=font)
    pad = 16
    tw = bbox[2] - bbox[0] + pad * 2
    th = bbox[3] - bbox[1] + pad * 2
    txt_im = Image.new("RGBA", (tw, th), (255, 255, 255, 0))
    td = ImageDraw.Draw(txt_im)
    td.text((pad - bbox[0], pad - bbox[1]), text, font=font, fill=fill + (255,))
    rot = txt_im.rotate(angle, expand=True, resample=Image.BICUBIC)
    px = int(round(cx - rot.width / 2))
    py = int(round(cy - rot.height / 2))
    img.paste(rot, (px, py), rot)


def img_to_png_bytes(im, dpi=None):
    buf = io.BytesIO()
    if dpi:
        im.save(buf, format="PNG", dpi=dpi)
    else:
        im.save(buf, format="PNG")
    return buf.getvalue()


def localize_figures(zin):
    """Replace Chinese text labels and '/' unit slashes with crisp MDPI English labels."""
    patched = {}
    os.makedirs(QA_OUT_DIR, exist_ok=True)

    # 1) Figure 1 (media/image1.png, 2048x989)
    im1 = Image.open(io.BytesIO(zin.read("word/media/image1.png"))).convert("RGBA")
    d1 = ImageDraw.Draw(im1)
    # Wipe "(a) 形态特征融合" -> "(a) Morphological feature fusion"
    d1.rectangle([45, 30, 320, 78], fill=(255, 255, 255, 255))
    d1.text((52, 39), "(a) Morphological feature fusion", font=load_font("sans_bold", 28), fill=(27, 42, 56, 255))
    # Wipe "x · 30 维" -> "x (30 features)"
    d1.rectangle([1560, 224, 1840, 267], fill=(255, 255, 255, 255))
    draw_centered_text(d1, 1704, 246, "x (30 features)", load_font("sans_bold", 28), fill=(27, 42, 56, 255))
    # Wipe "训练残差" -> "Training residuals"
    d1.rectangle([1068, 570, 1210, 614], fill=(255, 255, 255, 255))
    d1.text((1074, 578), "Training residuals", font=load_font("sans", 24), fill=(92, 107, 122, 255))
    im1.save(os.path.join(QA_OUT_DIR, "patched_fig01.png"))
    patched["word/media/image1.png"] = img_to_png_bytes(im1)

    # 2) Figure 5 (media/image6.png, 4400x4680)
    im6 = Image.open(io.BytesIO(zin.read("word/media/image6.png"))).convert("RGB")
    d6 = ImageDraw.Draw(im6)
    f_title = load_font("serif", 96)
    f_axis = load_font("serif", 82)
    # Row 1 titles
    d6.rectangle([500, 90, 1850, 240], fill=(255, 255, 255))
    draw_centered_text(d6, 1180, 165, "(a) Side-view basic geometry", f_title)
    d6.rectangle([2600, 90, 4050, 240], fill=(255, 255, 255))
    draw_centered_text(d6, 3340, 165, "(b) Top-view basic geometry", f_title)
    # Row 2 titles
    d6.rectangle([500, 1500, 1850, 1650], fill=(255, 255, 255))
    draw_centered_text(d6, 1180, 1572, "(c) Side-view height profile", f_title)
    d6.rectangle([2600, 1500, 4050, 1650], fill=(255, 255, 255))
    draw_centered_text(d6, 3340, 1572, "(d) Top-view width profile", f_title)
    # Row 2 y-labels
    d6.rectangle([70, 1820, 210, 2430], fill=(255, 255, 255))
    paste_rotated_text(im6, 140, 2126, "Height (cm)", f_axis)
    d6.rectangle([2230, 1820, 2370, 2430], fill=(255, 255, 255))
    paste_rotated_text(im6, 2300, 2126, "Width (cm)", f_axis)
    # Row 2 x-labels
    d6.rectangle([620, 2655, 1740, 2785], fill=(255, 255, 255))
    draw_centered_text(d6, 1180, 2718, "Relative longitudinal position", f_axis)
    d6.rectangle([2780, 2655, 3900, 2785], fill=(255, 255, 255))
    draw_centered_text(d6, 3340, 2718, "Relative longitudinal position", f_axis)
    # Row 3 titles
    d6.rectangle([500, 3080, 1860, 3230], fill=(255, 255, 255))
    draw_centered_text(d6, 1180, 3152, "(e) Paired span product", f_title)
    d6.rectangle([2600, 3080, 4080, 3230], fill=(255, 255, 255))
    draw_centered_text(d6, 3340, 3152, "(f) Valid width-to-height ratio", f_title)
    # Row 3 y-labels
    d6.rectangle([70, 3380, 210, 4030], fill=(255, 255, 255))
    paste_rotated_text(im6, 140, 3708, "Product (cm²)", f_axis)
    d6.rectangle([2230, 3360, 2370, 4050], fill=(255, 255, 255))
    paste_rotated_text(im6, 2300, 3708, "Width-to-height ratio", load_font("serif", 76))
    # Row 3 x-labels
    d6.rectangle([620, 4235, 1740, 4365], fill=(255, 255, 255))
    draw_centered_text(d6, 1180, 4298, "Relative longitudinal position", f_axis)
    d6.rectangle([2780, 4235, 3900, 4365], fill=(255, 255, 255))
    draw_centered_text(d6, 3340, 4298, "Relative longitudinal position", f_axis)
    im6.save(os.path.join(QA_OUT_DIR, "patched_fig05.png"))
    patched["word/media/image6.png"] = img_to_png_bytes(im6)

    # 3) Figure 6 (media/figure7_paired_only_20261127.png, 2202x944, 400 dpi)
    im7_raw = Image.open(io.BytesIO(zin.read("word/media/figure7_paired_only_20261127.png")))
    dpi7 = im7_raw.info.get("dpi")
    im7 = im7_raw.convert("RGB")
    d7 = ImageDraw.Draw(im7)
    d7.rectangle([900, 845, 1800, 935], fill=(255, 255, 255))
    draw_centered_text(d7, 1316, 888, "Paired MAE improvement (g)", load_font("serif", 58))
    im7.save(os.path.join(QA_OUT_DIR, "patched_fig06.png"))
    patched["word/media/figure7_paired_only_20261127.png"] = img_to_png_bytes(im7, dpi=dpi7)

    # 4) Figure 8 (media/image9.png, 2861x1205, 400 dpi)
    im9_raw = Image.open(io.BytesIO(zin.read("word/media/image9.png")))
    dpi9 = im9_raw.info.get("dpi")
    im9 = im9_raw.convert("RGB")
    d9 = ImageDraw.Draw(im9)
    f9_t = load_font("serif", 52)
    f9_a = load_font("serif", 50)
    # Top titles
    d9.rectangle([280, 10, 1360, 90], fill=(255, 255, 255))
    draw_centered_text(d9, 817, 50, "(a) Observed vs. out-of-fold predicted weight", f9_t)
    d9.rectangle([1750, 10, 2840, 90], fill=(255, 255, 255))
    draw_centered_text(d9, 2303, 50, "(b) Signed error vs. observed weight", f9_t)
    # Bottom x-labels
    d9.rectangle([480, 1118, 1160, 1196], fill=(255, 255, 255))
    draw_centered_text(d9, 817, 1154, "Observed weight (g)", f9_a)
    d9.rectangle([1960, 1118, 2650, 1196], fill=(255, 255, 255))
    draw_centered_text(d9, 2303, 1154, "Observed weight (g)", f9_a)
    # Rotated y-labels
    d9.rectangle([16, 250, 88, 900], fill=(255, 255, 255))
    paste_rotated_text(im9, 52, 573, "Predicted weight (g)", f9_a)
    d9.rectangle([1500, 240, 1574, 910], fill=(255, 255, 255))
    paste_rotated_text(im9, 1537, 573, "Predicted − observed (g)", f9_a)
    im9.save(os.path.join(QA_OUT_DIR, "patched_fig08.png"))
    patched["word/media/image9.png"] = img_to_png_bytes(im9, dpi=dpi9)

    # 5) Figure 9 (media/figure10_three_regressors_20261127.png, 2458x1205, 400 dpi): MAE / g -> MAE (g)
    im10_raw = Image.open(io.BytesIO(zin.read("word/media/figure10_three_regressors_20261127.png")))
    dpi10 = im10_raw.info.get("dpi")
    im10 = im10_raw.convert("RGB")
    d10 = ImageDraw.Draw(im10)
    d10.rectangle([16, 115, 234, 185], fill=(255, 255, 255))
    d10.text((24, 123), "MAE (g)", font=load_font("serif", 52), fill=(0, 0, 0))
    im10.save(os.path.join(QA_OUT_DIR, "patched_fig09.png"))
    patched["word/media/figure10_three_regressors_20261127.png"] = img_to_png_bytes(im10, dpi=dpi10)

    # 6) Figure 10 (media/figure11_three_regressors_20261127.png, 2365x1965, 400 dpi): / g -> (g)
    im11_raw = Image.open(io.BytesIO(zin.read("word/media/figure11_three_regressors_20261127.png")))
    dpi11 = im11_raw.info.get("dpi")
    im11 = im11_raw.convert("RGB")
    d11 = ImageDraw.Draw(im11)
    d11.rectangle([940, 1875, 1820, 1955], fill=(255, 255, 255))
    draw_centered_text(d11, 1376, 1912, "Paired MAE improvement (g)", load_font("serif", 54))
    im11.save(os.path.join(QA_OUT_DIR, "patched_fig10.png"))
    patched["word/media/figure11_three_regressors_20261127.png"] = img_to_png_bytes(im11, dpi=dpi11)

    return patched


# ==================== OOXML BUILDER HELPERS ====================
def w_el(tag, attrib=None, text=None):
    el = etree.Element(W + tag, attrib or {})
    if text is not None:
        el.text = text
        if text.startswith(" ") or text.endswith(" "):
            el.set(XML + "space", "preserve")
    return el


def m_el(tag, attrib=None, text=None):
    el = etree.Element(M + tag, attrib or {})
    if text is not None:
        el.text = text
        if text.startswith(" ") or text.endswith(" "):
            el.set(XML + "space", "preserve")
    return el


def make_run(text, bold=False, italic=False, sz=None):
    r = w_el("r")
    rPr = w_el("rPr")
    rPr.append(w_el("rFonts", {W + "ascii": "Palatino Linotype", W + "hAnsi": "Palatino Linotype"}))
    if bold:
        rPr.append(w_el("b"))
    if italic:
        rPr.append(w_el("i"))
    if sz is not None:
        rPr.append(w_el("sz", {W + "val": str(sz)}))
    rPr.append(w_el("lang", {W + "val": "en-US"}))
    r.append(rPr)
    r.append(w_el("t", text=text))
    return r


def make_math_run(text, bold_italic=False, plain=False, sz="20"):
    mr = m_el("r")
    if bold_italic:
        mrPr = m_el("rPr")
        mrPr.append(m_el("sty", {M + "val": "bi"}))
        mr.append(mrPr)
    elif plain:
        mrPr = m_el("rPr")
        mrPr.append(m_el("sty", {M + "val": "p"}))
        mr.append(mrPr)
    wrPr = w_el("rPr")
    wrPr.append(w_el("rFonts", {W + "ascii": "Cambria Math", W + "hAnsi": "Cambria Math"}))
    wrPr.append(w_el("sz", {W + "val": sz}))
    mr.append(wrPr)
    mr.append(m_el("t", text=text))
    return mr


def make_inline_math(token):
    om = m_el("oMath")
    if token in ("v", "u", "j", "m", "M", "N", "i", "n"):
        om.append(make_math_run(token))
    elif token == "eta":
        om.append(make_math_run("η"))
    elif token == "eps":
        om.append(make_math_run("ε"))
    elif token == "alpha":
        om.append(make_math_run("α"))
    elif token == "cap":
        om.append(make_math_run("∩", plain=True))
    elif token == "cup":
        om.append(make_math_run("∪", plain=True))
    elif token == "absS":
        om.append(make_math_run("|", plain=True))
        om.append(make_math_run("S"))
        om.append(make_math_run("|", plain=True))
    elif token == "bx":
        om.append(make_math_run("x", bold_italic=True))
    elif token == "1e-6":
        sup = m_el("sSup")
        e = m_el("e"); e.append(make_math_run("10", plain=True))
        s = m_el("sup"); s.append(make_math_run("−6", plain=True))
        sup.extend([e, s]); om.append(sup)
    elif token == "R2":
        sup = m_el("sSup")
        e = m_el("e"); e.append(make_math_run("R"))
        s = m_el("sup"); s.append(make_math_run("2", plain=True))
        sup.extend([e, s]); om.append(sup)
    elif token == "l_v(u)":
        sub = m_el("sSub")
        e = m_el("e"); e.append(make_math_run("l"))
        s = m_el("sub"); s.append(make_math_run("v"))
        sub.extend([e, s]); om.append(sub)
        om.append(make_math_run("(", plain=True))
        om.append(make_math_run("u"))
        om.append(make_math_run(")", plain=True))
    elif token == "y_max(u)":
        sub = m_el("sSub")
        e = m_el("e"); e.append(make_math_run("y"))
        s = m_el("sub"); s.append(make_math_run("max", plain=True))
        sub.extend([e, s]); om.append(sub)
        om.append(make_math_run("(", plain=True))
        om.append(make_math_run("u"))
        om.append(make_math_run(")", plain=True))
    elif token == "y_min(u)":
        sub = m_el("sSub")
        e = m_el("e"); e.append(make_math_run("y"))
        s = m_el("sub"); s.append(make_math_run("min", plain=True))
        sub.extend([e, s]); om.append(sub)
        om.append(make_math_run("(", plain=True))
        om.append(make_math_run("u"))
        om.append(make_math_run(")", plain=True))
    elif token in ("h_j", "w_j", "q_j", "r_j", "p_v", "L_v", "s_v", "y_i", "e_i", "F_0"):
        base, sb = token.split("_")
        sub = m_el("sSub")
        e = m_el("e"); e.append(make_math_run(base))
        s = m_el("sub"); s.append(make_math_run(sb, plain=sb.isdigit()))
        sub.extend([e, s]); om.append(sub)
    elif token in ("l_px", "l_cm", "A_px2", "A_cm2", "S_pred", "S_ref", "s_side", "s_top"):
        base, sb = token.split("_")
        sb_txt = sb.replace("2", "²")
        sub = m_el("sSub")
        e = m_el("e"); e.append(make_math_run(base))
        s = m_el("sub"); s.append(make_math_run(sb_txt, plain=True))
        sub.extend([e, s]); om.append(sub)
    elif token == "F_M(bx)":
        sub = m_el("sSub")
        e = m_el("e"); e.append(make_math_run("F"))
        s = m_el("sub"); s.append(make_math_run("M"))
        sub.extend([e, s]); om.append(sub)
        om.append(make_math_run("(", plain=True))
        om.append(make_math_run("x", bold_italic=True))
        om.append(make_math_run(")", plain=True))
    elif token == "f_m(bx)":
        sub = m_el("sSub")
        e = m_el("e"); e.append(make_math_run("f"))
        s = m_el("sub"); s.append(make_math_run("m"))
        sub.extend([e, s]); om.append(sub)
        om.append(make_math_run("(", plain=True))
        om.append(make_math_run("x", bold_italic=True))
        om.append(make_math_run(")", plain=True))
    elif token == "yhat_i":
        sub = m_el("sSub")
        e = m_el("e")
        acc = m_el("acc")
        accPr = m_el("accPr"); accPr.append(m_el("chr", {M + "val": "̂"}))
        ae = m_el("e"); ae.append(make_math_run("y"))
        acc.extend([accPr, ae]); e.append(acc)
        s = m_el("sub"); s.append(make_math_run("i"))
        sub.extend([e, s]); om.append(sub)
    elif token == "ybar":
        bar = m_el("bar")
        barPr = m_el("barPr"); barPr.append(m_el("pos", {M + "val": "top"}))
        e = m_el("e"); e.append(make_math_run("y"))
        bar.extend([barPr, e]); om.append(bar)
    elif token == "y=x":
        om.append(make_math_run("y"))
        om.append(make_math_run(" = ", plain=True))
        om.append(make_math_run("x"))
    else:
        om.append(make_math_run(token))
    return om


def make_para(style, text, keep_next=False, keep_lines=False, jc=None, bold_all=False, italic_all=False, num_id=None, space_before=None, indent_left=None, hanging=None):
    p = w_el("p")
    pPr = w_el("pPr")
    if style:
        pPr.append(w_el("pStyle", {W + "val": style}))
    if keep_next:
        pPr.append(w_el("keepNext"))
    if keep_lines:
        pPr.append(w_el("keepLines"))
    if num_id is not None:
        numPr = w_el("numPr")
        numPr.append(w_el("ilvl", {W + "val": "0"}))
        numPr.append(w_el("numId", {W + "val": str(num_id)}))
        pPr.append(numPr)
        pPr.append(w_el("suppressAutoHyphens"))
    if space_before is not None:
        pPr.append(w_el("spacing", {W + "before": str(space_before)}))
    if indent_left is not None:
        ind_attr = {W + "left": str(indent_left)}
        if hanging is not None:
            ind_attr[W + "hanging"] = str(hanging)
        pPr.append(w_el("ind", ind_attr))
    if jc:
        pPr.append(w_el("jc", {W + "val": jc}))
    p.append(pPr)

    # Parse inline {{math:TOKEN}}, **bold**, and *italic*
    tokens = re.split(r"(\{\{math:[^}]+\}\}|\*\*[^*]+\*\*|\*[^*]+\*)", text)
    for tok in tokens:
        if not tok:
            continue
        if tok.startswith("{{math:") and tok.endswith("}}"):
            p.append(make_inline_math(tok[7:-2]))
        elif tok.startswith("**") and tok.endswith("**"):
            p.append(make_run(tok[2:-2], bold=True, italic=italic_all))
        elif tok.startswith("*") and tok.endswith("*"):
            p.append(make_run(tok[1:-1], bold=bold_all, italic=True))
        else:
            p.append(make_run(tok, bold=bold_all, italic=italic_all))
    return p


def make_table(headers, rows, col_widths, alignments=None, bold_cells=None, keep_together=False):
    bold_cells = bold_cells or set()
    total_w = sum(col_widths)
    tbl = w_el("tbl")
    tblPr = w_el("tblPr")
    tblPr.append(w_el("tblW", {W + "w": str(total_w), W + "type": "dxa"}))
    tblPr.append(w_el("jc", {W + "val": "center"}))
    bdr = w_el("tblBorders")
    bdr.append(w_el("top", {W + "val": "single", W + "sz": "6", W + "space": "0", W + "color": "000000"}))
    bdr.append(w_el("bottom", {W + "val": "single", W + "sz": "6", W + "space": "0", W + "color": "000000"}))
    tblPr.append(bdr)
    tblPr.append(w_el("tblLayout", {W + "type": "fixed"}))
    mar = w_el("tblCellMar")
    mar.append(w_el("top", {W + "w": "45", W + "type": "dxa"}))
    mar.append(w_el("left", {W + "w": "80", W + "type": "dxa"}))
    mar.append(w_el("bottom", {W + "w": "45", W + "type": "dxa"}))
    mar.append(w_el("right", {W + "w": "80", W + "type": "dxa"}))
    tblPr.append(mar)
    tblPr.append(w_el("tblLook", {W + "val": "04A0", W + "firstRow": "1", W + "lastRow": "0", W + "firstColumn": "1", W + "lastColumn": "0", W + "noHBand": "0", W + "noVBand": "1"}))
    tbl.append(tblPr)

    tblGrid = w_el("tblGrid")
    for w in col_widths:
        tblGrid.append(w_el("gridCol", {W + "w": str(w)}))
    tbl.append(tblGrid)

    n_rows = len(rows)

    def build_row(cells, is_header=False, r_idx=-1):
        tr = w_el("tr")
        trPr = w_el("trPr")
        trPr.append(w_el("cantSplit"))
        if is_header:
            trPr.append(w_el("tblHeader"))
        trPr.append(w_el("jc", {W + "val": "center"}))
        tr.append(trPr)
        for c_i, val in enumerate(cells):
            tc = w_el("tc")
            tcPr = w_el("tcPr")
            tcPr.append(w_el("tcW", {W + "w": str(col_widths[c_i]), W + "type": "dxa"}))
            if is_header:
                tcB = w_el("tcBorders")
                tcB.append(w_el("bottom", {W + "val": "single", W + "sz": "4", W + "space": "0", W + "color": "000000"}))
                tcPr.append(tcB)
            tcPr.append(w_el("vAlign", {W + "val": "center"}))
            tc.append(tcPr)

            jc_val = (alignments[c_i] if alignments else ("left" if c_i == 0 else "center"))
            p = w_el("p")
            pPr = w_el("pPr")
            pPr.append(w_el("pStyle", {W + "val": "MDPI42tablebody"}))
            if is_header or (keep_together and r_idx < n_rows - 1):
                pPr.append(w_el("keepNext"))
            pPr.append(w_el("spacing", {W + "line": "240", W + "lineRule": "atLeast"}))
            pPr.append(w_el("jc", {W + "val": jc_val}))
            p.append(pPr)
            is_b = is_header or ((r_idx, c_i) in bold_cells)
            p.append(make_run(val, bold=is_b, sz="18"))
            tc.append(p)
            tr.append(tc)
        return tr

    tbl.append(build_row(headers, is_header=True))
    for r_i, row in enumerate(rows):
        tbl.append(build_row(row, is_header=False, r_idx=r_i))
    return tbl


def fix_eq1(eq_p):
    p = copy.deepcopy(eq_p)
    for t in p.findall(".//" + M + "t"):
        if t.text == "x":
            t.text = "u"
        elif t.text and "(x)" in t.text:
            t.text = t.text.replace("(x)", "(u)")
    return p


def fix_eq7(eq_p):
    p = copy.deepcopy(eq_p)
    om = p.find(M + "oMath")
    children = list(om)
    sSubs = [i for i, ch in enumerate(children) if ch.tag == M + "sSub"]
    if len(sSubs) >= 2:
        idx_f0 = sSubs[1]
        r1, r2, r3 = children[idx_f0 + 1], children[idx_f0 + 2], children[idx_f0 + 3]
        t1 = "".join(x.text or "" for x in r1.findall(".//" + M + "t"))
        t2 = "".join(x.text or "" for x in r2.findall(".//" + M + "t"))
        t3 = "".join(x.text or "" for x in r3.findall(".//" + M + "t"))
        if t1.strip() == "(" and t2.strip() == "x" and ")" in t3:
            om.remove(r1)
            om.remove(r2)
            for mt in r3.findall(".//" + M + "t"):
                if mt.text and ")" in mt.text:
                    mt.text = mt.text.replace(")", "", 1)
    return p


def fix_eq11(eq_p):
    p = copy.deepcopy(eq_p)
    om = p.find(M + "oMath")
    changed_num = False
    for mt in om.findall(".//" + M + "num//" + M + "t"):
        if mt.text and mt.text.strip() == "100":
            mt.text = "100%"
            changed_num = True
            break
    if changed_num:
        for mt in om.findall(".//" + M + "t"):
            if mt.text and "%" in mt.text and "100%" not in mt.text:
                mt.text = mt.text.replace("%", "").rstrip()
        children = list(om)
        for idx, ch in enumerate(children):
            if ch.tag == M + "f" and idx + 1 < len(children) and children[idx + 1].tag == M + "nary":
                om.insert(idx + 1, make_math_run(" · ", plain=True))
                break
    return p


def build_animals_header3(orig_h3_bytes):
    root = etree.fromstring(orig_h3_bytes)
    for bv in list(root.findall(".//" + W + "bidiVisual")):
        bv.getparent().remove(bv)
    tcs = root.findall(".//" + W + "tc")
    if len(tcs) >= 1:
        left_tc = tcs[0]
        for p in list(left_tc.findall(W + "p")):
            left_tc.remove(p)
        p = w_el("p")
        pPr = w_el("pPr")
        pPr.append(w_el("jc", {W + "val": "left"}))
        pPr.append(w_el("spacing", {W + "before": "0", W + "after": "0"}))
        p.append(pPr)
        r = w_el("r")
        rPr = w_el("rPr")
        rPr.append(w_el("rFonts", {W + "ascii": "Palatino Linotype", W + "hAnsi": "Palatino Linotype"}))
        rPr.append(w_el("b"))
        rPr.append(w_el("i"))
        rPr.append(w_el("color", {W + "val": "1B365D"}))
        rPr.append(w_el("sz", {W + "val": "44"}))
        r.append(rPr)
        r.append(w_el("t", text="animals"))
        p.append(r)
        left_tc.append(p)
    return etree.tostring(root, xml_declaration=True, encoding="UTF-8", standalone=True)


def count_words(text):
    return len(re.findall(r"[A-Za-z0-9]+(?:[.'’\-–][A-Za-z0-9]+)*", text))


# ==================== MANUSCRIPT CONTENT ====================
SIMPLE_SUMMARY_TEXT = (
    "Monitoring live body weight is essential for tracking broiler chicken growth, flock uniformity, "
    "and market readiness, yet manual catching and weighing is labor-intensive and stressful for birds. "
    "Non-contact weight estimation using standard color cameras offers a low-cost, welfare-friendly alternative, "
    "but it remains unclear whether adding a second camera angle or complex shape descriptors consistently improves accuracy. "
    "Using side- and top-view photographs of 203 broiler chickens without age inputs, we evaluated basic geometric, "
    "contour profile, and cross-view morphological features under a fixed gradient boosted decision tree benchmark, "
    "and tested robustness using random forests and linear ridge regression. "
    "A single top-view image already achieved strong accuracy, whereas side-view images alone performed poorly due to "
    "perspective distortion and posture variation. Under the fixed benchmark, combining both views and all shape features "
    "modestly reduced prediction error, mainly by curbing extreme errors; however, this benefit varied across modeling "
    "algorithms, and heavy birds remained underestimated. These findings guide practical camera placement and model "
    "selection for affordable, low-stress precision poultry weighing systems."
)

ABSTRACT_TEXT = (
    "To evaluate viewpoint configuration and interpretable morphological feature fusion for visual live-weight estimation "
    "of broilers from standard RGB images, we grouped 30 mask-derived descriptors into basic geometric (B, 10), contour "
    "profile (P, 12), and cross-view (I, 8) sets. Using 203 broilers (406 dual-view images) with in-image scale references "
    "and no age inputs, we compared four dual-view configurations and content-matched single-view baselines under frozen "
    "masks, a fixed-parameter gradient boosting decision tree (GBDT) reference regressor, and identical 3 × 5-fold "
    "age-stratified cross-validation, alongside random forest (RF) and ridge regression (Ridge) sensitivity checks. Under "
    "GBDT, dual-view B, B+P, B+I, and B+P+I achieved mean absolute errors (MAEs) of 55.42, 53.53, 54.45, and 51.67 g "
    "(full model: RMSE = 86.07 g, MAPE = 9.92%, {{math:R2}} = 0.941), while top-view B+P (56.52 g) vastly outperformed "
    "side-view B+P (189.90 g). Full fusion improved MAE over top-view B+P by 4.86 g (95% interval [1.23, 8.96] g), whereas "
    "RF reached 50.48 g with B+I (50.71 g with B) and Ridge performed best with top-view B+P (61.83 g). Top-view geometry "
    "dominates performance, and fusion gains are regressor-dependent."
)


def main():
    with zipfile.ZipFile(SRC_DOCX, "r") as zin:
        patched_media = localize_figures(zin)

        orig_doc = etree.fromstring(zin.read("word/document.xml"))
        orig_body = orig_doc.find(W + "body")
        orig_sectPr = copy.deepcopy(orig_body.find(W + "sectPr"))
        # Strip RTL <w:bidi/> so all tables and first-page header render LTR
        for bidi_el in list(orig_sectPr.findall(W + "bidi")):
            orig_sectPr.remove(bidi_el)

        fig_by_rid = {}
        eq_list = []
        for ch in orig_body:
            if ch.tag != W + "p":
                continue
            st_el = ch.find("./w:pPr/w:pStyle", NSMAP)
            st = st_el.attrib.get(W + "val", "") if st_el is not None else ""
            if st == "MDPI39equation":
                eq_list.append(copy.deepcopy(ch))
            blip = ch.find(".//" + A + "blip")
            if blip is not None:
                rid = blip.attrib.get(R + "embed")
                if rid:
                    fig_by_rid[rid] = copy.deepcopy(ch)

        assert len(eq_list) == 14, f"Expected 14 equations, found {len(eq_list)}"
        eq1 = fix_eq1(eq_list[0])
        eq2, eq3, eq4, eq5, eq6 = eq_list[1], eq_list[2], eq_list[3], eq_list[4], eq_list[5]
        eq7 = fix_eq7(eq_list[6])
        eq8, eq9, eq10 = eq_list[7], eq_list[8], eq_list[9]
        eq11 = fix_eq11(eq_list[10])
        eq12, eq13, eq14 = eq_list[11], eq_list[12], eq_list[13]

        new_doc = copy.deepcopy(orig_doc)
        body = new_doc.find(W + "body")
        for ch in list(body):
            body.remove(ch)

        def add(el):
            body.append(el)

        # ==================== FRONT MATTER ====================
        add(make_para("MDPI11articletype", "Article", italic_all=True))
        add(make_para("MDPI12title", "Incremental Evaluation of Viewpoint Configuration and Morphological Feature Fusion for Visual Live-Weight Estimation of Broiler Chickens"))
        add(make_para("MDPI13authornames", "[To be completed by authors: Full Author Names, Corresponding Author Indicator *, and ORCID IDs]"))
        add(make_para("MDPI16affiliation", "[To be completed by authors: Institutional Affiliations, Postal Addresses, and Corresponding Author Email]"))

        # Simple Summary (<= 200 words, mandatory in MDPI Animals)
        add(make_para("MDPI17abstract", "**Simple Summary:** " + SIMPLE_SUMMARY_TEXT))

        # Abstract (<= 200 words, single paragraph, no subheadings)
        add(make_para("MDPI17abstract", "**Abstract:** " + ABSTRACT_TEXT))

        # Keywords (3-10 keywords separated by semicolons)
        add(make_para("MDPI18keywords", "**Keywords:** broiler weight estimation; precision livestock farming; computer vision; morphological feature fusion; contour profile statistics; cross-view features; incremental evaluation; regressor sensitivity"))

        # ==================== 1. INTRODUCTION ====================
        add(make_para("MDPI21heading1", "1. Introduction", keep_next=True, keep_lines=True))

        add(make_para(
            "MDPI31text",
            "Live body weight of broiler chickens is a primary phenotypic indicator for monitoring growth trajectories, evaluating flock uniformity, and scheduling slaughter, forming a cornerstone of precision livestock farming (PLF). Although manual weighing yields direct measurements, repeated catching and handling are labor-intensive and can induce physiological stress that compromises animal welfare and growth performance. Automated platform scales and computer-vision estimation offer lower-intervention alternatives for continuous weight monitoring. Campbell et al. estimated broiler live weight from conventional top-view two-dimensional (2D) video features and machine learning, while Pasian et al. compared the operational efficiency and reliability of broiler weighing methods under commercial conditions [1,2]. However, voluntary platform scales remain vulnerable to behavioral sampling bias: Chedad et al. demonstrated that heavier broilers visit automatic weighing platforms significantly less frequently than lighter birds [3]. Non-contact visual estimation using standard color cameras therefore supports welfare-oriented poultry monitoring, while raising a fundamental methodological question: how to construct reliable, interpretable body-weight representations from limited image observations."
        ))

        add(make_para(
            "MDPI31text",
            "Conventional 2D visual weight estimation segments the bird foreground and maps morphological descriptors—such as projected area, perimeter, bounding-box extents, or fitted-ellipse axes—to body mass. Mollah et al. related projected body-surface pixels to broiler live weight [4]; Amraei et al. combined morphological descriptors with support vector regression and artificial neural networks [5,6], and subsequently derived six top-view body-shape features for transfer-function weight prediction [7]. These studies established that geometric cues extracted from standard red–green–blue (RGB) images can predict live weight. Nevertheless, because area, span, and contour-shape summaries are all computed from the same 2D silhouette, strong individual correlations with body weight do not guarantee independent predictive information. Whether newly engineered morphological descriptors genuinely add information beyond basic geometry must be verified through controlled incremental ablations on an identical sample cohort."
        ))

        add(make_para(
            "MDPI31text",
            "Recent research has continued advancing morphological feature extraction and machine-learning regression for poultry weighing. Setiaji et al. extracted geometric descriptors from chicken images and benchmarked random forest (RF) against competing regressors [8], whereas Küçüktopçu et al. evaluated supervised machine learning on physically measured back length and width alongside image-projected pixels in Anadolu-T broilers [9]. The fundamental distinction between manually measured morphometrics and image-derived silhouettes underscores the need to clearly define input provenance when interpreting prediction accuracy. For purely image-based workflows, attention should focus on how multi-level morphological descriptors are organized, on which baselines feature fusion delivers measurable net gains, and where those gains plateau."
        ))

        add(make_para(
            "MDPI31text",
            "Deep learning has substantially improved bird localization and instance segmentation in complex environments. Mask R-CNN extended object detection to direct instance-mask prediction [10]. In broiler weighing, Shams et al. integrated YOLO-based segmentation for automated on-site live-weight estimation [11]; Hewe et al. coupled YOLOv5 detection with image-based regression [12]; and Kuzu et al. investigated morphological image processing alongside YOLOv8 weight-class prediction, approximating continuous weight error from class outputs [13]. Because continuous regression, discrete weight classification, and detection workflows operate under distinct targets and error metrics, cross-study comparisons cannot rely solely on network architectures or single summary errors without accounting for task formulation."
        ))

        add(make_para(
            "MDPI31text",
            "Upstream segmentation accuracy and bird visibility directly govern the reliability of downstream morphological descriptors. Bumbálek et al. combined instance segmentation, visibility and activity filtering, and projected-area regression, validating the end-to-end pipeline on independent data [14], while Guo et al. developed machine-vision algorithms to restore broiler silhouettes occluded by feeding and drinking equipment [15]. Within mask-based frameworks, contour truncation or background mis-segmentation directly perturbs area, span, and contour-distribution statistics, and posture changes introduce additional observation noise. Consequently, regression error analyses must transparently report upstream segmentation status, inclusion criteria, and data-splitting protocols. Fixing upstream masks cleanly isolates feature- and regression-stage differences, but resulting errors must be distinguished from end-to-end generalization on unseen images."
        ))

        add(make_para(
            "MDPI31text",
            "Depth sensing and three-dimensional (3D) shape modeling represent an alternative route to capturing spatial volume. Mortensen et al. predicted broiler weight using 3D depth vision [16]; Wang et al. combined depth images, numerical integration, and backpropagation (BP) neural networks to estimate broiler body mass [17]; Zheng et al. leveraged single-view point clouds for individual live-chicken weight prediction [18]; and Jørgensen et al. inferred 3D spatial descriptors from 2D broiler carcass images via 3D statistical shape priors [19]. Unlike dedicated depth sensors, standard RGB cameras do not measure surface depth directly. Cross-view products or ratios constructed from side-view height and top-view width therefore represent 2D body-shape proxies that rely on spatial correspondence assumptions; their predictive utility must be demonstrated empirically through ablation rather than presumed from geometric naming."
        ))

        add(make_para(
            "MDPI31text",
            "Feature fusion integrates descriptors from complementary sources or granularities into a unified predictive model. Li et al. fused depth-image instance segmentation, handcrafted geometric features, and deep learned representations with a gradient boosting decision tree (GBDT) regressor for 63-day-old dwarf broilers [20], providing an informative precedent for multi-feature poultry weight estimation. Under low-cost standard RGB imaging, however, the incremental contributions of whole-silhouette basic geometry, longitudinal contour profile statistics, and cross-view combined descriptors remain insufficiently disentangled. Observing a lower mean error for a full feature set only indicates strong point performance under that specific setting; establishing whether an added feature group provides genuine net value requires quantifying bird-level paired error changes on the exact same cohort before and after adding that group."
        ))

        add(make_para(
            "MDPI31text",
            "Multi-view imaging and ensemble regression have likewise been explored across poultry species. Qiao et al. combined front-, top-, and side-view RGB images for constraint-free weight estimation of Pekin ducks [21], and Li et al. fed side- and dorsal-view descriptors of caged laying hens into multiple base regressors for ensemble prediction [22]. Given substantial differences in species morphology, camera viewpoints, and fusion levels, findings from ducks or laying hens do not automatically transfer to feature-level side-and-top concatenation in broilers. Incorporating content-matched single-view baselines is therefore essential: comparing single-view versus dual-view inputs at identical feature complexity before contrasting full dual-view fusion against the strongest single-view baseline cleanly separates the effect of adding a second viewpoint from that of adding cross-view interaction features."
        ))

        add(make_para(
            "MDPI31text",
            "Crucially, the practical payoff of feature fusion depends heavily on the functional structure of the regressor. Gradient boosting iteratively fits shallow additive trees to residuals, random forests aggregate deep randomized trees, and ridge regression (Ridge) mitigates linear multicollinearity through L2 coefficient shrinkage [23,24,25]. Because these model families differ fundamentally in how they handle collinear inputs, high-dimensional profile statistics, and pre-constructed product or ratio terms, feature increments observed under a single regressor cannot be assumed to be algorithm-invariant. Accordingly, rather than presupposing any single regressor or feature set as universally optimal, we adopt a fixed-parameter GBDT as a standardized reference regressor to hold model capacity constant while dissecting viewpoint and feature-group increments, and subsequently introduce RF and Ridge in cross-regressor sensitivity analyses to define the model-dependent boundaries of fusion gains."
        ))

        add(make_para(
            "MDPI31text",
            "From a statistical evaluation standpoint, data-splitting strategies and repeated model selection can introduce substantial bias. Roberts et al. emphasized aligning cross-validation structure with data dependence and intended deployment [26], while Cawley and Talbot demonstrated that repeated feature selection or hyperparameter tuning on cross-validation estimates induces overfitting and selection bias in finite samples [27]. In multi-feature fusion studies, inconsistent sample subsets or folds confound feature increments with sampling variance, and iterative out-of-fold feature pruning can inflate apparent gains. We therefore fix a common bird cohort, identical age-stratified splits, and pre-specified feature groups, reporting bird-level paired error differences with bootstrap resampling intervals and interpreting all findings cautiously as controlled exploratory benchmark evidence."
        ))

        add(make_para(
            "MDPI31text",
            "In summary, this study investigates the incremental boundaries of interpretable morphological features and viewpoint configurations for broiler visual weight estimation under standard RGB imaging. Conducted as a controlled proof-of-concept benchmark with in-image scale references, the protocol deliberately isolates feature- and viewpoint-level information limits from commercial barn occlusions and extrinsic calibration drift. On a common cohort of 203 broilers with dual-view scale references and without age or historical weight inputs, we partition descriptors into basic geometric (B), contour profile (P), and cross-view combined (I) groups, evaluate four dual-view configurations and content-matched single-view baselines under a fixed GBDT reference regressor, and verify cross-model sensitivity with RF and Ridge. Specifically, we (1) establish a transparent B/P/I morphological feature hierarchy with content-matched single- versus dual-view baselines; (2) separate overall fusion gains from conditional P and I group increments using bird-level paired resampling; and (3) characterize severe single-view asymmetry and regressor-dependent fusion boundaries to guide practical camera layout and model selection for low-cost PLF weighing systems. Pixel-scale controls and exploratory analyses of relatively low-weight birds are provided in the Supplementary Materials, keeping all main-text conclusions strictly anchored to the in-image scale-converted benchmark."
        ))

        # ==================== 2. MATERIALS AND METHODS ====================
        add(make_para("MDPI21heading1", "2. Materials and Methods", keep_next=True, keep_lines=True))

        # 2.1
        add(make_para("MDPI22heading2", "2.1. Method Overview and Morphological Feature Grouping", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Thirty interpretable morphological descriptors were extracted from paired side-view and top-view RGB images of each broiler and partitioned into three groups by geometric hierarchy and computational origin: basic geometric features (B, 10 features), contour profile statistics (P, 12 features), and cross-view combined features (I, 8 features). Feature indices, group assignments, viewpoint origins, definitions, and scale-converted physical units are listed in Table 1. Throughout this study, standard deviation (SD) descriptors along the normalized longitudinal profile were computed using the population definition (ddof = 0) to quantify dispersion across sampled contour positions."
        ))

        # Table 1 (5-column structured table, LTR)
        add(make_para("MDPI41tablecaption", "**Table 1.** Grouping, viewpoint source, definitions, and physical units of the 30 dual-view morphological features.", keep_next=True))
        t1_headers = ["No.", "Group", "View", "Feature Name", "Physical Unit"]
        t1_rows = [
            ["1", "B", "Side", "Side-view contour area", "cm²"],
            ["2", "B", "Side", "Side-view bounding box width", "cm"],
            ["3", "B", "Side", "Side-view bounding box height", "cm"],
            ["4", "B", "Side", "Side-view minimum-area rectangle long side", "cm"],
            ["5", "B", "Side", "Side-view minimum-area rectangle short side", "cm"],
            ["6", "B", "Top", "Top-view contour area", "cm²"],
            ["7", "B", "Top", "Top-view bounding box width", "cm"],
            ["8", "B", "Top", "Top-view bounding box height", "cm"],
            ["9", "B", "Top", "Top-view minimum-area rectangle long side", "cm"],
            ["10", "B", "Top", "Top-view minimum-area rectangle short side", "cm"],
            ["11", "P", "Side", "Sum of side-view heights", "cm"],
            ["12", "P", "Side", "Mean nonzero side-view height", "cm"],
            ["13", "P", "Side", "Maximum side-view height", "cm"],
            ["14", "P", "Side", "SD of nonzero side-view heights", "cm"],
            ["15", "P", "Side", "Fraction of nonzero side-view heights", "Dimensionless"],
            ["16", "P", "Side", "Sum of squared side-view heights", "cm²"],
            ["17", "P", "Top", "Sum of top-view widths", "cm"],
            ["18", "P", "Top", "Mean nonzero top-view width", "cm"],
            ["19", "P", "Top", "Maximum top-view width", "cm"],
            ["20", "P", "Top", "SD of nonzero top-view widths", "cm"],
            ["21", "P", "Top", "Fraction of nonzero top-view widths", "Dimensionless"],
            ["22", "P", "Top", "Sum of squared top-view widths", "cm²"],
            ["23", "I", "Dual", "Sum of paired span products", "cm²"],
            ["24", "I", "Dual", "Maximum paired span product", "cm²"],
            ["25", "I", "Dual", "SD of paired span products", "cm²"],
            ["26", "I", "Dual", "Product of maximum height and width", "cm²"],
            ["27", "I", "Dual", "Mean valid width-to-height ratio", "Dimensionless"],
            ["28", "I", "Dual", "SD of valid width-to-height ratios", "Dimensionless"],
            ["29", "I", "Dual", "Maximum valid width-to-height ratio", "Dimensionless"],
            ["30", "I", "Dual", "Minimum valid width-to-height ratio", "Dimensionless"],
        ]
        add(make_table(t1_headers, t1_rows, [750, 900, 1000, 6215, 1600], alignments=["center", "center", "center", "left", "center"]))
        add(make_para(
            "MDPI43tablefooter",
            "Note: B = basic geometric features (10 dual-view, 5 per single view); P = contour profile statistics (12 dual-view, 6 per single view); I = cross-view combined features (8 features, dual-view only); SD = population standard deviation (ddof = 0). Groups P and I share the orientation-normalized 100-point contour profiles, but I is computed directly from the paired profiles rather than from the summary vector of P. Detailed calculations and scale conversion are given in Sections 2.3 and 2.4."
        ))

        add(make_para(
            "MDPI31text",
            "The overall estimation pipeline is illustrated in Figure 1. Binary chicken body masks were first extracted using a lightweight instance segmentation network (YOLOv8n-seg) with fixed weights. Basic geometric descriptors (B) were computed directly in the original image plane, whereas contour profile statistics (P) and cross-view combined descriptors (I) were derived from orientation-normalized 100-point span profiles. Following in-image physical scale conversion, feature vectors were concatenated according to each experimental configuration. In the primary evaluation, a fixed-parameter GBDT served as the standardized reference regressor to isolate viewpoint and feature-group effects across identical splits on the 203-bird cohort, complemented by content-matched single-view baselines and cross-regressor sensitivity checks."
        ))

        # Figure 1
        add(fig_by_rid["rId8"])
        add(make_para(
            "MDPI51figurecaption",
            "**Figure 1.** Dual-view morphological feature fusion and fixed GBDT reference framework. (**a**) Dual-view RGB images are segmented by a frozen YOLOv8n-seg network to extract B (10), P (12), and I (8) descriptors, which are scale-converted using in-image scale references prior to concatenation (schematic labels *s*ᵢ, *h*ᵢ, and *w*ᵢ correspond to normalized sample height {{math:h_j}} and width {{math:w_j}} at position {{math:j}} in Section 2.4). (**b**) Fixed-parameter GBDT reference regressor (200 trees, learning rate 0.05; dashed arrows and *r*₁…*r*₂₀₀ denote iterative training residuals, distinct from the width-to-height ratio {{math:r_j}} in Equation (3)). Primary experiments include dual-view ablations and content-matched single-view baselines."
        ))

        # 2.2
        add(make_para("MDPI22heading2", "2.2. Data Acquisition and Study Cohort", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Source data were collected from 226 Chinese small-sized white-feathered broiler chickens spanning 1 to 5 weeks of age. For each bird, one sequentially captured side-view RGB image, one top-view RGB image, and one live body weight measured on an electronic scale were recorded and linked via a unique individual bird identifier. Following an integrity check of in-image planar scale references, 203 broilers with valid scale references in both views formed the primary evaluation cohort (406 images in total); the remaining 23 birds were excluded from primary modeling due to missing or invalid scale references. Live weights in the primary cohort ranged from 108.49 to 1768.20 g (sample-weighted mean: 480.48 g). Age-week sample counts and weight distributions are summarized in Table 2 and Figure 2."
        ))

        # Table 2
        add(make_para("MDPI41tablecaption", "**Table 2.** Age-week composition and live body-weight distribution of the primary experimental cohort.", keep_next=True))
        t2_headers = ["Age (Weeks)", "Number of Birds", "Mean Weight (g)", "Weight Range (g)"]
        t2_rows = [
            ["1", "59", "143.00", "108.49–170.94"],
            ["2", "60", "348.70", "248.40–401.60"],
            ["3", "46", "586.29", "419.80–781.80"],
            ["4", "23", "871.04", "554.60–998.20"],
            ["5", "15", "1411.70", "1110.00–1768.20"],
            ["Total / Overall", "203", "480.48", "108.49–1768.20"],
        ]
        add(make_table(t2_headers, t2_rows, [2100, 2300, 2600, 3465], alignments=["center", "center", "center", "center"], bold_cells={(5, 0), (5, 1), (5, 2), (5, 3)}, keep_together=True))
        add(make_para(
            "MDPI43tablefooter",
            "Note: Each bird contributed exactly one dual-view image pair and one ground-truth weight; the independent statistical evaluation unit is the individual bird. Age week was used solely to describe cohort composition and construct age-stratified cross-validation folds, and was excluded from all visual regression inputs."
        ))

        # Figure 2
        add(fig_by_rid["rId9"])
        add(make_para(
            "MDPI51figurecaption",
            "**Figure 2.** Age-week and body-weight composition of the primary cohort ({{math:n}} = 203). (**a**) Number of birds per age week. (**b**) Weekly mean body weight (filled circles) and observed minimum-to-maximum range (vertical bars; not standard deviations or confidence intervals)."
        ))

        add(make_para(
            "MDPI31text",
            "All images were acquired using the rear wide-angle main camera of a single iPhone 15 smartphone (Apple Inc., Cupertino, CA, USA) at a native resolution of 5712 × 4284 pixels, with a physical focal length of 5.96 mm (35 mm equivalent: 26 mm), aperture f/1.6, flash disabled, and automatic exposure enabled (representative single-frame EXIF example: shutter speed ~1/121 s, ISO 100; exposure parameters varied automatically across frames). Ground-truth live weights were measured using two electronic scales: a Suofei SF-400C (capacity 500 g, display resolution 0.01 g) and a Bailunsi BWS-snr (capacity 6 kg). Note that nominal display readability does not equate to true live-bird weighing accuracy under standing movement."
        ))

        add(make_para(
            "MDPI31text",
            "Figure 3 illustrates the dual-view acquisition setup. During a single weighing session, each broiler stood on the electronic scale platform while the operator captured side-view and top-view photographs sequentially using the same handheld smartphone, with the known scale-platform dimensions serving as an in-image 2D planar reference. Because the two views were captured sequentially rather than simultaneously and the reference lies on the platform plane rather than on the bird surface, scale conversion provides an approximate planar pixel density rather than direct 3D depth measurement. All comparative experiments were strictly restricted to the 203 birds possessing valid dual-view references to guarantee exact sample alignment across configurations."
        ))

        # Figure 3
        add(fig_by_rid["rId10"])
        add(make_para(
            "MDPI51figurecaption",
            "**Figure 3.** Schematic of 2D RGB side-view and top-view acquisition. The two camera icons depict sequential shooting positions of the same handheld iPhone 15 during a single weighing session (non-synchronous capture). Paired images and electronic-scale readings are matched by bird ID, with the known scale platform edge or diameter serving as an in-image planar scale reference."
        ))

        # 2.3
        add(make_para("MDPI22heading2", "2.3. YOLOv8n-seg Instance Segmentation and Contour Orientation Normalization", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Chicken body instance segmentation was performed using the lightweight YOLOv8n-seg architecture from the Ultralytics YOLOv8 framework [28]. The network comprises a Conv/C2f/SPPF backbone, a multi-scale Feature Pyramid Network and Path Aggregation Network (FPN + PAN) neck, and a Segment head predicting bounding boxes and prototype-based instance masks. Configured for a single target class (chicken_body), the network was initialized from official pretrained weights (yolov8n-seg.pt) and fine-tuned on annotated broiler images. Segmentation weights were then held strictly frozen across all downstream feature extraction and weight regression comparisons."
        ))

        add(make_para(
            "MDPI31text",
            "The segmentation dataset consisted of 452 annotated images split into 362 training and 90 validation images. Fine-tuning used an input size of imgsz = 1024 pixels, maximum epochs = 100, batch size = 6, early-stopping patience = 30, optimizer = auto, random seed = 0, and automatic mixed precision (Ultralytics version 8.4.49), selecting the best validation checkpoint (best.pt) for inference. The segmentation split was created independently of downstream regression cross-validation; image overlap between the two stages is explicitly audited in Section 2.7."
        ))

        add(make_para(
            "MDPI31text",
            "During inference via model.predict (imgsz = 1024 pixels, confidence threshold = 0.25, retina_masks = True), candidate masks were resized to the original image dimensions using bilinear interpolation, binarized at a threshold of 0.5, and filtered to retain the single foreground instance with the largest pixel area. Each binary mask was then post-processed in OpenCV with one morphological closing followed by one opening using a 5 × 5 all-ones structuring element, and filled along its largest external contour. Figure 4 summarizes the network architecture and study-specific mask post-processing pipeline. Regression ablations exclusively reused these fixed masks without iterative refinement."
        ))

        # Figure 4
        add(fig_by_rid["rId11"])
        add(make_para(
            "MDPI51figurecaption",
            "**Figure 4.** YOLOv8n-seg instance segmentation architecture and study-specific mask post-processing workflow. The standard network diagram (top) was redrawn according to the official Ultralytics configuration [28] following the segmentation-head schematic style of Liang et al. [29], without architectural modifications; the bottom panel details the binary mask post-processing steps and inference settings applied in this study."
        ))

        add(make_para(
            "MDPI31text",
            "For contour orientation normalization, the largest external contour was extracted using OpenCV findContours, its rotated minimum-area bounding rectangle vertices were obtained via minAreaRect and boxPoints, and the bird principal axis was aligned horizontally via getPerspectiveTransform and warpPerspective (nearest-neighbor interpolation). Head-to-tail polarity followed acquisition conventions (left-to-right in side view; top-to-bottom in top view): if the absolute projection of the principal axis onto the expected direction fell below 0.5, the rectangle edge more aligned with the expected direction was selected, and profiles with reversed polarity were flipped. No separate head-keypoint detection network was employed."
        ))

        add(make_para(
            "MDPI31text",
            "Let {{math:v}} index the viewpoint (side or top) and {{math:u}} denote the image column coordinate along the horizontally aligned body axis. For each column containing foreground pixels, the transverse span is defined as:"
        ))
        add(eq1)
        add(make_para(
            "MDPI31text",
            "where {{math:l_v(u)}} is the foreground span at column {{math:u}} in view {{math:v}} (pixels), and {{math:y_max(u)}} and {{math:y_min(u)}} are the maximum and minimum vertical coordinates of foreground pixels in that column (empty columns are assigned 0). Longitudinal column coordinates were normalized to [0, 1] and linearly interpolated onto 100 equally spaced sample points to form the side-view height profile and top-view width profile. Crucially, the normalized index denotes relative position along the projected contour and does not guarantee exact anatomical cross-sectional correspondence across views. When proportional image rescaling occurred during processing, pixel dimensions were restored using the original-to-processed long-edge ratio."
        ))

        # 2.4
        add(make_para("MDPI22heading2", "2.4. Morphological Feature Calculation and In-Image Scale Conversion", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Basic geometric features (B) were extracted from the original-plane binary mask, yielding 5 descriptors per view (10 dual-view total): maximum external contour area (contourArea), axis-aligned bounding-box width and height (boundingRect), and rotated minimum-area rectangle long and short sides (minAreaRect). While group B concisely captures overall silhouette extent, it does not represent local thickness variation along the body axis. Contour profile statistics (P) therefore extracted 6 summary metrics per view (12 dual-view total) from each 100-point span profile: sum, mean of nonzero spans, maximum span, population SD of nonzero spans (ddof = 0), fraction of nonzero points, and sum of squared spans (computed over all 100 points for sums and over nonzero points for mean and SD). Because all 100 points are nonzero for fully filled silhouettes—making the sum proportional to the mean and linking the sum of squares algebraically to the mean and variance—nominal feature dimensionality in P exceeds independent information degrees of freedom and must be tested via ablation."
        ))

        add(make_para(
            "MDPI31text",
            "Cross-view combined features (I, 8 features) were constructed jointly from the paired 100-point profiles of each bird without introducing additional sensors. Let {{math:j}} = 1, …, 100 denote the normalized longitudinal sample index, and let {{math:h_j}} and {{math:w_j}} denote the side-view height and top-view width at position {{math:j}} (computed in pixels and subsequently converted to physical units). The paired span product {{math:q_j}} (cm² after conversion) and top-to-side width-to-height ratio {{math:r_j}} (dimensionless) are defined as:"
        ))
        add(eq2)
        add(eq3)
        add(make_para(
            "MDPI31text",
            "where {{math:eps}} = {{math:1e-6}} ensures numerical stability and {{math:r_j}} is evaluated only at valid positions where both spans are strictly positive. Group I comprises the sum, maximum, and population SD of {{math:q_j}}; the product of maximum side height and maximum top width; and the mean, population SD, maximum, and minimum of valid {{math:r_j}}. Because the sum of {{math:q_j}} aggregates across 100 normalized indices without multiplying by physical body length, its unit is area (cm²) rather than volume; group I should therefore be interpreted as pre-engineered 2D multiplicative and ratio interaction proxies rather than true 3D volumetric measurements."
        ))

        add(make_para(
            "MDPI31text",
            "Figure 5 illustrates the extraction of B, P, and I descriptors for sample B088 (observed live weight: 365.80 g), objectively selected as the median-ranked bird (rank 102 of 203) by observed weight rather than by model error."
        ))

        # Figure 5 (formerly Fig 6, now 100% localized to English!)
        add(fig_by_rid["rId13"])
        add(make_para(
            "MDPI51figurecaption",
            "**Figure 5.** Extraction of dual-view B, P, and I morphological features illustrated on median-weight sample B088 (observed weight: 365.80 g). (**a**,**b**) Cropped side-view and top-view images showing the segmented mask contour (blue solid line), axis-aligned bounding box (ochre solid line), and rotated minimum-area rectangle (purple dashed line) for group B. (**c**,**d**) Orientation-normalized 100-point side-view height and top-view width profiles for group P. (**e**,**f**) Paired span product and valid width-to-height ratio curves for group I. Vertical axes are expressed in scale-converted physical units; horizontal relative positions do not imply exact anatomical cross-sectional alignment."
        ))

        add(make_para(
            "MDPI31text",
            "To correct pixel-scale variation caused by changes in shooting distance, planar physical scale conversion was performed using the known dimensions of the in-image electronic scale platform. Among the 203 primary-cohort birds, 59 were photographed on a circular 12.0 cm diameter pan (SF-400C), 138 on a 25.3 cm × 20.2 cm rectangular platform (BWS-snr), and 6 on a recorded 25.0 cm × 19.0 cm rectangular reference. Given the measured pixel span {{math:p_v}} (pixels) of a known physical reference length {{math:L_v}} (cm) in view {{math:v}}, the planar pixel density {{math:s_v}} (pixels/cm) and conversions of length-type ({{math:l_px}} → {{math:l_cm}}) and area-type ({{math:A_px2}} → {{math:A_cm2}}) features are:"
        ))
        add(eq4)
        add(eq5)
        add(eq6)
        add(make_para(
            "MDPI31text",
            "Specifically, length-type B and P features were divided by {{math:s_v}}, area and squared-span sums were divided by {{math:s_v}}², and nonzero fractions remained unchanged. In group I, product-type features were divided by {{math:s_side}} · {{math:s_top}}, while width-to-height ratios were multiplied by {{math:s_side}} / {{math:s_top}}. This conversion establishes dimensional consistency across viewpoints on the reference plane, but cannot fully eliminate geometric errors induced by bird elevation above the scale platform, oblique camera tilt, or wide-angle perspective distortion."
        ))

        # 2.5
        add(make_para("MDPI22heading2", "2.5. Fusion Configurations and Fixed GBDT Reference Regressor", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Feature fusion was implemented via feature-column concatenation. Four core dual-view configurations were evaluated: B (10 features), B+P (22 features), B+I (18 features), and full B+P+I (30 features). Here, B → B+P tests the incremental contribution of contour profile statistics beyond basic geometry, and B+P → B+P+I evaluates cross-view combinations beyond B+P; complementary paths B → B+I and B+I → B+P+I assess whether incremental gains depend on the existing baseline. Four content-matched single-view controls—side-view B, top-view B (5 features each), side-view B+P, and top-view B+P (11 features each)—were evaluated alongside the dual-view models (8 input configurations total). All feature sets were pre-specified without out-of-fold feature selection and tested on the exact same 203-bird cohort."
        ))

        add(make_para(
            "MDPI31text",
            "To isolate changes in viewpoint and morphological representation under a controlled, constant model capacity, a fixed-parameter GBDT [23] implemented in scikit-learn (version 1.7.2) [30] was designated as the standardized reference regressor for primary comparisons. Hyperparameters were fixed across all configurations without per-configuration tuning: number of trees {{math:M}} = 200, learning rate {{math:eta}} = 0.05, maximum tree depth = 3, minimum samples per leaf = 1, subsample ratio = 1.0, squared-error loss, and random seed = 42. Training-fold median imputation and the regressor were encapsulated within a single pipeline fitted exclusively on training folds; neither age nor historical weights were provided. The additive GBDT prediction takes the form:"
        ))
        add(eq7)
        add(make_para(
            "MDPI31text",
            "where {{math:bx}} is the concatenated morphological feature vector, {{math:F_M(bx)}} is the predicted live weight (g), {{math:F_0}} is the initial constant prediction equal to the training-fold mean observed weight (g), {{math:f_m(bx)}} is the residual prediction of the {{math:m}}-th regression tree (g), and {{math:eta}} is the dimensionless learning rate. Segmentation inference verification was executed on an NVIDIA A30 GPU (NVIDIA Corp., Santa Clara, CA, USA) with PyTorch 2.5.1, OpenCV 4.13.0, and NumPy 2.2.5; regression modeling and statistical analyses were conducted in Python 3.10.20 using NumPy 2.2.5, pandas 2.3.3, and scikit-learn 1.7.2."
        ))

        # 2.6
        add(make_para("MDPI22heading2", "2.6. Cross-Validation Split and Paired Statistical Analysis", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Predictive performance was evaluated using 3-repeat 5-fold age-stratified cross-validation (random seeds 42, 2026, and 3407). Within each repeat, every bird received exactly one out-of-fold prediction, and all viewpoint and feature configurations shared identical training/validation splits. This scheme estimates within-domain out-of-fold generalization across unseen regression subjects under consistent acquisition conditions, rather than external cross-batch or cross-house generalization."
        ))

        add(make_para(
            "MDPI31text",
            "Within each repeat, out-of-fold predictions across all {{math:N}} = 203 birds were aggregated to compute five standard metrics: mean absolute error (MAE), root mean square error (RMSE), mean absolute percentage error (MAPE), mean signed bias (Bias), and coefficient of determination ({{math:R2}}). Letting {{math:y_i}} and {{math:yhat_i}} denote observed and predicted weights (g) of bird {{math:i}} ({{math:i}} = 1, …, {{math:N}}), {{math:ybar}} denote cohort mean observed weight (g), and {{math:e_i}} denote signed error (positive indicating overestimation, negative indicating underestimation), the metrics are given by:"
        ))
        add(eq8)
        add(eq9)
        add(eq10)
        add(eq11)
        add(eq12)
        add(eq13)
        add(make_para(
            "MDPI31text",
            "MAE, RMSE, and Bias are expressed in grams (g), MAPE in percent (%), and {{math:R2}} is dimensionless. MAE is reported as the mean ± sample SD across the 3 repeats (denominator = 2, reflecting split sensitivity), while other metrics are reported as 3-repeat means; repeated splits do not increase the effective independent sample size. To characterize individual-level error dispersion, each bird's absolute error was first averaged across the 3 repeats, and the median, 90th percentile, and 95th percentile (linear interpolation) alongside bird-level win/loss counts were computed across the 203 birds. Scatter and residual plots depict out-of-fold predictions from Repeat 1 (seed 42) rather than cherry-picking a best repeat or pooling 609 non-independent observations."
        ))

        add(make_para(
            "MDPI31text",
            "Paired incremental comparisons between configurations were likewise performed at the individual bird level: after averaging each bird's absolute error across the 3 repeats, paired differences (baseline minus candidate, so positive values indicate error reduction by the candidate) were subjected to 10,000 bird-level bootstrap resamples with replacement (seed 20261123), taking the 2.5th and 97.5th percentiles as nominal 95% intervals. Four primary comparisons (top-view B+P → dual-view B+P, B → B+P, B+P → B+P+I, and top-view B+P → B+P+I) and two supplementary comparisons (B → B+I and B+I → B+P+I) were pre-specified. Because these intervals are conditioned on frozen upstream masks and fixed cross-validation folds—excluding full pipeline retraining variance and without multiplicity adjustment—they are interpreted as exploratory empirical evidence; intervals spanning zero indicate insufficient evidence to establish improvement direction."
        ))

        # 2.7
        add(make_para("MDPI22heading2", "2.7. Segmentation Quality Control and Data-Overlap Audit", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Provenance auditing revealed that all 406 images from the 203 primary-cohort broilers appeared in the YOLOv8n-seg fine-tuning dataset, with 325 images (80.0%) located in the segmentation training split and 81 in the validation split. Consequently, cross-validation strictly isolates the downstream weight-regression stage rather than the upstream instance-segmentation stage. Primary results therefore represent controlled feature-representation and regression comparisons conditioned on fixed masks, and must not be equated with end-to-end generalization accuracy on completely unseen images."
        ))

        add(make_para(
            "MDPI31text",
            "To quantify agreement between fixed predicted masks and manual LabelMe polygon annotations, intersection over union (IoU) was computed per image. Letting {{math:S_pred}} and {{math:S_ref}} denote predicted and manually annotated foreground pixel sets (with rasterized manual polygons undergoing identical 5 × 5 closing, opening, and largest-contour filling), {{math:cap}} and {{math:cup}} denote set intersection and union, and {{math:absS}} denote pixel cardinality:"
        ))
        add(eq14)
        add(make_para(
            "MDPI31text",
            "During mask quality control across the 406 images, 70 top-view annotations exhibited a 90° orientation offset and were pixel-aligned prior to IoU evaluation. Two additional top-view images (B159 and B203) contained localized black occlusions that broke exact alignment with the original polygon annotations; these two frames were excluded solely from the primary IoU summary (retaining 404 valid images: 203 side-view and 201 top-view), while the full 406-image IoU summary is reported alongside. Exclusion applied strictly to image corruption—all low-IoU segmentation cases (such as B216) were retained—and did not alter the 203-bird regression cohort."
        ))

        # 2.8
        add(make_para("MDPI22heading2", "2.8. Cross-Regressor Sensitivity Analysis", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Because primary ablations fixed GBDT as the standardized reference regressor, we evaluated whether observed viewpoint and feature-fusion trends generalized across distinct model families by adding random forest (RF) [24] and ridge regression (Ridge) [25] on the exact same 203-bird cohort, scale-converted features, and 3 × 5-fold splits. Five configurations were evaluated per regressor—top-view B+P and dual-view B, B+P, B+I, and B+P+I—yielding 225 model fits (3 regressors × 5 configurations × 3 repeats × 5 folds) and 9135 out-of-fold predictions. Hyperparameters for all three regressors were fixed prior to fitting ([To be completed by authors: exact fixed RF parameters (n_estimators, max_depth, max_features) and Ridge regularization parameter {{math:alpha}} from the original experiment script]). GBDT and RF applied training-fold median imputation, whereas Ridge additionally applied training-fold mean–variance standardization. Paired MAE improvements of full B+P+I relative to baselines were estimated using the same 10,000-iteration bird-level bootstrap procedure (Section 2.6). This analysis was designed to probe regressor sensitivity of feature-fusion conclusions rather than conduct a hyperparameter-tuned algorithm benchmark."
        ))

        # ==================== 3. RESULTS ====================
        add(make_para("MDPI21heading1", "3. Results", keep_next=True, keep_lines=True))

        # 3.1
        add(make_para("MDPI22heading2", "3.1. Consistency Between Fixed Segmentation Masks and Manual Annotations", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Table 3 summarizes IoU agreement between post-processed predicted masks and manual annotations across the 404 quality-controlled images. Mean IoU reached 0.9710 in side view and 0.9670 in top view (medians: 0.9758 and 0.9816), confirming high overall silhouette alignment for downstream feature extraction. Nevertheless, notable segmentation errors persisted in the lower tail—top-view minimum IoU dropped to 0.3437 (with sample B216 recording a top-view IoU of 0.5557), and side-view minimum IoU dropped to 0.6325—indicating sporadic background inclusion or contour truncation. Including the two locally occluded top-view frames (B159 and B203) yielded an all-406 top-view mean IoU of 0.9658. Given the train/validation overlap noted in Section 2.7, Table 3 documents upstream mask consistency rather than independent test-set segmentation accuracy; full per-image IoU records are provided in Supplementary Material S5."
        ))

        # Table 3
        add(make_para("MDPI41tablecaption", "**Table 3.** IoU consistency between post-processed predicted masks and manual polygon annotations in the primary cohort.", keep_next=True))
        t3_headers = ["View", "Valid Images", "Mean ± SD", "Median", "Minimum", "Maximum"]
        t3_rows = [
            ["Side", "203", "0.9710 ± 0.0279", "0.9758", "0.6325", "0.9888"],
            ["Top", "201", "0.9670 ± 0.0630", "0.9816", "0.3437", "0.9888"],
        ]
        add(make_table(t3_headers, t3_rows, [1400, 1700, 2565, 1600, 1600, 1600], alignments=["center", "center", "center", "center", "center", "center"], keep_together=True))
        add(make_para(
            "MDPI43tablefooter",
            "Note: Manual polygons were rasterized and subjected to identical 5 × 5 closing/opening and largest-contour filling. Images with IoU < 0.90, < 0.75, and < 0.50 numbered 3, 1, and 0 in side view, and 6, 3, and 1 in top view, respectively. All valid images (including low-IoU cases) were retained in statistics and downstream regression; including B159 and B203 gave an all-406 top-view mean IoU of 0.9658."
        ))

        # 3.2
        add(make_para("MDPI22heading2", "3.2. Dual-View Morphological Fusion Under the Fixed GBDT Benchmark", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Table 4 reports out-of-fold live-weight estimation performance for the four dual-view configurations under the fixed-parameter GBDT reference regressor. Basic geometry alone (B, 10 features) yielded an MAE of 55.42 ± 2.65 g, RMSE of 95.64 g, and {{math:R2}} of 0.928. Adding contour profile statistics (B+P, 22 features) or cross-view combinations (B+I, 18 features) individually lowered point MAE to 53.53 ± 3.54 g and 54.45 ± 2.57 g, respectively. Incorporating all three groups (B+P+I, 30 features) achieved the lowest point error within the GBDT benchmark: MAE = 51.67 ± 3.00 g (~6.8% lower than B), RMSE = 86.07 g, MAPE = 9.92%, and {{math:R2}} = 0.941."
        ))

        # Table 4
        add(make_para("MDPI41tablecaption", "**Table 4.** Out-of-fold weight estimation performance of four dual-view morphological configurations under the fixed GBDT reference regressor.", keep_next=True))
        t4_headers = ["Configuration", "Features", "MAE (g)", "RMSE (g)", "MAPE (%)", "R²"]
        t4_rows = [
            ["B", "10", "55.42 ± 2.65", "95.64", "10.34", "0.928"],
            ["B+P", "22", "53.53 ± 3.54", "89.89", "10.43", "0.936"],
            ["B+I", "18", "54.45 ± 2.57", "92.44", "10.23", "0.932"],
            ["B+P+I", "30", "51.67 ± 3.00", "86.07", "9.92", "0.941"],
        ]
        add(make_table(t4_headers, t4_rows, [1750, 1300, 2265, 1750, 1700, 1700], alignments=["left", "center", "center", "center", "center", "center"], bold_cells={(3, 2), (3, 3), (3, 4), (3, 5)}, keep_together=True))
        add(make_para(
            "MDPI43tablefooter",
            "Note: All models shared the same 203 birds, frozen masks, and 3 × 5-fold age-stratified splits without age inputs. MAE is reported as mean ± sample SD across 3 repeats; other metrics are 3-repeat means. Bold values mark the best point estimates within the GBDT benchmark. Paired differences reported in the text were computed from unrounded values and may differ by 0.01 g from differences between rounded table entries."
        ))

        add(make_para(
            "MDPI31text",
            "Although full B+P+I ranked best across all four metrics under GBDT, intermediate ablations exhibited metric divergence: B+P improved MAE and RMSE relative to B, yet slightly increased MAPE from 10.34% to 10.43%, reflecting differing contributions of lighter versus heavier birds to relative versus absolute errors."
        ))

        # 3.3
        add(make_para("MDPI22heading2", "3.3. Paired Incremental Contributions of Contour Profile and Cross-View Features", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Figure 6 displays bird-level paired MAE improvements and nominal 95% bootstrap intervals for added feature groups under the fixed GBDT benchmark. Adding contour profile statistics P on top of B+I (B+I → B+P+I) yielded a mean paired MAE reduction of 2.78 g with a nominal 95% interval of [0.50, 5.11] g, lying entirely above zero and indicating interval-supported conditional value for profile statistics beyond basic geometry and cross-view terms. Relative to dual-view basic geometry B, full B+P+I (B → B+P+I) reduced MAE by 3.75 g (nominal 95% interval [0.40, 7.18] g)."
        ))

        # Figure 6 (localized x-axis label!)
        add(fig_by_rid["rIdFigure7PairedOnly20261127"])
        add(make_para(
            "MDPI51figurecaption",
            "**Figure 6.** Bird-level paired MAE improvements and nominal 95% bootstrap intervals for incremental feature additions under the fixed GBDT benchmark ({{math:n}} = 203, identical 3 × 5-fold splits). Filled circles represent mean paired error differences (baseline minus candidate; positive values indicate improvement by the right-hand configuration) and the vertical dashed line denotes zero improvement. Intervals were derived from 10,000 bird-level bootstrap resamples without full retraining variance or multiplicity adjustment; the top two rows denote primary comparisons and the bottom two denote supplementary comparisons."
        ))

        add(make_para(
            "MDPI31text",
            "In contrast, the remaining single-step additions produced positive point estimates whose nominal 95% intervals crossed zero: B → B+P improved MAE by 1.89 g ([−0.70, 4.54] g), B → B+I by 0.97 g ([−1.93, 3.60] g), and B+P → B+P+I by 1.86 g ([−0.58, 4.16] g). Achieving the lowest point error with full fusion is therefore distinct from demonstrating independent, baseline-invariant gains for each individual feature group. Furthermore, because no formal interaction test was conducted between addition paths (B → B+P versus B+I → B+P+I), whether one interval excludes zero while another includes zero cannot be interpreted as a statistically significant difference between paths."
        ))

        # 3.4
        add(make_para("MDPI22heading2", "3.4. Content-Matched Single-View Versus Dual-View Comparisons", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Table 5 and Figure 7 compare content-matched single-view and dual-view configurations under the fixed GBDT benchmark. A pronounced viewpoint asymmetry emerged: top-view B alone achieved an MAE of 57.25 ± 2.73 g and {{math:R2}} of 0.923, improving further to 56.52 ± 1.34 g ({{math:R2}} = 0.928) with top-view B+P. Conversely, side-view B collapsed to an MAE of 193.84 ± 1.84 g, RMSE of 328.18 g, and {{math:R2}} of only 0.150, remaining severely degraded at 189.90 ± 3.50 g ({{math:R2}} = 0.204) even after adding side-view P. Under handheld smartphone capture and planar scale-platform referencing, top-view features thus carried nearly all reliable weight-predictive signal, whereas side-view features alone failed to support usable regression (geometric mechanisms are analyzed in Section 4.2)."
        ))

        # Table 5
        add(make_para("MDPI41tablecaption", "**Table 5.** Content-matched single-view versus dual-view weight estimation under the fixed GBDT reference regressor.", keep_next=True))
        t5_headers = ["View and Feature Configuration", "Features", "MAE (g)", "RMSE (g)", "R²"]
        t5_rows = [
            ["Side B", "5", "193.84 ± 1.84", "328.18", "0.150"],
            ["Top B", "5", "57.25 ± 2.73", "98.77", "0.923"],
            ["Dual B", "10", "55.42 ± 2.65", "95.64", "0.928"],
            ["Side B+P", "11", "189.90 ± 3.50", "317.52", "0.204"],
            ["Top B+P", "11", "56.52 ± 1.34", "95.79", "0.928"],
            ["Dual B+P", "22", "53.53 ± 3.54", "89.89", "0.936"],
        ]
        add(make_table(t5_headers, t5_rows, [2900, 1300, 2465, 1900, 1900], alignments=["left", "center", "center", "center", "center"], bold_cells={(5, 2), (5, 3), (5, 4)}, keep_together=True))
        add(make_para(
            "MDPI43tablefooter",
            "Note: All configurations shared the same 203-bird dual-view cohort and splits. MAE is reported as 3-repeat mean ± sample SD; RMSE and R² are 3-repeat means. Single- and dual-view feature definitions are matched within B and B+P levels; paired differences were computed from unrounded values."
        ))

        add(make_para(
            "MDPI31text",
            "In paired comparisons against the strong top-view B+P baseline (56.52 g), full dual-view B+P+I (51.67 g) reduced MAE by 4.86 g (~8.6%, nominal 95% interval [1.23, 8.96] g), offering exploratory evidence that complete dual-view fusion outperforms the single top-view model under GBDT. However, decomposing this gain into individual steps revealed wide intervals crossing zero: adding side-view features to top-view B+P (top-view B+P → dual-view B+P) yielded a 3.00 g improvement ([−0.68, 7.12] g), and adding side-view B to top-view B yielded 1.83 g ([−1.34, 5.37] g). Thus, the 4.86 g net reduction reflects the combined effect of adding the second view and cross-view interactions I, rather than an isolated gain from either component alone."
        ))

        # Figure 7
        add(fig_by_rid["rId15"])
        add(make_para(
            "MDPI51figurecaption",
            "**Figure 7.** Content-matched single-view versus dual-view MAE comparison under the fixed GBDT benchmark. Bar heights represent 3-repeat mean MAE values (repeat SDs are provided in Table 5), highlighting the markedly higher error of side-view-only models relative to top-view and dual-view models."
        ))

        # 3.5
        add(make_para("MDPI22heading2", "3.5. Prediction Agreement and Bird-Level Error Distribution", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Figure 8 presents out-of-fold predicted versus observed weights and signed residuals from Repeat 1 (seed 42) for dual-view B and full B+P+I under GBDT. Predictions tracked observed weights monotonically overall, but both configurations exhibited pronounced systematic underestimation and wide residual scatter in the heavy-weight range (>1100 g, corresponding primarily to the 15 birds at 5 weeks of age), where several individuals were underestimated by more than 200 g and extreme errors approached −500 g. Across all 3 repeats, mean signed Bias was 4.01 g for B+P+I and 4.71 g for B; because positive and negative errors offset in cohort averages, small overall Bias masks substantial individual-level errors."
        ))

        # Figure 8 (localized to English!)
        add(fig_by_rid["rId16"])
        add(make_para(
            "MDPI51figurecaption",
            "**Figure 8.** Out-of-fold prediction agreement and residual distribution for dual-view B and full B+P+I under the fixed GBDT benchmark. (**a**) Observed versus predicted live weight with the ideal {{math:y=x}} identity line (dashed). (**b**) Signed error (predicted minus observed) against observed weight with the zero-error reference line (dashed). Plots display Repeat 1 (seed 42, {{math:n}} = 203), revealing pronounced negative underestimation above 1100 g; quantitative summaries in tables average all 3 repeats."
        ))

        add(make_para(
            "MDPI31text",
            "Bird-level absolute error quantiles are reported in Table 6. Full B+P+I exhibited a median absolute error of 27.91 g—slightly higher than B (27.20 g) and B+I (25.80 g)—and a 90th percentile (141.79 g) nearly identical to B (142.03 g). Error reduction was concentrated almost entirely in the extreme upper tail, with the 95th percentile dropping from 234.11 g (B) to 190.35 g (B+P+I). Bird-level win/loss counts corroborated this tail-driven pattern: full B+P+I improved error for 103 birds and worsened it for 100 birds relative to B (mean improvement: 3.75 g), and improved 118 versus 85 birds relative to top-view B+P (mean improvement: 4.86 g). Under GBDT, mean MAE gains from full fusion were therefore driven predominantly by curbing severe tail errors rather than uniformly improving typical individuals."
        ))

        # Table 6
        add(make_para("MDPI41tablecaption", "**Table 6.** Quantiles of bird-level mean absolute error (g) across four dual-view configurations under the fixed GBDT reference regressor.", keep_next=True))
        t6_headers = ["Configuration", "Median (g)", "90th Percentile (g)", "95th Percentile (g)"]
        t6_rows = [
            ["B", "27.20", "142.03", "234.11"],
            ["B+P", "27.50", "139.08", "201.78"],
            ["B+I", "25.80", "138.49", "200.45"],
            ["B+P+I", "27.91", "141.79", "190.35"],
        ]
        add(make_table(t6_headers, t6_rows, [2200, 2600, 2800, 2865], alignments=["left", "center", "center", "center"], bold_cells={(2, 1), (2, 2), (3, 3)}, keep_together=True))
        add(make_para(
            "MDPI43tablefooter",
            "Note: Absolute out-of-fold error was first averaged across 3 repeats per bird before computing linear-interpolated quantiles across the 203 birds. Bold values indicate descriptive column minima."
        ))

        # 3.6
        add(make_para("MDPI22heading2", "3.6. Cross-Regressor Sensitivity Results", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "To test whether fusion trends observed under the GBDT benchmark held across distinct model families, Table 7 and Figure 9 summarize out-of-fold MAE for GBDT, RF, and Ridge across five input configurations, while Figure 10 shows bird-level paired MAE improvements of full B+P+I relative to three baselines within each regressor. Optimal feature configurations diverged sharply by model family. Whereas GBDT achieved its lowest within-model MAE under full 30-feature B+P+I (51.67 ± 3.00 g), RF reached 50.71 ± 2.14 g using only 10-feature dual-view B and attained the lowest overall point MAE of 50.48 ± 3.21 g with 18-feature B+I; adding P to form full B+P+I slightly increased RF error to 51.69 ± 2.35 g (and top-view B+P alone already achieved 52.89 ± 1.25 g). Conversely, Ridge performed best with single top-view B+P (61.83 ± 0.32 g), whereas introducing dual-view or group I features markedly degraded Ridge MAE to 68.60–73.81 g."
        ))

        # Table 7
        add(make_para("MDPI41tablecaption", "**Table 7.** Out-of-fold MAE (g) across three regressors and five morphological feature configurations.", keep_next=True))
        t7_headers = ["Regressor", "Top B+P", "Dual B", "Dual B+P", "Dual B+I", "Dual B+P+I"]
        t7_rows = [
            ["GBDT (Reference)", "56.52 ± 1.34", "55.42 ± 2.65", "53.53 ± 3.54", "54.45 ± 2.57", "51.67 ± 3.00"],
            ["RF", "52.89 ± 1.25", "50.71 ± 2.14", "51.73 ± 1.31", "50.48 ± 3.21", "51.69 ± 2.35"],
            ["Ridge", "61.83 ± 0.32", "70.01 ± 1.72", "62.24 ± 0.94", "73.81 ± 1.86", "68.60 ± 1.81"],
        ]
        add(make_table(t7_headers, t7_rows, [2165, 1660, 1660, 1660, 1660, 1660], alignments=["left", "center", "center", "center", "center", "center"], bold_cells={(0, 5), (1, 4), (2, 1)}, keep_together=True))
        add(make_para(
            "MDPI43tablefooter",
            "Note: Values are 3-repeat mean ± sample SD; bold indicates the lowest point MAE within each regressor row. GBDT = gradient boosting decision tree (standardized reference benchmark); RF = random forest; Ridge = ridge regression. Paired differences were computed from unrounded values."
        ))

        # Figure 9 (formerly Fig 10 — now properly cited + unit fixed!)
        add(fig_by_rid["rIdFigure10ThreeRegressors20261127"])
        add(make_para(
            "MDPI51figurecaption",
            "**Figure 9.** Out-of-fold MAE comparison across three regressors (GBDT, RF, and Ridge) and five morphological feature configurations. Error bars indicate sample SD across the 3 cross-validation repeats."
        ))

        # Figure 10 (formerly Fig 11 — color legend explained + unit fixed!)
        add(fig_by_rid["rIdFigure11ThreeRegressors20261127"])
        add(make_para(
            "MDPI51figurecaption",
            "**Figure 10.** Bird-level paired MAE improvements and nominal 95% bootstrap intervals for full dual-view B+P+I relative to three baselines across regressors. (**a**) Dual B → Dual B+P+I; (**b**) Dual B+P → Dual B+P+I; (**c**) Top B+P → Dual B+P+I. Positive values indicate error reduction by full B+P+I and vertical dashed lines denote zero change. Green intervals lie entirely above zero (positive improvement), red intervals lie entirely below zero (error degradation), and gray intervals span zero (insufficient evidence to confirm direction). Intervals were computed from 10,000 bird-level bootstrap resamples without multiplicity adjustment."
        ))

        add(make_para(
            "MDPI31text",
            "Paired bootstrap intervals in Figure 10 underscore the regressor dependence of feature fusion. Under the GBDT benchmark, full B+P+I improved MAE over dual-view B by 3.75 g ([0.40, 7.18] g) and over top-view B+P by 4.86 g ([1.23, 8.96] g). Under RF, however, all three intervals spanned zero (with a negative point estimate relative to dual-view B), failing to reproduce an advantage for full 30-feature fusion. Under Ridge, full B+P+I significantly worsened MAE by 6.35 g relative to dual-view B+P (improvement interval [−13.06, −1.46] g) and by 6.77 g relative to top-view B+P ([−14.98, −0.40] g). Full 30-feature fusion is therefore not universally advantageous; its utility depends tightly on how the chosen regressor handles correlated and noisy descriptors."
        ))

        # ==================== 4. DISCUSSION ====================
        add(make_para("MDPI21heading1", "4. Discussion", keep_next=True, keep_lines=True))

        # 4.1
        add(make_para("MDPI22heading2", "4.1. Conditional Fusion Gains and Regressor-Dependent Boundaries", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Using a fixed-parameter GBDT as a standardized benchmark, this study disentangled the predictive contributions of basic geometric (B), contour profile (P), and cross-view combined (I) descriptors extracted from standard RGB masks. Within the GBDT benchmark, full fusion achieved the lowest point MAE (51.67 g) and RMSE (86.07 g), improving upon top-view B+P by 4.86 g and dual-view B by 3.75 g, with P delivering an interval-supported 2.78 g conditional gain over B+I. Nevertheless, granular ablations and error quantiles expose clear boundaries: single-step intervals for B → B+P and B+P → B+P+I both spanned zero, and mean error gains stemmed largely from attenuating extreme 95th-percentile errors (234.11 g to 190.35 g) rather than improving median accuracy (27.91 vs. 27.20 g) or bird-level win rates (103/203)."
        ))

        add(make_para(
            "MDPI31text",
            "Cross-regressor sensitivity checks (Table 7, Figure 9, and Figure 10) explain this behavior structurally. Designating GBDT as a fixed reference regressor locked model complexity to evaluate input features rather than implying algorithmic superiority; indeed, RF achieved lower MAE with just 10 basic geometric features (50.71 g) or 18 B+I features (50.48 g) than GBDT attained with all 30 features (51.67 g), while showing no benefit from full fusion over simpler baselines, and Ridge deteriorated markedly upon adding dual-view or I features. Mechanistically, shallow depth-3 GBDT trees benefit from pre-computed profile summaries and multiplicative/ratio interaction terms that reduce the split depth needed to approximate nonlinear body-mass scaling. Conversely, deeper randomized trees in RF already capture nonlinear interactions among the 10 basic geometric features directly, so appending collinear P summaries can dilute split-feature subsampling probability. In linear Ridge regression, collinear high-dimensional features and noisy side-view or product terms inflate coefficient variance and outlier sensitivity. Even without a formal regressor-by-feature statistical interaction test, these diverging responses demonstrate that feature engineering and regressor choice are tightly coupled and must be co-designed."
        ))

        add(make_para(
            "MDPI31text",
            "Compared with prior multi-feature or 3D studies—such as Li et al. fusing depth masks, handcrafted features, deep embeddings, and GBDT in 63-day-old broilers [20], or Mortensen et al., Wang et al., and Zheng et al. exploiting depth cameras and point clouds [16,17,18]—absolute errors cannot be ranked directly across differing sensor modalities, genetic strains, weight ranges, and validation splits. The distinctive contribution of the present work lies in empirically mapping the marginal-return boundaries of handcrafted RGB morphological fusion under a controlled benchmark, avoiding the common pitfall of generalizing a single model's full-feature point error into an algorithm-agnostic fusion rule."
        ))

        # 4.2
        add(make_para("MDPI22heading2", "4.2. Viewpoint Asymmetry, Side-View Scale Distortion, and Error Propagation", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Table 5 and Figure 7 highlight a striking empirical asymmetry: on the exact same 203 broilers spanning a 16-fold weight range (108.49–1768.20 g), top-view B achieved {{math:R2}} = 0.923 (MAE = 57.25 g), whereas side-view B collapsed to {{math:R2}} = 0.150 (MAE = 193.84 g; {{math:R2}} = 0.204 with P). Considering acquisition geometry and error propagation, four compounding factors likely explain this collapse: (1) perspective foreshortening of horizontal references in side view—whereas top-view imaging aligns the scale platform and dorsal silhouette roughly parallel to the image plane (stabilizing {{math:s_top}}), low-angle close-range wide-angle (26 mm equivalent) side views severely foreshorten horizontal platform edges, introducing substantial noise or outliers into {{math:s_side}}; (2) non-coplanarity bias, because the bird's sagittal mid-plane lies at a different working distance than the scale-platform edge, which wide-angle optics amplify; (3) heightened postural sensitivity in side view, where standing, crouching, neck extension, wing droop, and leg occlusion alter vertical height and silhouette area far more drastically than compact dorsal projections; and (4) platform-reference transitions across growth stages (59 birds on a 12.0 cm circular pan versus 144 on rectangular platforms), which may accentuate geometric scale inconsistency in oblique side views."
        ))

        add(make_para(
            "MDPI31text",
            "These mechanisms also account for the fragility of cross-view features I and the degradation of Ridge regression. By error propagation, paired products {{math:q_j}} compound scale noise from both views ({{math:s_side}} · {{math:s_top}}), while ratios {{math:r_j}} directly amplify pixel-density ratio errors; moreover, slight head or body movement between sequential non-synchronous shots shifts the 100-point normalized index away from matching anatomical sections, causing pronounced ratio oscillations near silhouette endpoints (Figure 5f). Noise-sensitive linear Ridge regression suffered a 6.35–6.77 g MAE penalty when fed these noisy side-view and I features, whereas tree ensembles (GBDT and RF) prioritized high-signal top-view splits and selectively exploited side-view cues only in localized high-weight regimes. Because independent extrinsic side-view calibration and controlled posture-perturbation experiments were not performed here, these geometric mechanisms remain well-grounded hypotheses awaiting dedicated calibration trials. Together with multi-view poultry studies such as Qiao et al. [21], our matched baselines emphasize that adding a second viewpoint must be justified by verified calibration fidelity and net marginal accuracy rather than assumed a priori."
        ))

        # 4.3
        add(make_para("MDPI22heading2", "4.3. Implications for Precision Livestock Farming, Animal Welfare, and Commercial Deployment", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "From an animal welfare and production-management perspective, non-contact visual weighing matters not only for tracking flock-average growth curves (as modeled by Roush et al. [31]), but also for detecting weight divergence among same-age birds. Although Campbell et al. showed that adding bird age markedly improves 2D visual weight accuracy [1], models heavily anchored to age priors risk systematically overestimating stunted or diseased individuals suffering from immune stress, enteric challenges, or reduced feed intake [32]. Prior computer-vision studies have quantified daily broiler growth rates [33] and combined posture, morphology, and locomotion cues to flag sick birds early [34]. Deliberately withholding age and historical weights in this study directly tested the standalone capacity of current visual morphology to sense body mass (note that no clinical disease diagnoses were collected here; exploratory checks on relatively light birds appear only in Supplementary Material S4)."
        ))

        add(make_para(
            "MDPI31text",
            "With respect to commercial farm translation, the gap between our experimental protocol and commercial broiler houses must be acknowledged transparently. Photographing individual broilers standing on an electronic scale with a handheld smartphone constitutes a controlled proof-of-concept benchmark designed to strip away commercial crowding, lighting flicker, and camera-mount drift so that feature- and viewpoint-level information limits can be quantified cleanly. Clearly, commercial PLF systems should never catch birds onto scales for photography; instead, our findings offer two direct engineering guidelines for commercial deployment: (1) a fixed top-view single RGB camera represents a highly cost-effective architecture—mounted above drinker lines, feeder corridors, or one-way walk-through lanes with one-time checkerboard extrinsic calibration, eliminating in-image scale references entirely while already achieving 56.52 g (GBDT) and 52.89 g (RF) MAE ({{math:R2}} > 0.92) without the synchronization, occlusion, and oblique-calibration burdens of a side camera; and (2) where dual-view sensing is pursued to tighten heavy-bird accuracy, hardware-synchronized fixed corridor cameras with dedicated vertical-plane extrinsic calibration should be used instead of non-synchronous capture or horizontal floor referencing."
        ))

        # 4.4
        add(make_para("MDPI22heading2", "4.4. Limitations and Future Work", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "Four key limitations qualify the interpretation and generalization of our findings. First, all 406 images of the 203 primary-cohort birds overlapped with the YOLOv8n-seg training or validation set (325 in training). Although all regression models shared identical frozen masks, cross-validation isolated only the regression stage, so reported absolute errors may underestimate true end-to-end error on unseen images; future work should implement strict bird-grouped 5-fold end-to-end segmentation-plus-regression validation and independent external flock testing."
        ))

        add(make_para(
            "MDPI31text",
            "Second, total sample size ({{math:n}} = 203) was modest and age-imbalanced—specifically, Week 5 contained only 15 birds (7.4%, leaving ~12 training birds per fold), contributing directly to the heavy-weight (>1100 g) underestimation and large residual outliers visible in Figure 8b through sparse high-end support, tree-extrapolation limits, and severe heteroscedasticity of raw gram-scale squared-error loss across a 16-fold weight span. Moreover, data came from a single controlled site with scale-platform transitions between Week 1 and Weeks 2–5 and non-synchronous dual-view capture. Future studies should expand late-growth (Weeks 4–6) sampling, evaluate log-weight allometric transformations or heteroscedasticity-robust losses, and deploy synchronized fixed-mount dual-camera rigs with formal extrinsic calibration."
        ))

        add(make_para(
            "MDPI31text",
            "Third, GBDT, RF, and Ridge used pre-specified fixed hyperparameters rather than unified nested cross-validation tuning, and neither feature importance (e.g., SHAP or permutation importance), multicollinearity diagnostics (variance inflation factors), nor formal regressor-by-feature interaction tests were conducted. Likewise, bird-level bootstrap intervals computed over 3-repeat 5-fold out-of-fold means do not correct for cross-validation training-set overlap or multiple comparisons. Finally, raw pixel-scale controls and exploratory analyses of relatively light birds in the Supplementary Materials did not exhibit consistent fusion advantages, further bounding our scope. Accordingly, these results should not be extrapolated as evidence that full 30-feature fusion universally improves performance across arbitrary regressors, commercial barns, or independent flocks."
        ))

        # ==================== 5. CONCLUSIONS ====================
        add(make_para("MDPI21heading1", "5. Conclusions", keep_next=True, keep_lines=True))

        add(make_para(
            "MDPI31text",
            "This study organized 30 interpretable RGB morphological descriptors into basic geometric (B), contour profile (P), and cross-view combined (I) groups and systematically evaluated dual-view ablations against content-matched single-view baselines on 203 broilers without age or historical weight inputs, adopting a fixed-parameter GBDT as a standardized reference benchmark alongside RF and Ridge cross-regressor checks."
        ))

        add(make_para(
            "MDPI31text",
            "Under the fixed GBDT benchmark, full dual-view B+P+I achieved the lowest within-model MAE of 51.67 ± 3.00 g (RMSE = 86.07 g, MAPE = 9.92%, {{math:R2}} = 0.941), improving MAE by 4.86 g (nominal 95% interval [1.23, 8.96] g) over top-view B+P (56.52 g) and by 3.75 g ([0.40, 7.18] g) over dual-view B (55.42 g), while adding P to B+I reduced MAE by 2.78 g ([0.50, 5.11] g). However, single top-view imaging already accounted for nearly all predictive power ({{math:R2}} = 0.923–0.928), whereas standalone side-view prediction failed severely ({{math:R2}} = 0.150–0.204) due to planar reference foreshortening and posture sensitivity, and single-step additions of I onto B+P or side-view features alone yielded intervals spanning zero. Individual error quantiles showed that GBDT fusion gains were driven mainly by curbing extreme 95th-percentile errors rather than uniformly improving median accuracy."
        ))

        add(make_para(
            "MDPI31text",
            "Cross-regressor sensitivity testing confirmed strong model dependence: RF attained lower point MAEs using only 10-feature dual-view B (50.71 g) or 18-feature B+I (50.48 g) without reproducing an advantage for full 30-feature fusion, whereas Ridge performed best with single top-view B+P (61.83 g) and degraded significantly when dual-view or I features were added. For low-cost RGB broiler weighing systems, stacking extra viewpoints and handcrafted cross-view features is therefore not universally optimal; a well-calibrated single top-view geometric/profile configuration provides a robust, cost-effective foundation whose further expansion should be co-optimized with regressor architecture, camera calibration quality, and balanced late-stage sampling."
        ))

        # ==================== BACK MATTER (MDPI Animals Mandatory Order) ====================
        add(make_para("MDPI62backmatter", "**Supplementary Materials:** The following supporting information is available online: File S1, cohort documentation and analysis protocol; File S2, complete fixed-configuration visual estimation results under pixel-scale and reference-scale conditions; File S3, bird-level paired feature-increment statistics; File S4, age-reference comparison and exploratory analysis of relatively low-weight birds; File S5, per-image IoU records, orientation alignment logs, and exclusion list across all 406 masks (primary summary covering 404 valid images alongside the all-406 control).", space_before=240))
        add(make_para("MDPI62backmatter", "**Author Contributions:** [To be completed by authors following CRediT taxonomy: Conceptualization; Methodology; Software; Validation; Formal analysis; Investigation; Resources; Data curation; Writing—original draft preparation; Writing—review and editing; Visualization; Supervision; Funding acquisition. All authors have read and agreed to the published version of the manuscript.]"))
        add(make_para("MDPI62backmatter", "**Funding:** [To be completed by authors: Please specify funding agencies and grant numbers, or state 'This research received no external funding.']"))
        add(make_para("MDPI62backmatter", "**Institutional Review Board Statement:** [To be completed by authors: Please provide the full name of the Ethics Committee/Institutional Review Board, protocol approval code, and date of approval, or provide a formal ethical-waiver justification compliant with MDPI *Animals* guidelines for non-invasive farm monitoring.]"))
        add(make_para("MDPI62backmatter", "**Informed Consent Statement:** Not applicable."))
        add(make_para("MDPI62backmatter", "**Data Availability Statement:** The morphological feature tables, cross-validation split indices, and out-of-fold prediction tables generated in this study are available from the corresponding author upon reasonable request. Access to raw broiler images and weighing logs is subject to data-owner approval. [To be finalized by authors prior to submission.]"))
        add(make_para("MDPI62backmatter", "**Acknowledgments:** [To be completed by authors: Acknowledge farm personnel, technical support, and disclose any generative AI tools used for language editing in accordance with MDPI guidelines.]"))
        add(make_para("MDPI62backmatter", "**Conflicts of Interest:** The authors declare no conflicts of interest."))

        # ==================== REFERENCES (34 strictly sequential, MDPI ACS style) ====================
        add(make_para("MDPI21heading1", "References", keep_next=True, keep_lines=True, space_before=240))

        refs = [
            "Campbell, M.; Miller, P.; Díaz-Chito, K.; Irvine, S.; Baxter, M.; Martínez Del Rincón, J.; Hong, X.; McLaughlin, N.; Arumugam, T.; O’Connell, N. Automated precision weighing: Leveraging 2D video feature analysis and machine learning for live body weight estimation of broiler chickens. Smart Agric. Technol. 2025, 10, 100793. https://doi.org/10.1016/j.atech.2025.100793.",
            "Pasian, I.M.D.L.; Silveira, R.M.F.; Reple, J.N.; Couto, H.T.Z.; da Silva, I.J.O. Efficiency and Reliability of Broiler Weighing Methods in Commercial Environments: A Comparative Evaluation. AgriEngineering 2025, 7, 141. https://doi.org/10.3390/agriengineering7050141.",
            "Chedad, A.; Aerts, J.-M.; Vranken, E.; Lippens, M.; Zoons, J.; Berckmans, D. Do heavy broiler chickens visit automatic weighing systems less than lighter birds? Br. Poult. Sci. 2003, 44, 663–668. https://doi.org/10.1080/00071660310001643633.",
            "Mollah, M.B.R.; Hasan, M.A.; Salam, M.A.; Ali, M.A. Digital image analysis to estimate the live weight of broiler. Comput. Electron. Agric. 2010, 72, 48–52. https://doi.org/10.1016/j.compag.2010.02.002.",
            "Amraei, S.; Abdanan Mehdizadeh, S.; Sallary, S. Application of computer vision and support vector regression for weight prediction of live broiler chicken. Eng. Agric. Environ. Food 2017, 10, 266–271. https://doi.org/10.1016/j.eaef.2017.04.003.",
            "Amraei, S.; Abdanan Mehdizadeh, S.; Salari, S. Broiler weight estimation based on machine vision and artificial neural network. Br. Poult. Sci. 2017, 58, 200–205. https://doi.org/10.1080/00071668.2016.1259530.",
            "Amraei, S.; Mehdizadeh, S.A.; Nääs, I. de A. Development of a transfer function for weight prediction of live broiler chicken using machine vision. Eng. Agríc. 2018, 38, 776–782. https://doi.org/10.1590/1809-4430-Eng.Agric.v38n5p776-782/2018.",
            "Setiaji, P.; Setiawan, A.; Setiawan, R.R. Non-Invasive Live Chicken Weight Estimation Using Geometric Features and Random Forest Regression. Ing. Syst. Inf. 2025, 30, 2189–2198. https://doi.org/10.18280/isi.300824.",
            "Küçüktopçu, E.; Cemek, B.; Yıldırım, D.; Simsek, H.; Erensoy, K.; Sarıca, M. Application of Supervised Machine Learning Techniques and Digital Image Analysis for Predicting Live Weight in Anadolu-T Broilers. Animals 2026, 16, 68. https://doi.org/10.3390/ani16010068.",
            "He, K.; Gkioxari, G.; Dollár, P.; Girshick, R. Mask R-CNN. In Proceedings of the 2017 IEEE International Conference on Computer Vision (ICCV), Venice, Italy, 22–29 October 2017; pp. 2980–2988. https://doi.org/10.1109/ICCV.2017.322.",
            "Shams, M.Y.; Elmessery, W.M.; Oraiath, A.A.T.; Elbeltagi, A.; Salem, A.; Kumar, P.; El-Messery, T.M.; El-Hafeez, T.A.; Abdelshafie, M.F.; Abd El-Wahhab, G.G.; El-Soaly, I.S.; Elwakeel, A.E. Automated on-site broiler live weight estimation through YOLO-based segmentation. Smart Agric. Technol. 2025, 10, 100828. https://doi.org/10.1016/j.atech.2025.100828.",
            "Hewe, T.R.A.; Mondia, K.M.J.; Empas, P.E.G. Advancing Poultry Farming Efficiency Through YOLOv5 and Image Regression-Based Broiler Weight Estimation. In Proceedings of the 2024 15th International Conference on Information and Communication Technology Convergence (ICTC), Jeju Island, Republic of Korea, 16–18 October 2024; pp. 7–12. https://doi.org/10.1109/ICTC62082.2024.10827717.",
            "Kuzu, H.; Aybek, A.; Karadöl, H.; Tekerek, A. Broiler Live Weight Estimation through Image Processing and YOLO-based Deep Learning. J. Agric. Sci.-Tarim Bili. 2026, 32, 317–335. https://doi.org/10.15832/ankutbd.1761039.",
            "Bumbálek, R.; Zoubek, T.; Ufitikirezi, J.D.D.M.; Umurungi, S.N.; Kuneš, R.; Havelka, Z.; Šramhauser, K.; Lin, H.I.; Bartoš, P. A computer vision system for automated live chicken weight estimation using instance segmentation and body-area regression. Smart Agric. Technol. 2026, 14, 102369. https://doi.org/10.1016/j.atech.2026.102369.",
            "Guo, Y.; Aggrey, S.E.; Oladeinde, A.; Johnson, J.; Zock, G.; Chai, L. A Machine Vision-Based Method Optimized for Restoring Broiler Chicken Images Occluded by Feeding and Drinking Equipment. Animals 2021, 11, 123. https://doi.org/10.3390/ani11010123.",
            "Mortensen, A.K.; Lisouski, P.; Ahrendt, P. Weight prediction of broiler chickens using 3D computer vision. Comput. Electron. Agric. 2016, 123, 319–326. https://doi.org/10.1016/j.compag.2016.03.011.",
            "Wang, L.; Sun, C.; Li, W.; Ji, Z.; Zhang, X.; Wang, Y.; Lei, P.; Yang, X. Establishment of broiler quality estimation model based on depth image and BP neural network. Trans. Chin. Soc. Agric. Eng. 2017, 33, 199–205. https://doi.org/10.11975/j.issn.1002-6819.2017.13.026. (In Chinese)",
            "Zheng, H.; Ma, C.; Liu, D.; Huang, J.; Chen, R.; Fang, C.; Yang, J.; Berckmans, D.; Norton, T.; Zhang, T. Weight prediction method for individual live chickens based on single-view point cloud information. Comput. Electron. Agric. 2025, 234, 110232. https://doi.org/10.1016/j.compag.2025.110232.",
            "Jørgensen, A.; Dueholm, J.V.; Fagertun, J.; Moeslund, T.B. Weight Estimation of Broilers in Images Using 3D Prior Knowledge. In Image Analysis, SCIA 2019; Lecture Notes in Computer Science; Springer: Cham, Switzerland, 2019; Volume 11482, pp. 221–232. https://doi.org/10.1007/978-3-030-20205-7_19.",
            "Li, X.; Wu, J.; Zhao, Z.; Zhuang, Y.; Sun, S.; Xie, H.; Gao, Y.; Xiao, D. An Improved Method for Broiler Weight Estimation Integrating Multi-Feature with Gradient Boosting Decision Tree. Animals 2023, 13, 3721. https://doi.org/10.3390/ani13233721.",
            "Qiao, Z.; Liu, J.; Yang, F.; Hao, J.; Hou, Z.; Li, H.; Zhu, F. A cost-effective image-based model without constraint for weight estimation of poultries using deep learning. Smart Agric. Technol. 2025, 12, 101152. https://doi.org/10.1016/j.atech.2025.101152.",
            "Li, K.; Su, Y.; Yue, D.; Yu, J.; Zheng, Z.; Dong, Y.; Li, X. Visual weight estimation of caged laying hens via semantic segmentation and ensemble regression. Smart Agric. Technol. 2025, 12, 101582. https://doi.org/10.1016/j.atech.2025.101582.",
            "Friedman, J.H. Greedy function approximation: A gradient boosting machine. Ann. Statist. 2001, 29, 1189–1232. https://doi.org/10.1214/aos/1013203451.",
            "Breiman, L. Random Forests. Mach. Learn. 2001, 45, 5–32. https://doi.org/10.1023/A:1010933404324.",
            "Hoerl, A.E.; Kennard, R.W. Ridge Regression: Biased Estimation for Nonorthogonal Problems. Technometrics 1970, 12, 55–67. https://doi.org/10.1080/00401706.1970.10488634.",
            "Roberts, D.R.; Bahn, V.; Ciuti, S.; Boyce, M.S.; Elith, J.; Guillera-Arroita, G.; Hauenstein, S.; Lahoz-Monfort, J.J.; Schröder, B.; Thuiller, W.; Warton, D.I.; Wintle, B.A.; Hartig, F.; Dormann, C.F. Cross-validation strategies for data with temporal, spatial, hierarchical, or phylogenetic structure. Ecography 2017, 40, 913–929. https://doi.org/10.1111/ecog.02881.",
            "Cawley, G.C.; Talbot, N.L.C. On Over-fitting in Model Selection and Subsequent Selection Bias in Performance Evaluation. J. Mach. Learn. Res. 2010, 11, 2079–2107. https://jmlr.org/papers/v11/cawley10a.html.",
            "Ultralytics. YOLOv8-seg model configuration, version 8.4.49. Available online: https://github.com/ultralytics/ultralytics/blob/v8.4.49/ultralytics/cfg/models/v8/yolov8-seg.yaml (accessed on 24 November 2026).",
            "Liang, Z.; Xu, A.; Ye, J.; Zhou, S.; Weng, X.; Bao, S. An Automatic Movement Monitoring Method for Group-Housed Pigs. Animals 2024, 14, 2985. https://doi.org/10.3390/ani14202985.",
            "Pedregosa, F.; Varoquaux, G.; Gramfort, A.; Michel, V.; Thirion, B.; Grisel, O.; Blondel, M.; Prettenhofer, P.; Weiss, R.; Dubourg, V.; Vanderplas, J.; Passos, A.; Cournapeau, D.; Brucher, M.; Perrot, M.; Duchesnay, E. Scikit-learn: Machine Learning in Python. J. Mach. Learn. Res. 2011, 12, 2825–2830. https://jmlr.org/papers/v12/pedregosa11a.html.",
            "Roush, W.B.; Dozier, W.A., III; Branton, S.L. Comparison of Gompertz and neural network models of broiler growth. Poult. Sci. 2006, 85, 794–797. https://doi.org/10.1093/ps/85.4.794.",
            "Osho, S.; Bolek, K.; Saddoris-Clemons, K.; Humphrey, B.; Garcia, M. Impact of a direct-fed microbial supplementation on intestinal permeability and immune response in broiler chickens during a coccidia challenge. Front. Microbiol. 2023, 14, 1283393. https://doi.org/10.3389/fmicb.2023.1283393.",
            "de Wet, L.; Vranken, E.; Chedad, A.; Aerts, J.M.; Ceunen, J.; Berckmans, D. Computer-assisted image analysis to quantify daily growth rates of broiler chickens. Br. Poult. Sci. 2003, 44, 524–532. https://doi.org/10.1080/00071660310001616192.",
            "Okinda, C.; Lu, M.; Liu, L.; Nyalala, I.; Muneri, C.; Wang, J.; Zhang, H.; Shen, M. A machine vision system for early detection and prediction of sick birds: A broiler chicken model. Biosyst. Eng. 2019, 188, 229–242. https://doi.org/10.1016/j.biosystemseng.2019.09.015.",
        ]
        for ref in refs:
            add(make_para("MDPI81references", ref, keep_lines=True, num_id=3, indent_left=425, hanging=425, jc="left"))

        body.append(orig_sectPr)

        # Clean relationships
        rels_root = etree.fromstring(zin.read("word/_rels/document.xml.rels"))
        for rel in list(rels_root):
            if rel.attrib.get("Target") in ("media/image5.png", "media/image7.png"):
                rels_root.remove(rel)

        h3_rels_root = etree.fromstring(zin.read("word/_rels/header3.xml.rels"))
        for rel in list(h3_rels_root):
            if rel.attrib.get("Target") == "media/image12.png":
                h3_rels_root.remove(rel)

        h2_bytes = zin.read("word/header2.xml").decode("utf-8").replace("Agriculture ", "Animals ").replace("Agriculture", "Animals").encode("utf-8")
        f2_bytes = zin.read("word/footer2.xml").decode("utf-8").replace("Agriculture ", "Animals ").replace("Agriculture", "Animals").encode("utf-8")
        h3_bytes = build_animals_header3(zin.read("word/header3.xml"))

        skip_files = {"word/media/image5.png", "word/media/image7.png", "word/media/image12.png"}
        out_dir = os.path.dirname(os.path.abspath(OUT_DOCX))
        if out_dir:
            os.makedirs(out_dir, exist_ok=True)
        with zipfile.ZipFile(OUT_DOCX, "w", compression=zipfile.ZIP_DEFLATED) as zout:
            for item in zin.infolist():
                if item.filename in skip_files:
                    continue
                if item.filename == "word/document.xml":
                    zout.writestr(item, etree.tostring(new_doc, xml_declaration=True, encoding="UTF-8", standalone=True))
                elif item.filename == "word/_rels/document.xml.rels":
                    zout.writestr(item, etree.tostring(rels_root, xml_declaration=True, encoding="UTF-8", standalone=True))
                elif item.filename == "word/_rels/header3.xml.rels":
                    zout.writestr(item, etree.tostring(h3_rels_root, xml_declaration=True, encoding="UTF-8", standalone=True))
                elif item.filename == "word/header2.xml":
                    zout.writestr(item, h2_bytes)
                elif item.filename == "word/footer2.xml":
                    zout.writestr(item, f2_bytes)
                elif item.filename == "word/header3.xml":
                    zout.writestr(item, h3_bytes)
                elif item.filename in patched_media:
                    zout.writestr(item, patched_media[item.filename])
                else:
                    zout.writestr(item, zin.read(item.filename))

    print("SUCCESS! Wrote:", OUT_DOCX, "Size:", os.path.getsize(OUT_DOCX), "bytes")
    ss_wc, ab_wc = run_full_qa()
    write_submission_checklist(ss_wc, ab_wc)


def run_full_qa():
    import docx

    os.makedirs(QA_OUT_DIR, exist_ok=True)
    qa_lines = [
        "# Cloud Build & QA Report — Full-English MDPI *Animals* Submission",
        "",
        f"- Source manuscript: `{SRC_DOCX}`",
        f"- Output manuscript: `{OUT_DOCX}` (`{os.path.getsize(OUT_DOCX):,}` bytes)",
        "",
    ]

    with open(OUT_DOCX, "rb") as f:
        head = f.read(16)
    hx = " ".join(f"{b:02x}" for b in head[:12])
    assert head.startswith(b"PK\x03\x04"), f"Output docx invalid zip header: {hx}"
    qa_lines.append(f"- Plaintext OOXML header check: `VALID_OOXML_ZIP` (`{hx}`)")

    d = docx.Document(OUT_DOCX)
    qa_lines.append(f"- `python-docx` integrity check: OK (`{len(d.paragraphs)}` paragraphs, `{len(d.tables)}` tables)")

    NS = {"w": W_NS, "m": M_NS, "r": R_NS, "a": A_NS}
    with zipfile.ZipFile(OUT_DOCX, "r") as z:
        names = set(z.namelist())
        for deleted in ("word/media/image5.png", "word/media/image7.png", "word/media/image12.png"):
            assert deleted not in names, f"Deleted media still present: {deleted}"
        for rfile in ("word/_rels/document.xml.rels", "word/_rels/header3.xml.rels"):
            rroot = etree.fromstring(z.read(rfile))
            for rel in rroot:
                if rel.attrib.get("TargetMode") == "External":
                    continue
                tgt = rel.attrib.get("Target")
                full = ("word/" + tgt) if not tgt.startswith("..") else tgt.replace("../", "")
                assert full in names, f"Missing rel target: {rfile} -> {full}"
        for hf in ("word/header1.xml", "word/header2.xml", "word/header3.xml", "word/footer1.xml", "word/footer2.xml"):
            txt = z.read(hf).decode("utf-8")
            assert "Agriculture" not in txt and "agriculture" not in txt, f"Agriculture leaked in {hf}"

        doc_root = etree.fromstring(z.read("word/document.xml"))
        body = doc_root.find(W + "body")
        sect_pr = body.find(W + "sectPr")
        assert sect_pr is not None and sect_pr.find(W + "bidi") is None, "RTL <w:bidi/> still in sectPr!"

        all_paras, ref_paras, eq_paras, abs_paras = [], [], [], []
        for p in body.findall(W + "p"):
            st_el = p.find("./w:pPr/w:pStyle", NS)
            st = st_el.attrib.get(W + "val", "") if st_el is not None else ""
            txt = "".join(x.text or "" for x in p.xpath(".//w:t | .//m:t", namespaces=NS))
            all_paras.append((st, txt, p))
            if st == "MDPI81references":
                ref_paras.append(txt)
            elif st == "MDPI39equation":
                eq_paras.append((txt, p))
            elif st == "MDPI17abstract":
                abs_paras.append(txt)

        full_text = "\n".join(t for _, t, _ in all_paras)
        tbl_text = "\n".join("".join(x.text or "" for x in t.xpath(".//w:t | .//m:t", namespaces=NS)) for t in body.findall(W + "tbl"))
        combined_text = full_text + "\n" + tbl_text

        # Zero Chinese characters anywhere in the English manuscript!
        cjk = re.findall(r"[\u4e00-\u9fff]", combined_text)
        assert len(cjk) == 0, f"Unexpected Chinese characters found: {''.join(cjk[:30])}"

        # Forbidden leaks
        for term in ("Agriculture", "agriculture", "Chengde", "{{math:", "**"):
            cnt = combined_text.count(term)
            assert cnt == 0, f"Forbidden term '{term}' found {cnt} times!"

        # Strict MDPI Animals <= 200-word check for Simple Summary & Abstract
        assert len(abs_paras) == 2, f"Expected 2 MDPI17abstract paragraphs (Simple Summary + Abstract), got {len(abs_paras)}"
        ss_body = re.sub(r"^Simple Summary:\s*", "", abs_paras[0]).strip()
        ab_body = re.sub(r"^Abstract:\s*", "", abs_paras[1]).strip()
        ss_wc = count_words(ss_body)
        ab_wc = count_words(ab_body)
        assert ss_wc <= 200, f"Simple Summary exceeds 200 words: {ss_wc}"
        assert ab_wc <= 200, f"Abstract exceeds 200 words: {ab_wc}"
        assert not re.search(r"\[\d+\]", ss_body), "Simple Summary must not contain citations!"

        # Strict sequential citations 1..34
        body_before_refs = "\n".join(t for st, t, _ in all_paras if st != "MDPI81references")
        cited_order, seen = [], set()
        for m in re.finditer(r"\[([0-9,\-–]+)\]", body_before_refs):
            for part in m.group(1).split(","):
                part = part.strip()
                if "-" in part or "–" in part:
                    a, b = re.split(r"[-–]", part)
                    nums = list(range(int(a), int(b) + 1))
                else:
                    nums = [int(part)]
                for n in nums:
                    if n not in seen:
                        seen.add(n)
                        cited_order.append(n)
        assert len(ref_paras) == 34, f"Expected 34 refs, got {len(ref_paras)}"
        assert cited_order == list(range(1, 35)), f"Citations not strictly sequential 1..34: {cited_order}"

        # Check Figure 1..10 & Table 1..7 cited
        for i in range(1, 11):
            cnt = len(re.findall(rf"Figure {i}(?!\d)", combined_text))
            assert cnt >= 2, f"Figure {i} only mentioned {cnt} times!"
        for i in range(1, 8):
            cnt = len(re.findall(rf"Table {i}(?!\d)", combined_text))
            assert cnt >= 2, f"Table {i} only mentioned {cnt} times!"

        # Check embedded images and equations
        blips = body.findall(".//" + A + "blip")
        assert len(blips) == 10, f"Expected 10 embedded figures, got {len(blips)}"
        assert len(eq_paras) == 14, f"Expected 14 equations, got {len(eq_paras)}"
        assert "(u)" in eq_paras[0][0] and "(x)" not in eq_paras[0][0], f"Eq1 failed: {eq_paras[0][0]}"
        assert "F0 +" in eq_paras[6][0] or "F0+" in eq_paras[6][0].replace(" ", ""), f"Eq7 failed: {eq_paras[6][0]}"
        assert "100%" in eq_paras[10][0], f"Eq11 failed: {eq_paras[10][0]}"
        assert eq_paras[12][1].find(".//" + M + "bar") is not None, "Eq13 missing m:bar!"

        body_words = count_words(body_before_refs)
        qa_lines.extend([
            f"- **Simple Summary word count**: `{ss_wc} words` (MDPI *Animals* limit: ≤ 200 words — **PASS**, 0 citations)",
            f"- **Abstract word count**: `{ab_wc} words` (MDPI *Animals* limit: ≤ 200 words — **PASS**)",
            f"- **Main body word count** (excl. References): `{body_words:,} words`",
            f"- **Zero Chinese characters in text/tables**: `PASS (0 CJK chars)`",
            f"- **Zero `Agriculture` / `Chengde` / markup leaks**: `PASS`",
            f"- **LTR layout check (`<w:bidi/>` removed)**: `PASS`",
            f"- **References**: `34` entries, strictly sequential `[1]`–`[34]` (`PASS`)",
            f"- **Figures / Tables / Equations**: `10` English figures (Figures 1–10 all cited; Figs 1, 5, 6, 8, 9, 10 localized to MDPI English), `7` LTR three-line tables (Tables 1–7 all cited), `14` OMML equations (`PASS`)",
        ])

    if os.environ.get("RUN_PDF_QA", "0") == "1":
        subprocess.run(
            ["libreoffice", "-env:UserInstallation=file:///tmp/lo_profile", "--headless", "--convert-to", "pdf", "--outdir", QA_OUT_DIR, OUT_DOCX],
            check=True,
        )
        pdf_files = [os.path.join(QA_OUT_DIR, fn) for fn in os.listdir(QA_OUT_DIR) if fn.lower().endswith(".pdf")]
        assert pdf_files, "LibreOffice failed to produce PDF!"
        pdf_path = pdf_files[0]

        import fitz

        pdf_doc = fitz.open(pdf_path)
        n_pages = len(pdf_doc)
        qa_lines.extend([
            "",
            "## LibreOffice Cloud Layout & Visual QA",
            "",
            f"- Rendered PDF: `{os.path.basename(pdf_path)}` (`{os.path.getsize(pdf_path):,}` bytes, `{n_pages}` pages)",
        ])
        page_imgs, empty_pages = [], []
        for pno in range(n_pages):
            pg = pdf_doc[pno]
            if len(pg.get_text("text").strip()) < 10 and len(pg.get_images()) == 0:
                empty_pages.append(pno + 1)
            pix = pg.get_pixmap(dpi=150, alpha=False, colorspace=fitz.csRGB)
            im = Image.frombytes("RGB", [pix.width, pix.height], pix.samples)
            page_imgs.append(im)
            if pno in (0, n_pages - 1):
                im.save(os.path.join(QA_OUT_DIR, f"page_{pno+1:02d}.png"))
        qa_lines.append(f"- Blank page check: `{empty_pages if empty_pages else 'None (0 blank pages)'}`")

        sheets = []
        for start in range(0, n_pages, 4):
            batch = page_imgs[start:start + 4]
            pw, ph = batch[0].size
            pad = 24
            sheet = Image.new("RGB", (pw * 2 + pad * 3, ph * 2 + pad * 3), (235, 238, 242))
            draw = ImageDraw.Draw(sheet)
            for bi, bim in enumerate(batch):
                r, c = divmod(bi, 2)
                x = pad + c * (pw + pad)
                y = pad + r * (ph + pad)
                if bim.size != (pw, ph):
                    bim = bim.resize((pw, ph))
                sheet.paste(bim, (x, y))
                draw.rectangle([x - 1, y - 1, x + pw, y + ph], outline=(160, 165, 175), width=2)
                draw.rectangle([x, y, x + 90, y + 28], fill=(27, 54, 93))
                draw.text((x + 10, y + 7), f"Page {start + bi + 1}", fill=(255, 255, 255))
            sheet_name = f"qa_sheet_{len(sheets) + 1:02d}.jpg"
            sheet.save(os.path.join(QA_OUT_DIR, sheet_name), quality=88)
            sheets.append(sheet_name)
        qa_lines.append(f"- Contact sheets (2×2): `{', '.join(sheets)}`")
        pdf_doc.close()

    with open(os.path.join(QA_OUT_DIR, "QA_REPORT.md"), "w", encoding="utf-8") as f:
        f.write("\n".join(qa_lines) + "\n")
    print("ALL ENGLISH QA CHECKS PASSED! Simple Summary:", ss_wc, "words | Abstract:", ab_wc, "words")
    return ss_wc, ab_wc


def write_submission_checklist(ss_wc, ab_wc):
    lines = [
        "# MDPI *Animals* Full-English Submission Package & Pre-Flight Checklist",
        "",
        f"- **Submission Manuscript**: `{OUT_DOCX}` (cloud-built on GitHub Actions `ubuntu-latest`, plaintext OOXML verified)",
        f"- **Source Draft**: `{SRC_DOCX}` (commit `10fb950`)",
        "- **Target Journal**: *Animals* (MDPI, ISSN 2076-2615)",
        "",
        "## 1. Automated Compliance Verification",
        "",
        f"- **Simple Summary**: `{ss_wc}` words (MDPI *Animals* limit ≤ 200 words; lay language, zero citations, zero acronyms)",
        f"- **Abstract**: `{ab_wc}` words (MDPI *Animals* limit ≤ 200 words; single structured paragraph, no subheadings)",
        "- **Keywords**: 8 semicolon-separated keywords tailored to *Animals* / PLF indexing",
        "- **Template & Branding**: All *Agriculture* headers, footers, and logo removed; replaced with *Animals* branding; `<w:bidi/>` removed so all 7 tables and first-page header render strictly Left-to-Right",
        "- **Figure Localization (100% English)**:",
        "  - Figures 2, 3, 4, 7: native English retained pixel-intact",
        "  - Figures 1, 5, 6, 8: all Chinese labels cleanly replaced with publication-grade English and MDPI `(unit)` notation while preserving 100% of original photos, scatter points, and error bars",
        "  - Figures 9, 10: axis units standardized from `/ g` to MDPI `(g)`",
        "  - Redundant original Figure 5 and orphaned `image7.png` / `image12.png` removed; Figures 1–10 and Tables 1–7 all cited sequentially in text",
        "- **Equations & References**: 14 native OMML equations (Eqs. 1, 7, 11, 13 verified); 34 references strictly sequential `[1]`–`[34]` in MDPI ACS style (including newly added Liang et al., *Animals* 2024, 14, 2985 as `[29]` and standardized English citation for `[17]`)",
        "- **Core Framing**: Fixed-parameter GBDT presented consistently as the standardized reference regressor; RF outperformance (50.48 g with B+I; 50.71 g with B) and Ridge degradation analyzed transparently; all mentions of undefined `Chengde` and internal audit jargon removed",
        "",
        "## 2. Author Action Items Before Uploading to Susy (MDPI Submission System)",
        "",
        "Search `[To be` inside the `.docx` to fill in the remaining author-specific metadata left as placeholders per your instructions:",
        "",
        "1. **Title Page**: Full author names, corresponding author `*`, ORCID IDs, affiliations, postal addresses, and corresponding email.",
        "2. **Section 2.8**: Exact fixed hyperparameters used for RF (`n_estimators`, `max_depth`, `max_features`) and Ridge (`alpha`) from the original experiment script.",
        "3. **Back Matter**:",
        "   - **Author Contributions** (CRediT roles)",
        "   - **Funding** (grant numbers or no external funding statement)",
        "   - **Institutional Review Board Statement** (Ethics Committee name, protocol code, and approval date, or formal non-invasive farm monitoring waiver)",
        "   - **Data Availability Statement** (finalize repository URL / request contact)",
        "   - **Acknowledgments** (assistants, farm site, and GenAI disclosure if applicable)",
        "4. **Supplementary Files (S1–S5)**: Prepare English versions of Files S1–S5 referenced in Supplementary Materials before final upload.",
        "",
    ]
    with open(OUT_REPORT, "w", encoding="utf-8") as f:
        f.write("\n".join(lines))
    print("Wrote submission checklist:", OUT_REPORT)


if __name__ == "__main__":
    with open(SRC_DOCX, "rb") as _sf:
        _h = _sf.read(4)
    assert _h == b"PK\x03\x04", f"Source docx {SRC_DOCX} is not valid unencrypted OOXML! Header={_h!r}"
    main()
