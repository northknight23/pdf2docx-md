# -*- coding: utf-8 -*-
"""Thư viện bộ truyện: mỗi bộ là một thư mục có _bo-truyen.json + sổ tay riêng của bộ.

    <thư mục bộ truyện>/
        _bo-truyen.json          {"name": "Mushoku Tensei"}
        _so-tay-bo-truyen.md     sổ tay dùng cho MỌI tập của bộ (bản chính)
        vol 23/.../<tên PDF> - ban dich/   các tập = thư mục đã xuất để dịch, nằm bên trong (sâu tối đa 3 cấp)

Một tập thuộc bộ nào = thư mục tổ tiên gần nhất có _bo-truyen.json. Mỗi tập vẫn có _so-tay-dich.md riêng
(để tải lên claude.ai), nhưng đó chỉ là BẢN SAO của sổ tay bộ: tool chép đè mỗi lần xuất, dịch tự động
hoặc nhập bản dịch. Bản sao cũ khác sổ tay bộ được giữ lại một lần dưới tên _so-tay-dich.ban-cu.md.
"""

import json
import os
import shutil

import translate

SERIES_FILE = "_bo-truyen.json"
SERIES_GLOSSARY = "_so-tay-bo-truyen.md"
BACKUP_NAME = "_so-tay-dich.ban-cu.md"
APP_DIR = os.path.dirname(os.path.abspath(__file__))
TEMPLATE = os.path.join(APP_DIR, "so-tay-mau.md")
COPY_HEADER = ("<!-- Bản sao sổ tay của bộ truyện \"{name}\" — tool tự chép đè. "
               "Muốn sửa: sửa {file} ở thư mục bộ truyện (trang Sổ tay của app). -->\n\n")
MAX_UP = 5      # tìm _bo-truyen.json lên tối đa chừng này cấp
MAX_DEPTH = 3   # tìm các tập xuống tối đa chừng này cấp


def is_series(folder):
    return bool(folder) and os.path.isfile(os.path.join(folder, SERIES_FILE))


def find_series(folder):
    """Thư mục bộ truyện chứa `folder` (kể cả chính nó), hoặc None. `folder` không cần tồn tại."""
    d = os.path.abspath(folder)
    for _ in range(MAX_UP + 1):
        if is_series(d):
            return d
        parent = os.path.dirname(d)
        if parent == d:
            break
        d = parent
    return None


def info(series_dir):
    with open(os.path.join(series_dir, SERIES_FILE), encoding="utf-8-sig") as f:
        data = json.load(f)
    data.setdefault("name", os.path.basename(series_dir))
    return data


def glossary_path(series_dir):
    return os.path.join(series_dir, SERIES_GLOSSARY)


def create(series_dir, name, glossary_from=None):
    """Tạo (hoặc đánh dấu thư mục có sẵn thành) bộ truyện. glossary_from: file sổ tay để chép làm sổ tay
    ban đầu; None → sổ tay mẫu. Không ghi đè sổ tay bộ đã có."""
    os.makedirs(series_dir, exist_ok=True)
    data = info(series_dir) if is_series(series_dir) else {}
    data["name"] = name.strip() or os.path.basename(os.path.abspath(series_dir))
    with open(os.path.join(series_dir, SERIES_FILE), "w", encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False, indent=2)
    gl = glossary_path(series_dir)
    if not os.path.exists(gl):
        src = glossary_from if glossary_from and os.path.isfile(glossary_from) else TEMPLATE
        with open(src, encoding="utf-8-sig") as f:
            text = f.read()
        text = _strip_copy_header(text).replace("{TEN_BO}", data["name"])
        with open(gl, "w", encoding="utf-8") as f:
            f.write(text)
    return data


def volumes(series_dir):
    """Các thư mục đã xuất để dịch nằm trong bộ truyện (không đi vào bên trong một tập)."""
    out = []

    def walk(d, depth):
        try:
            entries = sorted(os.scandir(d), key=lambda e: e.name.lower())
        except OSError:
            return
        for e in entries:
            if not e.is_dir() or e.name.startswith((".", "_")) or e.name.endswith(translate.PARTIAL_TAG):
                continue
            if translate.is_export_folder(e.path):
                out.append(e.path)
            elif depth < MAX_DEPTH and not is_series(e.path):  # bộ lồng trong bộ: để bộ con tự quản
                walk(e.path, depth + 1)

    walk(series_dir, 1)
    return out


