# -*- coding: utf-8 -*-
"""Trang Biên tập: đọc từng chương (gốc ↔ bản dịch), lưu chỗ sửa tay, đánh dấu đã soát, dịch lại một đoạn.

Chỗ sửa tay lưu ở da-dich/_sua-tay.md (cùng định dạng "[#0001] …"); translate.done_files() luôn áp dụng file này
sau cùng nên sửa tay thắng mọi bản dịch khác, kể cả dịch tự động hay file Claude trả về sau đó.
Đoạn đã soát lưu ở _da-soat.json của thư mục dịch.
"""

import json
import os
import shutil
import tempfile

import autotranslate
import series
import translate


def _manifest(folder):
    with open(os.path.join(folder, translate.DATA_DIR, "book.json"), encoding="utf-8") as f:
        return json.load(f)


def load_reviewed(folder):
    path = os.path.join(folder, translate.REVIEW_NAME)
    try:
        with open(path, encoding="utf-8") as f:
            return set(json.load(f).get("ids", []))
    except (OSError, ValueError):
        return set()


def _save_reviewed(folder, ids):
    path = os.path.join(folder, translate.REVIEW_NAME)
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump({"ids": sorted(ids)}, f)
    os.replace(tmp, path)


def load_edits(folder):
    path = os.path.join(folder, translate.DONE_DIR, translate.EDIT_NAME)
    if not os.path.isfile(path):
        return {}
    with open(path, encoding="utf-8-sig") as f:
        return translate.parse_translation(f.read())


def load_chapter(folder, chapter_file):
    """Các đoạn của một chương: mã, cấp tiêu đề, gốc (markdown), bản dịch hiện hành, đã soát, đã sửa tay, vấn đề."""
    m = _manifest(folder)
    width = m["id_width"]
    ch = next((c for c in m["chapters"] if c["file"] == chapter_file), None)
    if ch is None:
        raise KeyError(chapter_file)
    items = {it["id"]: it for it in m["items"] if it.get("id")}
    done = autotranslate.existing_translations(folder)
    edits = load_edits(folder)
    reviewed = load_reviewed(folder)
    rules = translate._load_glossary_rules(folder)
    paras = []
    for i in ch["ids"]:
        it = items.get(i)
        if not it:
            continue
        src_plain = translate._plain(it["runs"])
        tr = done.get(i, "")
        paras.append({
            "id": i, "code": f"{i:0{width}d}", "heading": it.get("heading", 0),
            "source": translate.runs_to_md(it["runs"]), "translation": tr,
            "reviewed": i in reviewed, "edited": i in edits,
            "flags": [{"key": k, "params": p} for k, p in translate.paragraph_flags(src_plain, tr, rules)],
        })
    return {"file": ch["file"], "title": ch["title"], "paragraphs": paras,
            "skipped": ch["file"] in translate.load_skipped(folder)}


def save(folder, edits=None, reviewed_on=(), reviewed_off=()):
    """Ghi chỗ sửa tay (mã → markdown; chuỗi rỗng = bỏ chỗ sửa của đoạn đó) và trạng thái đã soát."""
    m = _manifest(folder)
    width = m["id_width"]
    if edits:
        cur = load_edits(folder)
        for k, v in edits.items():
            k = int(k)
            if v and v.strip():
                cur[k] = " ".join(v.split("\n")).strip()  # mỗi đoạn một dòng, như mọi file trong da-dich/
            else:
                cur.pop(k, None)
        done_dir = os.path.join(folder, translate.DONE_DIR)
        os.makedirs(done_dir, exist_ok=True)
        path = os.path.join(done_dir, translate.EDIT_NAME)
        if cur:
            tmp = path + ".tmp"
            with open(tmp, "w", encoding="utf-8") as f:
                f.write("<!-- Sửa tay ở trang Biên tập. File này luôn thắng các bản dịch khác. -->\n\n")
                f.write("\n\n".join(f"[#{k:0{width}d}] {cur[k]}" for k in sorted(cur)) + "\n")
            os.replace(tmp, path)
        elif os.path.exists(path):
            os.remove(path)
    if reviewed_on or reviewed_off:
        ids = load_reviewed(folder)
        ids |= {int(x) for x in reviewed_on}
        ids -= {int(x) for x in reviewed_off}
        _save_reviewed(folder, ids)


def retranslate(folder, pid, note="", model="opus"):
    """Nhờ Claude dịch lại một đoạn (kèm ghi chú của người biên tập). Trả về markdown; KHÔNG tự lưu."""
    exe = autotranslate.find_claude()
    if not exe:
        raise autotranslate.CliError("err_cli_missing")
    m = _manifest(folder)
    width = m["id_width"]
    pid = int(pid)
    items = {it["id"]: it for it in m["items"] if it.get("id")}
    if pid not in items:
        raise KeyError(pid)
    done = autotranslate.existing_translations(folder)
    series.sync_volume_glossary(folder)
    glossary = series.glossary_for(folder, os.path.join(series.APP_DIR, "so-tay-dich.md"))
    sys_text = ""
    if glossary and os.path.isfile(glossary):
        with open(glossary, encoding="utf-8-sig") as f:
            sys_text = f.read()

    before = sorted(i for i in done if i < pid)[-autotranslate.CONTEXT_PARAS:]
    after = sorted(i for i in done if i > pid)[:3]
    it = items[pid]
    prefix = "#" * it.get("heading", 0) + " " if it.get("heading") else ""
    parts = []
    if before:
        parts.append("Ngữ cảnh — các đoạn ngay trước, đã dịch (KHÔNG dịch lại):\n\n"
                     + "\n\n".join(f"[#{i:0{width}d}] {done[i]}" for i in before))
    if after:
        parts.append("Ngữ cảnh — các đoạn ngay sau, đã dịch (KHÔNG dịch lại):\n\n"
                     + "\n\n".join(f"[#{i:0{width}d}] {done[i]}" for i in after))
    parts.append("---")
    parts.append(f"Dịch lại MỘT đoạn sau:\n\n{prefix}[#{pid:0{width}d}] {translate.runs_to_md(it['runs'])}")
    if done.get(pid):
        parts.append(f"Bản dịch hiện tại (người biên tập chưa hài lòng):\n\n[#{pid:0{width}d}] {done[pid]}")
    if note.strip():
        parts.append(f"Yêu cầu của người biên tập: {note.strip()}")
    prompt = "\n\n".join(parts) + "\n"

    workdir = tempfile.mkdtemp(prefix="claude-sua-")
    try:
        system_file = os.path.join(workdir, "system.md")
        with open(system_file, "w", encoding="utf-8") as f:
            f.write(sys_text + autotranslate.AUTO_RULES)
        text = autotranslate.call_claude(exe, system_file, prompt, model, workdir)
    finally:
        shutil.rmtree(workdir, ignore_errors=True)
    parsed = translate.parse_translation(text)
    if parsed.get(pid, "").strip():
        return parsed[pid].strip()
    # Claude quên mã → lấy cả câu trả lời (bỏ dòng trống, gộp một dòng)
    return " ".join(line.strip() for line in text.splitlines() if line.strip())
