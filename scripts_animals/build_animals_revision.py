# -*- coding: utf-8 -*-
import os
import re
import copy
import zipfile
from lxml import etree

SRC_DOCX = os.environ.get("SRC_DOCX", "肉鸡视觉估重_引言扩充_33篇文献版(1).docx")
OUT_DOCX = os.environ.get("OUT_DOCX", "肉鸡视觉估重_Animals投稿重构修订版.docx")
OUT_CHANGELOG = os.environ.get("OUT_CHANGELOG", "肉鸡视觉估重_Animals投稿重构修订说明.md")
QA_OUT_DIR = os.environ.get("QA_OUT_DIR", "/tmp/qa_animals_out")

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


def make_run(text, bold=False, italic=False, sz=None, east_asia_hint=True):
    r = w_el("r")
    rPr = w_el("rPr")
    if east_asia_hint:
        rPr.append(w_el("rFonts", {W + "hint": "eastAsia"}))
    if bold:
        rPr.append(w_el("b"))
    if italic:
        rPr.append(w_el("i"))
    if sz is not None:
        rPr.append(w_el("sz", {W + "val": str(sz)}))
    rPr.append(w_el("lang", {W + "eastAsia": "zh-CN"}))
    r.append(rPr)
    t = w_el("t", text=text)
    r.append(t)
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
    """Build genuine OMML <m:oMath> for inline math tokens."""
    om = m_el("oMath")
    if token == "v":
        om.append(make_math_run("v"))
    elif token == "u":
        om.append(make_math_run("u"))
    elif token == "j":
        om.append(make_math_run("j"))
    elif token == "m":
        om.append(make_math_run("m"))
    elif token == "M":
        om.append(make_math_run("M"))
    elif token == "N":
        om.append(make_math_run("N"))
    elif token == "i":
        om.append(make_math_run("i"))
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
        s = m_el("sub"); s.append(make_math_run(sb, plain=(sb.isdigit())))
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
    else:
        om.append(make_math_run(token))
    return om


def make_para(style, text_or_segments, keep_next=False, keep_lines=False, jc=None, bold_all=False, num_id=None, space_before=None, indent_left=None, hanging=None):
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

    if isinstance(text_or_segments, str):
        # Parse inline tokens: {{math:TOKEN}} and **bold**
        tokens = re.split(r"(\{\{math:[^}]+\}\}|\*\*[^*]+\*\*)", text_or_segments)
        for tok in tokens:
            if not tok:
                continue
            if tok.startswith("{{math:") and tok.endswith("}}"):
                mkey = tok[7:-2]
                p.append(make_inline_math(mkey))
            elif tok.startswith("**") and tok.endswith("**"):
                p.append(make_run(tok[2:-2], bold=True))
            else:
                p.append(make_run(tok, bold=bold_all))
    else:
        for seg in text_or_segments:
            p.append(seg)
    return p


def make_table(headers, rows, col_widths, alignments=None, bold_cells=None, keep_together=False):
    """Build MDPI three-line table matching exact original styles."""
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
    """Change column variable x -> u in Eq (1): l_v(u) = y_max(u) - y_min(u) + 1."""
    p = copy.deepcopy(eq_p)
    for t in p.findall(".//" + M + "t"):
        if t.text == "x":
            t.text = "u"
        elif t.text and "(x)" in t.text:
            t.text = t.text.replace("(x)", "(u)")
    return p


def fix_eq7(eq_p):
    """Change F_0(x) -> F_0 in Eq (7) to match text & Fig. 1(b)."""
    p = copy.deepcopy(eq_p)
    om = p.find(M + "oMath")
    children = list(om)
    # Find the second sSub (F_0), then remove the next 3 runs: '(', 'x', ')' before '+ η'
    sSubs = [i for i, ch in enumerate(children) if ch.tag == M + "sSub"]
    if len(sSubs) >= 2:
        idx_f0 = sSubs[1]
        # Verify sequence after idx_f0: '(', 'x', ') + η'
        r1 = children[idx_f0 + 1]
        r2 = children[idx_f0 + 2]
        r3 = children[idx_f0 + 3]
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
    """Change (100/N) sum(|e_i|/y_i) % -> (100%/N) · sum(|e_i|/y_i) cleanly with crisp spacing."""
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
        # Insert thin multiplication dot spacing between fraction and summation nary
        children = list(om)
        for idx, ch in enumerate(children):
            if ch.tag == M + "f" and idx + 1 < len(children) and children[idx + 1].tag == M + "nary":
                om.insert(idx + 1, make_math_run(" · ", plain=True))
                break
    return p


def build_animals_header3(orig_h3_bytes):
    """Replace the left cell green Agriculture logo with crisp 'animals' italic header text (LTR)."""
    root = etree.fromstring(orig_h3_bytes)
    for bv in list(root.findall(".//" + W + "bidiVisual")):
        bv.getparent().remove(bv)
    tcs = root.findall(".//" + W + "tc")
    if len(tcs) >= 1:
        left_tc = tcs[0]
        # Clear existing paragraphs in left cell (which hold rId1 agriculture logo)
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


