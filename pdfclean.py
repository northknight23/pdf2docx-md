# -*- coding: utf-8 -*-
"""Nhận diện và bỏ tiêu đề/chân trang lặp lại trong PDF: số trang, watermark, tên sách chạy đầu trang.

Cách nhận diện: dòng nằm trong dải mép trên/dưới của trang, và sau khi thay mọi chữ số bằng "#"
thì cùng một nội dung xuất hiện ở nhiều trang (vd. "Page 12" và "Page 13" → "page #").
Dòng văn bản thường không bao giờ lặp y hệt ở mép trang của hàng chục trang.
"""

import re
from collections import defaultdict

BAND = 0.10       # dải mép trên/dưới = 10% chiều cao trang
MIN_SHARE = 0.25  # phải lặp ở >= 25% số trang có chữ...
MIN_PAGES = 3     # ...và ít nhất 3 trang


def _norm(text):
    t = re.sub(r"\s+", " ", text.strip().lower())
    t = re.sub(r"\d+", "#", t)
    if re.fullmatch(r"[ivxlcdm]+", t):  # số trang La Mã: "iv", "xii"
        t = "#"
    return t


def find_running_lines(doc):
    """{chỉ số trang: [bbox, ...]} các dòng tiêu đề/chân trang lặp lại.

    Tiêu đề chương thật chỉ xuất hiện 1 lần/chương nên không đạt ngưỡng lặp và không bị bỏ.
    """
    import pymupdf
    flags = pymupdf.TEXTFLAGS_DICT & ~pymupdf.TEXT_PRESERVE_IMAGES  # chỉ cần chữ, bỏ qua ảnh cho nhanh
    hits = defaultdict(list)  # (vùng, nội dung chuẩn hoá) -> [(trang, bbox)]
    text_pages = 0
    for pno, page in enumerate(doc):
        h = page.rect.height
        has_text = False
        for block in page.get_text("dict", flags=flags)["blocks"]:
            for line in block.get("lines", []):
                text = "".join(s["text"] for s in line["spans"]).strip()
                if not text:
                    continue
                has_text = True
                y0, y1 = line["bbox"][1], line["bbox"][3]
                zone = "top" if y1 <= h * BAND else "bottom" if y0 >= h * (1 - BAND) else None
                if zone:
                    hits[(zone, _norm(text))].append((pno, tuple(line["bbox"])))
        text_pages += has_text
    need = max(MIN_PAGES, MIN_SHARE * text_pages)
    result = defaultdict(list)
    for (zone, key), found in hits.items():
        if len({p for p, _ in found}) < need:
            continue
        for pno, bbox in found:
            result[pno].append(bbox)
    return dict(result)


def is_running(bbox, running, tol=1.0):
    """bbox (của một dòng) có trùng một dòng lặp đã tìm thấy không."""
    return any(all(abs(a - b) <= tol for a, b in zip(bbox, r)) for r in running)


def write_clean_pdf(src, dst, running):
    """Ghi bản sao PDF đã xoá các dòng lặp (chỉ xoá chữ, không đụng ảnh/hình vẽ)."""
    import pymupdf
    with pymupdf.open(src) as doc:
        for pno, boxes in running.items():
            page = doc[pno]
            for bbox in boxes:
                page.add_redact_annot(bbox)
            page.apply_redactions(images=pymupdf.PDF_REDACT_IMAGE_NONE,
                                  graphics=pymupdf.PDF_REDACT_LINE_ART_NONE)
        doc.save(dst, garbage=1, deflate=True)
