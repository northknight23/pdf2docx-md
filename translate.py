# -*- coding: utf-8 -*-
"""Dịch bằng Claude (claude.ai) qua file Markdown: xuất mỗi chương một file .md, nhập bản dịch về.

Thư mục xuất (vd. "Mushoku Tensei Vol. 23 - ban dich/"):
    01 - Chapter 1 ....md, 02 - ...md   ← mỗi chương một file, tải từng file lên Claude để dịch
    _so-tay-dich.md                      ← đưa vào phần hướng dẫn của Project trên claude.ai (1 lần)
    _huong-dan.txt                       ← các bước làm
    da-dich/                             ← lưu bản dịch Claude trả về vào đây (tên file tuỳ ý)
    anh-goc/                             ← ảnh gốc, tên theo số (03.jpeg ↔ dòng [[ẢNH 03]] trong .md)
    anh-thay-the/                        ← ảnh mới (vd. tranh đã Việt hoá) tên bắt đầu bằng số ảnh cần thay
    _du-lieu/                            ← dữ liệu để ghép lại (định dạng) — không sửa
Mỗi đoạn cần dịch có mã [#0001] ở đầu dòng. Tool dựa vào mã (không dựa vào tên file) để ghép
bản dịch đúng chỗ và kiểm tra thiếu đoạn; định dạng (tiêu đề, căn giữa, ảnh) lấy từ bản gốc.
"""

import json
import os
import re
import shutil
from collections import Counter

import reflow