def main():
    with zipfile.ZipFile(SRC_DOCX, "r") as zin:
        orig_doc = etree.fromstring(zin.read("word/document.xml"))
        orig_body = orig_doc.find(W + "body")
        orig_sectPr = copy.deepcopy(orig_body.find(W + "sectPr"))
        # CRITICAL: Remove RTL <w:bidi/> from sectPr so all tables & header render Left-to-Right!
        for bidi_el in list(orig_sectPr.findall(W + "bidi")):
            orig_sectPr.remove(bidi_el)

        # Extract original figure paragraphs by rId and original 14 equation paragraphs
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
        eq2 = eq_list[1]
        eq3 = eq_list[2]
        eq4 = eq_list[3]
        eq5 = eq_list[4]
        eq6 = eq_list[5]
        eq7 = fix_eq7(eq_list[6])
        eq8 = eq_list[7]
        eq9 = eq_list[8]
        eq10 = eq_list[9]
        eq11 = fix_eq11(eq_list[10])
        eq12 = eq_list[11]
        eq13 = eq_list[12]  # already has <m:bar> over y
        eq14 = eq_list[13]

        # Build new document body
        new_doc = copy.deepcopy(orig_doc)
        body = new_doc.find(W + "body")
        for ch in list(body):
            body.remove(ch)

        def add(el):
            body.append(el)

        # ==================== FRONT MATTER ====================
        add(make_para("MDPI11articletype", "Article"))
        add(make_para("MDPI12title", "肉鸡视觉估重中视角配置与形态特征融合的增量评价"))
        add(make_para("MDPI13authornames", "[待作者补充：作者姓名（含通讯作者标注 * 与 ORCID）]"))
        add(make_para("MDPI16affiliation", "[待作者补充：作者单位、地址与通讯邮箱]"))

        # Simple Summary (Animals mandatory, <=200 English words equivalent; ~275 CN chars)
        add(make_para("MDPI17abstract", "**通俗摘要（Simple Summary）**", jc="left"))
        add(make_para(
            "MDPI17abstract",
            "监测活体体重对评估肉鸡生长和安排出栏至关重要，但人工抓鸡称重费力且易引发应激。利用普通彩色相机进行非接触视觉估重有望改善动物福利，但增加拍摄视角和复杂形态特征是否总能提升精度仍不明确。本研究基于203只肉鸡的侧视与俯视图像，在不依赖日龄的条件下，以固定参数的梯度提升决策树作为标准基准，比较了基础几何、轮廓统计与跨视角组合特征及单双视角配置的估重效果，并以随机森林和岭回归检验稳健性。结果显示，单俯视图像已具有较高精度；标准基准下双视角完整融合带来适度改善，但该增益随回归模型改变而变化，且高体重阶段误差仍较大。研究为低成本精准养禽视觉称重系统的相机布置与模型选型提供了实用依据。"
        ))

        # Abstract (<=200 English words equivalent; ~295 CN chars, crisp structured single paragraph)
        add(make_para("MDPI17abstract", "**摘要（Abstract）**", jc="left"))
        add(make_para(
            "MDPI17abstract",
            "为评估普通RGB图像中视角配置与可解释形态特征融合对肉鸡活体估重的增量贡献，本文构建基础几何（B）、轮廓统计（P）和跨视角组合（I）三组特征，在不输入日龄和历史体重的条件下，基于203只肉鸡（406幅图像）比较四种双视角配置及匹配单视角基线。在固定分割掩码、固定参数梯度提升决策树（GBDT）标准回归器与3次5折周龄分层交叉验证下评价折外预测，并采用整鸡配对重采样估计误差改善区间，同时以随机森林（RF）和岭回归（Ridge）检验跨回归器敏感性。GBDT基准下，双视角B、B+P、B+I和B+P+I的MAE分别为55.42、53.53、54.45和51.67 g（完整配置RMSE = 86.07 g，MAPE = 9.92%，{{math:R2}} = 0.941）；单俯视B+P（56.52 g）显著优于单侧视（189.90 g）。完整融合相对单俯视B+P改善4.86 g（名义95%区间[1.23, 8.96] g），在B+I上加P改善2.78 g（[0.50, 5.11] g），在B+P上加I改善1.86 g（[−0.58, 4.16] g）。跨回归器检验中，RF在B+I与B下分别取得50.48与50.71 g，Ridge在单俯视B+P下最优（61.83 g）。综上，俯视信息占主导，形态特征融合收益具有回归器依赖性，系统设计应统筹视角成本、特征复杂度与模型选择。"
        ))

        add(make_para("MDPI18keywords", "**关键词：**肉鸡体重估计；精准畜牧；机器视觉；形态特征融合；轮廓统计；跨视角组合；增量评价；回归器敏感性"))

        # ==================== 1. 引言 ====================
        add(make_para("MDPI21heading1", "1. 引言", keep_next=True, keep_lines=True))

        add(make_para(
            "MDPI31text",
            "肉鸡活体体重是评价生长发育、群体均匀度与出栏时机的重要生产表型，也是精准畜牧（precision livestock farming，PLF）管理中的基础监测指标。传统人工称重能够提供直接测量值，但频繁捕捉和操作鸡只不仅耗时费力，还容易诱发动物应激反应、影响福利与生长性能。自动平台称重与计算机视觉估重为生产过程中的非接触或低干预体重监测提供了不同技术途径。Campbell等利用常规俯视相机和二维图像特征估计肉鸡活重，Pasian等比较了商业养殖条件下不同称重方式的效率与可靠性[1,2]。然而，自动称重平台的数据代表性可能受到鸡只访问行为偏差的影响：Chedad等在生产条件下发现，较重肉鸡主动站上称重平台的频率明显低于较轻个体[3]。因此，基于普通彩色图像的非接触视觉估重不仅有助于降低抓捕应激、契合动物福利监测需求，其核心科学问题更在于如何从有限图像观测中构建可靠且可解释的个体体重表征。"
        ))

        add(make_para(
            "MDPI31text",
            "二维视觉估重通常先分离鸡体前景区域，再利用投影面积、周长、包围框或椭圆轴长等形态描述建立体重映射。Mollah等研究了鸡体表面投影像素与活重之间的关系[4]；Amraei等先后将形态特征与支持向量回归、人工神经网络结合[5,6]，并进一步从俯视图像提取六项体型特征构建传递函数模型[7]。这些研究表明，普通红绿蓝三通道（red–green–blue，RGB）图像中的几何信息能够实现活体估重。与此同时，面积、跨度和形状统计量均从同一鸡体轮廓导出，各项特征与体重高度相关并不意味着其提供相互独立的预测信息；新增形态描述是否真正超出了基础几何特征的表达范围，必须在共同样本与受控条件下开展增量检验。"
        ))

        add(make_para(
            "MDPI31text",
            "近期研究继续沿着形态提取与机器学习回归的路线推进。Setiaji等从鸡体图像提取几何特征并比较了随机森林（random forest，RF）与其他预测模型[8]；Küçüktopçu等在Anadolu-T肉鸡上分别开展了实测背长、背宽的机器学习预测以及图像投影像素的回归估重[9]。两类输入的测量来源存在本质差异，提示解读估重结果时必须清晰界定特征来源。对于仅以图像形态为输入的算法而言，研究重点应进一步聚焦于不同层级形态信息的组织方式、特征组合在何种基线上产生净增益，以及增益的适用边界。"
        ))

        add(make_para(
            "MDPI31text",
            "深度学习显著提升了复杂背景下的鸡体定位与实例分割能力。He等提出的掩码区域卷积神经网络（mask region-based convolutional neural network，Mask R-CNN）在目标检测之外直接预测实例掩码[10]。在禽类估重领域，Shams等基于单阶段目标检测框架YOLO（You Only Look Once）分割实现了现场肉鸡活重估计[11]；Hewe等将YOLOv5检测与图像回归相结合[12]；Kuzu等则分别开展了形态图像处理与YOLOv8体重分级预测，并基于类别输出近似推算估重误差[13]。上述研究在连续回归、体重分级与检测任务评价方面存在明显差别，对比结果时必须结合预测目标与误差计算口径，而不能仅凭网络名称或单一误差值直接评判方法优劣。"
        ))

        add(make_para(
            "MDPI31text",
            "前端分割质量与个体可见性直接制约下游形态描述的可靠性。Bumbálek等将实例分割、可见性及活动筛选与鸡体投影面积回归相结合，并在独立数据上验证了完整流程[14]；Guo等研究了饲喂和饮水设备遮挡下的鸡体轮廓恢复方法[15]。对于基于掩码的估重框架，轮廓缺损或背景误分割会直接改变面积、跨度及轮廓分布统计量，鸡体姿态变化亦会引入观测波动。因此，分析回归误差时需同步交代前端分割状态、样本纳入范围及评价划分方式；固定前端分割掩码有助于纯粹隔离特征与回归阶段的变化，但其结果仍须与完整系统在未见图像上的端到端泛化性能加以区分。"
        ))

        add(make_para(
            "MDPI31text",
            "引入深度传感或三维建模是提升空间信息获取能力的另一条技术路线。Mortensen等利用三维深度视觉估计肉鸡体重[16]；Wang等结合深度图像、数值积分与反向传播（backpropagation，BP）神经网络建立了肉鸡体质量估测模型[17]；Zheng等利用单视角点云信息实现了活鸡个体估重[18]；在肉鸡胴体研究中，Jørgensen等还借助三维统计形状先验从二维图像推导空间描述，并对比了其相对二维特征的贡献[19]。与具备明确深度测量的传感器不同，普通RGB图像无法直接获取鸡体表面深度；由侧视高度与俯视宽度构造的乘积或比值特征本质上属于带有空间对应假设的二维体型代理量，必须通过实证消融检验其预测价值，而不能仅凭几何命名认定恢复了真实三维结构。"
        ))

        add(make_para(
            "MDPI31text",
            "特征融合将不同来源或不同粒度的描述整合至统一预测模型中。Li等结合深度图像实例分割、手工几何特征与网络学习表示以及梯度提升决策树（gradient boosting decision tree，GBDT），在63日龄矮脚鸡上开展了估重研究[20]，为禽类估重中的多特征融合提供了有益先例。然而，在低成本普通RGB条件下，由掩码导出的整体几何量、沿体轴轮廓分布统计量与跨视角组合量各自贡献几何，尚缺乏细粒度剥离。完整融合配置取得较低绝对误差，仅能说明该组合在当前设定下表现较好；要识别某一特征组的真实增量，还需在共同样本上直接量化其加入已有特征集前后的逐鸡配对误差变化。"
        ))

        add(make_para(
            "MDPI31text",
            "多视角观测与多模型集成亦是常见融合路径。Qiao等结合正视、俯视与侧视图像实现了北京鸭体重估计[21]；Li等针对笼养蛋鸡，将侧视和背视形态描述输入多个基础回归器并集成预测结果[22]。不同研究在禽种、拍摄视角与融合层级上差异较大，难以直接外推至肉鸡侧视与俯视特征级拼接的效果。为此，本研究将特征内容严格匹配的单视角基线纳入对照体系：先在同一特征层级内比较单视角与双视角，再将完整双视角融合配置与较强的单视角基线对比，从而将额外视角的贡献与跨视角组合特征的贡献清晰剥离。"
        ))

        add(make_para(
            "MDPI31text",
            "更重要的是，特征融合的实际收益与回归模型的函数结构密切相关。梯度提升方法通过加法回归树逐步拟合残差，随机森林集成多棵随机化决策树，岭回归（ridge regression，Ridge）则通过系数平方惩罚缓解线性估计中的共线性问题[23,24,25]。三类模型对共线特征、高维分布统计以及预构造乘积/比值项的利用机制截然不同。因此，在单一回归器下观察到的特征增量，不能自动视为算法无关的普适规律。基于此，本文不预设任何单一回归器或特征组合为全局最优，而是以固定参数的GBDT作为标准化评价基准（标准回归器），在控制模型容量不变的前提下系统解剖不同视角配置与形态特征组的增量贡献，随后引入RF与Ridge开展跨回归器敏感性检验，以明确特征融合收益的模型依赖边界。"
        ))

        add(make_para(
            "MDPI31text",
            "在统计评价层面，样本划分策略与重复模型选择同样可能引入性能偏倚。Roberts等指出，交叉验证划分必须与数据的依赖结构及目标应用情景相匹配[26]；Cawley和Talbot论证了在有限样本上反复依据交叉验证结果筛选特征或调参所导致的过拟合与选择偏倚[27]。对多特征融合研究而言，若各配置使用不一致的样本子集或划分折，观察到的误差差异便可能混杂抽样波动；若依赖折外表现反复剔除特征，亦会夸大融合收益。因此，本研究严格固定共同样本队列、相同周龄分层划分与预设特征分组，采用逐鸡配对误差及其重采样区间报告增量证据，并将全部结果按受控基准下的探索性实证研究进行审慎解读。"
        ))

        add(make_para(
            "MDPI31text",
            "综上所述，本研究聚焦普通RGB肉鸡视觉估重中可解释形态表征的分组增量与视角配置边界，在可控尺度参照条件下开展概念验证基准评价，以剥离复杂鸡舍遮挡与外参漂移干扰，纯粹揭示特征与视角层面的信息上限。基于具有双视角图内尺度参照的203只肉鸡主队列，我们将输入划分为基础几何特征（B）、轮廓统计特征（P）与跨视角组合特征（I），在不输入日龄及历史体重的前提下，以固定GBDT作为标准回归器系统比较四种双视角融合配置及匹配的单视角基线，并通过RF与Ridge检验融合趋势的跨模型稳健性。本文主要工作包括：（1）建立定义清晰的B/P/I分层形态表征体系与特征内容匹配的单双视角对照框架；（2）基于共同队列的逐鸡配对误差与重采样区间，分别量化整体方案收益与P、I特征组的条件性增量；（3）揭示单侧视与单俯视的显著性能差异及融合收益的回归器依赖性，为商业肉鸡精准视觉称重系统的视角布置与特征选型提供实证依据。相关像素尺度对照与相对偏低体重探索性分析作为补充材料报告，正文结论严格限定于图内参照尺度条件。"
        ))

        # ==================== 2. 材料与方法 ====================
        add(make_para("MDPI21heading1", "2. 材料与方法", keep_next=True, keep_lines=True))

        # 2.1
        add(make_para("MDPI22heading2", "2.1. 方法概述与形态特征分组", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "本文从同一肉鸡个体的侧视与俯视RGB图像中提取30项可解释形态特征，按几何层级与计算来源划分为三组：基础几何特征（B，10维）、轮廓统计特征（P，12维）和跨视角组合特征（I，8维）。各特征的编号、分组、视角来源、中英文名称及尺度换算后的物理单位见表1。表内与下文中的标准差（standard deviation，SD）均按总体定义（自由度修正参数ddof = 0）计算，用以度量跨度或组合量沿归一化纵向采样点的离散程度。"
        ))

        # Table 1 (Upgraded 5-column structured table!)
        add(make_para("MDPI41tablecaption", "表1 双视角30项形态特征分组定义与物理单位", keep_next=True))
        t1_headers = ["编号", "特征组", "视角", "特征名称（英文 / 中文）", "物理单位"]
        t1_rows = [
            ["1", "B", "侧视", "Side-view contour area / 侧视轮廓面积", "cm²"],
            ["2", "B", "侧视", "Side-view bounding box width / 侧视轴平行包围框宽度", "cm"],
            ["3", "B", "侧视", "Side-view bounding box height / 侧视轴平行包围框高度", "cm"],
            ["4", "B", "侧视", "Side-view minimum-area rectangle long side / 侧视最小外接矩形长边", "cm"],
            ["5", "B", "侧视", "Side-view minimum-area rectangle short side / 侧视最小外接矩形短边", "cm"],
            ["6", "B", "俯视", "Top-view contour area / 俯视轮廓面积", "cm²"],
            ["7", "B", "俯视", "Top-view bounding box width / 俯视轴平行包围框宽度", "cm"],
            ["8", "B", "俯视", "Top-view bounding box height / 俯视轴平行包围框高度", "cm"],
            ["9", "B", "俯视", "Top-view minimum-area rectangle long side / 俯视最小外接矩形长边", "cm"],
            ["10", "B", "俯视", "Top-view minimum-area rectangle short side / 俯视最小外接矩形短边", "cm"],
            ["11", "P", "侧视", "Sum of side-view heights / 侧视高度序列总和", "cm"],
            ["12", "P", "侧视", "Mean nonzero side-view height / 侧视非零高度均值", "cm"],
            ["13", "P", "侧视", "Maximum side-view height / 侧视最大高度", "cm"],
            ["14", "P", "侧视", "SD of nonzero side-view heights / 侧视非零高度标准差", "cm"],
            ["15", "P", "侧视", "Fraction of nonzero side-view heights / 侧视非零高度比例", "无量纲"],
            ["16", "P", "侧视", "Sum of squared side-view heights / 侧视高度平方和", "cm²"],
            ["17", "P", "俯视", "Sum of top-view widths / 俯视宽度序列总和", "cm"],
            ["18", "P", "俯视", "Mean nonzero top-view width / 俯视非零宽度均值", "cm"],
            ["19", "P", "俯视", "Maximum top-view width / 俯视最大宽度", "cm"],
            ["20", "P", "俯视", "SD of nonzero top-view widths / 俯视非零宽度标准差", "cm"],
            ["21", "P", "俯视", "Fraction of nonzero top-view widths / 俯视非零宽度比例", "无量纲"],
            ["22", "P", "俯视", "Sum of squared top-view widths / 俯视宽度平方和", "cm²"],
            ["23", "I", "双视角", "Sum of paired span products / 对应位置跨度乘积总和", "cm²"],
            ["24", "I", "双视角", "Maximum paired span product / 对应位置最大跨度乘积", "cm²"],
            ["25", "I", "双视角", "SD of paired span products / 对应位置跨度乘积标准差", "cm²"],
            ["26", "I", "双视角", "Product of maximum height and width / 最大高度与最大宽度乘积", "cm²"],
            ["27", "I", "双视角", "Mean valid width-to-height ratio / 有效位置宽高比均值", "无量纲"],
            ["28", "I", "双视角", "SD of valid width-to-height ratios / 有效位置宽高比标准差", "无量纲"],
            ["29", "I", "双视角", "Maximum valid width-to-height ratio / 有效位置最大宽高比", "无量纲"],
            ["30", "I", "双视角", "Minimum valid width-to-height ratio / 有效位置最小宽高比", "无量纲"],
        ]
        add(make_table(t1_headers, t1_rows, [750, 900, 1000, 6615, 1200], alignments=["center", "center", "center", "left", "center"]))
        add(make_para(
            "MDPI43tablefooter",
            "注：B为基础几何特征（双视角10维，单视角各5维），P为轮廓统计特征（双视角12维，单视角各6维），I为跨视角组合特征（8维，仅双视角可构造）。P与I共用方向标准化后的100点轮廓序列，但I的计算不依赖P的统计向量。具体计算流程与参照尺度换算见2.3节和2.4节。"
        ))

        add(make_para(
            "MDPI31text",
            "整体估重流程见图1：首先采用轻量级实例分割模型YOLOv8n-seg获取鸡体二值实例掩码；随后在原图平面计算基础几何特征B，并对方向标准化后的100点跨度序列分别计算轮廓统计特征P与跨视角组合特征I，经图内参照换算至统一物理尺度后按配置拼接输入向量；主评价阶段采用固定参数的GBDT作为标准回归器将形态特征映射为预测体重，以隔离特征配置与视角变化的影响，并在相同203只肉鸡队列与一致划分上开展消融对照及跨回归器敏感性验证。"
        ))

        # Figure 1
        add(fig_by_rid["rId8"])
        add(make_para(
            "MDPI51figurecaption",
            "图1 双视角形态特征融合与固定GBDT基准估重框架。（a）双视角RGB图像经固定权重的YOLOv8n-seg获取掩码，分别构造B（10维）、P（12维）与I（8维）特征，拼接前依据图内参照换算尺度（图中示意性记号sᵢ、hᵢ、wᵢ对应正文2.4节第j个归一化采样点的高度hⱼ与宽度wⱼ）；（b）作为标准回归基准的GBDT加法模型（200棵回归树，学习率0.05，虚线与r₁…r₂₀₀示意逐轮拟合的训练残差，与公式(3)中宽高比rⱼ区分）。主实验同步设置双视角消融与特征内容匹配的单视角对照。"
        ))

        # 2.2
        add(make_para("MDPI22heading2", "2.2. 数据来源与采集条件", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "试验源数据共采集中国小白鸡226只，涵盖1—5周龄生长阶段。每只鸡记录一组先后拍摄的侧视与俯视RGB图像及对应的电子秤实测活重，图像与体重标签通过唯一样本编号一一配对。经图内尺度参照完整性审核后，203只具有双视角可用参照的肉鸡构成本文主实验队列（共406幅图像），其余23只因参照缺失或未通过审核未纳入主分析。主队列体重范围为108.49—1768.20 g（样本加权均重480.48 g），各周龄样本数量与体重分布见表2和图2。"
        ))

        # Table 2
        add(make_para("MDPI41tablecaption", "表2 主实验队列的周龄与体重分布", keep_next=True))
        t2_headers = ["周龄", "鸡只数 (只)", "平均体重 (g)", "体重范围 (g)"]
        t2_rows = [
            ["1", "59", "143.00", "108.49—170.94"],
            ["2", "60", "348.70", "248.40—401.60"],
            ["3", "46", "586.29", "419.80—781.80"],
            ["4", "23", "871.04", "554.60—998.20"],
            ["5", "15", "1411.70", "1110.00—1768.20"],
            ["合计 / 总体", "203", "480.48", "108.49—1768.20"],
        ]
        add(make_table(t2_headers, t2_rows, [2000, 2400, 2600, 3465], alignments=["center", "center", "center", "center"], bold_cells={(5, 0), (5, 1), (5, 2), (5, 3)}, keep_together=True))
        add(make_para(
            "MDPI43tablefooter",
            "注：每只鸡仅包含一次双视角采集和一条体重真值，统计分析的独立评价单位为个体鸡只。周龄仅用于描述队列构成与构建周龄分层交叉验证划分，不作为模型输入特征。"
        ))

        # Figure 2
        add(fig_by_rid["rId9"])
        add(make_para(
            "MDPI51figurecaption",
            "图2 主实验队列的周龄与体重组成。（a）各周龄鸡只样本数；（b）各周龄平均体重（圆点）与最小值至最大值范围（垂线，非标准差或置信区间）。"
        ))

        add(make_para(
            "MDPI31text",
            "所有源图像均使用同一部iPhone 15智能手机（Apple Inc., Cupertino, CA, USA）的后置广角主摄采集，原始分辨率为5712 × 4284像素，镜头实际焦距5.96 mm（35 mm等效焦距26 mm），光圈f/1.6，拍摄时关闭闪光灯并启用自动曝光（单幅原片EXIF示例：曝光时间约1/121 s，ISO 100；自动曝光下各幅图像快门与ISO未统一锁定）。个体真实体重采用两台电子秤测量：索菲SF-400C（最大量程500 g，显示分度值0.01 g）和佰伦斯BWS-snr（最大量程6 kg）；需指出，仪器标称显示分度值不等同于活鸡站立状态下的实际称量误差。"
        ))

        add(make_para(
            "MDPI31text",
            "双视角采集示意如图3所示：在单次称重过程中，鸡只站立于电子秤台面上，由同一部手机先后从侧视与俯视两个位置完成拍摄，并以电子秤已知尺寸台面作为图内二维平面尺度参照。由于两视角为非同步先后拍摄，且参照位于秤台平面而非鸡体表面，该换算仅估计秤台平面的近似像素密度，并非三维深度测量。本文在具备有效双视角参照的203只肉鸡范围内开展所有对照实验，以确保各模型严格同源可比。"
        ))

        # Figure 3
        add(fig_by_rid["rId10"])
        add(make_para(
            "MDPI51figurecaption",
            "图3 二维RGB侧视与俯视采集场景示意。两个相机图标示意同一部iPhone 15在单次称重过程中的先后两个拍摄视角（非同步双机拍摄），图像与电子秤读数按鸡只编号配对，电子秤台面已知边长或直径作为图内平面尺度参照。"
        ))

        # 2.3
        add(make_para("MDPI22heading2", "2.3. YOLOv8n-seg 鸡体分割与轮廓标准化", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "鸡体实例分割采用Ultralytics YOLOv8框架中的轻量级模型YOLOv8n-seg[28]。该网络由包含Conv、C2f和SPPF模块的主干网络、基于特征金字塔与路径聚合的多尺度颈部融合层以及Segment分割头组成，输出候选边界框与实例掩码。模型仅设单一目标类别chicken_body，以官方预训练权重yolov8n-seg.pt初始化并在鸡体标注图像上微调；在全部后续特征提取与体重回归对照实验中，分割网络权重保持固定不变。"
        ))

        add(make_para(
            "MDPI31text",
            "分割标注数据集共包含452幅图像，按362幅训练集与90幅验证集划分用于模型微调。训练参数设定为：输入图像尺寸imgsz = 1024像素，最大训练轮数epochs = 100，批量大小batch size = 6，早停耐心值patience = 30，优化器设为auto，随机种子为0，并启用自动混合精度训练；最终选用验证集性能最优的best.pt权重进行推理（Ultralytics版本8.4.49）。分割训练划分独立于后续体重回归的交叉验证划分，两者图像重叠情况在2.7节详细核查说明。"
        ))

        add(make_para(
            "MDPI31text",
            "推理阶段通过model.predict接口执行预测，输入尺寸设为1024像素、检测置信度阈值为0.25，并启用retina_masks导出与原图分辨率一致的候选掩码。候选掩码经双线性插值恢复至原图尺寸后，以0.5为阈值二值化，并选取前景像素面积最大的有效实例。随后使用OpenCV对二值掩码依次执行一次5 × 5全一结构元素的形态学闭运算与开运算，并提取填充最大外部轮廓。模型网络结构与掩码后处理流程见图4。回归对照全程复用统一提取的固定特征，不依据回归结果反向调整掩码。"
        ))

        # Figure 4 (arrow verified intact at 1:1; Liang et al. formally cited as [29]!)
        add(fig_by_rid["rId11"])
        add(make_para(
            "MDPI51figurecaption",
            "图4 YOLOv8n-seg鸡体实例分割网络及掩码后处理流程。上半部分标准网络结构依据Ultralytics官方配置[28]并参考Liang等[29]的分割头图示方式重绘，未改动网络架构；下半部分为本研究采用的鸡体掩码后处理与推理参数配置。"
        ))

        add(make_para(
            "MDPI31text",
            "轮廓方向标准化通过OpenCV的findContours提取最大外轮廓，利用minAreaRect与boxPoints求取旋转最小外接矩形顶点，再通过getPerspectiveTransform与warpPerspective（最近邻插值）将鸡体主轴对齐至水平方向。头尾朝向依据采集约定统一校正（侧视自左向右、俯视自上而下）：若主轴方向与预期方向投影绝对值小于0.5，则选取外接矩形中更接近预期方向的边重新对齐；若朝向相反则翻转序列。该步骤仅依赖采集朝向约定，未引入额外的头部关键点检测网络。"
        ))

        add(make_para(
            "MDPI31text",
            "令视角索引{{math:v}}表示侧视或俯视，{{math:u}}表示方向标准化后沿体轴方向的图像列坐标。对于包含前景像素的每一列，其横向跨度定义为："
        ))
        add(eq1)
        add(make_para(
            "MDPI31text",
            "式中，{{math:l_v(u)}}为视角{{math:v}}在列坐标{{math:u}}处的前景跨度（单位：像素）；{{math:y_max(u)}}与{{math:y_min(u)}}分别为该列前景像素纵向坐标的最大值与最小值；无前景像素的空列跨度置为0。随后将纵向列坐标归一化至[0, 1]区间，采用线性插值重采样为100个等间距采样点，分别形成侧视高度序列与俯视宽度序列。需强调，采样点序号仅表征轮廓上的相对纵向位置，不保证严格对应同一解剖横截面。当处理图像存在等比例缩放时，按原图与处理图长边之比恢复像素尺度。"
        ))

        # 2.4
        add(make_para("MDPI22heading2", "2.4. 形态特征计算与图内参照尺度换算", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "基础几何特征（B）在原图掩码平面计算，单视角包含5项：最大外轮廓面积（contourArea）、原图坐标轴平行包围框宽度与高度（boundingRect），以及旋转最小外接矩形的长边与短边（minAreaRect），双视角共10维。B组以低维直观几何量刻画投影大小与外轮廓极值，但无法反映体轴不同区段的局部胖瘦分布。因此，轮廓统计特征（P）进一步对100点标准化跨度序列提取每视角6项汇总量（总和、非零均值、最大值、非零总体标准差、非零比例及平方和），双视角共12维，其中均值与标准差仅基于非零采样点计算（总体方差定义，ddof = 0），总和与平方和覆盖全部100个点。需注意，当100点全为非零时，总和与均值成正比且平方和与均值、方差存在确定代数联系，因此P组输入维数不等于独立信息维数，其实际净增量须经分组消融检验。"
        ))

        add(make_para(
            "MDPI31text",
            "跨视角组合特征（I）由同一只鸡的两视角100点轮廓序列联合构造，不引入新的传感器观测。令{{math:j}}（1至100）表示归一化纵向采样点序号，{{math:h_j}}与{{math:w_j}}分别为第{{math:j}}个位置的侧视高度与俯视宽度（先在像素域构造，再统一按参照换算至物理单位）。定义对应位置跨度乘积{{math:q_j}}（换算后单位：cm²）及俯视宽度与侧视高度之比{{math:r_j}}（无量纲）如下："
        ))
        add(eq2)
        add(eq3)
        add(make_para(
            "MDPI31text",
            "式中，{{math:eps}} = {{math:1e-6}}为分母数值稳定项，宽高比{{math:r_j}}仅在两视角跨度均大于0的有效采样位置计算。I组共8维，依次包括跨度乘积{{math:q_j}}的总和、最大值、总体标准差，两视角最大跨度乘积，以及有效宽高比{{math:r_j}}的均值、总体标准差、最大值和最小值。其中，乘积总和是对固定100个归一化位置直接求和，未乘以真实纵向体长，量纲为面积而非体积，故不能解释为三维体积测量，而应视为预先编码乘积与比值交互关系的二维体型代理特征。"
        ))

        add(make_para(
            "MDPI31text",
            "图5以主队列真实体重中位排序第102位样本B088（365.80 g）为例，直观展示了双视角掩码轮廓、轴平行包围框、旋转最小外接矩形（B组）、100点高度与宽度曲线（P组）以及对应位置跨度乘积与宽高比曲线（I组）的构造过程。该示例按真实体重排序客观选取，不依赖模型预测误差，仅用于阐明三组特征的几何含义。"
        ))

        # New Figure 5 (formerly Figure 6, rId13 -> media/image6.png; redundant old Fig 5 removed!)
        add(fig_by_rid["rId13"])
        add(make_para(
            "MDPI51figurecaption",
            "图5 双视角B、P、I形态特征构建实例（样本B088，实测体重365.80 g）。（a、b）侧视与俯视图像局部视野，蓝线为鸡体掩码轮廓，赭黄色实线为轴平行包围框，紫色虚线为旋转最小外接矩形，用于B组特征提取；（c、d）方向标准化后的100点侧视高度与俯视宽度序列，用于P组统计汇总；（e、f）对应相对位置的跨度乘积与有效宽高比曲线，用于I组组合统计。曲线纵轴均已按图内参照换算为物理单位，横轴相对位置不等同于同一解剖截面。"
        ))

        add(make_para(
            "MDPI31text",
            "为消除拍摄距离变化带来的像素尺度漂移，本文利用图像内电子秤台面的已知尺寸进行平面尺度换算。在203只主队列样本中，59只采用直径12.0 cm的圆形秤盘（对应SF-400C规格），138只采用25.3 cm × 20.2 cm的矩形秤台（对应BWS-snr规格），另有6只采用25.0 cm × 19.0 cm矩形参照记录。令视角{{math:v}}中参照边的像素长度为{{math:p_v}}（像素）、对应实物长度为{{math:L_v}}（cm），则像素密度{{math:s_v}}（像素/cm）以及长度型特征（{{math:l_px}}→{{math:l_cm}}）与面积型特征（{{math:A_px2}}→{{math:A_cm2}}）的换算式为："
        ))
        add(eq4)
        add(eq5)
        add(eq6)
        add(make_para(
            "MDPI31text",
            "具体而言，长度型B/P特征除以对应视角的像素密度{{math:s_v}}，面积与跨度平方和除以{{math:s_v}}的平方，非零比例保持不变；I组的乘积类特征除以侧视与俯视像素密度之积（{{math:s_side}}·{{math:s_top}}），宽高比乘以侧视与俯视像素密度之比（{{math:s_side}}/{{math:s_top}}）。该换算提供秤台参考平面上的近似物理尺度表征，旨在作为多视角特征拼接的必要量纲统一条件，不能完全消除鸡体高出台面、相机倾角及广角透视畸变引起的几何误差。"
        ))

        # 2.5
        add(make_para("MDPI22heading2", "2.5. 融合配置与标准回归基准", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "特征融合采用特征列拼接方式。双视角核心消融设置四种配置：B（10维）、B+P（22维）、B+I（18维）与完整B+P+I（30维）。其中，B→B+P检验轮廓统计在基础几何之外的增量，B+P→B+P+I检验跨视角组合在已有几何和轮廓统计之外的增量；B→B+I与B+I→B+P+I作为补充路径，用于考察特征收益对既有表征基线的依赖。支撑单视角对照包括侧视B、俯视B（各5维）及侧视B+P、俯视B+P（各11维），与双视角配置合计8种输入方案。所有配置均预先固定特征列，不执行基于折外结果的逐特征筛选，且均在完全相同的203只双视角合格队列上评价。"
        ))

        add(make_para(
            "MDPI31text",
            "为在可控且一致的模型容量下纯粹评价视角与形态特征配置的变化，本文选用固定参数的GBDT[23]作为主实验的标准回归器（基准模型），基于scikit-learn（1.7.2）实现[30]。固定超参数设为：回归树总数{{math:M}} = 200，学习率{{math:eta}} = 0.05，单树最大深度为3，最小叶节点样本数为1，子采样比例为1.0，损失函数为平方误差损失，随机种子为42，不针对不同特征配置单独调参。预处理缺失值填补（训练折中位数填补）与回归器封装于同一流水线内，仅利用训练折统计量拟合；主模型不输入日龄、历史称重或基于日龄的目标中心化信息。GBDT加法预测形式为："
        ))
        add(eq7)
        add(make_para(
            "MDPI31text",
            "式中，{{math:bx}}为拼接后的形态特征向量；{{math:F_M(bx)}}为{{math:M}}棵回归树累加输出的预测体重（g）；{{math:F_0}}为对应训练折真实体重均值的初始常数预测（g）；{{math:f_m(bx)}}为第{{math:m}}棵回归树拟合当前残差的输出（g）；{{math:eta}}为无量纲学习率。推理核查在NVIDIA A30 GPU平台（NVIDIA Corp., Santa Clara, CA, USA）上使用PyTorch 2.5.1、OpenCV 4.13.0与NumPy 2.2.5完成，回归建模与统计分析基于Python 3.10.20、NumPy 2.2.5、pandas 2.3.3与scikit-learn 1.7.2执行。"
        ))

        # 2.6
        add(make_para("MDPI22heading2", "2.6. 验证划分与配对统计分析", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "模型性能采用3次重复5折周龄分层交叉验证（随机种子42、2026、3407）评估。每次重复中，每只鸡恰好在某一验证折产生一条折外预测，全部特征与视角配置共享完全一致的训练/验证折划分。该策略评估模型在相同采集条件下对未参与回归拟合个体的泛化误差，但不等同于跨批次或跨鸡舍外部验证。"
        ))

        add(make_para(
            "MDPI31text",
            "每次重复先汇总全部{{math:N}} = 203只鸡的折外预测，再计算五项常用回归评价指标：平均绝对误差（mean absolute error，MAE）、均方根误差（root mean square error，RMSE）、平均绝对百分比误差（mean absolute percentage error，MAPE）、平均有符号偏差（Bias）及决定系数（{{math:R2}}）。令{{math:i}}（1至{{math:N}}）为鸡只序号，{{math:y_i}}与{{math:yhat_i}}分别为第{{math:i}}只鸡的实测体重与预测体重（g），{{math:ybar}}为队列实测体重均值（g），有符号误差{{math:e_i}}（g）定义为预测值减实测值（正值表示高估，负值表示低估），各项指标计算式如下："
        ))
        add(eq8)
        add(eq9)
        add(eq10)
        add(eq11)
        add(eq12)
        add(eq13)
        add(make_para(
            "MDPI31text",
            "其中MAE、RMSE与Bias单位为g，MAPE单位为%，{{math:R2}}无量纲。MAE以3次重复的均值±样本标准差（分母为重复次数减1，反映划分敏感性）报告，其余指标报告3次重复均值；重复划分不增加独立鸡只样本量。为补充刻画个体误差分布，另对每只鸡3次折外绝对误差取均值后，计算203只鸡之间的中位数、第90和第95百分位数（线性插值）以及配置间逐鸡改善数。散点与残差可视化固定展示第1次重复（种子42）的203只鸡折外预测，不挑选最优划分，亦不将3次重复合并视作609个独立样本。"
        ))

        add(make_para(
            "MDPI31text",
            "配置间的配对增量评价同样以个体鸡只为单位：先对每只鸡取3次重复绝对误差的均值，再计算基线减候选配置的误差差（正值表示候选配置误差更低），随后执行10 000次整鸡有放回自助重采样（随机种子20261123），取2.5%与97.5%分位数作为名义95%区间。本研究预设四组主要比较（单俯视B+P→双视角B+P、B→B+P、B+P→B+P+I、单俯视B+P→B+P+I）及两组补充比较（B→B+I、B+I→B+P+I）。需明确，该名义区间条件于固定分割前端与当前交叉验证划分，未涵盖全流程重训练与新批次变异，亦未作多重比较校正，因此全部配对区间均作为探索性实证证据解读；当区间包含0时，表明现有样本证据不足以确定改善方向。"
        ))

        # 2.7
        add(make_para("MDPI22heading2", "2.7. 分割一致性质量控制与数据重叠核查", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "对分割数据集与主回归队列的来源核查显示，主队列203只鸡的406幅图像均出现在YOLOv8n-seg的训练或验证目录中，其中325幅（80.0%）位于分割训练集。因此，本文交叉验证严格隔离的是下游体重回归阶段，而非前端实例分割阶段；正文主结果应界定为固定分割前端条件下的特征表征与回归增量评价，尚不能直接等同于端到端系统在完全未见图像上的独立测试精度。"
        ))

        add(make_para(
            "MDPI31text",
            "为量化固定分割掩码与人工LabelMe多边形标注的一致性，逐图计算交并比（intersection over union，IoU）：令{{math:S_pred}}和{{math:S_ref}}分别表示单幅图像中模型预测与人工标注的前景像素集合（人工多边形栅格化后执行与模型推理相同的5 × 5闭运算、开运算及最大外轮廓填充），{{math:cap}}与{{math:cup}}为集合交与并，{{math:absS}}表示集合像素数，则："
        ))
        add(eq14)
        add(make_para(
            "MDPI31text",
            "在406幅主队列图像的质量控制中，70幅俯视标注在方向核对中存在90°旋转差异，经像素级坐标对齐后统一计算IoU；另有2幅俯视图像（B159、B203）因当前复核图像局部存在黑色遮挡而与原始标注不再完全对应，故仅将这2幅排除于主要IoU统计之外（保留侧视203幅、俯视201幅，共404幅），并同步报告全部406幅的全样本对照值。需要说明，该排除仅针对图像损坏，不依据IoU高低剔除低质量分割样本（如B216等低IoU样本均保留），且不改变203只鸡的体重回归队列。"
        ))

        # 2.8
        add(make_para("MDPI22heading2", "2.8. 跨回归器敏感性分析", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "由于主实验以固定参数GBDT作为标准回归器，为检验在此基准下观察到的视角与特征融合趋势是否具有跨模型稳健性，本研究在完全相同的203只鸡队列、尺度换算特征与3次5折划分上，补充引入随机森林（RF）[24]与岭回归（Ridge）[25]作为跨模型家族对照，分别评估单俯视B+P及双视角B、B+P、B+I、B+P+I五种配置（3种回归器 × 5种配置 × 3次重复 × 5折，合计225次拟合与9 135条折外预测）。三类模型参数均在拟合前预先固定（注：RF与Ridge的具体固定超参数，如树数量、最大深度及正则化系数{{math:alpha}}，待作者核对原始实验脚本后补齐）；GBDT与RF在训练折内执行中位数填补，Ridge在填补后额外执行训练折均值-方差标准化。完整配置相对各基线的配对MAE改善沿用2.6节的10 000次整鸡重采样方法计算。本分析旨在检验特征融合结论对回归器选择的敏感性，而非开展调参后的跨算法性能竞赛。"
        ))

        # ==================== 3. 结果 ====================
        add(make_para("MDPI21heading1", "3. 结果", keep_next=True, keep_lines=True))

        # 3.1
        add(make_para("MDPI22heading2", "3.1. 固定掩码与人工参照的一致性", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "表3汇总了404幅有效对照图像中后处理预测掩码与人工标注掩码的IoU统计结果。侧视与俯视的平均IoU分别达到0.9710和0.9670（中位数0.9758与0.9816），表明固定分割前端在多数样本上保持了较高轮廓重合度；但分布低值尾部仍存在明显分割误差，例如俯视最低IoU降至0.3437（样本B216俯视IoU为0.5557），侧视最低IoU为0.6325，提示个别图像仍存在背景误分割或局部轮廓缺损。若纳入因局部黑色遮挡排除的2幅俯视图像（B159、B203），全部406幅样本的俯视平均IoU为0.9658。鉴于主队列与分割训练/验证集存在重叠（见2.7节），表3结果仅用于确认下游特征提取前端的一致性基础，不代表独立测试集分割精度；完整逐图IoU明细见补充材料S5。"
        ))

        # Table 3
        add(make_para("MDPI41tablecaption", "表3 主队列后处理预测掩码与人工标注的IoU一致性", keep_next=True))
        t3_headers = ["视角", "有效图像数 (幅)", "均值 ± 标准差", "中位数", "最小值", "最大值"]
        t3_rows = [
            ["侧视", "203", "0.9710 ± 0.0279", "0.9758", "0.6325", "0.9888"],
            ["俯视", "201", "0.9670 ± 0.0630", "0.9816", "0.3437", "0.9888"],
        ]
        add(make_table(t3_headers, t3_rows, [1400, 1800, 2465, 1600, 1600, 1600], alignments=["center", "center", "center", "center", "center", "center"], keep_together=True))
        add(make_para(
            "MDPI43tablefooter",
            "注：人工多边形栅格化后执行与模型输出一致的5 × 5闭/开运算与最大外轮廓填充。侧视IoU < 0.90、 < 0.75与 < 0.50的图像分别为3、1和0幅；俯视对应为6、3和1幅。所有有效对照样本（含低IoU案例）均保留于统计及下游回归中；纳入B159、B203后全406幅俯视平均IoU为0.9658。"
        ))

        # 3.2
        add(make_para("MDPI22heading2", "3.2. 固定GBDT标准基准下的双视角融合表现", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "在固定参数GBDT标准回归器下，四种双视角形态特征配置的折外估重结果见表4。基础几何配置B（10维）的MAE为55.42 ± 2.65 g，RMSE为95.64 g，{{math:R2}}为0.928；单独加入轮廓统计P（B+P，22维）或跨视角组合I（B+I，18维）后，MAE点估计分别降至53.53 ± 3.54 g与54.45 ± 2.57 g；同时纳入三组特征的完整配置B+P+I（30维）取得该基准内的最低误差点估计，MAE为51.67 ± 3.00 g（较B降低约6.8%），RMSE为86.07 g，MAPE为9.92%，{{math:R2}}达到0.941。"
        ))

        # Table 4
        add(make_para("MDPI41tablecaption", "表4 固定GBDT标准回归器下四种双视角形态特征配置的折外估重表现", keep_next=True))
        t4_headers = ["特征配置", "特征维数", "MAE (g)", "RMSE (g)", "MAPE (%)", "R²"]
        t4_rows = [
            ["B", "10", "55.42 ± 2.65", "95.64", "10.34", "0.928"],
            ["B+P", "22", "53.53 ± 3.54", "89.89", "10.43", "0.936"],
            ["B+I", "18", "54.45 ± 2.57", "92.44", "10.23", "0.932"],
            ["B+P+I", "30", "51.67 ± 3.00", "86.07", "9.92", "0.941"],
        ]
        add(make_table(t4_headers, t4_rows, [1600, 1400, 2265, 1750, 1750, 1700], alignments=["left", "center", "center", "center", "center", "center"], bold_cells={(3, 2), (3, 3), (3, 4), (3, 5)}, keep_together=True))
        add(make_para(
            "MDPI43tablefooter",
            "注：203只鸡、固定分割掩码及3次5折周龄分层划分完全一致，不输入日龄。MAE报告3次重复均值 ± 样本标准差，其余指标为3次重复均值；粗体表示GBDT基准内的最低误差/最高R²点估计。下文成对差值均基于未舍入原值计算，与表内保留两位小数后的直接相减可能存在0.01 g舍入差异。"
        ))

        add(make_para(
            "MDPI31text",
            "从多指标一致性看，完整配置B+P+I在MAE、RMSE、MAPE和{{math:R2}}四项指标上均表现最优，但中间消融配置的排序存在指标分化：例如B+P的MAE与RMSE优于B，但其MAPE（10.43%）反而略高于B（10.34%），提示不同体重区间样本对绝对误差与相对误差的贡献存在差异。"
        ))

        # 3.3
        add(make_para("MDPI22heading2", "3.3. 轮廓统计与跨视角组合的配对增量", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "图6给出了GBDT标准基准下各新增特征组的逐鸡配对MAE改善及其名义95%重采样区间。在已有B+I基础上加入轮廓统计P（B+I→B+P+I）的平均MAE改善为2.78 g，名义95%区间为[0.50, 5.11] g，区间完全位于0以上，提示轮廓分布统计在基础几何与跨视角组合之外提供了具有区间支持的条件性增益。此外，完整配置相对基础几何B（B→B+P+I）的平均MAE改善为3.75 g，名义95%区间为[0.40, 7.18] g。"
        ))

        # New Figure 6 (formerly Figure 7, rIdFigure7PairedOnly20261127)
        add(fig_by_rid["rIdFigure7PairedOnly20261127"])
        add(make_para(
            "MDPI51figurecaption",
            "图6 固定GBDT标准基准下新增形态特征组的逐鸡配对MAE改善及名义95%区间。各配置共享相同203只鸡与3次5折划分；圆点表示基线减候选配置的平均绝对误差差（正值表示箭头右侧配置改善），竖直虚线表示零改善。区间由10 000次整鸡有放回配对重采样得到，未涵盖完整重训练变异且未作多重比较校正；前两行为主要比较，后两行为补充比较。"
        ))

        add(make_para(
            "MDPI31text",
            "相比之下，其余三组单步增量的点估计虽为正值，但名义95%区间均跨过0：在B上加入P改善1.89 g（[−0.70, 4.54] g），在B上加入I改善0.97 g（[−1.93, 3.60] g），在B+P上继续加入I改善1.86 g（[−0.58, 4.16] g）。由此可见，完整配置取得最低点估计与单个特征组已具备稳定独立收益属于两个不同层面的结论；同时，由于未开展两条加入路径（B→B+P与B+I→B+P+I）的正式交互效应检验，不能仅凭单一区间是否含0认定不同路径间存在统计显著差异。"
        ))

        # 3.4
        add(make_para("MDPI22heading2", "3.4. 特征内容匹配的单双视角对照", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "在GBDT标准基准下，特征内容严格匹配的单视角与双视角对照结果见表5与图7。一个极为显著的现象是两视角预测能力呈现高度不对称性：单俯视B的MAE为57.25 ± 2.73 g、{{math:R2}}为0.923，加入P后进一步降至56.52 ± 1.34 g（{{math:R2}} = 0.928）；而单侧视B的MAE高达193.84 ± 1.84 g、RMSE达328.18 g、{{math:R2}}仅0.150，加入侧视P后仍高达189.90 ± 3.50 g（{{math:R2}} = 0.204）。这表明在当前手机采集与秤台平面参照条件下，单俯视已承担了绝大部分有效体重映射信息，而单独依赖侧视特征难以建立可靠的估重模型（其潜在几何成因见4.2节讨论）。"
        ))

        # Table 5
        add(make_para("MDPI41tablecaption", "表5 固定GBDT标准回归器下特征内容匹配的单双视角对照结果", keep_next=True))
        t5_headers = ["视角与特征配置", "特征维数", "MAE (g)", "RMSE (g)", "R²"]
        t5_rows = [
            ["侧视 B", "5", "193.84 ± 1.84", "328.18", "0.150"],
            ["俯视 B", "5", "57.25 ± 2.73", "98.77", "0.923"],
            ["双视角 B", "10", "55.42 ± 2.65", "95.64", "0.928"],
            ["侧视 B+P", "11", "189.90 ± 3.50", "317.52", "0.204"],
            ["俯视 B+P", "11", "56.52 ± 1.34", "95.79", "0.928"],
            ["双视角 B+P", "22", "53.53 ± 3.54", "89.89", "0.936"],
        ]
        add(make_table(t5_headers, t5_rows, [2400, 1500, 2665, 2000, 1900], alignments=["left", "center", "center", "center", "center"], bold_cells={(5, 2), (5, 3), (5, 4)}, keep_together=True))
        add(make_para(
            "MDPI43tablefooter",
            "注：全部配置使用相同的203只双视角合格队列及一致划分，MAE报告3次重复均值 ± 样本标准差，RMSE与R²为重复均值。B与B+P层级内严格匹配单双视角特征类型，以避免特征集不对等放大视角差异；成对差值由未舍入原值计算。"
        ))

        add(make_para(
            "MDPI31text",
            "进一步配对比较显示，与较强的单俯视B+P基线（56.52 g）相比，双视角完整融合B+P+I（51.67 g）平均降低MAE 4.86 g（约8.6%），名义95%区间为[1.23, 8.96] g，提供了完整双视角方案优于单俯视基线的探索性证据。但若将这一变化拆解为单步叠加：仅在俯视B+P基础上加入侧视同类特征得到双视角B+P，平均改善为3.00 g，区间为[−0.68, 7.12] g；仅在俯视B上加入侧视B，改善为1.83 g，区间为[−1.34, 5.37] g。可见，4.86 g的整体收益由新增侧视信息与跨视角组合特征I共同促成，不能单独归功于第二视角或I组的独立作用。"
        ))

        # New Figure 7 (formerly Figure 8, rId15 -> media/image8.png)
        add(fig_by_rid["rId15"])
        add(make_para(
            "MDPI51figurecaption",
            "图7 固定GBDT标准基准下特征内容匹配的单双视角MAE对照。柱高为3次重复的MAE均值，具体重复标准差见表5；图中可见单侧视MAE显著高于单俯视与双视角配置。"
        ))

        # 3.5
        add(make_para("MDPI22heading2", "3.5. 预测一致性与个体误差分布特征", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "图8展示了第1次重复划分（种子42）中GBDT基准下基础B与完整B+P+I的折外预测散点及残差分布。整体预测值随实测体重单调上升，但在高体重区间（> 1100 g，主要对应仅含15只样本的5周龄阶段），两类配置均呈现出较明显的系统性低估趋势与较大离散残差（部分个体低估超过200 g，个别样本接近−500 g），表明增加手工形态特征并未消除大体重尾部的欠拟合与高估/低估离群点。汇总3次重复后的平均有符号偏差（Bias）分别为完整配置4.01 g与基础B 4.71 g；由于正负误差在全队列均值中相互抵消，较小的总体Bias不能掩盖个体层面的大幅绝对误差。"
        ))

        # New Figure 8 (formerly Figure 9, rId16 -> media/image9.png)
        add(fig_by_rid["rId16"])
        add(make_para(
            "MDPI51figurecaption",
            "图8 固定GBDT标准基准下基础B与完整B+P+I的折外预测及残差分布。（a）实测体重与折外预测体重散点，虚线为理想预测线y = x；（b）有符号误差（预测减实测）随实测体重的分布，虚线为零误差基准。图示固定展示第1次重复（种子42）的203只鸡折外结果，高体重区段（> 1100 g）可见明显的负向低估倾向；全文定量汇总仍基于全部3次重复。"
        ))

        add(make_para(
            "MDPI31text",
            "逐鸡平均绝对误差的分位数统计见表6。B+P+I的中位绝对误差为27.91 g，略高于基础B（27.20 g）与B+I（25.80 g）；第90百分位（141.79 g）亦与基础B（142.03 g）接近，主要降幅集中在极端误差尾部——第95百分位由B的234.11 g下降至B+P+I的190.35 g。逐鸡配对计数进一步证实了这一非均匀受益特征：完整配置相对基础B有103只鸡误差下降、100只误差上升（平均改善3.75 g）；相对单俯视B+P有118只下降、85只上升（平均改善4.86 g）。这说明在GBDT基准下，完整融合对平均MAE的改善主要由高误差尾部个体的修正驱动，并非对每只鸡产生普遍一致的误差缩减。"
        ))

        # Table 6
        add(make_para("MDPI41tablecaption", "表6 固定GBDT标准回归器下四种双视角配置的逐鸡平均绝对误差分位数分布", keep_next=True))
        t6_headers = ["特征配置", "中位数 (g)", "第90百分位 (g)", "第95百分位 (g)"]
        t6_rows = [
            ["B", "27.20", "142.03", "234.11"],
            ["B+P", "27.50", "139.08", "201.78"],
            ["B+I", "25.80", "138.49", "200.45"],
            ["B+P+I", "27.91", "141.79", "190.35"],
        ]
        add(make_table(t6_headers, t6_rows, [2200, 2600, 2800, 2865], alignments=["left", "center", "center", "center"], bold_cells={(2, 1), (2, 2), (3, 3)}, keep_together=True))
        add(make_para(
            "MDPI43tablefooter",
            "注：每只鸡先对其3次折外绝对误差取均值，再在203只鸡间采用线性插值计算分位数（非平均预测值的绝对误差）；粗体标示各分位列最小值，仅作描述性比较。"
        ))

        # 3.6
        add(make_para("MDPI22heading2", "3.6. 跨回归器敏感性检验结果", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "为检验在GBDT标准基准下观察到的融合收益是否跨模型稳健，表7与图9汇总了GBDT、RF和Ridge三种回归器在五种输入配置下的折外MAE表现，图10展示了各回归器内完整配置B+P+I相对三种基线的逐鸡配对MAE改善区间。结果显示，不同回归器取得最低误差的特征配置明显分化：GBDT在完整双视角B+P+I下取得组内最低MAE（51.67 ± 3.00 g）；而RF仅凭10维双视角基础几何特征B即达到50.71 ± 2.14 g，在B+I（18维）下取得全场最低点估计50.48 ± 3.21 g，继续加入P构成完整B+P+I反而回升至51.69 ± 2.35 g（且单俯视B+P亦已达到52.89 ± 1.25 g）；Ridge线性回归则在单俯视B+P下表现最佳（61.83 ± 0.32 g），引入双视角或I组特征后误差明显攀升至68.60—73.81 g。"
        ))

        # Table 7
        add(make_para("MDPI41tablecaption", "表7 不同回归器与形态特征配置的折外MAE (g)", keep_next=True))
        t7_headers = ["回归器", "单俯视 B+P", "双视角 B", "双视角 B+P", "双视角 B+I", "双视角 B+P+I"]
        t7_rows = [
            ["GBDT（标准基准）", "56.52 ± 1.34", "55.42 ± 2.65", "53.53 ± 3.54", "54.45 ± 2.57", "51.67 ± 3.00"],
            ["RF", "52.89 ± 1.25", "50.71 ± 2.14", "51.73 ± 1.31", "50.48 ± 3.21", "51.69 ± 2.35"],
            ["Ridge", "61.83 ± 0.32", "70.01 ± 1.72", "62.24 ± 0.94", "73.81 ± 1.86", "68.60 ± 1.81"],
        ]
        add(make_table(t7_headers, t7_rows, [1965, 1700, 1700, 1700, 1700, 1700], alignments=["left", "center", "center", "center", "center", "center"], bold_cells={(0, 5), (1, 4), (2, 1)}, keep_together=True))
        add(make_para(
            "MDPI43tablefooter",
            "注：MAE报告3次重复均值 ± 样本标准差；粗体为各回归器行内最低MAE点估计。GBDT为本文特征消融标准基准，RF为随机森林，Ridge为岭回归；成对差值由未舍入原值计算。"
        ))

        # New Figure 9 (formerly Figure 10, rIdFigure10ThreeRegressors20261127 — NOW PROPERLY CITED!)
        add(fig_by_rid["rIdFigure10ThreeRegressors20261127"])
        add(make_para(
            "MDPI51figurecaption",
            "图9 三种回归器（GBDT、RF、Ridge）在五种形态特征配置下的折外MAE对比。误差棒表示3次重复划分结果的样本标准差。"
        ))

        # New Figure 10 (formerly Figure 11, rIdFigure11ThreeRegressors20261127 — COLOR LEGEND ADDED!)
        add(fig_by_rid["rIdFigure11ThreeRegressors20261127"])
        add(make_para(
            "MDPI51figurecaption",
            "图10 三种回归器下完整配置B+P+I相对三种基线的逐鸡配对MAE改善及名义95%区间。（a）双视角B→B+P+I；（b）双视角B+P→B+P+I；（c）单俯视B+P→双视角B+P+I。正值表示完整配置误差更低，竖直虚线为零改善基准；绿色区间表示完全大于0的正向改善，红色区间表示完全小于0的误差增大，灰色区间表示跨越0（现有证据不足以确定改善方向）。区间由10 000次整鸡重采样获得，未作多重比较校正。"
        ))

        add(make_para(
            "MDPI31text",
            "图10的配对重采样结果清晰揭示了融合收益的回归器依赖性：在GBDT标准基准下，完整配置相对双视角B与单俯视B+P分别改善3.75 g（[0.40, 7.18] g）和4.86 g（[1.23, 8.96] g）；在RF下，完整配置相对三种基线的配对区间全部包含0（相对双视角B的点估计甚至为负），未复现额外加入P与I的融合优势；而在Ridge下，完整配置相对双视角B+P和单俯视B+P反而使MAE显著恶化6.35 g（改善区间[−13.06, −1.46] g）和6.77 g（[−14.98, −0.40] g）。上述结果表明，完整30维特征融合并非跨模型普适最优方案，其有效性高度取决于所选回归器处理高维冗余与噪声特征的能力。"
        ))

        # ==================== 4. 讨论 ====================
        add(make_para("MDPI21heading1", "4. 讨论", keep_next=True, keep_lines=True))

        # 4.1
        add(make_para("MDPI22heading2", "4.1. 形态特征融合的条件性收益与回归器依赖边界", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "本研究以固定参数GBDT作为标准评价基准，在普通RGB掩码上系统剥离了基础几何（B）、轮廓统计（P）和跨视角组合（I）三类表征的预测贡献。在GBDT基准内，完整融合配置取得最低MAE（51.67 g）和RMSE（86.07 g），相对单俯视B+P与基础B分别带来4.86 g与3.75 g的配对MAE改善，且P在B+I基础上提供了2.78 g的条件性增量证据。然而，进一步审视逐级消融与分位数结果可见，这种收益具有鲜明的条件边界：一是B→B+P与B+P→B+P+I的配对区间均包含0，无法认定单一特征组在任意基线上都具有独立稳定增益；二是完整融合的均值优势主要体现在修正第95百分位的高误差尾部（234.11 g→190.35 g），而典型个体的中位误差（27.91 g vs 27.20 g）与逐鸡胜率（103/203）并未同步改善。"
        ))

        add(make_para(
            "MDPI31text",
            "跨回归器敏感性检验（表7、图9与图10）为理解上述现象提供了关键视角。将GBDT作为固定标准基准的初衷是锁定回归器复杂度以比较输入特征，而非主张GBDT优于其他算法；事实上，RF仅用10维基础几何B即取得50.71 g的MAE（并在B+I下达到50.48 g），低于GBDT完整30维配置（51.67 g），且RF下完整融合相对各基线均无明显优势；而Ridge线性回归在加入双视角或I组特征后误差显著恶化。从模型结构看，GBDT在最大深度为3的浅层树迭代中，预先构造的轮廓统计量与跨视角乘积/比值项能够减少浅树分段逼近复杂非线性关系的分裂次数，因而更容易从高阶特征中获益；相反，RF凭借较深决策树与特征随机子抽样已能直接捕捉基础几何特征间的非线性交互，额外叠加高度相关的P组统计反而可能稀释关键特征的抽样概率；对于线性模型Ridge，共线高维特征及含噪侧视/乘积项则会放大回归系数方差与异常值敏感性。尽管本研究未正式检验回归器与特征组的统计交互效应，但三类模型的鲜明分化已明确提示：在肉鸡视觉估重中，特征工程的收益边界与回归器结构深度耦合，模型选型与特征精简应协同评估。"
        ))

        add(make_para(
            "MDPI31text",
            "与已有融合研究相比，Li等结合深度图像、手工特征、深度网络学习特征与GBDT在63日龄肉鸡上获得了良好估重效果[20]，而Mortensen等、Wang等和Zheng等则分别依托三维深度相机或单视角点云直接获取空间几何信息[16,17,18]。由于传感器模态、品种、体重跨度及验证划分存在本质差异，不同研究的绝对MAE不可直接横向排名；本文的差异化贡献在于在低成本普通RGB条件下，通过固定基准消融与跨模型检验，实证划定了手工形态特征递增的收益边界，避免了仅凭单一模型完整配置误差就将特征融合泛化为普适优势的常见误区。"
        ))

        # 4.2
        add(make_para("MDPI22heading2", "4.2. 视角不对称性、侧视尺度失真与跨视角代理量的误差传播", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "表5与图7揭示了一个值得重点剖析的实证现象：在同一203只鸡队列上，单俯视B的{{math:R2}}高达0.923（MAE = 57.25 g），而单侧视B的{{math:R2}}竟低至0.150（MAE = 193.84 g，加入P后亦仅0.204）。尽管体重跨越16倍（108.49—1768.20 g），单独使用换算后的侧视形态特征却几乎丧失了区分能力。结合采集几何与误差传播机制，这一剧烈视角不对称性可能源于四方面因素的叠加：（1）水平参照平面的侧视透视缩短效应：俯视拍摄时，电子秤台面与鸡体背部投影面近似平行于相机像平面，平面像素密度{{math:s_top}}的近似误差相对可控；而在低角度近距离广角（26 mm等效焦距）侧视拍摄中，水平秤台边缘存在强烈的斜向透视缩短与倾角畸变，用水平秤台边长估算侧视垂直/水平像素密度{{math:s_side}}极易引入大幅尺度噪声甚至离群失真；（2）物面不共面偏差：侧视中鸡体矢状中面与秤台边缘参照线处于不同物距，近距广角放大了该距离差带来的尺度偏移；（3）侧视姿态敏感性远高于俯视：肉鸡站立、蹲伏、颈部伸展、翅羽松弛及腿部遮挡在侧视轮廓中引起的高度与轮廓面积波动远大于俯视相对紧凑的背投影；（4）跨秤台参照衔接差异：队列中59只个体使用12.0 cm圆盘、144只使用矩形秤台，侧视下不同台面几何形态与物距变化可能进一步放大尺度波动。"
        ))

        add(make_para(
            "MDPI31text",
            "上述机制不仅合理解释了单侧视预测崩溃的原因，也为理解跨视角组合特征I的脆弱性以及Ridge模型的性能退化提供了线索。从误差传播角度看，跨视角乘积{{math:q_j}}同时累积侧视与俯视两个方向的尺度误差（{{math:s_side}}·{{math:s_top}}），宽高比{{math:r_j}}则直接受两视角像素密度比值误差的扰动；此外，非同步先后拍摄期间鸡只的头颈或躯干轻微移动会使100点归一化序号偏离同一解剖截面，使局域比值在首尾端剧烈震荡（如图5f所示）。对于对输入噪声高度敏感的线性模型Ridge，引入含噪的侧视特征与I组组合量直接导致MAE恶化6.35—6.77 g；而树模型（GBDT、RF）能够在分裂节点上优先依赖高信噪比的俯视特征，仅在局部高体重样本上选择性利用侧视与I组信息，从而避免了整体性能崩塌。需要审慎指出，本文尚未开展独立的侧视外参标定或姿态扰动对照实验，因此上述几何解释仍属于有待后续专门标定试验验证的合理机理假设。同时，匹配视角对照与Qiao等的多视角禽类研究[21]共同提示：在增加额外相机视角之前，必须评估该视角的几何标定可靠性与边际收益，而非默认多视角必然显著优于单视角。"
        ))

        # 4.3
        add(make_para("MDPI22heading2", "4.3. 面向精准养禽与动物福利的应用意义及商业转化路径", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "从动物生产与福利视角看，非接触视觉估重的长期价值不仅在于估算群体平均生长曲线（如Roush等研究的肉鸡生长模型[31]），更在于捕捉同龄个体间的体重分化。尽管Campbell等证实引入日龄能够显著提升二维视觉估重精度[1]，但当个别肉鸡因免疫应激、肠道健康挑战或采食受限而发育滞后于群体均线时[32]，强依赖日龄先验的模型可能系统高估弱雏或病鸡体重。已有研究表明，计算机视觉可用于连续量化肉鸡日增重[33]，并结合姿态、形态与运动特征辅助识别异常或患病个体[34]。本文刻意排除日龄与历史体重输入，正是为了检验“纯当前视觉形态”独立感知个体体型的能力上限（需明确，本研究不含疾病确诊标签，亦未直接验证病鸡估重，相关相对偏低体重的探索性评估仅见补充材料S4）。"
        ))

        add(make_para(
            "MDPI31text",
            "在商业化落地层面，需坦诚面对本实验与真实商业鸡舍的场景差距：本研究在电子秤台面上使用手持智能手机先后采集单只肉鸡，属于受控条件下的概念验证基准研究（controlled proof-of-concept benchmark）——利用秤台已知尺寸与无遮挡单鸡画面，剥离商业鸡舍常见的群体粘连、光照剧烈波动与相机外参漂移，以纯粹厘清特征工程与视角配置的增益规律。在真实规模化鸡舍中，自然不应通过人工抓鸡上秤拍照来估重；本研究对实际PLF系统部署的直接工程启示在于：（1）单俯视构型具备极高性价比：固定于饮水线、料线上方或单向通道顶部的单俯视RGB相机只需一次棋盘格静态外参标定即可脱离秤盘参照，且在本队列中单俯视B+P在GBDT和RF下已分别达到56.52 g和52.89 g的MAE（{{math:R2}} > 0.92），无需承担双视角硬件同步、侧视遮挡及斜视角标定误差的高昂成本；（2）若确需引入双视角提升高体重段精度，则必须采用硬件同步触发的固定通道式双机架设并针对侧视垂直平面开展独立外参标定，而不能依赖非同步拍摄或水平地面参照换算。"
        ))

        # 4.4
        add(make_para("MDPI22heading2", "4.4. 研究局限与未来工作", keep_next=True, keep_lines=True, space_before=240))
        add(make_para(
            "MDPI31text",
            "本研究存在四方面主要局限，在解读和外推结论时应予以充分注意。首先，主队列203只肉鸡的406幅图像与YOLOv8n-seg的训练或验证目录存在完全重叠（325幅位于训练集）。尽管所有特征配置共享完全一致且固定的分割前端，交叉验证仅隔离了回归阶段，绝对估重误差仍可能因前端分割在已见图像上的乐观表现而被低估；后续工作计划按鸡只分组实施端到端5折防泄露分割与回归联合验证，并在独立外部鸡群图像上测试完整流程的真实泛化误差。"
        ))

        add(make_para(
            "MDPI31text",
            "其次，样本规模（n = 203）有限且周龄分布明显不均衡，特别是5周龄仅含15只肉鸡（占7.4%，每折训练仅约12只），导致图8(b)中高体重区间（> 1100 g）出现明显的系统性低估与大残差离群点——这既与高端样本稀疏和树模型外推受限有关，也受原始克数平方误差损失在16倍体重跨度下存在强烈异方差的影响；此外，数据集来自单一受控采集环境，跨体重阶段存在圆形秤盘与矩形秤台的参照切换，且侧视与俯视采用非同步先后拍摄。未来需扩大高日龄与出栏期（4—6周龄）样本量，探索对数体重变换（异速生长建模）或异方差稳健损失，并建立同步双机固定外参标定采集平台。"
        ))

        add(make_para(
            "MDPI31text",
            "第三，在统计与模型比较层面，GBDT、RF和Ridge均采用预设固定超参数而未在嵌套交叉验证（nested cross-validation）框架内统一调参，亦未对特征重要性（如SHAP或置换重要性）、特征共线性（VIF）以及回归器与特征组间的正式交互效应进行检验；同时，整鸡配对自助区间基于3次重复5折折外误差均值计算，未校正交叉验证训练集重叠效应，亦未进行多重比较校正。此外，补充材料中的原始像素尺度对照与相对偏低体重探索性分析未观察到一致的融合优势，进一步限定了正文结论的适用范围。因此，本文结果不应外推为完整融合在任意回归模型、商业复杂鸡舍或跨批次群体的普适提升。"
        ))

        # ==================== 5. 结论 ====================
        add(make_para("MDPI21heading1", "5. 结论", keep_next=True, keep_lines=True))
        add(make_para(
            "MDPI31text",
            "本研究针对普通RGB肉鸡活体估重构建了基础几何（B）、轮廓统计（P）与跨视角组合（I）三层可解释形态特征体系，在203只肉鸡的受控图内参照尺度队列上，不依赖日龄与历史体重，以固定参数GBDT作为标准回归基准系统评价了双视角消融及特征内容匹配的单视角对照，并通过RF与Ridge检验了结论的跨回归器稳健性。"
        ))

        add(make_para(
            "MDPI31text",
            "在固定GBDT标准基准下，完整双视角配置B+P+I取得组内最低MAE点估计51.67 ± 3.00 g（RMSE = 86.07 g，MAPE = 9.92%，{{math:R2}} = 0.941），相对单俯视B+P（56.52 g）和双视角基础B（55.42 g）分别实现4.86 g（名义95%区间[1.23, 8.96] g）和3.75 g（[0.40, 7.18] g）的配对改善，在B+I基础上加入P改善2.78 g（[0.50, 5.11] g）；但单俯视已具备显著主导优势（{{math:R2}} = 0.923—0.928），单侧视受平面参照透视失真与姿态变化影响表现极差（{{math:R2}} = 0.150—0.204），且在B+P基础上叠加I或仅增加侧视特征的配对区间均包含0。个体误差分布表明，GBDT基准下的均值收益主要由高误差尾部（第95百分位）修正驱动，而非对多数个体普遍有效。"
        ))

        add(make_para(
            "MDPI31text",
            "跨回归器敏感性分析进一步证实了特征融合收益的模型依赖性：RF仅使用10维基础几何特征B或18维B+I即取得50.71 g和50.48 g的更低MAE，未在完整30维配置下复现正向增量；Ridge线性回归则在单俯视B+P下表现最优（61.83 g），叠加双视角与I特征反而引起显著误差增大。因此，在低成本RGB肉鸡视觉称重系统设计中，不应盲目堆叠多视角与高阶手工组合特征，而应以单俯视几何与轮廓特征作为稳健高效的基础构型，并结合目标回归器结构、相机标定条件与高体重阶段样本均衡性进行协同优化。"
        ))

        # ==================== BACK MATTER (MDPI Animals Standard Order) ====================
        add(make_para("MDPI21heading1", "稿件声明（Back Matter）", keep_next=True, keep_lines=True))
        add(make_para("MDPI62backmatter", "**补充材料（Supplementary Materials）：**以下辅助材料可随稿件在线获取：S1为队列补充说明与分析协议；S2为全部固定配置（含像素尺度与参照尺度）的纯视觉估重结果；S3为各条件内的逐鸡配对特征增量统计；S4为日龄参考对照与相对偏低体重探索性分析；S5为406幅掩码的逐图IoU明细、方向核对记录及排除清单（主要统计含404幅有效对照图像，并保留全406幅全样本对照）。"))
        add(make_para("MDPI62backmatter", "**作者贡献（Author Contributions）：**[待作者按CRediT分类补充：Conceptualization; Methodology; Software; Validation; Formal analysis; Investigation; Resources; Data curation; Writing—original draft preparation; Writing—review and editing; Visualization; Supervision; Funding acquisition。所有作者均已阅读并同意发表本稿件最终版本。]"))
        add(make_para("MDPI62backmatter", "**经费来源（Funding）：**[待作者补充资助机构全称与项目编号，或填写“本研究未获得外部资金资助（This research received no external funding）”。]"))
        add(make_para("MDPI62backmatter", "**动物伦理审查声明（Institutional Review Board Statement）：**[待作者依据正式审批文件补充动物伦理委员会全称、审批编号（Protocol Code）与批准日期；若属农场常规非侵入式生产监测豁免，请提供符合MDPI Animals要求的正式豁免理由说明。]"))
        add(make_para("MDPI62backmatter", "**知情同意声明（Informed Consent Statement）：**不适用（Not applicable；本研究未涉及人类受试者）。"))
        add(make_para("MDPI62backmatter", "**数据可获得性声明（Data Availability Statement）：**本研究产生的形态特征表、交叉验证划分索引及折外预测结果可在合理请求下向通讯作者获取；原始鸡只图像及称重原始记录的共享方式须经数据权属方同意。[投稿前请结合实际公开链接或DOI进一步明确。]"))
        add(make_para("MDPI62backmatter", "**致谢（Acknowledgments）：**[待作者补充对数据采集协助人员、养殖场地及技术支持的致谢；如在语言润色等环节使用生成式AI工具，须按MDPI规范在此处声明工具名称与用途。]"))
        add(make_para("MDPI62backmatter", "**利益冲突（Conflicts of Interest）：**作者声明不存在任何可能影响本研究客观性的利益冲突（The authors declare no conflicts of interest）。"))

        # ==================== REFERENCES (34 strictly sequential, MDPI ACS style) ====================
        add(make_para("MDPI21heading1", "参考文献", keep_next=True, keep_lines=True))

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

        # Re-append original section properties (page size, margins, headers/footers, line numbers)
        body.append(orig_sectPr)

        # Clean document.xml.rels (remove deleted image5 & unused image7)
        rels_root = etree.fromstring(zin.read("word/_rels/document.xml.rels"))
        for rel in list(rels_root):
            if rel.attrib.get("Target") in ("media/image5.png", "media/image7.png"):
                rels_root.remove(rel)

        # Clean header3.xml.rels (remove deleted image12 agriculture logo)
        h3_rels_root = etree.fromstring(zin.read("word/_rels/header3.xml.rels"))
        for rel in list(h3_rels_root):
            if rel.attrib.get("Target") == "media/image12.png":
                h3_rels_root.remove(rel)

        # Patch header2.xml & footer2.xml (Agriculture -> Animals)
        h2_bytes = zin.read("word/header2.xml").decode("utf-8").replace("Agriculture ", "Animals ").replace("Agriculture", "Animals").encode("utf-8")
        f2_bytes = zin.read("word/footer2.xml").decode("utf-8").replace("Agriculture ", "Animals ").replace("Agriculture", "Animals").encode("utf-8")
        h3_bytes = build_animals_header3(zin.read("word/header3.xml"))

        # Write clean output docx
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
                else:
                    zout.writestr(item, zin.read(item.filename))

    print("SUCCESS! Wrote:", OUT_DOCX, "Size:", os.path.getsize(OUT_DOCX), "bytes")
    write_changelog()
    run_full_qa()


