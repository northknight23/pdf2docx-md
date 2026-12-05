# -*- coding: utf-8 -*-
"""Logic chuyển PDF → Word.

Hàm `run_job` chạy trong một multiprocessing.Process riêng và gửi tin nhắn về GUI
qua multiprocessing.Queue. Mọi hàm worker đặt ở cấp module để pickle được trên Windows.

Tin nhắn gửi về (tuple):
    ("progress", pct, key, params)  tiến độ đo được (0–100) + chuỗi trạng thái
    ("status", key, params)         đang làm việc nhưng không đo được tiến độ
    ("warn", key, params)           cảnh báo, vẫn chạy tiếp
    ("word_pid", pid)               PID của WINWORD.EXE do job mở (để kill khi Huỷ)
    ("done", out_path)
    ("error", key, params)
`key` là khoá chuỗi trong i18n.py — GUI tự dịch, worker không chứa chữ hiển thị.

Chạy thử bằng dòng lệnh:
    py converter.py in.pdf out.docx [--engine reflow|word] [--start 5 --end 10] [--flow]
                    [--keep-running] [--cancel-after 3]
"""

import logging
import os
import re
import subprocess
import sys
import time
import traceback

import fonts

# pdf2docx: giữ bố cục từng trang | reflow: văn bản liền mạch (để dịch) | word: Microsoft Word
ENGINES = ("pdf2docx", "reflow", "word")
FORMATS = ("docx", "doc")
JPEG_QUALITY = 88  # ảnh PNG do pdf2docx tạo → JPEG: ảnh bìa màu 6,7 MB → ~1 MB, mắt thường không thấy khác

# Mã định dạng của Word.SaveAs2: wdFormatDocumentDefault / wdFormatDocument (97-2003)
WD_FORMAT = {"docx": 16, "doc": 0}

# File tạm nằm cùng thư mục với file đích để os.replace() ở bước cuối là nguyên tử:
# file đích chỉ xuất hiện khi đã chuyển xong, Huỷ giữa chừng không để lại file dở.
PARTIAL_TAG = ".~partial"

# Chia thanh tiến trình cho 3 pha có báo tiến độ theo trang của pdf2docx:
#   [2/4] Analyzing (đọc bố cục thô từng trang) — đo thực tế chiếm ~60% thời gian
#   [3/4] Parsing pages   [4/4] Creating pages
# Nếu chỉ chia pha 3 → 0–50%, pha 4 → 50–100% thì thanh đứng ở 0% hơn nửa thời gian.
PHASES = {
    2: (0.0, 55.0, "st_analyzing"),
    3: (55.0, 75.0, "st_parsing"),
    4: (75.0, 100.0, "st_creating"),
}

_CREATE_NO_WINDOW = 0x08000000
_RFONTS_ATTR_RE = re.compile(rb'(w:(?:ascii|hAnsi|eastAsia|cs)=")([^"]+)(")')


class ConvertError(Exception):
    """Lỗi có khoá i18n để GUI hiển thị thông báo dễ hiểu."""

    def __init__(self, key, **params):
        super().__init__(key)
        self.key = key
        self.params = params


# ---------------------------------------------------------------------------
# Tiện ích dùng chung cho GUI và worker
# ---------------------------------------------------------------------------

def partial_paths(out_path):
    """Trả về {"docx", "doc", "pdf"}: các file tạm dùng khi tạo `out_path`
    ("pdf" = bản PDF đã bỏ số trang/watermark lặp lại, dùng làm đầu vào)."""
    folder, name = os.path.split(os.path.abspath(out_path))
    stem = os.path.splitext(name)[0]
    return {ext: os.path.join(folder, f"{stem}{PARTIAL_TAG}.{ext}") for ext in (*FORMATS, "pdf")}


