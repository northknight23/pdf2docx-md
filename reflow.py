# -*- coding: utf-8 -*-
"""Chế độ "Liền mạch (để dịch)": dựng lại PDF thành văn bản Word chảy liên tục.

pdf2docx giữ mỗi trang PDF thành một khung cố định, nên câu bị cắt ngang trang vẫn nằm ở hai
đoạn khác nhau. Ở đây văn bản được dựng lại từ đầu:
- mỗi khối chữ của PDF = một đoạn văn; đoạn bị cắt ngang trang (kể cả khi có trang ảnh minh
  hoạ chen giữa) được nối lại;
- bỏ tiêu đề/chân trang lặp lại (số trang, watermark) — xem pdfclean.py;
- tiêu đề chương (theo mục lục PDF, hoặc chữ to hẳn) → Heading 1/2, dùng được Navigation Pane;
- ảnh chèn bằng dữ liệu gốc trong PDF (JPEG giữ nguyên → file nhẹ);
- giữ chữ nghiêng/đậm, căn giữa; giãn dòng bình thường để dễ sửa và dịch.
Hợp với sách chữ một cột (light novel, tiểu thuyết); không hợp với bảng biểu, trang nhiều cột.
"""

import io
import re
import statistics
import unicodedata
from collections import Counter, defaultdict

import pymupdf
from docx import Document
from docx.enum.section import WD_ORIENT, WD_SECTION
from docx.enum.style import WD_STYLE_TYPE
from docx.enum.text import WD_ALIGN_PARAGRAPH, WD_COLOR_INDEX
from docx.image.image import Image as DocxImage
from docx.oxml import parse_xml
from docx.oxml.ns import nsdecls, qn
from docx.shared import Cm, Pt, RGBColor

import fonts
import pdfclean

PAGE_W, PAGE_H, MARGIN = Cm(21), Cm(29.7), Cm(2.5)  # A4
TEXT_W_PT = (PAGE_W - 2 * MARGIN) / 12700           # EMU → pt
TEXT_H_PT = (PAGE_H - 2 * MARGIN) / 12700
BODY_INDENT = Cm(0.75)
# Ảnh lớn (tranh màu, bìa, tranh minh hoạ cả trang) → một trang riêng, khổ trang = đúng tỉ lệ ảnh, cạnh dài
# bằng cạnh dài A4; ảnh đặt "In Front of Text" phủ kín trang. Ảnh nhỏ (icon, hoạ tiết) vẫn nằm trong dòng chữ.
FULL_PAGE_LONG = Cm(29.7)
FULL_PAGE_MIN_W, FULL_PAGE_MIN_H = 300, 400   # pt — kích thước hiển thị trong PDF (trang LN ~451×643)
# Dấu kết câu/đoạn: đoạn kết thúc bằng các dấu này coi như đã trọn vẹn (dùng cho sách không thụt đầu dòng)
END_PUNCT = '.!?…:;"”’\')]»›—–*~。！？」』）'
# Ligature (ﬁ, ﬂ) tách thành chữ thường để dễ tìm kiếm/dịch; không lấy ảnh ở lượt đọc chữ
TEXT_FLAGS = pymupdf.TEXTFLAGS_DICT & ~pymupdf.TEXT_PRESERVE_LIGATURES & ~pymupdf.TEXT_PRESERVE_IMAGES
PAGE_FLAGS = pymupdf.TEXTFLAGS_DICT & ~pymupdf.TEXT_PRESERVE_LIGATURES


# ---------------------------------------------------------------------------
# Đọc trang
# ---------------------------------------------------------------------------

def _span_style(span):
    font, flags = span["font"].lower(), span["flags"]
    italic = bool(flags & 2) or "italic" in font or "oblique" in font
    bold = bool(flags & 16) or any(w in font for w in ("bold", "black", "heavy", "semibold"))
    return italic, bold


def _dominant(values_weights):
    c = Counter()
    for v, w in values_weights:
        c[v] += w
    return c.most_common(1)[0][0] if c else None


def _read_blocks(page, running, flags):
    """[("text", [dòng...]) | ("image", block)] theo thứ tự đọc, đã bỏ dòng lặp."""
    out = []
    for b in page.get_text("dict", flags=flags, sort=True)["blocks"]:
        if b["type"] == 1:
            out.append(("image", b))
            continue
        lines = []
        for l in b["lines"]:
            spans = [s for s in l["spans"] if s["text"]]
            text = "".join(s["text"] for s in spans).replace("­", "")
            if not text.strip() or (running and pdfclean.is_running(tuple(l["bbox"]), running)):
                continue
            lines.append({
                "x0": l["bbox"][0], "x1": l["bbox"][2], "y0": l["bbox"][1],
                "spans": spans, "text": text,
                "size": _dominant((round(s["size"], 1), len(s["text"].strip())) for s in spans) or 0,
            })
        if lines:
            out.append(("text", lines))
    return out


