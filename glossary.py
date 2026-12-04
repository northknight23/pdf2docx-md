# -*- coding: utf-8 -*-
"""Lưu sổ tay kèm lịch sử + trạng thái sổ tay của từng tập.

Mọi lần lưu sổ tay (trang Sổ tay, thêm thuật ngữ, thêm từ cấm, lấy sổ tay của tập cho cả bộ…) đều đi qua save():
bản cũ được cất vào thư mục _so-tay-lich-su/<tên file>/ cạnh sổ tay (giữ KEEP bản gần nhất), rồi mới ghi bản mới.

Trạng thái sổ tay của một tập trong bộ truyện (status):
    synced      bản sao trong tập giống hệt sổ tay bộ
    outdated    bản sao cũ / chưa có — lần xuất, dịch hoặc nhập sau tool sẽ chép đè bản mới
    own_richer  tập có sổ tay riêng dài hơn hẳn sổ tay bộ → tool KHÔNG chép đè (sợ mất quy tắc), cần người dùng chọn
"""

import datetime
import os
import re

import series
import translate

HISTORY_DIR = "_so-tay-lich-su"
KEEP = 30
TOOL_GLOSSARY = os.path.join(series.APP_DIR, "so-tay-dich.md")


def _read(path):
    with open(path, encoding="utf-8-sig") as f:
        return f.read()


def _write(path, text):
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    os.replace(tmp, path)


def _lines(text):
    return len(text.splitlines())


def history_dir(path):
    stem = os.path.splitext(os.path.basename(path))[0]
    return os.path.join(os.path.dirname(os.path.abspath(path)), HISTORY_DIR, stem)


def snapshot(path):
    """Cất bản hiện tại của `path` vào lịch sử (nếu khác bản mới nhất đã cất). Trả về mã bản đã cất hoặc None."""
    if not os.path.isfile(path):
        return None
    text = _read(path)
    d = history_dir(path)
    items = history(path)
    if items and _read(os.path.join(d, items[0]["id"])) == text:
        return None
    os.makedirs(d, exist_ok=True)
    vid = datetime.datetime.now().strftime("%Y%m%d-%H%M%S-%f") + ".md"
    _write(os.path.join(d, vid), text)
    for old in history(path)[KEEP:]:
        try:
            os.remove(os.path.join(d, old["id"]))
        except OSError:
            pass
    return vid


def save(path, text):
    """Ghi sổ tay, cất bản cũ vào lịch sử. Trả về False nếu nội dung không đổi."""
    text = text.replace("\r\n", "\n")
    if os.path.isfile(path) and _read(path) == text:
        return False
    snapshot(path)
    _write(path, text)
    return True


def history(path):
    """Các bản đã cất của `path`, mới nhất trước: [{id, time, lines, size}]."""
    d = history_dir(path)
    if not os.path.isdir(d):
        return []
    out = []
    for name in sorted(os.listdir(d), reverse=True):
        if not name.endswith(".md"):
            continue
        p = os.path.join(d, name)
        try:
            t = datetime.datetime.strptime(name[:-3], "%Y%m%d-%H%M%S-%f")
            text = _read(p)
        except (ValueError, OSError):
            continue
        out.append({"id": name, "time": t.isoformat(timespec="seconds"), "lines": _lines(text), "size": len(text)})
    return out


def version(path, vid):
    if os.path.basename(vid) != vid or not vid.endswith(".md"):
        raise ValueError(vid)
    return _read(os.path.join(history_dir(path), vid))


# ---------------------------------------------------------------------------
# Trạng thái + đồng bộ trong bộ truyện
# ---------------------------------------------------------------------------

def volume_state(folder, master=None):
    """Trạng thái bản sao sổ tay của một tập thuộc bộ (xem đầu file). master: nội dung sổ tay bộ (đọc sẵn)."""
    s = series.find_series(folder)
    if not s or not os.path.isfile(series.glossary_path(s)):
        return None
    if master is None:
        master = _read(series.glossary_path(s))
    dest = os.path.join(folder, translate.GLOSSARY_NAME)
    if not os.path.isfile(dest):
        return "outdated"
    current = _read(dest)
    if series._strip_copy_header(current) == master:
        return "synced"
    own = not current.startswith("<!-- Bản sao sổ tay của bộ truyện")
    if own and len(master.strip()) < series.SHRINK_LIMIT * len(current.strip()):
        return "own_richer"
    return "outdated"


def status(folder):
    """Sổ tay nào đang áp cho tập `folder` + trạng thái bản sao trong tập."""
    s = series.find_series(folder)
    own = os.path.join(folder, translate.GLOSSARY_NAME)
    own_lines = _lines(_read(own)) if os.path.isfile(own) else 0
    if s and os.path.isfile(series.glossary_path(s)):
        gl = series.glossary_path(s)
        master = _read(gl)
        return {"applies": "series", "path": os.path.normpath(gl), "lines": _lines(master),
                "series": os.path.normpath(s), "series_name": series.info(s)["name"],
                "volume_lines": own_lines, "state": volume_state(folder, master)}
    if own_lines:
        return {"applies": "volume", "path": os.path.normpath(own), "lines": own_lines, "state": "none"}
    tool = TOOL_GLOSSARY if os.path.isfile(TOOL_GLOSSARY) else ""
    return {"applies": "tool", "path": tool, "lines": _lines(_read(tool)) if tool else 0, "state": "none"}


