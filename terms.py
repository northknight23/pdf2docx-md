# -*- coding: utf-8 -*-
"""Kiểm tra thuật ngữ của một tập:

1. Từ mới — tên riêng / thuật ngữ viết hoa trong bản tiếng Anh mà sổ tay CHƯA nhắc tới ở đâu cả. Nên điền
   cách dịch vào sổ tay TRƯỚC khi dịch để Claude dịch thống nhất ngay từ đầu.
2. Dịch lệch — đoạn có thuật ngữ trong bảng "## Thuật ngữ" của sổ tay nhưng bản dịch không chứa cách dịch đã quy định.

Bảng thuật ngữ: | Tiếng Anh | Tiếng Việt | …, nhiều mục trên một dòng ngăn bằng " · " (ghép theo thứ tự),
ghi chú trong ngoặc bị bỏ qua, "A, B" ở cột tiếng Anh = hai cách viết cùng một thuật ngữ.
Từ bỏ qua (không phải thuật ngữ, hoặc chấp nhận nhiều cách dịch): _thuat-ngu-bo-qua.txt cạnh sổ tay.
"""

import os
import re
import unicodedata
from collections import defaultdict

import autotranslate
import series
import translate

IGNORE_NAME = "_thuat-ngu-bo-qua.txt"
MAX_CANDIDATES = 200

# Từ hay viết hoa đầu câu / trong hội thoại nhưng không phải thuật ngữ
_STOP = set("""
a an and are as at be but by do did does for from had has have he her hers him his how i i'd i'll i'm i've if in
into is it it's its just me my no not now of oh ok okay on or our she so than that that's the their them then there
these they this those to too up us was we well were what when where which while who why will with yes you your
yeah huh hmm ah eh uh um hey wait still even though because after before again also all any both each every
here how however maybe more most much never nothing once only other perhaps really right some something soon
sure thank thanks very what's let's don't can't won't didn't isn't wasn't aren't couldn't wouldn't shouldn't
mr mrs ms miss sir lady lord master mister chapter part prologue epilogue interlude afterword volume
monday tuesday wednesday thursday friday saturday sunday january february march april may june july august
september october november december
""".split())
_CONNECT = {"of", "the", "de", "von", "van", "la", "le", "du"}
_WORD = re.compile(r"[A-Za-z][A-Za-z'’\-]*")
_SENT_END = re.compile(r"[.!?…:;\"“”‘’—–(\[]\s*$")


def _norm(s):
    return unicodedata.normalize("NFC", s).replace("’", "'").replace("‘", "'").casefold()


def _ascii_quotes(s):
    return s.replace("’", "'").replace("‘", "'")


def _glossary_file(folder):
    return series.glossary_for(folder, os.path.join(series.APP_DIR, "so-tay-dich.md"))


def _ignore_path(folder):
    g = _glossary_file(folder)
    return os.path.join(os.path.dirname(g) if g else folder, IGNORE_NAME)


def load_ignored(folder):
    p = _ignore_path(folder)
    if not os.path.isfile(p):
        return set()
    with open(p, encoding="utf-8-sig") as f:
        return {_norm(line.strip()) for line in f if line.strip() and not line.startswith("#")}


def ignore(folder, term):
    p = _ignore_path(folder)
    new = not os.path.exists(p)
    with open(p, "a", encoding="utf-8") as f:
        if new:
            f.write("# Không coi là thuật ngữ / chấp nhận nhiều cách dịch (trang Thuật ngữ). Mỗi dòng một từ.\n")
        f.write(term.strip() + "\n")


# ---------------------------------------------------------------------------
# Đọc bảng thuật ngữ
# ---------------------------------------------------------------------------

def _clean_cell(text):
    text = re.sub(r"\([^)]*\)", "", text)       # ghi chú trong ngoặc
    text = re.split(r"\s+—\s+|\.\s|\"|“", text)[0]  # phần ghi chú sau gạch dài / dấu chấm / ngoặc kép
    return text.replace("*", "").strip(" .;")