# ---------------------------------------------------------------------------
# Phân tích toàn tài liệu: cỡ chữ thân bài, font, lề, có thụt đầu dòng không
# ---------------------------------------------------------------------------

class _Layout:
    def __init__(self, doc, pages, running):
        sizes, font_w = Counter(), Counter()
        cont_x0 = defaultdict(list)   # (khổ trang, chẵn/lẻ) -> x0 các dòng tiếp theo trong khối
        right_x1 = defaultdict(list)
        indented = multi = 0
        indents, pitches = [], []
        has_text = False
        for pno in pages:
            page = doc[pno]
            key = (round(page.rect.width), pno % 2)
            for kind, lines in _read_blocks(page, running.get(pno), TEXT_FLAGS):
                if kind != "text":
                    continue
                has_text = True
                for l in lines:
                    for s in l["spans"]:
                        n = len(s["text"].strip())
                        sizes[round(s["size"], 1)] += n
                        font_w[s["font"]] += n
                    right_x1[key].append(l["x1"])
                if len(lines) >= 2:
                    rest = min(l["x0"] for l in lines[1:])
                    cont_x0[key].extend(l["x0"] for l in lines[1:])
                    multi += 1
                    pitches.extend(b["y0"] - a["y0"] for a, b in zip(lines, lines[1:]) if b["y0"] > a["y0"])
                    if lines[0]["x0"] - rest >= 3:
                        indented += 1
                        indents.append(lines[0]["x0"] - rest)
        self.has_text = has_text
        self.body_size = sizes.most_common(1)[0][0] if sizes else 11.0
        self.body_font = font_w.most_common(1)[0][0] if font_w else fonts.DEFAULT_FONT
        # Sách có thụt đầu dòng: phần lớn đoạn nhiều dòng có dòng đầu thụt vào
        self.indent_mode = multi >= 5 and indented / multi >= 0.5
        # Độ thụt đầu dòng thường gặp — dòng căn giữa phải cách lề trái xa hơn hẳn mức này,
        # nếu không, dòng đầu đoạn (thụt vào, cuối dòng lề phải so le) dễ bị tưởng là căn giữa
        self.indent_amount = statistics.median(indents) if self.indent_mode else 0.0
        # Khoảng cách giữa 2 dòng liền nhau trong một đoạn (dùng để phân biệt "cùng đoạn" và "đoạn mới")
        self.pitch = statistics.median(pitches) if pitches else self.body_size * 1.2
        self.size_headings = False
        self.left = {k: min(v) for k, v in cont_x0.items() if v}
        self.right = {k: sorted(v)[int(len(v) * 0.98)] for k, v in right_x1.items() if v}

    def margins(self, page, pno, lines_all):
        """(lề trái, lề phải) của chữ thân bài trên trang."""
        key = (round(page.rect.width), pno % 2)
        cont = [l["x0"] for lines in lines_all if len(lines) >= 2 for l in lines[1:]]
        left = min(cont) if cont else self.left.get(key, min((l[0]["x0"] for l in lines_all), default=0))
        right = self.right.get(key, max((l["x1"] for lines in lines_all for l in lines), default=page.rect.width))
        return left, right


# ---------------------------------------------------------------------------
# Đoạn văn
# ---------------------------------------------------------------------------

def _is_cjk(ch):
    return unicodedata.east_asian_width(ch) in ("W", "F")


def _needs_space(a, b):
    """Có cần chèn dấu cách khi nối 2 dòng không (a: chữ cuối dòng trước, b: chữ đầu dòng sau)."""
    if not a or not b or a.isspace() or b.isspace():
        return False
    if a in "-—–/":  # "pitch-" + "black", "tôi—" + "mà"
        return False
    return not (_is_cjk(a) and _is_cjk(b))