DATA_DIR = "_du-lieu"
DONE_DIR = "da-dich"
ORIG_IMG_DIR = "anh-goc"
REPLACE_DIR = "anh-thay-the"
IMG_EXTS = (".jpg", ".jpeg", ".jfif", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp")
GLOSSARY_NAME = "_so-tay-dich.md"
GUIDE_NAME = "_huong-dan.txt"
REPORT_NAME = "_bao-cao-kiem-tra.md"
SKIP_NAME = "_bo-qua.txt"  # chương bỏ qua: mỗi dòng một tên file chương (.md)
PARTIAL_TAG = ".~partial"
NO_HEADING_CHUNK = 5000  # sách không có tiêu đề chương: chia mỗi file ~5000 từ

HEADER = """<!--
Tệp gốc để dịch — {book} · {chapter} · {n} đoạn (mã [#{first}] → [#{last}])
YÊU CẦU (theo sổ tay dịch của Project):
- Dịch toàn bộ sang tiếng Việt, trả về dưới dạng một file Markdown (.md).
- GIỮ NGUYÊN mã [#…] ở đầu mỗi đoạn. Mỗi đoạn một dòng. Không gộp, không tách, không bỏ đoạn.
- Giữ *nghiêng* và **đậm**. Các dòng [[ẢNH …]] và *** giữ nguyên.
- Nếu quá dài: dừng ở cuối một đoạn, chờ lệnh "tiếp tục" rồi dịch tiếp từ mã kế tiếp.
-->
"""

GUIDE = """HƯỚNG DẪN DỊCH BẰNG CLAUDE
===========================

Chuẩn bị (làm một lần cho cả bộ truyện):
  1. Trên claude.ai tạo một Project, vd. "Dịch Mushoku Tensei".
  2. Mở file {glossary}, chép toàn bộ nội dung vào phần hướng dẫn (instructions) của Project.
     Sửa sổ tay khi cần; sổ tay trong thư mục này là bản chép từ sổ tay chung của tool.

Dịch từng chương:
  3. Trong Project, mở một cuộc trò chuyện mới cho mỗi chương.
  4. Tải file chương lên (vd. "01 - Chapter 1 ....md") và gõ: Dịch file này.
  5. Nếu Claude dừng giữa chừng: gõ "tiếp tục". Lưu từng phần trả về thành file .md.
  6. Lưu bản dịch (file .md Claude tạo, hoặc chép nội dung vào một file .md) vào thư mục "{done}".
     Tên file tuỳ ý — tool ghép theo mã [#…], không theo tên file.

Ghép lại:
  7. Trong tool bấm "Nhập bản dịch…", chọn thư mục này.
     Tool kiểm tra thiếu đoạn, đoạn bị rút gọn, sót tiếng Anh, từ cấm trong sổ tay,
     ghi báo cáo {report}, rồi tạo file Word tiếng Việt.
  8. Đoạn nào còn thiếu sẽ được giữ nguyên văn và tô vàng trong bản tiếng Việt.
     Bảo Claude "dịch lại từ [#…] đến [#…]", lưu vào "{done}" rồi nhập lại (bản mới hơn được ưu tiên).

Thay ảnh (vd. tranh màu đã Việt hoá):
  - Ảnh gốc nằm trong "{orig}", tên theo số: 03.jpeg là ảnh ở dòng [[ẢNH 03]] trong file .md.
  - Lưu ảnh mới vào "{repl}", tên BẮT ĐẦU bằng số ảnh cần thay: "03.png", "03 - viet hoa.jpg"...
    Định dạng JPG hoặc PNG. Ảnh mới nằm đúng chỗ ảnh cũ, giữ tỉ lệ của chính nó.
  - Bấm "Nhập bản dịch…" lại là xong. Xuất lại .md không xoá "{repl}" và "{done}".
"""


# ---------------------------------------------------------------------------
# Markdown <-> runs
# ---------------------------------------------------------------------------

def _escape(text):
    return re.sub(r"([\\*_\[\]])", r"\\\1", text)


def runs_to_md(runs):
    """[[chữ, nghiêng, đậm], ...] → Markdown một dòng (*nghiêng*, **đậm**)."""
    out = []
    for text, italic, bold in runs:
        text = _escape(text.replace("\n", " "))
        mark = ("*" if italic else "") + ("**" if bold else "")
        core = text.strip()
        if not mark or not core:
            out.append(text)
            continue
        lead, trail = text[: len(text) - len(text.lstrip())], text[len(text.rstrip()):]
        out.append(f"{lead}{mark}{core}{mark[::-1]}{trail}")
    return "".join(out)


_MD_TOKEN = re.compile(r"\\([\\*_\[\]`#])|(\*\*\*|___|\*\*|__|\*|_)")


def md_to_runs(text):
    """Markdown một đoạn → runs. Hiểu *nghiêng*/_nghiêng_, **đậm**/__đậm__, ***cả hai*** và \\* thoát."""
    runs, buf = [], []
    italic = bold = False

    def push():
        if buf:
            chunk = "".join(buf)
            if runs and runs[-1][1:] == [italic, bold]:
                runs[-1][0] += chunk
            else:
                runs.append([chunk, italic, bold])
            buf.clear()

    pos = 0
    for m in _MD_TOKEN.finditer(text):
        buf.append(text[pos:m.start()])
        pos = m.end()
        if m.group(1):  # ký tự được thoát → chữ thường
            buf.append(m.group(1))
            continue
        tok = m.group(2)
        if tok.startswith("_"):
            before = text[m.start() - 1] if m.start() > 0 else " "
            after = text[m.end()] if m.end() < len(text) else " "
            if before.isalnum() and after.isalnum():  # gạch dưới giữa chữ (snake_case) → giữ nguyên
                buf.append(tok)
                continue
        push()
        if len(tok) == 3:
            italic, bold = not italic, not bold
        elif len(tok) == 2:
            bold = not bold
        else:
            italic = not italic
    buf.append(text[pos:])
    push()
    return [r for r in runs if r[0]]


def _plain(runs):
    return "".join(r[0] for r in runs)


# ---------------------------------------------------------------------------
# Xuất
# ---------------------------------------------------------------------------

def _safe_name(text, limit=70):
    text = re.sub(r'[\\/:*?"<>|\x00-\x1f]', " ", text)
    text = re.sub(r"\s+", " ", text).strip(" .")
    return text[:limit].rstrip(" .") or "Chương"


def _split_chapters(items):
    """[(tiêu đề, [chỉ số item...])] — mỗi Heading 1 mở một chương; phần trước chương đầu = "Mở đầu"."""
    chapters, cur, title = [], [], "Mở đầu"
    has_h1 = any(it["type"] == "para" and it["heading"] == 1 for it in items)
    words = 0
    for i, it in enumerate(items):
        if it["type"] == "para" and it["heading"] == 1:
            if cur:
                chapters.append((title, cur))
            cur, title = [], _plain(it["runs"])
        elif not has_h1 and it["type"] == "para" and words >= NO_HEADING_CHUNK:
            chapters.append((title, cur))
            cur, words = [], 0
            title = f"Phần {len(chapters) + 1:02d}"
        cur.append(i)
        if it["type"] == "para":
            words += len(_plain(it["runs"]).split())
    if cur:
        chapters.append((title, cur))
    if not has_h1 and chapters:
        chapters[0] = ("Phần 01", chapters[0][1])
    # Bỏ "chương" không có đoạn nào cần dịch (vd. chỉ toàn ảnh bìa)
    return [(t, idx) for t, idx in chapters if any(items[i].get("id") for i in idx)]


def export_book(book, folder, source_name, glossary=None, skip_pages=None):
    """Ghi thư mục để dịch. Giữ nguyên thư mục da-dich/ và sổ tay đã có. Trả về số chương."""
    tmp = folder + PARTIAL_TAG
    shutil.rmtree(tmp, ignore_errors=True)
    os.makedirs(os.path.join(tmp, DATA_DIR))
    os.makedirs(os.path.join(tmp, ORIG_IMG_DIR))
    ids = [it["id"] for it in book.items if it.get("id")]
    width = max(4, len(str(max(ids, default=0))))
    chapters = _split_chapters(book.items)

    img_no, manifest_items = 0, []
    iw = max(2, len(str(sum(1 for it in book.items if it["type"] == "image"))))  # 01…99 hoặc 001…
    for it in book.items:
        if it["type"] == "image":
            img_no += 1
            name = f"{img_no:0{iw}d}.{it['ext']}"
            with open(os.path.join(tmp, ORIG_IMG_DIR, name), "wb") as f:
                f.write(it["data"])
            manifest_items.append({"type": "image", "path": f"{ORIG_IMG_DIR}/{name}", "w": it["w"],
                                   "h": it["h"], "ext": it["ext"], "no": img_no})
        else:
            manifest_items.append(dict(it))

    chapter_info = []
    for n, (title, idx) in enumerate(chapters, start=1):
        fname = f"{n:02d} - {_safe_name(title)}.md"
        ch_ids = [manifest_items[i]["id"] for i in idx if manifest_items[i].get("id")]
        lines = [HEADER.format(book=source_name, chapter=title, n=len(ch_ids),
                               first=f"{ch_ids[0]:0{width}d}", last=f"{ch_ids[-1]:0{width}d}")]
        for i in idx:
            it = manifest_items[i]
            if it["type"] == "image":
                lines.append(f"[[ẢNH {it['no']:0{iw}d}]]")
            elif it.get("id"):
                prefix = "#" * it["heading"] + " " if it["heading"] else ""
                lines.append(f"{prefix}[#{it['id']:0{width}d}] {runs_to_md(it['runs'])}")
            else:
                lines.append(_plain(it["runs"]))  # "***", "…": giữ nguyên, không cần dịch
        with open(os.path.join(tmp, fname), "w", encoding="utf-8") as f:
            f.write("\n\n".join(lines) + "\n")
        chapter_info.append({"file": fname, "title": title, "ids": ch_ids})

    manifest = {
        "version": 1, "source": source_name, "font": book.font, "size": book.size,
        "indent_mode": book.indent_mode, "title": book.title, "author": book.author,
        "id_width": width, "chapters": chapter_info, "items": manifest_items,
        "skip_pages": sorted(int(p) for p in (skip_pages or ())),
    }
    with open(os.path.join(tmp, DATA_DIR, "book.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, ensure_ascii=False)
    with open(os.path.join(tmp, GUIDE_NAME), "w", encoding="utf-8") as f:
        f.write(GUIDE.format(glossary=GLOSSARY_NAME, done=DONE_DIR, report=REPORT_NAME,
                             orig=ORIG_IMG_DIR, repl=REPLACE_DIR))

    # Chương bỏ qua lưu theo tên file ("05 - Chapter 3.md"). Xuất lại với danh sách trang bỏ khác thì số thứ tự
    # chương có thể đổi → dò lại theo tiêu đề chương (trùng tiêu đề thì theo thứ tự xuất hiện).
    old_skip = load_skipped(folder)
    if old_skip and os.path.isfile(os.path.join(folder, DATA_DIR, "book.json")):
        try:
            with open(os.path.join(folder, DATA_DIR, "book.json"), encoding="utf-8") as f:
                old_chapters = json.load(f)["chapters"]
            keys = []          # (tiêu đề, lần xuất hiện thứ mấy) của các chương bị bỏ qua
            seen = Counter()
            for ch in old_chapters:
                seen[ch["title"]] += 1
                if ch["file"] in old_skip:
                    keys.append((ch["title"], seen[ch["title"]]))
            seen = Counter()
            new_skip = []
            for ch in chapter_info:
                seen[ch["title"]] += 1
                if (ch["title"], seen[ch["title"]]) in keys:
                    new_skip.append(ch["file"])
            save_skipped(folder, new_skip)
        except (OSError, ValueError, KeyError):
            pass  # không đọc được bản cũ → giữ nguyên danh sách

    # Chuyển vào thư mục đích: thay file gốc cũ, giữ da-dich/ và sổ tay người dùng đã sửa
    os.makedirs(os.path.join(folder, DONE_DIR), exist_ok=True)
    os.makedirs(os.path.join(folder, REPLACE_DIR), exist_ok=True)
    for f in os.listdir(folder):
        if re.match(r"^\d{2,3} - .*\.md$", f):
            os.remove(os.path.join(folder, f))
    shutil.rmtree(os.path.join(folder, DATA_DIR), ignore_errors=True)
    shutil.rmtree(os.path.join(folder, ORIG_IMG_DIR), ignore_errors=True)
    for f in os.listdir(tmp):
        os.replace(os.path.join(tmp, f), os.path.join(folder, f))
    shutil.rmtree(tmp, ignore_errors=True)
    if glossary and os.path.isfile(glossary) and not os.path.exists(os.path.join(folder, GLOSSARY_NAME)):
        shutil.copyfile(glossary, os.path.join(folder, GLOSSARY_NAME))
    return len(chapters)


# ---------------------------------------------------------------------------
# Nhập
# ---------------------------------------------------------------------------

_ID_LINE = re.compile(r"^\s*(?:#{1,6}\s*)?(?:\*\*|__)?\[\s*#\s*(\d{1,6})\s*\](?:\*\*|__)?\s*(.*)$")
_SKIP_LINE = re.compile(r"^\s*(\[\[.*\]\]|[*\-_\s]{3,}|```.*)\s*$")
_EN_STOP = re.compile(r"\b(the|and|of|to|was|were|you|that|with|his|her|she|he|it|is|in|for|but|had)\b")


EDIT_NAME = "_sua-tay.md"       # trong da-dich/: chỗ sửa ở trang Biên tập — luôn thắng mọi file khác
REVIEW_NAME = "_da-soat.json"   # mã các đoạn đã soát (trang Biên tập)


def done_files(folder):
    """Các file bản dịch trong da-dich/, theo thứ tự áp dụng: cũ → mới (file sau ghi đè file trước).
    _sua-tay.md (sửa tay ở trang Biên tập) luôn áp dụng sau cùng, dù cũ hơn."""
    done_dir = os.path.join(folder, DONE_DIR)
    if not os.path.isdir(done_dir):
        return []
    files = [os.path.join(done_dir, f) for f in os.listdir(done_dir)
             if f.lower().endswith((".md", ".markdown", ".txt"))]
    return sorted(files, key=lambda p: (os.path.basename(p).lower() == EDIT_NAME, os.path.getmtime(p)))


def paragraph_flags(source, translation_md, rules=()):
    """Vấn đề của một đoạn dịch (cùng tiêu chí với báo cáo kiểm tra): danh sách (khoá, tham số).
    source = chữ gốc thuần; translation_md = bản dịch (markdown) hoặc rỗng."""
    if not translation_md or not translation_md.strip():
        return [("missing", {})]
    plain = _plain(md_to_runs(translation_md))
    flags = []
    if (len(_EN_STOP.findall(plain.lower())) >= 3
            or (plain.strip() == source.strip() and (len(source.split()) >= 4 or _EN_STOP.search(source.lower())))):
        flags.append(("english", {}))
    if len(source.split()) >= 30 and len(plain.split()) < 0.55 * len(source.split()):
        flags.append(("short", {}))
    for bad, good, pat in rules:
        if pat.search(plain):
            flags.append(("banned", {"term": bad, "fix": good or "—"}))
    word = opening_interjection(plain)
    if word:
        flags.append(("interjection", {"word": word}))  # chỉ để lọc ở trang Biên tập, không phải lỗi
    return flags


# Thán từ mở đầu câu hay bị dịch một-đổi-một từ Yeah / Ah / Oh / Oops / Oof… (xem sổ tay, mục Văn phong).
# Từ dài: theo sau là dấu câu hoặc khoảng trắng ("Ôi chết"). Từ một chữ cái (A, Á, Ê): chỉ khi theo sau là dấu câu.
# Không tính Hả / Hừm / Hửm / Chà: sổ tay cho phép dùng (Huh → Hả, Hmm → Hừm, Wow → Chà).
_INTERJ_LONG = ("Ừm", "Ừ", "Ồ", "Ôi", "Ối", "Ơ", "Ủa", "Ui", "Úi", "Ái", "À")
_INTERJ_SHORT = ("A", "Á", "Ê")
INTERJECTION_MIN = 6        # một chương có từ chừng này đoạn mở đầu bằng thán từ…
INTERJECTION_RATIO = 0.03   # …và chiếm từ chừng này số đoạn đã dịch → cảnh báo


def opening_interjection(plain):
    """Thán từ mở đầu đoạn dịch ("Ừ, anh nghĩ…" → "Ừ"), hoặc None."""
    s = plain.lstrip(" \t“\"'‘—–-(")
    for w in _INTERJ_LONG:
        if s.startswith(w) and (len(s) == len(w) or s[len(w)] in " ,.!?…;:—–-”\""):
            return w
    for w in _INTERJ_SHORT:
        if s.startswith(w) and len(s) > len(w) and s[len(w)] in ",.!?…—–”\"":
            return w
    return None


def load_skipped(folder):
    """Tên file các chương người dùng đánh dấu bỏ qua (không dịch, lược khỏi file Word)."""
    path = os.path.join(folder, SKIP_NAME)
    if not os.path.isfile(path):
        return set()
    with open(path, encoding="utf-8-sig") as f:
        return {line.strip() for line in f if line.strip() and not line.lstrip().startswith("#")}


def save_skipped(folder, names):
    names = sorted(set(names))
    path = os.path.join(folder, SKIP_NAME)
    if not names:
        if os.path.exists(path):
            os.remove(path)
        return
    with open(path, "w", encoding="utf-8") as f:
        f.write("# Chương bỏ qua: không dịch, không kiểm tra, lược khỏi file Word. Mỗi dòng một tên file.\n")
        f.write("\n".join(names) + "\n")


def chapter_items(m):
    """[chỉ số item trong m["items"]] của từng chương trong m["chapters"] (cùng thứ tự).

    Chia lại bằng đúng hàm lúc xuất; nếu không khớp (thư mục xuất bởi bản cũ khác cách chia) → chỉ lấy
    các đoạn có mã của chương, không kèm ảnh/dòng trang trí.
    """
    split = _split_chapters(m["items"])
    if len(split) == len(m["chapters"]) and all(
            [m["items"][i]["id"] for i in idx if m["items"][i].get("id")] == ch["ids"]
            for (_, idx), ch in zip(split, m["chapters"])):
        return [idx for _, idx in split]
    pos = {it["id"]: i for i, it in enumerate(m["items"]) if it.get("id")}
    return [[pos[i] for i in ch["ids"] if i in pos] for ch in m["chapters"]]


def is_export_folder(folder):
    return os.path.isfile(os.path.join(folder, DATA_DIR, "book.json"))


def _image_number(filename):
    """Số ảnh trong tên file ảnh thay thế: "03.png", "03 - viet hoa.jpg", "anh 3.png", "img_003.png".

    Không đoán theo chữ số nằm lẫn trong tên (tên kiểu "FzjclLbWcAocV4G.jpg" từng bị gán nhầm vào ảnh 4):
    tên không rõ số → None (trang Ảnh thay thế gợi ý ảnh gốc giống nhất để gán)."""
    stem = os.path.splitext(filename)[0]
    m = (re.match(r"^\s*(\d+)(?!\d)(?:\s*[-_.)\]]|\s|$)", stem)
         or re.match(r"^\s*(?:anh|ảnh|img|image|pic)[\s_\-.]{0,3}(\d+)(?!\d)", stem, re.I))
    n = int(m.group(1)) if m else None
    return n if n is not None and n <= 999 else None  # "2024-01-05 bia.png" là ngày, không phải số ảnh


def _read_image(path):
    """Dữ liệu ảnh Word đọc được; định dạng lạ (webp...) đổi sang PNG; không đọc được → None."""
    from docx.image.image import Image as DocxImage
    with open(path, "rb") as f:
        data = f.read()
    try:
        DocxImage.from_blob(data)
        return data
    except Exception:
        pass
    try:
        import pymupdf
        pix = pymupdf.Pixmap(data)
        if pix.colorspace and pix.colorspace.n > 3:
            pix = pymupdf.Pixmap(pymupdf.csRGB, pix)
        return pix.tobytes("png")
    except Exception:
        return None


def load_book(folder):
    """Đọc lại sách đã xuất. Ảnh trong anh-thay-the/ thay cho ảnh gốc cùng số.

    Trả về (book, manifest, ghi chú ảnh {"replaced": [số], "unknown": [tên], "bad": [tên], "unnamed": [tên]}).
    """
    with open(os.path.join(folder, DATA_DIR, "book.json"), encoding="utf-8") as f:
        m = json.load(f)
    notes = {"replaced": [], "unknown": [], "bad": [], "unnamed": [], "missing": []}
    repl = {}
    repl_dir = os.path.join(folder, REPLACE_DIR)
    if os.path.isdir(repl_dir):
        files = sorted((f for f in os.listdir(repl_dir) if f.lower().endswith(IMG_EXTS)),
                       key=lambda f: os.path.getmtime(os.path.join(repl_dir, f)))
        for f in files:  # trùng số → file mới hơn thắng
            no = _image_number(f)
            if no is None:
                notes["unnamed"].append(f)
            else:
                repl[no] = f
    items, numbers = [], set()
    for it in m["items"]:
        if it["type"] == "image":
            numbers.add(it["no"])
            # bố cục mới: anh-goc/03.jpeg; thư mục xuất trước đây: _du-lieu/img_003.jpeg
            path = os.path.join(folder, it["path"]) if "path" in it else os.path.join(folder, DATA_DIR, it["file"])
            data = None
            if os.path.isfile(path):
                with open(path, "rb") as f:
                    data = f.read()
            elif it["no"] not in repl:
                notes["missing"].append(it["no"])  # ảnh gốc bị xoá, không có ảnh thay → bỏ ảnh này
                continue
            if it["no"] in repl:
                new = _read_image(os.path.join(repl_dir, repl[it["no"]]))
                if new:
                    data = new
                    notes["replaced"].append(it["no"])
                else:
                    notes["bad"].append(repl[it["no"]])
            if data is None:  # thiếu ảnh gốc và ảnh thay hỏng
                notes["missing"].append(it["no"])
                continue
            it = dict(it, data=data)
        items.append(it)
    notes["unknown"] = [f for no, f in sorted(repl.items()) if no not in numbers]
    book = reflow.Book(items, m["font"], m["size"], m["indent_mode"], m.get("title", ""), m.get("author", ""))
    book.stats["images"] = len(numbers)
    book.stats["images_replaced"] = len(notes["replaced"])
    return book, m, notes


def parse_translation(text):
    """{mã: markdown đoạn} từ một file Claude trả về (bỏ chú thích <!-- -->, khối ```)."""
    text = re.sub(r"<!--.*?-->", "", text, flags=re.S)
    found, cur_id, cur = {}, None, []

    def close():
        if cur_id is not None:
            found[cur_id] = " ".join(s.strip() for s in cur if s.strip())

    for line in text.splitlines():
        m = _ID_LINE.match(line)
        if m:
            close()
            cur_id, cur = int(m.group(1)), [re.sub(r"^#+\s*", "", m.group(2))]
        elif not line.strip() or _SKIP_LINE.match(line):
            close()
            cur_id, cur = None, []
        elif cur_id is not None:
            cur.append(line)  # đoạn bị xuống dòng giữa chừng → nối lại
    close()
    return found


def _load_glossary_rules(folder):
    """Mục "## Từ cấm" trong sổ tay: dòng "- sai → đúng" (hoặc "- sai")."""
    path = os.path.join(folder, GLOSSARY_NAME)
    if not os.path.isfile(path):
        return []
    rules, active = [], False
    with open(path, encoding="utf-8") as f:
        for line in f:
            if line.startswith("#"):
                active = line.lstrip("#").strip().lower().startswith("từ cấm")
                continue
            m = re.match(r"^\s*[-*]\s*(.+?)\s*(?:(?:→|->|=>)\s*(.+?))?\s*$", line)
            if active and m:
                bad = m.group(1).strip("`\"“”")
                if bad.startswith("-"):  # hậu tố kiểu "-sama": chỉ khớp khi dính sau chữ
                    pat = re.compile(r"(?<=\w)" + re.escape(bad) + r"\b")
                else:
                    flags = re.I if bad == bad.lower() else 0  # viết thường → không phân biệt hoa/thường
                    pat = re.compile(r"(?<!\w)" + re.escape(bad) + r"(?!\w)", flags)
                rules.append((bad, (m.group(2) or "").strip("`\"“”"), pat))
    return rules


def _ranges(ids, width):
    out, start, prev = [], None, None
    for i in sorted(ids):
        if start is None:
            start = prev = i
        elif i == prev + 1:
            prev = i
        else:
            out.append((start, prev))
            start = prev = i
    if start is not None:
        out.append((start, prev))
    return ", ".join(f"[#{a:0{width}d}]" if a == b else f"[#{a:0{width}d}]–[#{b:0{width}d}]" for a, b in out)


def import_folder(folder):
    """Đọc bản dịch trong da-dich/, kiểm tra. Trả về (book, manifest, {mã: runs}, cảnh báo, báo cáo md).

    cảnh báo: [(khoá i18n, tham số)] để GUI hiển thị.
    """
    book, m, img_notes = load_book(folder)
    os.makedirs(os.path.join(folder, REPLACE_DIR), exist_ok=True)  # để người dùng biết chỗ thả ảnh mới
    width = m["id_width"]
    done_dir = os.path.join(folder, DONE_DIR)
    files = done_files(folder)
    md = {}
    for path in files:  # file mới hơn ghi đè file cũ hơn
        with open(path, encoding="utf-8-sig", errors="replace") as f:
            md.update(parse_translation(f.read()))
    source = {it["id"]: _plain(it["runs"]) for it in book.items if it["type"] == "para" and it.get("id")}
    translations = {}
    for i, t in md.items():
        runs = md_to_runs(t) if i in source else []
        if _plain(runs).strip():
            translations[i] = runs
    rules = _load_glossary_rules(folder)
    skipped = load_skipped(folder) & {ch["file"] for ch in m["chapters"]}
    skipped_ids = {i for ch in m["chapters"] if ch["file"] in skipped for i in ch["ids"]}
    n_done = sum(1 for i in translations if i not in skipped_ids)

    warnings, report = [], [f"# Báo cáo kiểm tra bản dịch — {m['source']}", "",
                            f"Đã dịch **{n_done}/{len(source) - len(skipped_ids)}** đoạn, từ {len(files)} file.", ""]
    if skipped:
        report.append(f"- Bỏ qua {len(skipped)} chương (không dịch, lược khỏi file Word): "
                      + ", ".join(sorted(skipped)))
    unknown = sorted(set(md) - set(source))
    if unknown:
        warnings.append(("warn_tr_unknown", {"ids": _ranges(unknown, width)}))
        report.append(f"- Mã không có trong sách (bỏ qua): {_ranges(unknown, width)}")
    if img_notes["replaced"]:
        report.append(f"- Ảnh đã thay: {', '.join(str(n) for n in img_notes['replaced'])}")
    if img_notes["unknown"]:
        warnings.append(("warn_img_unknown", {"files": ", ".join(img_notes["unknown"]), "n": book.stats["images"]}))
        report.append(f"- Ảnh thay thế không khớp số ảnh nào (sách có {book.stats['images']} ảnh): "
                      + ", ".join(img_notes["unknown"]))
    if img_notes["bad"]:
        warnings.append(("warn_img_bad", {"files": ", ".join(img_notes["bad"])}))
        report.append("- Không đọc được ảnh thay thế: " + ", ".join(img_notes["bad"]))
    if img_notes["missing"]:
        nos = ", ".join(str(n) for n in img_notes["missing"])
        warnings.append(("warn_img_missing", {"nos": nos}))
        report.append(f"- Thiếu file ảnh gốc, đã bỏ khỏi file Word: ảnh {nos} (xuất lại .md để tạo lại anh-goc/)")
    if img_notes["unnamed"]:
        warnings.append(("warn_img_unnamed", {"files": ", ".join(img_notes["unnamed"])}))
        report.append("- Ảnh thay thế không rõ số (tên phải bắt đầu bằng số ảnh): " + ", ".join(img_notes["unnamed"]))
    untouched = [ch["file"] for ch in m["chapters"]
                 if ch["file"] not in skipped and not any(i in translations for i in ch["ids"])]
    if untouched:
        warnings.append(("warn_tr_untranslated", {"n": len(untouched), "files": ", ".join(untouched)}))
    for ch in m["chapters"]:
        ids = ch["ids"]
        name = ch["title"]
        if ch["file"] in skipped:
            report.append(f"## ⏭ {ch['file']} — bỏ qua")
            report.append("")
            continue
        got = [i for i in ids if i in translations]
        lines = []
        missing = [i for i in ids if i not in translations]
        if missing and got:
            warnings.append(("warn_tr_missing", {"chapter": name, "file": ch["file"], "n": len(missing), "ids": _ranges(missing, width)}))
            lines.append(f"- Thiếu {len(missing)} đoạn: {_ranges(missing, width)}")
        elif missing:
            lines.append("- Chưa dịch")
        en_words = sum(len(source[i].split()) for i in got)
        vn_words = sum(len(_plain(translations[i]).split()) for i in got)
        if en_words >= 200:
            ratio = vn_words / en_words
            if not 1.0 <= ratio <= 1.8:
                warnings.append(("warn_tr_ratio", {"chapter": name, "file": ch["file"], "ratio": f"{ratio:.2f}"}))
                lines.append(f"- Độ dài bất thường: {ratio:.2f} chữ Việt / từ Anh (bình thường ~1,2–1,45)")
        short = [i for i in got if len(source[i].split()) >= 30
                 and len(_plain(translations[i]).split()) < 0.55 * len(source[i].split())]
        if short:
            warnings.append(("warn_tr_short", {"chapter": name, "file": ch["file"], "n": len(short), "ids": _ranges(short, width)}))
            lines.append(f"- {len(short)} đoạn có thể bị rút gọn: {_ranges(short, width)}")
        # Còn tiếng Anh: nhiều từ chức năng tiếng Anh, hoặc giống hệt bản gốc — trừ dòng chỉ có tên
        # riêng ("Sylphiette", "Rudeus Greyrat") vốn dĩ giữ nguyên khi dịch
        english = [i for i in got if len(_EN_STOP.findall(_plain(translations[i]).lower())) >= 3
                   or (_plain(translations[i]).strip() == source[i].strip()
                       and (len(source[i].split()) >= 4 or _EN_STOP.search(source[i].lower())))]
        if english:
            warnings.append(("warn_tr_english", {"chapter": name, "file": ch["file"], "n": len(english), "ids": _ranges(english, width)}))
            lines.append(f"- {len(english)} đoạn còn tiếng Anh: {_ranges(english, width)}")
        for bad, good, pat in rules:
            hit = [i for i in got if pat.search(_plain(translations[i]))]
            if hit:
                warnings.append(("warn_tr_banned", {"chapter": name, "file": ch["file"], "term": bad, "fix": good or "—", "n": len(hit)}))
                lines.append(f"- Dùng từ cấm “{bad}”" + (f" (nên dùng “{good}”)" if good else "")
                             + f" ở {len(hit)} đoạn: {_ranges(hit, width)}")
        # Quá nhiều đoạn mở đầu bằng thán từ (Ừ, À, Ồ, Ôi, Ối…) → dấu hiệu dịch một-đổi-một
        interj = {}
        for i in got:
            w = opening_interjection(_plain(translations[i]))
            if w:
                interj.setdefault(w, []).append(i)
        n_interj = sum(len(v) for v in interj.values())
        if n_interj >= INTERJECTION_MIN and n_interj >= INTERJECTION_RATIO * len(got):
            words = ", ".join(f"{w} ×{len(v)}" for w, v in sorted(interj.items(), key=lambda kv: -len(kv[1])))
            warnings.append(("warn_tr_interjections", {"chapter": name, "file": ch["file"], "n": n_interj,
                                                       "words": words}))
            lines.append(f"- {n_interj} đoạn mở đầu bằng thán từ ({words}) — xem lại, nhiều chỗ nên bỏ hoặc "
                         f"đổi thành trợ từ cuối câu: {_ranges(sorted(i for v in interj.values() for i in v), width)}")
        status = "✓" if not lines else "⚠"
        report.append(f"## {status} {ch['file']} — {len(got)}/{len(ids)} đoạn")
        report.extend(lines or ["- Ổn"])
        report.append("")
    if skipped:
        # Lược hẳn chương bỏ qua (cả ảnh, dòng trang trí của chương đó) khỏi file Word
        drop = {i for ch, idx in zip(m["chapters"], chapter_items(m)) if ch["file"] in skipped for i in idx}
        book.items = [it for i, it in enumerate(book.items) if i not in drop]
        translations = {i: r for i, r in translations.items() if i not in skipped_ids}
    book.stats["skipped_chapters"] = len(skipped)
    book.stats["skipped_paras"] = len(skipped_ids)
    return book, m, translations, warnings, "\n".join(report)


def join_split_titles(items, translations):
    """Tập xuất bằng bản cũ: tiêu đề "Chapter 1:" và tên chương "Year 499" là hai đoạn (PDF ngắt dòng) → khi ghép
    file Word, nối thành một tiêu đề "Chương 1: Năm 499" (dùng bản dịch đã có, không cần xuất / dịch lại).
    Bản xuất mới đã nối sẵn từ lúc đọc PDF (reflow._title_rest). Trả về số tiêu đề đã nối."""
    joined, i = 0, 0
    while i + 1 < len(items):
        a, b = items[i], items[i + 1]
        if (a["type"] == "para" and a.get("heading") and a.get("id") and b["type"] == "para" and b.get("id")
                and reflow._BARE_CHAPTER.fullmatch(_plain(a["runs"]).strip())):
            src = _plain(b["runs"]).strip()
            looks_title = b.get("heading") or all(r[2] for r in b["runs"] if r[0].strip())
            if src and len(src) <= 80 and src[-1] not in ".!?…\"”" and looks_title:
                def glue(x, y):
                    x = [list(r) for r in x]
                    if x and y and not _plain(x).endswith(" "):
                        x[-1][0] += " "
                    return x + [list(r) for r in y]
                a["runs"] = glue(a["runs"], b["runs"])
                if a["id"] in translations or b["id"] in translations:
                    translations[a["id"]] = glue(translations.get(a["id"], []), translations.pop(b["id"], []))
                del items[i + 1]
                joined += 1
        i += 1
    return joined


def output_names(folder, source_name):
    stem = os.path.splitext(source_name)[0]
    return (os.path.join(folder, f"{stem} - tieng Viet.docx"),
            os.path.join(folder, f"{stem} - song ngu.docx"))