def cleanup_partials(out_path, retries=10):
    """Xoá file dở dang của job, kể cả file khoá `~$...` Word để lại khi bị kill.

    Trả về danh sách file không xoá được.
    """
    targets = list(partial_paths(out_path).values())
    targets.append(partial_paths(out_path)["docx"] + ".post.tmp")  # file tạm của postprocess_docx
    folder = os.path.dirname(targets[0])
    names = [os.path.basename(p) for p in targets]
    try:
        for f in os.listdir(folder):
            # Word đặt tên file khoá bằng cách thay 1–2 ký tự đầu bằng "~$"
            if f.startswith("~$") and PARTIAL_TAG in f and any(n.endswith(f[2:]) for n in names):
                targets.append(os.path.join(folder, f))
    except OSError:
        pass

    # Thư mục tạm khi xuất .md để dịch (out_path là thư mục xuất)
    temp_dir = os.path.abspath(out_path) + PARTIAL_TAG
    if os.path.isdir(temp_dir):
        import shutil
        shutil.rmtree(temp_dir, ignore_errors=True)

    failed = []
    for path in targets:
        for attempt in range(retries):
            try:
                if os.path.exists(path):
                    os.remove(path)
                break
            except PermissionError:
                # Word vừa bị kill có thể chưa nhả handle file ngay
                time.sleep(0.2)
            except OSError:
                break
        else:
            failed.append(path)
    return failed


def ensure_std_streams():
    """Chạy bằng pythonw (không console) thì sys.stdout/stderr là None.
    Thư viện nào lỡ ghi ra console có thể lỗi ngầm → chuyển hướng vào os.devnull.
    Gọi ở cả process giao diện lẫn process chuyển đổi (process con cũng là pythonw)."""
    for name in ("stdout", "stderr"):
        if getattr(sys, name) is None:
            setattr(sys, name, open(os.devnull, "w", encoding="utf-8"))


def _png_to_jpeg(data, quality=JPEG_QUALITY):
    """PNG không trong suốt → JPEG nếu nhỏ hơn hẳn; ngược lại trả về None (giữ PNG)."""
    import pymupdf
    try:
        pix = pymupdf.Pixmap(data)
        if pix.alpha or (pix.colorspace and pix.colorspace.n > 3):
            return None
        jpg = pix.tobytes("jpeg", jpg_quality=quality)
    except Exception:
        return None
    return jpg if len(jpg) < 0.8 * len(data) else None


def postprocess_docx(path, compress_images=True):
    """Ghi lại file .docx một lần để:
    1. đổi font máy không có sang font Windows tương đương (fonts.FONT_MAP);
    2. đổi ảnh PNG (pdf2docx lưu mọi ảnh thành PNG, JPEG gốc 1 MB thành PNG 6–7 MB) sang JPEG.

    Trả về (font_còn_thiếu: [tên], số_byte_tiết_kiệm).
    """
    import zipfile

    def sub_font(m):
        new = fonts.FONT_MAP.get(fonts.font_key(m.group(2).decode("utf-8")))
        return m.group(1) + new.encode("utf-8") + m.group(3) if new else m.group(0)

    tmp = path + ".post.tmp"
    used, saved = set(), 0
    try:
        with zipfile.ZipFile(path) as src:
            items = src.infolist()
            # Ảnh media/*.png đổi được sang JPEG → đổi tên .jpeg, sửa đường dẫn trong các file .rels
            renamed, jpegs = {}, {}
            if compress_images:
                for item in items:
                    if item.filename.startswith("word/media/") and item.filename.lower().endswith(".png"):
                        png = src.read(item.filename)
                        jpg = _png_to_jpeg(png)
                        if jpg:
                            new_name = item.filename[:-4] + ".jpeg"
                            renamed[item.filename] = new_name
                            jpegs[new_name] = jpg
                            saved += len(png) - len(jpg)
            with zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED) as dst:
                for item in items:
                    name = item.filename
                    if name in renamed:
                        # JPEG vốn đã nén → lưu không nén lại cho nhanh
                        dst.writestr(zipfile.ZipInfo(renamed[name], item.date_time), jpegs[renamed[name]],
                                     compress_type=zipfile.ZIP_STORED)
                        continue
                    data = src.read(name)
                    if name.startswith("word/") and name.endswith(".xml"):
                        data = _RFONTS_ATTR_RE.sub(sub_font, data)
                        if name == "word/document.xml":
                            used = {m.group(2).decode("utf-8") for m in _RFONTS_ATTR_RE.finditer(data)}
                    elif name.endswith(".rels") and renamed:
                        for old, new in renamed.items():
                            data = data.replace(b"media/" + old.rsplit("/", 1)[1].encode(),
                                                b"media/" + new.rsplit("/", 1)[1].encode())
                    elif name == "[Content_Types].xml" and renamed and b'Extension="jpeg"' not in data:
                        data = data.replace(b"<Default ", b'<Default Extension="jpeg" ContentType="image/jpeg"/><Default ', 1)
                    dst.writestr(item, data)  # giữ nguyên kiểu nén của từng phần
        os.replace(tmp, path)
    finally:
        if os.path.exists(tmp):
            os.remove(tmp)

    try:
        installed = fonts.installed_fonts()
    except Exception:
        return [], saved
    return sorted(f for f in used if not fonts.is_installed(f, installed)), saved


