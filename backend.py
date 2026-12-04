# -*- coding: utf-8 -*-
"""Cầu nối cho giao diện WPF: gọi phần xử lý Python qua dòng lệnh, trả kết quả dạng JSON.

    py backend.py run              job JSON đọc từ stdin; mỗi tin nhắn tiến độ là một dòng JSON trên stdout
    py backend.py info <pdf> <png> thông tin PDF + ảnh trang 1 (ghi ra file png)
    py backend.py status <thư mục> tiến độ dịch từng chương + cảnh báo kiểm tra
    py backend.py images <thư mục> danh sách ảnh gốc / ảnh thay thế
    py backend.py env              môi trường: Python, thư viện thiếu, Word, Claude Code
    py backend.py strings          chuỗi giao diện (i18n.STRINGS)
    py backend.py cleanup <out>    xoá file dở dang sau khi Huỷ
    py backend.py wordpids         PID các Word tự động hoá đang chạy
    py backend.py killword <pid>…  kill các WINWORD.EXE đó

Tin nhắn của lệnh `run` (một JSON mỗi dòng):
    {"type": "progress", "pct": 42.0, "key": "st_reflow", "params": {...}}
    {"type": "status", "key": ..., "params": {...}}
    {"type": "warn", "key": ..., "params": {...}}
    {"type": "word_pid", "pid": 1234}
    {"type": "done", "path": ..., "key": "st_done", "params": {...}}
    {"type": "error", "key": ..., "params": {...}}
Các lệnh khác in đúng một dòng JSON; lỗi có khoá i18n → {"error": key, "params": {...}}.
"""

import json
import os
import sys

APP_DIR = os.path.dirname(os.path.abspath(__file__))
if APP_DIR not in sys.path:
    sys.path.insert(0, APP_DIR)

_out = None  # stdout thật (chỉ dành cho JSON); stdout của Python trỏ sang stderr


def _claim_stdout():
    """Thư viện (pdf2docx, logging) có thể in ra stdout → làm hỏng dòng JSON.
    Giữ một bản sao của stdout cho JSON, còn fd 1 và sys.stdout trỏ sang stderr."""
    global _out
    sys.stdout.flush()
    fd = os.dup(1)
    os.dup2(2, 1)
    _out = open(fd, "w", encoding="utf-8", newline="\n", buffering=1)
    sys.stdout = sys.stderr


def emit(obj):
    _out.write(json.dumps(obj, ensure_ascii=False, default=str) + "\n")
    _out.flush()


class _JsonQueue:
    """Thay cho multiprocessing.Queue của converter.run_job: mỗi put() in một dòng JSON."""

    def put(self, msg):
        kind = msg[0]
        if kind == "progress":
            emit({"type": kind, "pct": msg[1], "key": msg[2], "params": msg[3]})
        elif kind in ("status", "warn", "error"):
            emit({"type": kind, "key": msg[1], "params": msg[2] if len(msg) > 2 else {}})
        elif kind == "word_pid":
            emit({"type": kind, "pid": msg[1]})
        elif kind == "done":
            emit({"type": kind, "path": msg[1], "key": msg[2] if len(msg) > 2 else "st_done",
                  "params": msg[3] if len(msg) > 3 else {}})
        else:
            emit({"type": kind, "data": list(msg[1:])})


# ---------------------------------------------------------------------------

def cmd_run(_args):
    import converter
    job = json.loads(sys.stdin.buffer.read().decode("utf-8-sig"))
    if job.get("kind", "convert") in ("convert", "export") and not job.get("page_count") and job.get("pdf"):
        import pymupdf
        with pymupdf.open(job["pdf"]) as d:
            job["page_count"] = d.page_count
    converter.cleanup_partials(job["out"])  # file tạm sót lại từ lần chạy bị gián đoạn trước
    converter.run_job(job, _JsonQueue())