def glossary_terms(path):
    """[(cách viết tiếng Anh, [cách dịch tiếng Việt chấp nhận])] từ bảng trong mục "Thuật ngữ"."""
    if not path or not os.path.isfile(path):
        return []
    out, active = [], False
    with open(path, encoding="utf-8-sig") as f:
        for line in f:
            if line.startswith("#"):
                active = "thuật ngữ" in line.lower()
                continue
            if not active or not line.strip().startswith("|"):
                continue
            cells = [c.strip() for c in line.strip().strip("|").split("|")]
            if len(cells) < 2 or set(cells[0]) <= set("-: ") or cells[0].lower() in ("tiếng anh", "english"):
                continue
            en_parts = [_clean_cell(p) for p in cells[0].split("·")]
            vi_parts = [_clean_cell(p) for p in cells[1].split("·")]
            if len(vi_parts) == 1:
                # chữ trong ngoặc kép ở cột tiếng Việt = cách dịch cũng chấp nhận ("ma pháp" cũng chấp nhận)
                extra = re.findall(r'["“]([^"”]+)["”]', cells[1])
                vi_parts = [" / ".join([vi_parts[0], *extra])] if extra else vi_parts
                pairs = [(e, vi_parts[0]) for e in en_parts]
            elif len(vi_parts) == len(en_parts):
                pairs = list(zip(en_parts, vi_parts))
            else:
                continue  # không ghép được chắc chắn
            for en, vi in pairs:
                if not vi:
                    continue
                for alt in en.split(","):
                    alt = alt.strip()
                    # chỉ nhận cụm chữ Latinh thuần (bỏ dòng mô tả bằng tiếng Việt như "Tên phép, tên nhóm…")
                    if alt and re.fullmatch(r"[A-Za-z][A-Za-z'’\- ]*", alt):
                        out.append((alt, [v.strip() for v in vi.split(" / ") if v.strip()]))
    return out


# ---------------------------------------------------------------------------
# Từ mới
# ---------------------------------------------------------------------------

def _phrases(text):
    """[(cụm từ viết hoa, ở đầu câu?)] trong một đoạn."""
    words = [(m.group(0), m.start()) for m in _WORD.finditer(text)]
    out, i = [], 0
    while i < len(words):
        w, pos = words[i]
        if not w[0].isupper():
            i += 1
            continue
        start_sentence = pos == 0 or bool(_SENT_END.search(text[:pos])) or not text[:pos].strip()
        seq = [w]
        j = i + 1
        while j < len(words):
            nxt, npos = words[j]
            gap = text[words[j - 1][1] + len(words[j - 1][0]):npos]
            if gap.strip():  # có dấu câu giữa hai từ → hết cụm
                break
            if nxt[0].isupper():
                seq.append(nxt)
                j += 1
            elif nxt.lower() in _CONNECT:
                # "of", "of the" nối hai phần viết hoa: "Fangs of the Black Wolf"
                k = j
                while (k < len(words) and k - j < 2 and words[k][0].lower() in _CONNECT
                       and not text[words[k - 1][1] + len(words[k - 1][0]):words[k][1]].strip()):
                    k += 1
                if (k < len(words) and words[k][0][0].isupper()
                        and not text[words[k - 1][1] + len(words[k - 1][0]):words[k][1]].strip()):
                    seq.extend(w for w, _ in words[j:k + 1])
                    j = k + 1
                else:
                    break
            else:
                break
        # bỏ từ dừng ở đầu cụm ("The Demon King" → "Demon King", "But Roxy" → "Roxy")
        if seq:
            seq[-1] = re.sub(r"['’]s?$", "", seq[-1])  # "Rudeus’s" → "Rudeus", "Adventurers’" giữ nguyên ở giữa cụm
        while seq and _ascii_quotes(seq[0]).lower() in _STOP:
            seq.pop(0)
            start_sentence = False
        while seq and seq[-1].lower() in _CONNECT:
            seq.pop()
        if seq:
            out.append((" ".join(seq).strip("'’-"), start_sentence))
        i = j
    return out