class _Para:
    def __init__(self, lines, centered, first_indented, heading=0):
        self.lines = lines
        self.runs = []  # [chữ, nghiêng, đậm]
        self.centered = centered
        self.first_indented = first_indented
        self.heading = heading  # 0 = thân bài, 1..3 = cấp Heading
        for l in lines:
            self.add_line(l)

    @property
    def text(self):
        return "".join(r[0] for r in self.runs)

    def _add(self, text, italic, bold):
        if not text:
            return
        if self.runs and self.runs[-1][1:] == [italic, bold]:
            self.runs[-1][0] += text
        else:
            self.runs.append([text, italic, bold])

    def add_line(self, line):
        first = line["text"].lstrip()[:1]
        if self.runs and _needs_space(self.text.rstrip(" ")[-1:], first):
            if not self.text.endswith(" "):
                self.runs[-1][0] += " "
        for s in line["spans"]:
            self._add(s["text"].replace("­", ""), *_span_style(s))

    def extend(self, other):
        """Nối đoạn bị cắt ngang trang (hoặc bị PDF tách thành nhiều khối)."""
        self.lines = self.lines + other.lines
        first = other.text.lstrip()[:1]
        if self.runs and _needs_space(self.text.rstrip(" ")[-1:], first) and not self.text.endswith(" "):
            self.runs[-1][0] += " "
        for r in other.runs:
            self._add(*r)

    def finish(self):
        """Bỏ khoảng trắng thừa đầu/cuối, gộp khoảng trắng kép."""
        for r in self.runs:
            r[0] = re.sub(r"[ \t]{2,}", " ", r[0])
        while self.runs and not self.runs[0][0].strip():
            self.runs.pop(0)
        while self.runs and not self.runs[-1][0].strip():
            self.runs.pop()
        if self.runs:
            self.runs[0][0] = self.runs[0][0].lstrip()
            self.runs[-1][0] = self.runs[-1][0].rstrip()


def _norm_title(text):
    return re.sub(r"[^\w]+", "", text.lower())


# ---------------------------------------------------------------------------
# Dựng tài liệu
# ---------------------------------------------------------------------------