def write_changelog():
    """Write structured revision changelog markdown next to the revised docx."""
    lines = [
        "# 《肉鸡视觉估重中视角配置与形态特征融合的增量评价》Animals 投稿重构修订说明",
        "",
        "- **源稿件**：`肉鸡视觉估重_引言扩充_33篇文献版(1).docx`（commit `10fb950`）",
        "- **修订稿件**：`肉鸡视觉估重_Animals投稿重构修订版.docx`（云端 GitHub Actions `ubuntu-latest` 直接构建并核验）",
        "- **目标期刊**：MDPI *Animals*（第一阶段：中文底稿内容重构与硬伤清零，便于核对后进入全英文模板转换）",
        "",
        "## 一、核心修改决策落实",
        "",
        "1. **实验数据保持冻结（不虚构任何新实验数据）**：主队列 203 只鸡（406 幅图像）、全部回归误差、分位数、配对重采样区间与 IoU 统计均 100% 忠实于原稿；未补跑 5 折防泄露分割或新回归器调参，相关限制在 4.4 节集中、结构化说明。",
        "2. **伦理批号与动物品系细节暂留规范占位**：按要求暂不补充具体动物品系/饲养参数与伦理审批号，在作者栏与文末 Back Matter（作者贡献、经费、IRB 动物伦理审查、数据可获得性、致谢）保留醒目的 `[待作者补充：...]` 占位符，正文保持叙事流畅。",
        "3. **主线重构——以固定参数 GBDT 作为标准回归基准（而非强推 GBDT 最优）**：全篇（通俗摘要、摘要、引言、2.5 节、3.2–3.6 节、4.1 节、结论）统一明确：固定参数 GBDT 用作锁定模型容量的标准化评价基准以纯粹解剖 B/P/I 特征与视角增量；正面呈现并机理解读 RF 仅用 10 维 B（50.71 g）或 18 维 B+I（50.48 g）优于 GBDT 30 维完整融合（51.67 g）、以及 Ridge 在加入双视角/I 组后误差恶化的跨回归器分化规律。",
        "4. **彻底清除“承德”相关描述**：全稿 0 处出现未定义的“承德”辅助数据集表述。",
        "",
        "## 二、MDPI *Animals* 格式与初审红线修复",
        "",
        "- **清除错误 *Agriculture* 模板标识**：替换页眉/页脚全部 `Agriculture` 字样为 `Animals`；移除首页页眉绿色 `agriculture` 标志图（`media/image12.png`），替换为深蓝色斜体 `animals` 刊名标识。",
        "- **增补强制项通俗摘要（Simple Summary）**：置于摘要之前，无文献引用与冗余缩写，聚焦降低抓捕应激、改善动物福利与低成本精准养禽应用价值，篇幅控制在直译 ≤ 200 英文词范围内。",
        "- **精简重构摘要（Abstract）**：删除 MAE/RMSE/MAPE/$R^2$ 教科书式常识解释，压缩为紧凑结构化单段（直译 ≤ 200 英文词），同步交代 GBDT 基准与 RF/Ridge 跨回归器结果。",
        "- **补齐规范 Back Matter 顺序**：按 MDPI *Animals* 顺序补全 Supplementary Materials、Author Contributions、Funding、Institutional Review Board Statement、Informed Consent Statement、Data Availability Statement、Acknowledgments、Conflicts of Interest。",
        "- **商业软硬件制造商标注**：补充 iPhone 15（Apple Inc., Cupertino, CA, USA）与 NVIDIA A30（NVIDIA Corp., Santa Clara, CA, USA）制造商地点信息。",
        "",
        "## 三、图表、公式、表格与参考文献硬伤修复",
        "",
        "- **删除冗余原图 5 及残留孤立图片**：原图 5 与原图 6(a,b) 重复展示 B088 轮廓与包围框，已删除原图 5 并彻底清理文档内部未引用的 `media/image7.png` 与 `media/image12.png`；原图 6–11 依次重编号为 **图 5–图 10**，全稿正文与图注一一对应。",
        "- **补齐原图 10（现图 9）正文引用**：在 3.6 节正式引用图 9 与图 10，并为现图 10 补齐绿/红/灰三色置信区间图注说明。",
        "- **清理 3.1 节 B216 悬空插图引用**：移除正文对不存在的“插图中背景误分割”的悬空指向，改为客观报告低值尾部 IoU 分布（含最低 0.3437 与 B216 0.5557）。",
        "- **核验原图 4 架构并补录漏列文献**：1:1 像素核验确认图 4 Neck 向上箭头完整存在；将图 4 图注中漏列于参考文献的 Liang et al. (*Animals* 2024, 14, 2985) 正式补录为文献 **[29]**，参考文献扩展至 **34 篇**并严格按首次引用顺次编号 `[1]`–`[34]`；同时将中文文献 `[17]`（Wang et al., 2017）规范为英文标题 + *Trans. Chin. Soc. Agric. Eng.* + `(In Chinese)`，并核校 `[8]` 等期刊 ISO 4 缩写。",
        "- **升级表 1 为五列结构化三线表**：由原两列纯英文列表升级为“编号 | 特征组 | 视角 | 特征名称（英文 / 中文） | 物理单位”五列规范表；全部表格表头单位统一采用括号格式（如 `MAE (g)`），并在表 4/5/7 补充 0.01 g 舍入差异说明。",
        "- **修正公式与符号冲突**：",
        "  - 公式 (1)：沿体轴列坐标由 `x` 改为 `u`（避免与公式 (7) 特征向量 **x** 冲突）；",
        "  - 公式 (7)：`F_0(x)` 统一修正为常数 `F_0`（与正文符号说明及图 1(b) 一致）；",
        "  - 公式 (11)：`MAPE` 百分号位置规范为 `(100%/N) Σ(|e_i|/y_i)`；",
        "  - 图 1 图注补充说明 `sᵢ/hᵢ/wᵢ` 与 `hⱼ/wⱼ` 的对应关系，以及 `r₁…r₂₀₀` 残差记号与公式 (3) 宽高比 `rⱼ` 的区分。",
        "",
        "## 四、科学深度与学术写作升级",
        "",
        "- **祛除“内部审计报告腔”**：全面清除“纯视觉重跑”“校验值”“历史版本”“两批既有数据”“2.27 × 10⁻¹³ g”等内部核对措辞，将 2.7 节改写为规范的分割一致性质量控制与数据重叠核查。",
        "- **深入剖析单侧视失效（$R^2 = 0.150$）机理（4.2 节）**：系统从水平参照平面的侧视透视缩短效应、物面不共面偏差、侧视姿态敏感性及跨秤台参照衔接差异四个维度给出物理与误差传播解释，并阐明其对 I 组特征及 Ridge 退化的连锁影响。",
        "- **回应“秤上拍照”的商业转化路径（4.3 节）**：清晰将本研究定位于受控概念验证基准研究，明确商业鸡舍应优先部署固定顶视单相机静态外参标定方案，双视角仅在具备硬件同步与独立垂直标定的通道场景下考虑。",
        "- **结构化整合局限性（4.4 节）**：将分散在各段的过度自我否定集中整合至 4.4 节（分割集重叠、5 周龄样本稀疏与高体重低估/异方差、固定超参数与未校正自助区间等），显著提升全文逻辑节奏与审稿友好度。",
        "",
    ]
    with open(OUT_CHANGELOG, "w", encoding="utf-8") as f:
        f.write("\n".join(lines))
    print("Wrote changelog:", OUT_CHANGELOG)