def candidates(folder, m=None, done=None):
    m = m or _manifest(folder)
    done = done if done is not None else autotranslate.existing_translations(folder)
    gpath = _glossary_file(folder)
    known_text = ""
    if gpath and os.path.isfile(gpath):
        with open(gpath, encoding="utf-8-sig") as f:
            known_text = _norm(f.read())
    ignored = load_ignored(folder)
    skipped_ids = _skipped_ids(folder, m)

    stats = defaultdict(lambda: {"count": 0, "mid": 0, "ids": []})
    lower_count = defaultdict(int)
    sources = {}
    for it in m["items"]:
        if not it.get("id") or it["id"] in skipped_ids:
            continue
        text = translate._plain(it["runs"])
        sources[it["id"]] = text
        for w in _WORD.findall(text):
            if w.islower():
                lower_count[w] += 1
        for phrase, initial in _phrases(text):
            s = stats[phrase]
            s["count"] += 1
            s["mid"] += 0 if initial else 1
            if len(s["ids"]) < 50:
                s["ids"].append(it["id"])

    out = []
    for phrase, s in stats.items():
        key = _norm(phrase)
        single = " " not in phrase
        if key in ignored or len(phrase) < 3:
            continue
        if single and (_ascii_quotes(phrase).lower() in _STOP or "'" in _ascii_quotes(phrase) or s["mid"] == 0):
            continue
        if single and lower_count[phrase.lower()] >= s["count"]:
            continue  # danh từ thường viết hoa đầu câu
        if s["count"] < 2:
            continue
        singular = re.sub(r"(?:es|s)$", "", key)
        if any(re.search(r"(?<![\w])" + re.escape(k) + r"(?![\w])", known_text) for k in {key, singular} if len(k) >= 3):
            continue  # sổ tay đã nhắc tới (kể cả dạng số ít)
        content = [w for w in key.split() if w not in _CONNECT]
        if not single and all(re.search(r"(?<![\w])" + re.escape(re.sub(r"(?:es|s)$", "", w)) + r"s?(?![\w])",
                                        known_text) for w in content):
            continue  # mọi từ đều đã biết: "Dragon God Orsted" = danh hiệu + tên đã có trong sổ tay
        with_tr = [i for i in s["ids"] if done.get(i)]
        kept = sum(1 for i in with_tr if phrase in done[i])
        ex_id = s["ids"][0]
        out.append({"term": phrase, "count": s["count"], "translated": len(with_tr), "kept": kept,
                    "example_id": ex_id, "example": _snippet(sources[ex_id], phrase),
                    "chapter": _chapter_of(m, ex_id)})
    out.sort(key=lambda c: (-c["count"], c["term"]))
    return out[:MAX_CANDIDATES]