def pywin32_available():
    import importlib.util
    return importlib.util.find_spec("win32com") is not None


def word_installed():
    """Kiểm tra Word đã đăng ký COM (Word.Application) trong registry."""
    try:
        import winreg
        winreg.CloseKey(winreg.OpenKey(winreg.HKEY_CLASSES_ROOT, r"Word.Application\CLSID"))
        return True
    except OSError:
        return False


def kill_word(pids):
    """Kill các WINWORD.EXE do app mở. Kiểm tra tên process trước để không kill nhầm
    khi PID đã bị tái sử dụng. Không bao giờ đụng tới Word người dùng đang mở."""
    for pid in pids:
        try:
            out = subprocess.run(
                ["tasklist", "/NH", "/FO", "CSV", "/FI", f"PID eq {pid}", "/FI", "IMAGENAME eq WINWORD.EXE"],
                capture_output=True, text=True, creationflags=_CREATE_NO_WINDOW, timeout=10,
            ).stdout
            if f'"{pid}"' in out:
                subprocess.run(["taskkill", "/F", "/T", "/PID", str(pid)],
                               capture_output=True, creationflags=_CREATE_NO_WINDOW, timeout=10)
        except (OSError, subprocess.SubprocessError):
            pass


def word_automation_pids():
    """PID các WINWORD.EXE ở chế độ tự động hoá ("/Automation -Embedding" — do chương trình
    mở qua COM, không phải cửa sổ Word người dùng tự mở). Lỗi/thiếu pywin32 → set rỗng."""
    try:
        procs = _word_processes()
    except Exception:
        return set()
    return {pid for pid, cmd in procs.items()
            if "automation" in cmd.lower() or "embedding" in cmd.lower()}


# ---------------------------------------------------------------------------
# Phần chạy trong process con
# ---------------------------------------------------------------------------

class _Reporter:
    """Gửi tin nhắn về GUI."""

    def __init__(self, queue):
        self.q = queue

    def progress(self, pct, key, **params):
        self.q.put(("progress", round(pct, 1), key, params))

    def status(self, key, **params):
        self.q.put(("status", key, params))

    def warn(self, key, **params):
        self.q.put(("warn", key, params))

    def send(self, *msg):
        self.q.put(msg)