def run_full_qa():
    """Run automated XML/OOXML/content audit and optional LibreOffice PDF + PyMuPDF visual QA."""
    import subprocess
    import docx

    os.makedirs(QA_OUT_DIR, exist_ok=True)
    qa_lines = [
        "# 云端构建与质量核验报告（Animals 投稿重构修订版）",
        "",
        f"- 源文件：`{SRC_DOCX}`",
        f"- 目标文件：`{OUT_DOCX}`（大小：`{os.path.getsize(OUT_DOCX):,}` bytes）",
        "",
    ]

    # 1. Magic bytes check
    with open(OUT_DOCX, "rb") as f:
        head = f.read(16)
    hx = " ".join(f"{b:02x}" for b in head[:12])
    assert head.startswith(b"PK\x03\x04"), f"Output docx is NOT valid PK zip! Head={hx}"
    qa_lines.append(f"- 文件头明文校验：`VALID_OOXML_ZIP` (`{hx}`)")

    # 2. python-docx open check
    d = docx.Document(OUT_DOCX)
    qa_lines.append(f"- `python-docx` 加载校验：OK（段落数 `{len(d.paragraphs)}`，表格数 `{len(d.tables)}`）")

    # 3. Zip relationships & XML checks
    NS = {"w": W_NS, "m": M_NS, "r": R_NS, "a": A_NS}
    with zipfile.ZipFile(OUT_DOCX, "r") as z:
        names = set(z.namelist())
        media = sorted([n for n in names if n.startswith("word/media/")])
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
        assert sect_pr is not None and sect_pr.find(W + "bidi") is None, "RTL <w:bidi/> still present in sectPr!"
        all_paras = []
        ref_paras = []
        eq_paras = []
        abs_paras = []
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

        forbidden = [
            "Agriculture", "agriculture", "承德", "纯视觉重跑", "校验值",
            "历史版本", "与插图中背景误分割", "两批既有数据", "10⁻⁷",
            "2.27 × 10⁻¹³", "{{math:", "**"
        ]
        for term in forbidden:
            cnt = combined_text.count(term)
            assert cnt == 0, f"Forbidden term '{term}' found {cnt} times!"

        # Check citations sequential 1..34
        body_before_refs = "\n".join(t for st, t, _ in all_paras if st != "MDPI81references")
        cited_order = []
        seen = set()
        for m in re.finditer(r"\[([0-9,\-–]+)\]", body_before_refs):
            grp = m.group(1)
            for part in grp.split(","):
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

        # Check Figures 1..10 & Tables 1..7 cited
        for i in range(1, 11):
            cnt = len(re.findall(rf"图{i}(?!\d)", combined_text))
            assert cnt >= 2, f"图{i} only mentioned {cnt} times!"
        for i in range(1, 8):
            cnt = len(re.findall(rf"表{i}(?!\d)", combined_text))
            assert cnt >= 2, f"表{i} only mentioned {cnt} times!"

        # Check embedded images and equations
        blips = body.findall(".//" + A + "blip")
        assert len(blips) == 10, f"Expected 10 embedded figures, got {len(blips)}"
        assert len(eq_paras) == 14, f"Expected 14 equations, got {len(eq_paras)}"
        assert "(u)" in eq_paras[0][0] and "(x)" not in eq_paras[0][0], f"Eq1 check failed: {eq_paras[0][0]}"
        assert "F0 +" in eq_paras[6][0] or "F0+" in eq_paras[6][0].replace(" ", ""), f"Eq7 check failed: {eq_paras[6][0]}"
        assert "100%" in eq_paras[10][0], f"Eq11 check failed: {eq_paras[10][0]}"
        assert eq_paras[12][1].find(".//" + M + "bar") is not None, "Eq13 missing m:bar!"

        qa_lines.extend([
            f"- 媒体文件清理：保留 `{len(media)}` 个有效媒体（已移除冗余 `image5.png`、未引用 `image7.png` 与错误刊标 `image12.png`）",
            f"- 内部关系与页眉页脚核验：全部 `.rels` 目标有效，`Agriculture` 残留 = `0`",
            f"- 违禁词 / 占位残余 / Markdown 符号残留校验：全部 `0` 项（含 `承德`、`纯视觉重跑`、`校验值`、`{{{{math:`、`**`）",
            f"- 参考文献核验：共 `{len(ref_paras)}` 篇，首次引用严格按 `[1]`–`[34]` 顺序编号：`True`",
            f"- 图表与公式核验：嵌入正文图 `10` 幅（图1–图10 全引用）、三线表 `7` 张（表1–表7 全引用）、OMML 公式 `14` 个（公式 1/7/11/13 专项核验通过）",
            "",
            "## 摘要篇幅核验",
            "",
        ])
        for idx, atxt in enumerate(abs_paras):
            cn_cnt = len(re.findall(r"[\u4e00-\u9fff]", atxt))
            qa_lines.append(f"- `MDPI17abstract[{idx}]`：总字符 `{len(atxt)}`，汉字 `{cn_cnt}` | 预览：`{atxt[:48]}...`")

    # 4. Optional LibreOffice PDF & PyMuPDF visual QA
    if os.environ.get("RUN_PDF_QA", "0") == "1":
        print("Running LibreOffice headless PDF export for visual QA...")
        subprocess.run(
            ["libreoffice", "-env:UserInstallation=file:///tmp/lo_profile", "--headless", "--convert-to", "pdf", "--outdir", QA_OUT_DIR, OUT_DOCX],
            check=True,
        )
        pdf_files = [os.path.join(QA_OUT_DIR, fn) for fn in os.listdir(QA_OUT_DIR) if fn.lower().endswith(".pdf")]
        assert pdf_files, "LibreOffice failed to produce PDF!"
        pdf_path = pdf_files[0]

        import fitz
        from PIL import Image, ImageDraw

        pdf_doc = fitz.open(pdf_path)
        n_pages = len(pdf_doc)
        qa_lines.extend([
            "",
            "## LibreOffice 云端排版与视觉 QA",
            "",
            f"- 云端渲染 PDF：`{os.path.basename(pdf_path)}`（`{os.path.getsize(pdf_path):,}` bytes，共 `{n_pages}` 页）",
        ])

        page_imgs = []
        empty_pages = []
        for pno in range(n_pages):
            pg = pdf_doc[pno]
            ptxt = pg.get_text("text").strip()
            if len(ptxt) < 10 and len(pg.get_images()) == 0:
                empty_pages.append(pno + 1)
            pix = pg.get_pixmap(dpi=150, alpha=False, colorspace=fitz.csRGB)
            im = Image.frombytes("RGB", [pix.width, pix.height], pix.samples)
            page_imgs.append(im)
            if pno in (0, 1, n_pages - 1):
                im.save(os.path.join(QA_OUT_DIR, f"page_{pno+1:02d}.png"))

        qa_lines.append(f"- 空白页检测：`{empty_pages if empty_pages else '无空白页'}`")

        # Build 2x2 contact sheets (4 pages per sheet)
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

        qa_lines.append(f"- 视觉检查拼图（2×2）：`{', '.join(sheets)}`")
        pdf_doc.close()

    qa_report_path = os.path.join(QA_OUT_DIR, "QA_REPORT.md")
    with open(qa_report_path, "w", encoding="utf-8") as f:
        f.write("\n".join(qa_lines) + "\n")
    print("ALL AUTOMATED QA CHECKS PASSED! Report:", qa_report_path)


if __name__ == "__main__":
    with open(SRC_DOCX, "rb") as _sf:
        _h = _sf.read(4)
    assert _h == b"PK\x03\x04", f"Source docx {SRC_DOCX} is not a valid unencrypted OOXML zip! Header={_h!r}"
    main()