def _strip_copy_header(text):
    if text.startswith("<!-- Bản sao sổ tay của bộ truyện"):
        end = text.find("-->")
        if end >= 0:
            return text[end + 3:].lstrip("\n")
    return text


def glossary_for(folder, fallback=None):
    """Sổ tay dùng cho một tập: sổ tay bộ (nếu tập nằm trong bộ truyện) → sổ tay của tập → fallback."""
    s = find_series(folder)
    if s and os.path.isfile(glossary_path(s)):
        return glossary_path(s)
    own = os.path.join(folder, translate.GLOSSARY_NAME)
    if os.path.isfile(own):
        return own
    return fallback


KEPT = "kept"  # sync_volume_glossary: không chép đè vì sổ tay bộ ngắn hơn hẳn sổ tay riêng của tập
SHRINK_LIMIT = 0.5


def sync_volume_glossary(folder, force=False):
    """Tập trong bộ truyện: chép sổ tay bộ đè lên _so-tay-dich.md của tập. Trả về True nếu có chép.
    force: bỏ qua lớp chặn bên dưới (người dùng chủ động bấm "Áp sổ tay bộ cho mọi tập").

    Lớp chặn: nếu sổ tay của tập là sổ tay riêng (không phải bản sao do tool chép) và sổ tay bộ ngắn hơn một nửa
    → KHÔNG chép đè, trả về KEPT để báo người dùng (vd. bộ vừa tạo bằng sổ tay mẫu trống trong khi các tập đã có
    sổ tay đầy đủ — chép đè sẽ làm mất hết quy tắc dịch)."""
    s = find_series(folder)
    if not s or not os.path.isfile(glossary_path(s)) or not os.path.isdir(folder):
        return False
    with open(glossary_path(s), encoding="utf-8-sig") as f:
        master = f.read()
    dest = os.path.join(folder, translate.GLOSSARY_NAME)
    if os.path.isfile(dest):
        with open(dest, encoding="utf-8-sig") as f:
            current = f.read()
        if _strip_copy_header(current) == master:
            return False
        own = not current.startswith("<!-- Bản sao sổ tay của bộ truyện")
        if own and not force and len(master.strip()) < SHRINK_LIMIT * len(current.strip()):
            return KEPT
        if own:
            import glossary
            glossary.snapshot(dest)  # sổ tay riêng: luôn cất vào lịch sử trước khi chép đè
        backup = os.path.join(folder, BACKUP_NAME)
        if not current.startswith("<!-- Bản sao sổ tay của bộ truyện") and not os.path.exists(backup):
            shutil.copyfile(dest, backup)  # sổ tay riêng người dùng từng sửa cho tập này: giữ lại một bản
    header = COPY_HEADER.format(name=info(s)["name"], file=SERIES_GLOSSARY)
    tmp = dest + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        f.write(header + master)
    os.replace(tmp, dest)
    return True


def summary(series_dir):
    """Thông tin bộ truyện + tiến độ từng tập (nhẹ: không đọc ảnh)."""
    import autotranslate
    import glossary
    data = info(series_dir)
    gl = glossary_path(series_dir)
    master = None
    if os.path.isfile(gl):
        with open(gl, encoding="utf-8-sig") as f:
            master = f.read()
    vols = []
    for v in volumes(series_dir):
        try:
            m, _todo, missing, total = autotranslate.plan(v)
            vols.append({"folder": os.path.normpath(v), "source": m.get("source", ""), "total": total, "done": total - missing,
                         "chapters": len(m.get("chapters", [])),
                         "has_output": any(f.endswith(" - tieng Viet.docx") for f in os.listdir(v)),
                         "glossary_state": glossary.volume_state(v, master) if master is not None else ""})
        except (OSError, ValueError, KeyError) as e:
            vols.append({"folder": v, "source": "", "total": 0, "done": 0, "chapters": 0, "error": str(e)})
    return {"dir": os.path.abspath(series_dir), "name": data["name"], "glossary": os.path.normpath(gl),
            "glossary_lines": len(master.splitlines()) if master is not None else 0, "volumes": vols, "done": sum(v["done"] for v in vols), "total": sum(v["total"] for v in vols)}