class _ProgressLogHandler(logging.Handler):
    """Đọc log của pdf2docx để suy ra tiến độ.

    pdf2docx log "[1/4] Opening document...", "[2/4] Analyzing document...",
    "[3/4] Parsing pages...", "[4/4] Creating pages..." và "(i/n) Page x" cho từng
    trang ở pha 3 và 4. Pha 2 không log theo trang nên được đếm qua `analyze_tick`.
    """

    PHASE_RE = re.compile(r"\[(\d)/4\]")
    PAGE_ERR_RE = re.compile(r"Ignore page (\d+) due to (.*)")

    def __init__(self, rep, n_pages):
        super().__init__(logging.INFO)
        self.rep = rep
        self.n_pages = n_pages
        self.phase = 0
        self.analyzed = 0

    def _report(self, i, n):
        lo, hi, key = PHASES[self.phase]
        # (i/n) được log TRƯỚC khi xử lý trang i → đã xong i-1 trang
        self.rep.progress(lo + (hi - lo) * (i - 1) / max(n, 1), key, i=i, n=n)

    def analyze_tick(self):
        self.analyzed += 1
        if self.phase == 2:
            self._report(min(self.analyzed, self.n_pages), self.n_pages)

    def emit(self, record):
        try:
            msg = record.getMessage()
            m = self.PHASE_RE.search(msg)
            if m:
                self.phase = int(m.group(1))
                if self.phase == 1:
                    self.rep.status("st_opening")
                elif self.phase in PHASES:
                    self._report(1, self.n_pages)
                return
            if record.msg == "(%d/%d) Page %d" and self.phase in (3, 4):
                i, n = record.args[0], record.args[1]
                self._report(i, n)
                return
            m = self.PAGE_ERR_RE.search(msg)
            if m and record.levelno >= logging.ERROR:
                self.rep.warn("warn_page_error", page=int(m.group(1)), detail=m.group(2))
                return
            if "scanned pdf" in msg:
                self.rep.warn("warn_scanned_convert")
        except Exception:
            # Handler log không được làm hỏng quá trình chuyển đổi
            pass


def _hook_analyze_progress(handler):
    """Đếm trang ở pha [2/4] bằng cách bọc RawPageFactory.create (gọi 1 lần/trang).
    Nếu phiên bản pdf2docx khác không có hàm này thì bỏ qua, chỉ mất tiến độ pha 2."""
    try:
        from pdf2docx.page.RawPageFactory import RawPageFactory
        original = RawPageFactory.create
    except (ImportError, AttributeError):
        return

    def create(*args, **kwargs):
        handler.analyze_tick()
        return original(*args, **kwargs)

    RawPageFactory.create = staticmethod(create)


def _force_exact_line_spacing():
    """Ép mọi đoạn văn dùng giãn dòng cố định (Exactly = khoảng cách dòng đo từ PDF).

    Mặc định pdf2docx dùng giãn dòng bội số theo metric font; Word tính chiều cao dòng
    khác PDF nên sai lệch cộng dồn, dòng cuối (thường là số trang) tràn sang trang mới
    → file Word nhiều trang hơn PDF. Đổi lại: tăng cỡ chữ sau này có thể bị chồng dòng.
    """
    try:
        from pdf2docx.layout.Blocks import Blocks
    except ImportError:
        return
    if not hasattr(Blocks, "_parse_line_spacing"):
        return

    def _parse_line_spacing(self):
        for block in self._instances:
            if block.is_text_block:
                block.line_space_type = 0
                block.parse_exact_line_spacing()

    Blocks._parse_line_spacing = _parse_line_spacing


def _com_error_text(e):
    """Lấy mô tả dễ đọc từ pywintypes.com_error."""
    try:
        info = e.excepinfo
        if info and info[2]:
            return str(info[2]).strip()
        return str(e.strerror or e)
    except Exception:
        return str(e)


def _word_processes():
    """{pid: command line} của mọi WINWORD.EXE đang chạy (qua WMI)."""
    import win32com.client
    try:
        wmi = win32com.client.GetObject("winmgmts:")
        rows = wmi.ExecQuery("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='WINWORD.EXE'")
        return {int(p.ProcessId): (p.CommandLine or "") for p in rows}
    except Exception:
        # Dự phòng khi WMI lỗi: tasklist chỉ có PID, không có command line
        out = subprocess.run(["tasklist", "/NH", "/FO", "CSV", "/FI", "IMAGENAME eq WINWORD.EXE"],
                             capture_output=True, text=True, creationflags=_CREATE_NO_WINDOW).stdout
        return {int(m): "" for m in re.findall(r'^"WINWORD\.EXE","(\d+)"', out, re.M)}