def cmd_info(args):
    from converter import ConvertError
    import pymupdf
    path, png = args[0], args[1]
    try:
        if not os.path.isfile(path):
            raise ConvertError("err_pdf_not_found", path=path)
        try:
            doc = pymupdf.open(path)
        except Exception as e:
            raise ConvertError("err_pdf_broken", detail=str(e))
        try:
            if not doc.is_pdf:
                raise ConvertError("err_not_pdf", path=path)
            if doc.needs_pass:
                raise ConvertError("err_pdf_password")
            n = doc.page_count
            if n == 0:
                raise ConvertError("err_pdf_broken", detail="0 pages")
            # Lấy mẫu 12 trang rải đều cả cuốn (light novel mở đầu bằng nhiều trang tranh màu)
            sample = sorted({round(i * (n - 1) / 11) for i in range(12)}) if n > 12 else range(n)
            has_text = any(doc[i].get_text("text").strip() for i in sample)
            page = doc[0]
            zoom = min(360 / page.rect.width, 480 / page.rect.height)
            page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), alpha=False).save(png)
            title = (doc.metadata or {}).get("title") or ""
        except ConvertError:
            raise
        except Exception as e:
            raise ConvertError("err_pdf_broken", detail=str(e))
        finally:
            doc.close()
    except ConvertError as e:
        return emit({"error": e.key, "params": e.params})
    emit({"path": os.path.abspath(path), "pages": n, "size": os.path.getsize(path),
          "has_text": has_text, "png": png, "title": title})


def cmd_status(args):
    import translate
    folder = args[0]
    if not translate.is_export_folder(folder):
        return emit({"error": "err_tr_not_folder", "params": {"path": folder}})
    try:
        _, m, translations, warnings, _ = translate.import_folder(folder)
    except Exception as e:
        return emit({"error": "err_tr_not_folder", "params": {"path": folder, "detail": str(e)}})
    chapters, general = [], []
    by_file = {}
    for key, params in warnings:
        # Theo tên file chứ không theo tiêu đề: nhiều chương có thể cùng tiêu đề ("Chapter 1:")
        if "file" in params:
            by_file.setdefault(params["file"], []).append({"key": key, "params": params})
        else:
            general.append({"key": key, "params": params})
    skipped = translate.load_skipped(folder)
    for ch in m["chapters"]:
        ids = ch["ids"]
        chapters.append({"title": ch["title"], "file": ch["file"], "total": len(ids),
                         "done": sum(1 for i in ids if i in translations),
                         "skipped": ch["file"] in skipped,
                         "warnings": by_file.pop(ch["file"], [])})
    for rest in by_file.values():
        general.extend(rest)
    out_vn, _ = translate.output_names(folder, m["source"])
    active = [c for c in chapters if not c["skipped"]]
    import series
    sdir = series.find_series(folder)
    emit({"folder": os.path.abspath(folder), "source": m["source"], "chapters": chapters,
          "series": {"dir": sdir, "name": series.info(sdir)["name"]} if sdir else None,
          "warnings": general, "done": sum(c["done"] for c in active),
          "total": sum(c["total"] for c in active),
          "skip_pages": m.get("skip_pages", []),
          "report": os.path.join(folder, translate.REPORT_NAME),
          "glossary": os.path.join(folder, translate.GLOSSARY_NAME),
          "output": out_vn if os.path.isfile(out_vn) else None})