class _Builder:
    """Đọc từng trang, gom thành danh sách phần tử của sách (đoạn văn, ảnh) theo thứ tự đọc."""

    def __init__(self, layout):
        self.layout = layout
        self.items = []       # {"type": "para", ...} | {"type": "image", ...}
        self.pending = None   # đoạn cuối cùng, chưa chốt vì có thể còn tiếp ở trang sau
        self.queued = []      # ảnh gặp khi đoạn trước còn dở → chèn sau khi đoạn khép lại
        self.stats = Counter()

    def _emit(self, para):
        para.finish()
        if not para.runs:
            return
        # Mã đoạn: chỉ đoạn có chữ mới cần dịch ("***", "…" giữ nguyên, không gắn mã)
        translatable = any(ch.isalpha() for ch in para.text)
        if translatable:
            self.stats["next_id"] += 1
        self.items.append({
            "type": "para",
            "id": self.stats["next_id"] if translatable else None,
            "heading": para.heading,
            "centered": para.centered,
            "first_indented": para.first_indented,
            "runs": [list(r) for r in para.runs],
        })
        self.stats["headings" if para.heading else "paragraphs"] += 1

    def _emit_image(self, block):
        data, ext = _image_bytes(block)
        x0, y0, x1, y1 = block["bbox"]
        w, h = x1 - x0, y1 - y0
        if not data or w < 4 or h < 4:
            self.stats["images_skipped"] += bool(not data)
            return
        self.items.append({"type": "image", "data": data, "ext": ext, "w": w, "h": h})
        self.stats["images"] += 1

    def flush(self):
        if self.pending is not None:
            self._emit(self.pending)
            self.pending = None
        for block in self.queued:
            self._emit_image(block)
        self.queued = []

    # --- nối đoạn qua trang ---
    @staticmethod
    def _continues(prev, nxt, indent_style):
        if prev is None or prev.heading or nxt.heading or prev.centered or nxt.centered:
            return False
        if indent_style:
            # Sách có thụt đầu dòng: đoạn mới luôn thụt vào; dòng đầu trang không thụt = phần tiếp
            return not nxt.first_indented
        prev_text, nxt_text = prev.text.rstrip(), nxt.text.lstrip()
        return bool(prev_text) and (prev_text[-1] not in END_PUNCT or nxt_text[:1].islower())

    # --- xử lý một trang ---
    def add_page(self, page, pno, running, toc_here):
        items = _read_blocks(page, running, PAGE_FLAGS)
        text_blocks = [lines for kind, lines in items if kind == "text"]
        left, right = self.layout.margins(page, pno, text_blocks)
        size = self.layout.body_size
        cx = (left + right) / 2
        # Trang này có dùng thụt đầu dòng không (trang mục lục, bản quyền... thường không)
        multi = [lines for lines in text_blocks if len(lines) >= 2]
        if multi:
            ind = sum(lines[0]["x0"] - min(l["x0"] for l in lines[1:]) >= 3 for lines in multi)
            indent_style = ind >= 0.5 * len(multi)
        else:
            indent_style = self.layout.indent_mode

        def centered(l):
            mid = (l["x0"] + l["x1"]) / 2
            near = min(abs(mid - cx), abs(mid - page.rect.width / 2)) < 0.03 * page.rect.width
            return (near and l["x0"] - left > self.layout.indent_amount + size
                    and right - l["x1"] > 2 * size)

        # boundary = đang ở "ranh giới" (đầu trang, hoặc ngay sau ảnh chen giữa một câu dở):
        # đoạn kế tiếp được xét nối với đoạn trước theo quy tắc nối qua trang
        boundary = True
        seen = 0
        for kind, obj in items:
            if kind == "image":
                if self.pending is not None and (boundary or self._unfinished(self.pending)):
                    # ảnh minh hoạ chen giữa một đoạn đang dở → chèn sau khi đoạn khép lại
                    self.queued.append(obj)
                    boundary = True
                else:
                    self.flush()
                    self._emit_image(obj)
                continue
            for para in self._split(obj, left, right, size, indent_style, centered):
                seen += 1
                if seen <= 6 and toc_here:
                    level, k = _match_toc(para.lines, toc_here)
                    if level:
                        # Tiêu đề chỉ gồm k dòng đầu; các dòng sau (vd. tên tác giả) là đoạn riêng
                        rest = para.lines[k:]
                        heading = _Para(para.lines[:k], centered=True, first_indented=False, heading=level)
                        self.flush()
                        self.pending = heading
                        boundary = False
                        if not rest:
                            continue
                        para = _Para(rest, centered=para.centered,
                                     first_indented=rest[0]["x0"] - left >= 0.5 * size)
                if not boundary and self._title_rest(self.pending, para):
                    # "Chapter 1:" + dòng dưới "Year 499" (cùng cỡ chữ) → một tiêu đề "Chapter 1: Year 499"
                    self.pending.extend(para)
                    self.stats["title_joined"] += 1
                    continue
                if not para.heading and not toc_here and self.layout.size_headings:
                    para.heading = self._size_heading(obj, para)
                if boundary and self._continues(self.pending, para, indent_style):
                    self.pending.extend(para)
                    self.stats["joined"] += 1
                elif not boundary and self._continues_in_page(self.pending, para, indent_style):
                    self.pending.extend(para)
                else:
                    self.flush()
                    self.pending = para
                boundary = False

    @staticmethod
    def _title_rest(heading, para):
        """Tiêu đề chương mới có phần số ("Chapter 1:", "Chapter 10") và đoạn ngay sau là một dòng ngắn cùng cỡ chữ
        (tên chương bị PDF ngắt xuống dòng) → nối vào tiêu đề. Không có điều kiện này thì "Chapter 10:" thành một
        chương rỗng và dòng "Epilogue" bên dưới thành một chương riêng."""
        if heading is None or not heading.heading or not _BARE_CHAPTER.fullmatch(heading.text.strip()):
            return False
        text = para.text.strip()
        if not text or len(text) > 80 or len(para.lines) > 2 or text[-1:] in ".!?…\"”":
            return False
        size = lambda p: max((l["size"] for l in p.lines), default=0)
        return abs(size(heading) - size(para)) <= 0.5

    @staticmethod
    def _unfinished(para):
        """Đoạn thân bài mà câu cuối chưa có dấu kết câu (còn tiếp ở sau)."""
        text = para.text.rstrip()
        return (not para.heading and not para.centered and bool(text)
                and text[-1] not in END_PUNCT)

    def _continues_in_page(self, prev, nxt, indent_style):
        """Hai khối liền nhau trong cùng trang thực ra là một đoạn (PDF tách dòng thành nhiều khối).

        Thận trọng hơn khi nối qua trang: khoảng cách dọc phải bằng khoảng cách dòng thông thường
        (đoạn mới thường cách xa hơn), và khối sau phải trông như phần tiếp của khối trước.
        """
        if prev is None or prev.heading or nxt.heading or prev.centered or nxt.centered:
            return False
        dy = nxt.lines[0]["y0"] - prev.lines[-1]["y0"]
        if not 0 < dy <= 1.15 * self.layout.pitch:
            return False
        if indent_style:
            return not nxt.first_indented
        prev_text = prev.text.rstrip()
        return bool(prev_text) and prev_text[-1] not in END_PUNCT and nxt.text.lstrip()[:1].islower()

    def _size_heading(self, lines, para):
        """Không có mục lục PDF: chữ to hẳn so với thân bài → Heading."""
        size = _dominant((l["size"], len(l["text"].strip())) for l in lines) or 0
        ratio = size / self.layout.body_size if self.layout.body_size else 1
        # Dòng ngắn dạng "Chapter 1:", "Prologue", "Epilogue", "Interlude"… chỉ cần to hơn thân bài một chút
        # (nhiều PDF light novel: tiêu đề 17,2 so với chữ 15 — dưới ngưỡng 1,3) → tiêu đề chương
        if ratio >= 1.08 and len(para.text) <= 120 and _CHAPTER_TITLE.match(para.text.strip()):
            return 1
        if ratio >= 1.3 and len(para.text) <= 150 and sum(c.isalpha() for c in para.text) >= 2:
            return 1 if ratio >= 1.6 else 2
        return 0

    @staticmethod
    def _split(lines, left, right, size, indent_style, centered):
        """Tách một khối chữ thành các đoạn."""
        if all(centered(l) for l in lines):
            return [_Para(lines, centered=True, first_indented=False)]
        groups, cur = [], [lines[0]]
        for prev, line in zip(lines, lines[1:]):
            if indent_style:
                # dòng thụt vào so với lề (và so với dòng trước, hoặc dòng trước ngắn) → đoạn mới
                new = line["x0"] - left >= 0.5 * size and (
                    line["x0"] > prev["x0"] + 0.5 * size or prev["x1"] < right - 3 * size)
            else:
                new = prev["x1"] < right - 3 * size  # dòng trước ngắn → hết đoạn
            if new:
                groups.append(cur)
                cur = [line]
            else:
                cur.append(line)
        groups.append(cur)
        return [_Para(g, centered=False, first_indented=g[0]["x0"] - left >= 0.5 * size) for g in groups]