class _WordApp:
    """Mở một instance Word RIÊNG (DispatchEx), ẩn, không hỏi han; luôn Quit() khi xong.

    Báo PID của instance mới về GUI để GUI kill được nếu người dùng Huỷ
    (terminate process con sẽ không đóng Word)."""

    def __init__(self, rep):
        self.rep = rep
        self.app = None
        self.pids = []

    def __enter__(self):
        try:
            import pythoncom
            import pywintypes
            import win32com.client
        except ImportError:
            raise ConvertError("err_no_pywin32")
        pythoncom.CoInitialize()
        before = _word_processes()
        try:
            self.app = win32com.client.DispatchEx("Word.Application")
        except pywintypes.com_error as e:
            raise ConvertError("err_no_word", detail=_com_error_text(e))
        # Instance tự động hoá có "/Automation -Embedding" trong command line
        for pid, cmd in _word_processes().items():
            if pid not in before and (not cmd or "automation" in cmd.lower() or "embedding" in cmd.lower()):
                self.pids.append(pid)
                self.rep.send("word_pid", pid)
        try:
            self.app.Visible = False
            self.app.DisplayAlerts = 0  # wdAlertsNone: không hiện hộp thoại chặn tiến trình
        except Exception:
            self.__exit__(None, None, None)  # __exit__ không tự chạy khi __enter__ lỗi
            raise
        return self.app

    def __exit__(self, exc_type, exc, tb):
        try:
            if self.app is not None:
                self.app.Quit(SaveChanges=0)
        except Exception:
            kill_word(self.pids)
        self.app = None
        try:
            import pythoncom
            pythoncom.CoUninitialize()
        except Exception:
            pass
        return False


def _word_save_as(word, src, dst, fmt):
    """Mở `src` (PDF hoặc DOCX) bằng Word rồi lưu thành `dst` theo định dạng `fmt`."""
    import pywintypes
    try:
        doc = word.Documents.Open(FileName=os.path.abspath(src), ConfirmConversions=False,
                                  ReadOnly=True, AddToRecentFiles=False, Visible=False)
    except pywintypes.com_error as e:
        raise ConvertError("err_word_open", detail=_com_error_text(e))
    try:
        doc.SaveAs2(FileName=os.path.abspath(dst), FileFormat=WD_FORMAT[fmt])
    except pywintypes.com_error as e:
        raise ConvertError("err_word_save", detail=_com_error_text(e))
    finally:
        try:
            doc.Close(SaveChanges=0)
        except Exception:
            pass


def _finish(tmp, out):
    """Đưa file tạm thành file đích (ghi đè nếu có)."""
    try:
        os.replace(tmp, out)
    except PermissionError:
        raise ConvertError("err_out_locked", path=out)


def _clean_source(job, rep):
    """Bỏ số trang/watermark lặp lại: trả về PDF đã làm sạch (file tạm) hoặc PDF gốc nếu không có gì."""
    if not job.get("strip_running"):
        return job["pdf"]
    rep.status("st_cleaning")
    import pymupdf
    import pdfclean
    clean = partial_paths(job["out"])["pdf"]
    try:
        with pymupdf.open(job["pdf"]) as doc:
            running = pdfclean.find_running_lines(doc)
        if not running:
            return job["pdf"]
        pdfclean.write_clean_pdf(job["pdf"], clean, running)
        return clean
    except Exception as e:
        # Không làm sạch được thì vẫn chuyển từ PDF gốc, chỉ báo cảnh báo
        if os.path.exists(clean):
            os.remove(clean)
        rep.warn("warn_clean_failed", detail=str(e))
        return job["pdf"]


def _postprocess(path, rep):
    rep.progress(100, "st_saving")
    try:
        missing, _ = postprocess_docx(path)
    except OSError as e:
        raise ConvertError("err_io", detail=str(e))
    if missing:
        rep.warn("warn_font_missing", names=", ".join(missing))


def _deliver_docx(job, rep, docx_path):
    """Bước cuối chung: .docx → file đích (hoặc nhờ Word lưu thành .doc)."""
    parts = partial_paths(job["out"])
    if job["fmt"] == "doc":
        # pdf2docx/reflow chỉ tạo được .docx → nhờ Word lưu lại thành .doc
        rep.status("st_saving_doc")
        with _WordApp(rep) as word:
            _word_save_as(word, docx_path, parts["doc"], "doc")
        _finish(parts["doc"], job["out"])
        os.remove(docx_path)
    else:
        _finish(docx_path, job["out"])