def cmd_images(args):
    import translate
    folder = args[0]
    if not translate.is_export_folder(folder):
        return emit({"error": "err_tr_not_folder", "params": {"path": folder}})
    with open(os.path.join(folder, translate.DATA_DIR, "book.json"), encoding="utf-8") as f:
        m = json.load(f)
    repl_dir = os.path.join(folder, translate.REPLACE_DIR)
    repl, unnamed = {}, []
    if os.path.isdir(repl_dir):
        files = sorted((f for f in os.listdir(repl_dir) if f.lower().endswith(translate.IMG_EXTS)),
                       key=lambda f: os.path.getmtime(os.path.join(repl_dir, f)))
        for f in files:  # trùng số → file mới hơn thắng (giống lúc nhập)
            no = translate._image_number(f)
            if no is None:
                unnamed.append(f)
            else:
                repl[no] = os.path.normpath(os.path.join(repl_dir, f))
    images, numbers = [], set()
    chapter = ""
    for it in m["items"]:
        if it.get("heading"):
            chapter = translate._plain(it.get("runs", [])) or chapter
        if it["type"] != "image":
            continue
        numbers.add(it["no"])
        path = os.path.normpath(os.path.join(folder, it["path"])) if "path" in it else os.path.join(folder, translate.DATA_DIR,
                                                                                  it["file"])
        images.append({"no": it["no"], "orig": path, "orig_missing": not os.path.isfile(path),
                       "replacement": repl.get(it["no"]),
                       "chapter": chapter, "width": it.get("w"), "height": it.get("h")})
    unknown = [p for no, p in sorted(repl.items()) if no not in numbers]
    # Ảnh chưa gán = tên không rõ số + số không khớp ảnh nào. So nội dung với ảnh gốc để gợi ý.
    pending = [os.path.normpath(os.path.join(repl_dir, f)) for f in unnamed] + unknown
    unassigned = []
    import imagematch
    if imagematch.available():
        origs = imagematch.fingerprints({im["no"]: im["orig"] for im in images})
        for im in images:
            if im["replacement"]:
                s = imagematch.similarity(imagematch.fingerprint(im["replacement"]), origs.get(im["no"]))
                im["similarity"] = s
                im["suspicious"] = s is not None and s < imagematch.SUSPICIOUS
        for p in pending:
            fp = imagematch.fingerprint(p)
            sug = imagematch.suggest(fp, origs) if fp is not None else None
            ranked = imagematch.best_matches(fp, origs)[:3] if fp is not None else []
            unassigned.append({"path": p, "name": os.path.basename(p),
                               "suggest": {"no": sug[0], "score": sug[1]} if sug else None,
                               "ranked": [{"no": no, "score": s} for s, no in ranked]})
    else:
        unassigned = [{"path": p, "name": os.path.basename(p), "suggest": None, "ranked": []} for p in pending]
    emit({"images": images, "replace_dir": os.path.normpath(repl_dir), "unassigned": unassigned,
          "unnamed": unnamed, "unknown": [os.path.basename(p) for p in unknown]})


def cmd_library(args):
    """library <thư mục bộ truyện …> — tóm tắt từng bộ: tên, sổ tay, các tập và tiến độ."""
    import series
    out = []
    for d in args:
        if not series.is_series(d):
            out.append({"dir": os.path.abspath(d), "missing": True})
            continue
        try:
            out.append(series.summary(d))
        except Exception as e:
            out.append({"dir": os.path.abspath(d), "missing": True, "detail": str(e)})
    emit({"series": out})


def cmd_series_create(args):
    """series-create <thư mục> <tên> [file sổ tay ban đầu] — tạo bộ mới hoặc đánh dấu thư mục có sẵn."""
    import series
    folder, name = args[0], args[1]
    src = args[2] if len(args) > 2 and args[2] else None
    try:
        data = series.create(folder, name, src)
    except OSError as e:
        return emit({"error": "err_io", "params": {"detail": str(e)}})
    emit({"dir": os.path.abspath(folder), "name": data["name"], "glossary": os.path.normpath(series.glossary_path(folder)),
          "volumes": len(series.volumes(folder))})


def cmd_editor_load(args):
    """editor-load <thư mục> <file chương> — các đoạn của chương cho trang Biên tập."""
    import editor
    import translate
    folder, chapter = args[0], args[1]
    if not translate.is_export_folder(folder):
        return emit({"error": "err_tr_not_folder", "params": {"path": folder}})
    try:
        emit(editor.load_chapter(folder, chapter))
    except KeyError:
        emit({"error": "err_tr_not_folder", "params": {"path": f"{folder}\\{chapter}"}})


def cmd_editor_save(args):
    """editor-save <thư mục> — stdin: {"edits": {mã: markdown}, "reviewed_on": [...], "reviewed_off": [...]}"""
    import editor
    folder = args[0]
    data = json.loads(sys.stdin.buffer.read().decode("utf-8-sig") or "{}")
    try:
        editor.save(folder, data.get("edits"), data.get("reviewed_on", ()), data.get("reviewed_off", ()))
    except OSError as e:
        return emit({"error": "err_io", "params": {"detail": str(e)}})
    emit({"ok": True})


def cmd_retranslate(args):
    """retranslate <thư mục> <mã> <model> [ghi chú] — Claude dịch lại một đoạn; trả về bản dịch, không lưu."""
    import autotranslate
    import editor
    folder, pid, model = args[0], args[1], args[2]
    note = args[3] if len(args) > 3 else ""
    try:
        emit({"text": editor.retranslate(folder, pid, note, model)})
    except autotranslate.CliError as e:
        emit({"error": e.key, "params": e.params})