_CHAPTER_TITLE = re.compile(
    r"^(chapter|chương|prologue|epilogue|interlude|afterword|side\s*story|extra(\s*chapter)?|bonus\s*(chapter|story)|"
    r"intermission|final\s*chapter)\b[\s\d:.\-–—IVXLC]*", re.I)
# Tiêu đề chỉ có phần số, chưa có tên: "Chapter 1:", "Chapter 10", "Chương 3 —", "Part IV:"
_BARE_CHAPTER = re.compile(r"(chapter|chương|part|phần)\s*([\d]+|[IVXLC]+)\s*[:.\-–—]?", re.I)


def _match_toc(lines, entries):
    """Đoạn (các dòng `lines`) có khớp một mục trong mục lục PDF của trang này không.

    Trả về (cấp Heading, số dòng đầu tạo thành tiêu đề) hoặc (0, 0). Mỗi mục chỉ dùng 1 lần.
    """
    texts = [_norm_title(l["text"]) for l in lines]
    full = "".join(texts)
    for i, (level, title) in enumerate(entries):
        if not title:
            continue
        joined = ""
        for k, t in enumerate(texts, start=1):
            joined += t
            if joined.startswith(title[:40]):  # đủ số dòng để phủ hết tiêu đề
                entries.pop(i)
                return min(level, 3), k
        if len(full) >= 5 and title.startswith(full[:40]):  # mục lục ghi dài hơn chữ trên trang
            entries.pop(i)
            return min(level, 3), len(lines)
    return 0, 0


def _image_bytes(block):
    """Dữ liệu ảnh Word đọc được: JPEG/PNG gốc giữ nguyên; định dạng khác hoặc có mặt nạ → PNG."""
    ext = (block.get("ext") or "").lower()
    data, mask = block.get("image"), block.get("mask")
    if not data:
        return None, None
    if ext in ("jpeg", "jpg", "png", "gif", "bmp") and not mask:
        return data, ext
    try:
        pix = pymupdf.Pixmap(data)
        if mask:
            try:
                pix = pymupdf.Pixmap(pix, pymupdf.Pixmap(mask))
            except Exception:
                pass
        if pix.colorspace and pix.colorspace.n > 3:
            pix = pymupdf.Pixmap(pymupdf.csRGB, pix)
        return pix.tobytes("png"), "png"
    except Exception:
        return None, None


# ---------------------------------------------------------------------------
# Mô hình sách + ghi ra Word
# ---------------------------------------------------------------------------