def _convert_reflow(job, rep):
    rep.status("st_starting")
    import reflow
    parts = partial_paths(job["out"])
    try:
        stats = reflow.build(job["pdf"], parts["docx"], job.get("start"), job.get("end"),
                             strip_running=job.get("strip_running", True),
                             progress=lambda i, n: rep.progress(95 * (i - 1) / n, "st_reflow", i=i, n=n))
    except OSError as e:
        raise ConvertError("err_io", detail=str(e))
    except (RuntimeError, ValueError) as e:  # pymupdf báo PDF hỏng bằng các lỗi này
        raise ConvertError("err_pdf_broken", detail=str(e))
    if not stats["has_text"]:
        rep.warn("warn_scanned_convert")
    if stats["images_skipped"]:
        rep.warn("warn_images_skipped", n=stats["images_skipped"])
    _postprocess(parts["docx"], rep)
    _deliver_docx(job, rep, parts["docx"])


GLOSSARY_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "so-tay-dich.md")


def _export_for_translation(job, rep):
    """Xuất mỗi chương một file .md để dịch bằng Claude. job["out"] = thư mục xuất."""
    rep.status("st_starting")
    import reflow
    import translate
    try:
        book = reflow.extract(job["pdf"], job.get("start"), job.get("end"),
                              strip_running=job.get("strip_running", True),
                              progress=lambda i, n: rep.progress(90 * (i - 1) / n, "st_reflow", i=i, n=n),
                              skip_pages=job.get("skip_pages"))
    except OSError as e:
        raise ConvertError("err_io", detail=str(e))
    except (RuntimeError, ValueError) as e:
        raise ConvertError("err_pdf_broken", detail=str(e))
    if not book.stats["has_text"]:
        raise ConvertError("err_tr_no_text")
    rep.progress(95, "st_exporting")
    try:
        import series
        n = translate.export_book(book, job["out"], os.path.basename(job["pdf"]),
                                  series.glossary_for(job["out"], GLOSSARY_FILE),
                                  skip_pages=book.stats.get("skipped_pages"))
        _sync_glossary(job["out"], rep)  # tập thuộc bộ truyện: sổ tay = bản sao sổ tay bộ
    except OSError as e:
        raise ConvertError("err_io", detail=str(e))
    rep.send("done", job["out"], "st_exported", {"n": n, "name": os.path.basename(job["out"])})


def _sync_glossary(folder, rep):
    """Đồng bộ sổ tay bộ → tập; báo nếu lớp chặn giữ lại sổ tay riêng (đầy đủ hơn) của tập."""
    import series
    if series.sync_volume_glossary(folder) == series.KEPT:
        rep.warn("warn_glossary_kept", series=series.info(series.find_series(folder))["name"])


def _import_translation(job, rep):
    """Ghép bản dịch trong <thư mục xuất>/da-dich/ thành .docx tiếng Việt, kèm báo cáo."""
    rep.status("st_importing")
    import reflow
    import series
    import translate
    folder = job["out"]
    if not translate.is_export_folder(folder):
        raise ConvertError("err_tr_not_folder", path=folder)
    try:
        _sync_glossary(folder, rep)  # mục "Từ cấm" lấy theo sổ tay bộ mới nhất
    except OSError as e:
        raise ConvertError("err_io", detail=str(e))
    try:
        book, m, translations, warnings, report = translate.import_folder(folder)
    except (ValueError, KeyError) as e:
        raise ConvertError("err_tr_not_folder", path=folder, detail=str(e))
    except OSError as e:
        raise ConvertError("err_io", detail=str(e))
    if not translations:
        raise ConvertError("err_tr_nothing", path=os.path.join(folder, translate.DONE_DIR))
    for key, params in warnings:
        rep.warn(key, **params)

    book.stats["titles_joined"] = translate.join_split_titles(book.items, translations)  # chỉ khi ghép file Word
    vn_path, _ = translate.output_names(folder, m["source"])
    tmp = partial_paths(folder)["docx"]
    rep.progress(50, "st_saving")
    try:
        reflow.write_docx(book, tmp, translations)
        with open(os.path.join(folder, translate.REPORT_NAME), "w", encoding="utf-8") as f:
            f.write(report + "\n")
    except OSError as e:
        raise ConvertError("err_io", detail=str(e))
    if job.get("fmt") == "doc":
        vn_path = os.path.splitext(vn_path)[0] + ".doc"
        rep.status("st_saving_doc")
        with _WordApp(rep) as word:
            _word_save_as(word, tmp, partial_paths(folder)["doc"], "doc")
        _finish(partial_paths(folder)["doc"], vn_path)
        os.remove(tmp)
    else:
        _finish(tmp, vn_path)
    total = sum(len(ch["ids"]) for ch in m["chapters"]) - book.stats.get("skipped_paras", 0)
    params = {"done": len(translations), "total": total, "imgs": book.stats["images_replaced"]}
    rep.send("done", vn_path, "st_imported_img" if params["imgs"] else "st_imported", params)