def cmd_terms(args):
    """terms <thư mục> — từ mới chưa có trong sổ tay + thuật ngữ dịch lệch."""
    import terms
    import translate
    folder = args[0]
    if not translate.is_export_folder(folder):
        return emit({"error": "err_tr_not_folder", "params": {"path": folder}})
    emit(terms.report(folder))


def cmd_term_add(args):
    """term-add <thư mục> <tiếng Anh> <tiếng Việt> — thêm vào bảng Thuật ngữ của sổ tay (sổ tay bộ nếu có)."""
    import terms
    try:
        emit({"glossary": terms.add_term(args[0], args[1], args[2])})
    except OSError as e:
        emit({"error": "err_io", "params": {"detail": str(e)}})


def cmd_banned_add(args):
    """banned-add <thư mục> <từ sai> [từ đúng] — thêm vào mục Từ cấm của sổ tay (sổ tay bộ nếu có)."""
    import terms
    try:
        path, added = terms.add_banned(args[0], args[1], args[2] if len(args) > 2 else "")
        emit({"glossary": path, "added": added})
    except OSError as e:
        emit({"error": "err_io", "params": {"detail": str(e)}})


def cmd_term_ignore(args):
    """term-ignore <thư mục> <từ> — không coi là thuật ngữ / chấp nhận nhiều cách dịch."""
    import terms
    try:
        terms.ignore(args[0], args[1])
        emit({"ok": True})
    except OSError as e:
        emit({"error": "err_io", "params": {"detail": str(e)}})


def cmd_glossary_info(args):
    """glossary-info <thư mục tập> — sổ tay nào đang áp cho tập + trạng thái bản sao trong tập."""
    import glossary
    emit(glossary.status(args[0]))


def cmd_glossary_save(args):
    """glossary-save <file sổ tay> — stdin: nội dung mới. Cất bản cũ vào lịch sử; sổ tay bộ → chép cho các tập."""
    import glossary
    text = sys.stdin.buffer.read().decode("utf-8-sig")
    try:
        emit(glossary.save_and_sync(args[0], text))
    except OSError as e:
        emit({"error": "err_io", "params": {"detail": str(e)}})


def cmd_glossary_check(_args):
    """glossary-check — stdin: nội dung sổ tay. Trả về các lỗi hay gặp (dòng bảng hỏng, thuật ngữ trùng…)."""
    import glossary
    emit({"issues": glossary.check(sys.stdin.buffer.read().decode("utf-8-sig"))})


def cmd_glossary_history(args):
    """glossary-history <file sổ tay> [mã bản] — danh sách các bản đã cất, hoặc nội dung một bản."""
    import glossary
    try:
        if len(args) > 1:
            emit({"text": glossary.version(args[0], args[1])})
        else:
            emit({"items": glossary.history(args[0])})
    except (OSError, ValueError) as e:
        emit({"error": "err_io", "params": {"detail": str(e)}})


def cmd_glossary_adopt(args):
    """glossary-adopt <thư mục tập> — lấy sổ tay riêng của tập làm sổ tay bộ, chép cho mọi tập."""
    import glossary
    try:
        emit(glossary.adopt(args[0]))
    except OSError as e:
        emit({"error": "err_io", "params": {"detail": str(e)}})


def cmd_series_sync(args):
    """series-sync <thư mục bộ> [force] — chép sổ tay bộ cho mọi tập (force: đè cả sổ tay riêng dài hơn)."""
    import glossary
    try:
        emit(glossary.sync_series(args[0], force=len(args) > 1 and args[1] == "force"))
    except OSError as e:
        emit({"error": "err_io", "params": {"detail": str(e)}})


def cmd_skip(args):
    """skip <thư mục> [tên file chương …] — đặt danh sách chương bỏ qua (không có tên nào = bỏ hết)."""
    import translate
    folder = args[0]
    if not translate.is_export_folder(folder):
        return emit({"error": "err_tr_not_folder", "params": {"path": folder}})
    translate.save_skipped(folder, args[1:])
    emit({"skipped": sorted(translate.load_skipped(folder))})