class Book:
    """Kết quả đọc PDF: danh sách phần tử theo thứ tự đọc + định dạng chung.

    items: {"type": "para", "id": int|None, "heading": 0..3, "centered", "first_indented",
            "runs": [[chữ, nghiêng, đậm], ...]} hoặc {"type": "image", "data", "ext", "w", "h"}.
    "id" = mã đoạn cần dịch (None với đoạn không có chữ như "***").
    """

    def __init__(self, items, font, size, indent_mode, title="", author="", stats=None):
        self.items = items
        self.font = font
        self.size = size
        self.indent_mode = indent_mode
        self.title = title
        self.author = author
        self.stats = stats if stats is not None else Counter()


def extract(pdf_path, start=None, end=None, strip_running=True, progress=None, skip_pages=None):
    """Đọc PDF thành Book. start/end tính từ 1 (None = tất cả); progress(i, n) trước mỗi trang.

    skip_pages: các số trang (tính từ 1) bỏ hẳn — không đọc chữ, ảnh, tiêu đề của các trang đó.
    """
    skip = {int(p) for p in (skip_pages or ())}
    with pymupdf.open(pdf_path) as doc:
        first, last = (start or 1) - 1, (end or doc.page_count)
        pages = [p for p in range(first, last) if p + 1 not in skip]
        running = pdfclean.find_running_lines(doc) if strip_running else {}
        layout = _Layout(doc, pages, running)
        toc = defaultdict(list)
        for level, title, page_no in doc.get_toc(simple=True):
            if page_no >= 1:
                toc[page_no - 1].append((level, _norm_title(title)))
        # Cả tài liệu không có mục lục (hoặc quá ít) → nhận tiêu đề theo cỡ chữ
        layout.size_headings = sum(len(v) for v in toc.values()) < 2
        if layout.size_headings:
            toc.clear()
        installed = None
        try:
            installed = fonts.installed_fonts()
        except Exception:
            pass
        meta = doc.metadata or {}
        builder = _Builder(layout)
        n = len(pages)
        for i, pno in enumerate(pages, start=1):
            if progress:
                progress(i, n)
            builder.add_page(doc[pno], pno, running.get(pno), toc.get(pno))
        builder.flush()
    stats = builder.stats
    stats["removed_lines"] = sum(len(v) for p, v in running.items() if first <= p < last and p + 1 not in skip)
    stats["skipped_pages"] = sorted(p for p in skip if first < p <= last)
    stats["has_text"] = layout.has_text
    return Book(builder.items, fonts.windows_font(layout.body_font, installed),
                min(13, max(11, round(layout.body_size))), layout.indent_mode,
                meta.get("title", ""), meta.get("author", ""), stats)