def _auto_translate(job, rep):
    """Dịch các đoạn còn thiếu bằng Claude Code CLI, rồi ghép luôn thành file Word."""
    import autotranslate
    import translate
    folder = job["out"]
    if not translate.is_export_folder(folder):
        raise ConvertError("err_tr_not_folder", path=folder)
    rep.status("st_starting")
    try:
        import series
        _sync_glossary(folder, rep)  # dịch theo sổ tay bộ mới nhất
        autotranslate.run(folder, job.get("model", "opus"), rep, GLOSSARY_FILE)
    except autotranslate.CliError as e:
        raise ConvertError(e.key, **e.params)
    except OSError as e:
        raise ConvertError("err_io", detail=str(e))
    _import_translation(job, rep)


def _convert_pdf2docx(job, rep):
    rep.status("st_starting")
    # Import muộn: pdf2docx kéo theo numpy/opencv, chỉ process con mới cần
    from pdf2docx import Converter
    from pdf2docx.converter import ConversionException

    total = job["page_count"]
    start = job.get("start") or 1
    end = job.get("end") or total
    handler = _ProgressLogHandler(rep, end - start + 1)
    # pdf2docx gọi logging.basicConfig lúc import → thay handler của root logger bằng handler của ta
    root = logging.getLogger()
    for h in root.handlers[:]:
        root.removeHandler(h)
    root.addHandler(handler)
    root.setLevel(logging.INFO)
    _hook_analyze_progress(handler)
    settings = {}
    if job.get("exact_layout"):
        _force_exact_line_spacing()
        # Lề dưới = 0 (vị trí chữ không đổi) để dư chỗ khi Word ngắt dòng khác PDF một chút
        settings["page_margin_factor_bottom"] = 0.0

    parts = partial_paths(job["out"])
    source = _clean_source(job, rep)
    try:
        cv = Converter(source)
    except Exception as e:
        raise ConvertError("err_pdf_broken", detail=str(e))
    try:
        # pdf2docx đếm trang từ 0, `end` không bao gồm → trang a..b = start=a-1, end=b
        cv.convert(parts["docx"], start=start - 1, end=end, **settings)
    except ConversionException as e:
        if "password" in str(e).lower():
            raise ConvertError("err_pdf_password")
        raise ConvertError("err_convert", detail=str(e))
    except OSError as e:
        raise ConvertError("err_io", detail=str(e))
    finally:
        cv.close()
        if source != job["pdf"]:
            os.remove(source)

    _postprocess(parts["docx"], rep)
    _deliver_docx(job, rep, parts["docx"])


def _convert_word(job, rep):
    source = _clean_source(job, rep)
    # Word không báo tiến trình → GUI hiển thị thanh dạng indeterminate
    rep.status("st_word_running")
    tmp = partial_paths(job["out"])[job["fmt"]]
    try:
        with _WordApp(rep) as word:
            _word_save_as(word, source, tmp, job["fmt"])
    finally:
        if source != job["pdf"]:
            os.remove(source)
    _finish(tmp, job["out"])