def cmd_thumbs(args):
    """thumbs <pdf> <thư mục ảnh> — ảnh nhỏ mọi trang (JPEG, rộng ~150 px) cho màn hình Chọn trang.
    Ảnh đã có (cùng PDF, cùng ngày sửa) được dùng lại."""
    import hashlib
    import pymupdf
    pdf, root = args[0], args[1]
    try:
        st = os.stat(pdf)
    except OSError:
        return emit({"error": "err_pdf_not_found", "params": {"path": pdf}})
    key = hashlib.sha1(f"{os.path.abspath(pdf)}|{st.st_size}|{st.st_mtime_ns}".encode("utf-8")).hexdigest()[:16]
    out = os.path.join(root, key)
    os.makedirs(out, exist_ok=True)
    os.utime(out)  # đánh dấu vừa dùng
    # Dọn ảnh nhỏ của các PDF không mở lại trong 30 ngày (bộ nhớ đệm không phình mãi)
    import shutil
    import time
    try:
        for d in os.scandir(root):
            if d.is_dir() and d.path != out and time.time() - d.stat().st_mtime > 30 * 86400:
                shutil.rmtree(d.path, ignore_errors=True)
    except OSError:
        pass
    files = []
    try:
        with pymupdf.open(pdf) as doc:
            for i, page in enumerate(doc):
                path = os.path.join(out, f"{i + 1:04d}.jpg")
                if not os.path.isfile(path):
                    zoom = 150 / max(page.rect.width, 1)
                    pix = page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), alpha=False)
                    tmp = path + ".tmp"
                    pix.save(tmp, output="jpeg", jpg_quality=70)
                    os.replace(tmp, path)
                files.append(path)
    except Exception as e:
        return emit({"error": "err_pdf_broken", "params": {"detail": str(e)}})
    emit({"pages": len(files), "files": files})


def cmd_env(_args):
    import importlib.util
    missing = [pip for mod, pip in (("pdf2docx", "pdf2docx"), ("pymupdf", "pymupdf"), ("docx", "python-docx"),
                                    ("win32com", "pywin32"))
               if importlib.util.find_spec(mod) is None]
    info = {"python": sys.version.split()[0], "executable": sys.executable, "app_dir": APP_DIR,
            "missing": missing, "word": False, "claude": None,
            "glossary": os.path.join(APP_DIR, "so-tay-dich.md")}
    try:
        import converter
        info["word"] = converter.pywin32_available() and converter.word_installed()
    except Exception:
        pass
    try:
        import autotranslate
        info["claude"] = autotranslate.find_claude()
        info["models"] = list(autotranslate.MODELS)
    except Exception:
        pass
    emit(info)


def cmd_strings(_args):
    import i18n
    emit({"default": i18n.DEFAULT_LANG, "fallback": i18n.FALLBACK_LANG, "strings": i18n.STRINGS})


def cmd_cleanup(args):
    import converter
    emit({"failed": converter.cleanup_partials(args[0])})


def cmd_wordpids(_args):
    import converter
    emit({"pids": sorted(converter.word_automation_pids())})


def cmd_killword(args):
    import converter
    converter.kill_word([int(a) for a in args])
    emit({"ok": True})


COMMANDS = {"run": cmd_run, "info": cmd_info, "status": cmd_status, "images": cmd_images, "env": cmd_env,
            "strings": cmd_strings, "cleanup": cmd_cleanup, "skip": cmd_skip, "thumbs": cmd_thumbs, "library": cmd_library, "series-create": cmd_series_create, "editor-load": cmd_editor_load, "editor-save": cmd_editor_save, "retranslate": cmd_retranslate, "terms": cmd_terms, "term-add": cmd_term_add, "term-ignore": cmd_term_ignore, "banned-add": cmd_banned_add,
            "glossary-info": cmd_glossary_info, "glossary-save": cmd_glossary_save, "glossary-history": cmd_glossary_history, "glossary-check": cmd_glossary_check,
            "glossary-adopt": cmd_glossary_adopt, "series-sync": cmd_series_sync, "wordpids": cmd_wordpids, "killword": cmd_killword}


def main():
    _claim_stdout()
    if len(sys.argv) < 2 or sys.argv[1] not in COMMANDS:
        emit({"error": "err_unexpected", "params": {"detail": "usage: backend.py " + "|".join(COMMANDS)}})
        return 2
    try:
        COMMANDS[sys.argv[1]](sys.argv[2:])
    except Exception as e:
        import traceback
        traceback.print_exc()
        emit({"type": "error", "error": "err_unexpected", "key": "err_unexpected",
              "params": {"detail": f"{type(e).__name__}: {e}"}})
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