def sync_series(series_dir, force=False):
    """Chép sổ tay bộ cho mọi tập. force: chép đè cả sổ tay riêng dài hơn (bản riêng được cất vào lịch sử).
    Trả về {"updated": số tập được chép, "kept": [tập bị giữ nguyên vì sổ tay riêng dài hơn]}."""
    updated, kept = 0, []
    for v in series.volumes(series_dir):
        r = series.sync_volume_glossary(v, force=force)
        if r is series.KEPT:
            kept.append(os.path.normpath(v))
        elif r:
            updated += 1
    return {"updated": updated, "kept": kept}


def adopt(folder):
    """Lấy sổ tay riêng của tập `folder` làm sổ tay bộ (bản cũ của sổ tay bộ vào lịch sử), rồi chép cho mọi tập."""
    s = series.find_series(folder)
    own = os.path.join(folder, translate.GLOSSARY_NAME)
    if not s or not os.path.isfile(own):
        raise FileNotFoundError(own)
    text = series._strip_copy_header(_read(own))
    gl = series.glossary_path(s)
    save(gl, text)
    res = sync_series(s)
    res["glossary"] = os.path.normpath(gl)
    return res


def save_and_sync(path, text):
    """Lưu từ trang Sổ tay: nếu là sổ tay bộ thì chép cho các tập luôn."""
    changed = save(path, text)
    res = {"saved": changed, "updated": 0, "kept": []}
    d = os.path.dirname(os.path.abspath(path))
    if os.path.basename(path) == series.SERIES_GLOSSARY and series.is_series(d):
        res.update(sync_series(d))
    return res


# ---------------------------------------------------------------------------
# Kiểm tra trước khi lưu (cùng cách đọc với terms.glossary_terms và translate._load_glossary_rules)
# ---------------------------------------------------------------------------

_BULLET = re.compile(r"^\s*[-*]\s*(.+?)\s*(?:(?:→|->|=>)\s*(.+?))?\s*$")


def _cells(line):
    return [c.strip() for c in line.strip().strip("|").split("|")]


def _is_separator(cells):
    return all(set(c) <= set("-: ") for c in cells)


def check(text):
    """Lỗi hay gặp trong sổ tay: [{"key": khoá i18n, "params": {...}}]. Không sửa gì."""
    import terms
    issues = []
    section = ""
    header_n = None
    seen = {}       # thuật ngữ (casefold) → (dòng, cách dịch)
    banned = {}     # từ cấm (casefold) → dòng
    for no, line in enumerate(text.replace("\r\n", "\n").split("\n"), 1):
        if line.startswith("#"):
            title = line.lstrip("#").strip().lower()
            section = ("terms" if "thuật ngữ" in title else "banned" if title.startswith("từ cấm")
                       else "address" if title.startswith("xưng hô") and line.startswith("## ") else "")
            header_n = None
            continue
        if section in ("terms", "address") and line.strip().startswith("|"):
            cells = _cells(line)
            if header_n is None:
                header_n = len(cells)
                continue
            if _is_separator(cells):
                continue
            if len(cells) != header_n:
                issues.append({"key": "gl_chk_cells", "params": {"line": no, "n": header_n, "got": len(cells),
                                                                "text": line.strip()[:80]}})
            if section != "terms" or len(cells) < 2:
                continue
            en_parts = [terms._clean_cell(x) for x in cells[0].split("·")]
            vi_parts = [terms._clean_cell(x) for x in cells[1].split("·")]
            if len(vi_parts) > 1 and len(vi_parts) != len(en_parts):
                issues.append({"key": "gl_chk_pair", "params": {"line": no, "en": len(en_parts), "vi": len(vi_parts),
                                                               "text": line.strip()[:80]}})
                continue
            pairs = list(zip(en_parts, vi_parts)) if len(vi_parts) > 1 else [(e, vi_parts[0]) for e in en_parts]
            for en, vi in pairs:
                for alt in en.split(","):
                    alt = alt.strip()
                    if not alt or not re.fullmatch(r"[A-Za-z][A-Za-z'’\- ]*", alt):
                        continue
                    k = alt.casefold()
                    if k in seen:
                        first, vi0 = seen[k]
                        same = vi0.casefold() == vi.casefold()
                        issues.append({"key": "gl_chk_dup" if same else "gl_chk_conflict",
                                       "params": {"term": alt, "line": no, "first": first, "vi": vi, "vi0": vi0}})
                    else:
                        seen[k] = (no, vi)
        elif section == "banned":
            m = _BULLET.match(line)
            if not m:
                continue
            bad = m.group(1).strip("`\"“”")
            if "(" in bad or ")" in bad:
                issues.append({"key": "gl_chk_banned_note", "params": {"line": no, "text": line.strip()[:80]}})
            k = bad  # từ cấm phân biệt hoa/thường khi có chữ hoa (như tool kiểm tra)
            if k in banned:
                issues.append({"key": "gl_chk_banned_dup", "params": {"line": no, "first": banned[k], "text": bad}})
            else:
                banned[k] = no
    return issues