def run_job(job, queue):
    """Điểm vào của process con.

    job = {kind: convert|export|import, pdf, out, fmt: docx|doc, engine: pdf2docx|reflow|word,
           page_count, start, end, exact_layout: bool, strip_running: bool}
    (start/end tính từ 1, None = tất cả trang; exact_layout chỉ áp dụng cho pdf2docx;
    strip_running = bỏ số trang/watermark lặp lại ở mép trang).
    kind="export": out = thư mục xuất .md để dịch; kind="import": out = thư mục đó, đọc bản dịch về.
    """
    ensure_std_streams()
    rep = _Reporter(queue)
    try:
        kind = job.get("kind", "convert")
        if kind == "export":
            _export_for_translation(job, rep)
        elif kind == "import":
            _import_translation(job, rep)
        elif kind == "translate":
            _auto_translate(job, rep)
        else:
            if job["engine"] == "word":
                _convert_word(job, rep)
            elif job["engine"] == "reflow":
                _convert_reflow(job, rep)
            else:
                _convert_pdf2docx(job, rep)
            rep.send("done", job["out"])
    except ConvertError as e:
        cleanup_partials(job["out"])
        rep.send("error", e.key, e.params)
    except MemoryError:
        cleanup_partials(job["out"])
        rep.send("error", "err_memory", {})
    except Exception as e:
        cleanup_partials(job["out"])
        traceback.print_exc()
        rep.send("error", "err_unexpected", {"detail": f"{type(e).__name__}: {e}"})


# ---------------------------------------------------------------------------
# Chạy thử bằng dòng lệnh (không cần GUI)
# ---------------------------------------------------------------------------

def _cli():
    import argparse
    import multiprocessing
    import queue as queue_mod

    import pymupdf

    ap = argparse.ArgumentParser(description="Chuyển PDF → Word (chạy thử converter)")
    ap.add_argument("pdf")
    ap.add_argument("out")
    ap.add_argument("--engine", choices=ENGINES, default="pdf2docx")
    ap.add_argument("--start", type=int)
    ap.add_argument("--end", type=int)
    ap.add_argument("--flow", action="store_true", help="tắt 'giữ bố cục sát PDF' (giãn dòng bội số)")
    ap.add_argument("--keep-running", action="store_true", help="giữ số trang/watermark lặp lại")
    ap.add_argument("--cancel-after", type=float, help="giả lập bấm Huỷ sau N giây")
    a = ap.parse_args()

    with pymupdf.open(a.pdf) as d:
        n = d.page_count
    fmt = os.path.splitext(a.out)[1].lstrip(".").lower()
    job = {"pdf": os.path.abspath(a.pdf), "out": os.path.abspath(a.out), "fmt": fmt,
           "engine": a.engine, "page_count": n, "start": a.start, "end": a.end,
           "exact_layout": not a.flow, "strip_running": not a.keep_running}
    q = multiprocessing.Queue()
    p = multiprocessing.Process(target=run_job, args=(job, q), daemon=True)
    t0 = time.perf_counter()
    p.start()
    word_pids, last = [], None
    while True:
        try:
            msg = q.get(timeout=0.1)
        except queue_mod.Empty:
            msg = None
        if msg:
            if msg[0] == "word_pid":
                word_pids.append(msg[1])
            if msg[0] == "progress" and msg[2] == last and int(msg[1]) % 10:
                pass  # in bớt cho gọn
            else:
                print(f"{time.perf_counter() - t0:7.2f}s", msg)
            last = msg[2] if msg[0] == "progress" else None
            if msg[0] in ("done", "error"):
                break
        if a.cancel_after and time.perf_counter() - t0 > a.cancel_after:
            p.terminate()
            p.join(2)
            kill_word(word_pids)
            left = cleanup_partials(job["out"])
            print("CANCELLED; word pids killed:", word_pids, "undeleted:", left)
            break
        if msg is None and not p.is_alive():
            print("worker died, exitcode", p.exitcode)
            break
    p.join(5)


if __name__ == "__main__":
    import multiprocessing
    multiprocessing.freeze_support()
    _cli()