class _DocxWriter:
    SOURCE_STYLE = "Nguyên văn"  # đoạn tiếng Anh trong bản song ngữ

    def __init__(self, book):
        self.book = book
        self.doc = Document()
        self._mode = "text"       # section hiện tại: "text" (trang chữ A4) hoặc "image" (trang ảnh)
        self._has_content = False
        self._setup()

    @staticmethod
    def _set_font(style, name):
        style.font.name = name
        rfonts = style.element.get_or_add_rPr().get_or_add_rFonts()
        for attr in ("w:asciiTheme", "w:hAnsiTheme", "w:cstheme"):  # font theo theme sẽ đè tên font
            rfonts.attrib.pop(qn(attr), None)
        rfonts.set(qn("w:cs"), name)

    def _setup(self):
        book, doc = self.book, self.doc
        sec = doc.sections[0]
        sec.page_width, sec.page_height = PAGE_W, PAGE_H
        sec.left_margin = sec.right_margin = sec.top_margin = sec.bottom_margin = MARGIN
        normal = doc.styles["Normal"]
        self._set_font(normal, book.font)
        normal.font.size = Pt(book.size)
        pf = normal.paragraph_format
        pf.line_spacing = 1.15
        pf.space_before = Pt(0)
        pf.space_after = Pt(3 if book.indent_mode else 8)
        pf.first_line_indent = BODY_INDENT if book.indent_mode else None
        for level, extra in ((1, 6), (2, 3), (3, 1)):
            st = doc.styles[f"Heading {level}"]
            self._set_font(st, book.font)
            st.font.size = Pt(book.size + extra)
            st.font.bold, st.font.italic = True, False
            st.font.color.rgb = RGBColor(0, 0, 0)
            color = st.element.rPr.find(qn("w:color"))
            for attr in ("w:themeColor", "w:themeShade", "w:themeTint"):
                color.attrib.pop(qn(attr), None)
            spf = st.paragraph_format
            spf.first_line_indent = Cm(0)
            spf.space_before = Pt(24 if level == 1 else 12)
            spf.space_after = Pt(12 if level == 1 else 6)
            spf.keep_with_next = True
            if level == 1:
                spf.alignment = WD_ALIGN_PARAGRAPH.CENTER
                spf.page_break_before = True  # mỗi chương sang trang mới như sách
        # Kiểu cho đoạn nguyên văn (bản song ngữ): chữ xám, nhỏ hơn, dính với đoạn dịch phía sau
        src = doc.styles.add_style(self.SOURCE_STYLE, WD_STYLE_TYPE.PARAGRAPH)
        src.base_style = normal
        src.font.size = Pt(book.size - 1)
        src.font.color.rgb = RGBColor(0x6E, 0x6E, 0x6E)
        src.paragraph_format.keep_with_next = True
        src.paragraph_format.space_after = Pt(2)
        doc.core_properties.title = book.title or ""
        doc.core_properties.author = book.author or ""

    @staticmethod
    def _add_runs(p, runs, highlight=False):
        for text, italic, bold in runs:
            run = p.add_run(text)
            if italic:
                run.italic = True
            if bold:
                run.bold = True
            if highlight:
                run.font.highlight_color = WD_COLOR_INDEX.YELLOW

    # ------------------------------------------------------------------
    # Section: trang chữ A4 có lề ↔ trang ảnh không lề, khổ theo ảnh
    # ------------------------------------------------------------------

    def _new_section(self):
        """Kết thúc section hiện tại ở đoạn cuối cùng (không chèn đoạn trống) và trả về section mới.
        Chưa có nội dung nào → dùng luôn section đầu tiên."""
        doc = self.doc
        if self._has_content:
            body = doc.element.body
            last_p = body.findall(qn("w:p"))[-1]
            if last_p.pPr is not None and last_p.pPr.sectPr is not None:
                last_p = doc.add_paragraph()._p  # đoạn cuối đã kết thúc một section khác
            last_p.set_sectPr(body.sectPr.clone())
        sec = doc.sections[-1]
        sec.start_type = WD_SECTION.NEW_PAGE
        return sec

    def _text_section(self):
        if self._mode == "text":
            return
        sec = self._new_section()
        sec.orientation = WD_ORIENT.PORTRAIT
        sec.page_width, sec.page_height = PAGE_W, PAGE_H
        sec.left_margin = sec.right_margin = sec.top_margin = sec.bottom_margin = MARGIN
        sec.header_distance = sec.footer_distance = Cm(1.25)
        self._mode = "text"

    def _image_section(self, width, height):
        sec = self._new_section()
        sec.orientation = WD_ORIENT.LANDSCAPE if width > height else WD_ORIENT.PORTRAIT
        sec.page_width, sec.page_height = width, height
        sec.left_margin = sec.right_margin = sec.top_margin = sec.bottom_margin = 0
        sec.header_distance = sec.footer_distance = sec.gutter = 0
        self._mode = "image"

    @staticmethod
    def _float_in_front(run, cx, cy):
        """Đổi ảnh inline vừa chèn thành ảnh nổi "In Front of Text", neo góc trên-trái của trang."""
        inline = run._r.find(".//" + qn("wp:inline"))
        anchor = parse_xml(
            f'<wp:anchor {nsdecls("wp")} distT="0" distB="0" distL="0" distR="0" simplePos="0" '
            f'relativeHeight="251658240" behindDoc="0" locked="0" layoutInCell="1" allowOverlap="1">'
            f'<wp:simplePos x="0" y="0"/>'
            f'<wp:positionH relativeFrom="page"><wp:posOffset>0</wp:posOffset></wp:positionH>'
            f'<wp:positionV relativeFrom="page"><wp:posOffset>0</wp:posOffset></wp:positionV>'
            f'<wp:extent cx="{int(cx)}" cy="{int(cy)}"/><wp:effectExtent l="0" t="0" r="0" b="0"/>'
            f'<wp:wrapNone/></wp:anchor>')
        for tag in ("wp:docPr", "wp:cNvGraphicFramePr", "a:graphic"):
            el = inline.find(qn(tag))
            if el is not None:
                anchor.append(el)
        inline.getparent().replace(inline, anchor)

    def paragraph(self, item, runs=None, style=None, highlight=False):
        self._text_section()
        self._has_content = True
        runs = item["runs"] if runs is None else runs
        if item["heading"] and style is None:
            p = self.doc.add_heading("", level=item["heading"])
            self._add_runs(p, [[r[0], False, False] for r in runs], highlight)
            return p
        p = self.doc.add_paragraph(style=style)
        pf = p.paragraph_format
        if item["centered"] or item["heading"]:
            p.alignment = WD_ALIGN_PARAGRAPH.CENTER
            pf.first_line_indent = Cm(0)
        elif self.book.indent_mode and not item["first_indented"]:
            pf.first_line_indent = Cm(0)
        elif not self.book.indent_mode and item["first_indented"]:
            pf.first_line_indent = BODY_INDENT
        self._add_runs(p, runs, highlight)
        return p

    def image(self, item):
        w, h = item["w"], item["h"]
        ratio = None
        try:  # tỉ lệ thật của ảnh (ảnh thay thế có thể khác tỉ lệ ảnh gốc)
            img = DocxImage.from_blob(item["data"])
            ratio = img.px_height / img.px_width
        except Exception:
            pass
        if ratio and (w >= FULL_PAGE_MIN_W or h >= FULL_PAGE_MIN_H):
            self._full_page_image(item, ratio)
            return
        if ratio:
            h = w * ratio  # giữ chiều rộng như trong PDF, chiều cao theo tỉ lệ thật (không méo)
        self._text_section()
        scale = min(1.0, TEXT_W_PT / w, TEXT_H_PT * 0.96 / h)
        p = self.doc.add_paragraph()
        p.alignment = WD_ALIGN_PARAGRAPH.CENTER
        p.paragraph_format.first_line_indent = Cm(0)
        try:
            p.add_run().add_picture(io.BytesIO(item["data"]), width=Pt(w * scale), height=Pt(h * scale))
            self._has_content = True
        except Exception:
            p._element.getparent().remove(p._element)

    def _full_page_image(self, item, ratio):
        """Một trang riêng cho ảnh: khổ trang = tỉ lệ ảnh (dọc → trang dọc, ngang → trang ngang), lề 0,
        ảnh nổi trước chữ, phủ kín trang."""
        if ratio >= 1:   # ảnh dọc (hoặc vuông)
            ph = FULL_PAGE_LONG
            pw = int(FULL_PAGE_LONG / ratio)
        else:            # ảnh ngang
            pw = FULL_PAGE_LONG
            ph = int(FULL_PAGE_LONG * ratio)
        self._image_section(pw, ph)
        p = self.doc.add_paragraph()
        pf = p.paragraph_format
        pf.first_line_indent = Cm(0)
        pf.space_before = pf.space_after = Pt(0)
        pf.line_spacing = 1.0
        try:
            run = p.add_run()
            run.add_picture(io.BytesIO(item["data"]), width=pw, height=ph)
            self._float_in_front(run, pw, ph)
            self._has_content = True
        except Exception:
            p._element.getparent().remove(p._element)