def _snippet(text, phrase, width=90):
    i = text.find(phrase)
    if i < 0:
        return text[:width]
    a = max(0, i - width // 2)
    b = min(len(text), i + len(phrase) + width // 2)
    return ("…" if a else "") + text[a:b].strip() + ("…" if b < len(text) else "")


# ---------------------------------------------------------------------------
# Dịch lệch
# ---------------------------------------------------------------------------

def mismatches(folder, m=None, done=None):
    """Thuật ngữ trong sổ tay mà bản dịch không theo: [{en, vi, count, total, chapters: [{file, ids}]}]."""
    m = m or _manifest(folder)
    done = done if done is not None else autotranslate.existing_translations(folder)
    terms = [(en, vis) for en, vis in glossary_terms(_glossary_file(folder)) if _norm(en) not in load_ignored(folder)]
    patterns = [(en, vis, re.compile(r"(?<![A-Za-z])" + re.escape(_ascii_quotes(en)) + r"(?:s|es)?(?![A-Za-z])",
                                      0 if any(c.isupper() for c in en) else re.I)) for en, vis in terms]
    skipped_ids = _skipped_ids(folder, m)
    hits = defaultdict(lambda: {"count": 0, "total": 0, "by_file": defaultdict(list), "vi": None})
    chapter_of = _chapter_map(m)
    for it in m["items"]:
        pid = it.get("id")
        if not pid or pid in skipped_ids or not done.get(pid):
            continue
        src = _ascii_quotes(translate._plain(it["runs"]))
        found = []
        for en, vis, pat in patterns:
            for mt in pat.finditer(src):
                found.append((mt.start(), mt.end(), en, vis))
        # bỏ chỗ khớp nằm trọn trong một thuật ngữ dài hơn ("Mage" trong "Mage Guild")
        found = [f for f in found if not any(g[0] <= f[0] and f[1] <= g[1] and (g[1] - g[0]) > (f[1] - f[0])
                                             for g in found)]
        tr = _norm(translate._plain(translate.md_to_runs(done[pid])))
        for en in {f[2] for f in found}:
            vis = next(f[3] for f in found if f[2] == en)
            h = hits[en]
            h["vi"] = vis
            h["total"] += 1
            if not any(_norm(v) in tr for v in vis):
                h["count"] += 1
                h["by_file"][chapter_of.get(pid, "")].append(pid)
    out = []
    for en, h in hits.items():
        if h["count"]:
            out.append({"en": en, "vi": " / ".join(h["vi"]), "count": h["count"], "total": h["total"],
                        "chapters": [{"file": f, "ids": ids} for f, ids in sorted(h["by_file"].items())]})
    out.sort(key=lambda x: (-x["count"], x["en"]))
    return out


# ---------------------------------------------------------------------------
# Thêm vào sổ tay
# ---------------------------------------------------------------------------

def _sync_after_edit(folder):
    """Sổ tay vừa sửa: tập thuộc bộ → chép sổ tay bộ cho mọi tập (giữ lớp chặn sổ tay riêng dài hơn); không thì thôi."""
    s = series.find_series(folder)
    if s:
        import glossary
        glossary.sync_series(s)
    series.sync_volume_glossary(folder)


def add_term(folder, en, vi):
    """Thêm một dòng | en | vi | vào cuối bảng của mục "Thuật ngữ" trong sổ tay (sổ tay bộ nếu tập thuộc bộ).
    Không có bảng → tạo bảng mới cuối mục; không có mục → thêm mục mới cuối file. Trả về đường dẫn sổ tay."""
    path = _glossary_file(folder)
    if not path:
        path = os.path.join(folder, translate.GLOSSARY_NAME)
    text = ""
    if os.path.isfile(path):
        with open(path, encoding="utf-8-sig") as f:
            text = f.read()
    lines = text.split("\n")
    row = f"| {en.strip()} | {vi.strip()} |"
    sec = next((i for i, l in enumerate(lines) if l.startswith("#") and "thuật ngữ" in l.lower()), None)
    if sec is None:
        lines += ["", "## Thuật ngữ", "", "| Tiếng Anh | Tiếng Việt |", "|---|---|", row, ""]
    else:
        end = next((i for i in range(sec + 1, len(lines)) if lines[i].startswith("#")), len(lines))
        table_rows = [i for i in range(sec + 1, end) if lines[i].strip().startswith("|")]
        if table_rows:
            lines.insert(table_rows[-1] + 1, row)
        else:
            insert_at = end
            while insert_at > sec + 1 and not lines[insert_at - 1].strip():
                insert_at -= 1
            lines[insert_at:insert_at] = ["", "| Tiếng Anh | Tiếng Việt |", "|---|---|", row]
    import glossary
    glossary.save(path, "\n".join(lines))
    _sync_after_edit(folder)
    return path


def add_banned(folder, bad, good=""):
    """Thêm dòng "- sai → đúng" vào mục "Từ cấm" của sổ tay (sổ tay bộ nếu tập thuộc bộ), sau dòng từ cấm cuối.
    Đã có đúng từ sai đó → không thêm. Trả về (đường dẫn sổ tay, có thêm không)."""
    path = _glossary_file(folder)
    if not path:
        path = os.path.join(folder, translate.GLOSSARY_NAME)
    text = ""
    if os.path.isfile(path):
        with open(path, encoding="utf-8-sig") as f:
            text = f.read()
    bad, good = " ".join(bad.split()), " ".join(good.split())
    lines = text.split("\n")
    row = f"- {bad} → {good}" if good else f"- {bad}"
    bullet = re.compile(r"^\s*[-*]\s*(.+?)\s*(?:(?:→|->|=>)\s*(.+?))?\s*$")
    sec = next((i for i, l in enumerate(lines) if l.startswith("#") and l.lstrip("#").strip().lower().startswith("từ cấm")), None)
    if sec is None:
        while lines and not lines[-1].strip():
            lines.pop()
        lines += ["", "## Từ cấm", "",
                  "Tool tự kiểm tra các từ dưới đây trong bản dịch (mỗi dòng: `- từ sai → từ đúng`).", "", row, ""]
    else:
        end = next((i for i in range(sec + 1, len(lines)) if lines[i].startswith("#")), len(lines))
        rows = [i for i in range(sec + 1, end) if bullet.match(lines[i])]
        if any(bullet.match(lines[i]).group(1).strip("`\"“”") == bad for i in rows):
            return path, False
        if rows:
            lines.insert(rows[-1] + 1, row)
        else:
            at = end
            while at > sec + 1 and not lines[at - 1].strip():
                at -= 1
            lines[at:at] = ["", row]
    import glossary
    glossary.save(path, "\n".join(lines))
    _sync_after_edit(folder)
    return path, True


# ---------------------------------------------------------------------------

def _manifest(folder):
    import json
    with open(os.path.join(folder, translate.DATA_DIR, "book.json"), encoding="utf-8") as f:
        return json.load(f)


def _skipped_ids(folder, m):
    skipped = translate.load_skipped(folder)
    return {i for ch in m["chapters"] if ch["file"] in skipped for i in ch["ids"]}


def _chapter_map(m):
    return {i: ch["file"] for ch in m["chapters"] for i in ch["ids"]}


def _chapter_of(m, pid):
    return _chapter_map(m).get(pid, "")


def report(folder):
    m = _manifest(folder)
    done = autotranslate.existing_translations(folder)
    g = _glossary_file(folder)
    return {"glossary": g, "terms": len(glossary_terms(g)),
            "candidates": candidates(folder, m, done), "mismatches": mismatches(folder, m, done)}