def write_docx(book, out_path, translations=None, bilingual=False):
    """Ghi Book ra .docx.

    translations: {mã đoạn: runs tiếng Việt} → bản dịch; đoạn chưa có bản dịch giữ nguyên văn và
    được tô vàng. bilingual=True: mỗi đoạn in nguyên văn (chữ xám) rồi tới bản dịch.
    """
    w = _DocxWriter(book)
    for item in book.items:
        if item["type"] == "image":
            w.image(item)
            continue
        if translations is None or item["id"] is None:
            w.paragraph(item)
            continue
        vn = translations.get(item["id"])
        if bilingual and item["heading"]:
            # Tiêu đề chương sang trang mới → in tiêu đề dịch trước, nguyên văn ngay dưới
            w.paragraph(item, runs=vn or None)
            if vn:
                w.paragraph(item, style=_DocxWriter.SOURCE_STYLE)
        elif bilingual:
            w.paragraph(item, style=_DocxWriter.SOURCE_STYLE)
            if vn:
                w.paragraph(item, runs=vn)
        elif vn:
            w.paragraph(item, runs=vn)
        else:
            w.paragraph(item, highlight=True)  # chưa dịch: giữ nguyên văn, tô vàng cho dễ thấy
    w.doc.save(out_path)


def build(pdf_path, out_path, start=None, end=None, strip_running=True, progress=None):
    """Dựng file .docx liền mạch từ PDF. Trả về Counter thống kê (paragraphs, headings, images,
    images_skipped, joined, removed_lines, has_text)."""
    book = extract(pdf_path, start, end, strip_running, progress)
    write_docx(book, out_path)
    return book.stats
