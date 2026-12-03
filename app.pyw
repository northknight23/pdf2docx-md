# -*- coding: utf-8 -*-
"""PDF → Word: giao diện Tkinter/ttk.

Chạy:  nhấp đúp app.pyw (chạy bằng pythonw, không hiện cửa sổ console)
       hoặc  py app.pyw  trong terminal để xem được lỗi in ra console khi cần gỡ lỗi.

Việc chuyển đổi chạy trong một multiprocessing.Process riêng (converter.run_job).
GUI chỉ đọc Queue bằng self.after(), không có vòng lặp chặn trong luồng giao diện.
"""

import base64
import ctypes
import importlib.util
import json
import multiprocessing
import os
import queue
import subprocess
import tempfile
import tkinter as tk
import traceback
from tkinter import filedialog, messagebox, ttk

try:
    import pymupdf
except ImportError:  # thiếu thư viện → main() báo bằng hộp thoại (.pyw không có console để in lỗi)
    pymupdf = None

import autotranslate
import converter
import i18n
import translate
from converter import ConvertError
from i18n import t

APP_DIR = os.path.dirname(os.path.abspath(__file__))
SETTINGS_FILE = os.path.join(APP_DIR, "settings.json")
POLL_MS = 100
PREVIEW_W, PREVIEW_H = 130, 180  # khung xem trước (px ở 96 DPI, tự nhân theo DPI màn hình)
INVALID_NAME_CHARS = set('\\/:*?"<>|')
RESERVED_NAMES = {"CON", "PRN", "AUX", "NUL"} | {f"{p}{i}" for p in ("COM", "LPT") for i in range(1, 10)}
OK_FG, WARN_FG, ERR_FG, NOTE_FG = "#1a7f37", "#b35900", "#c42b1c", "#6e6e6e"


def load_settings():
    try:
        with open(SETTINGS_FILE, encoding="utf-8") as f:
            data = json.load(f)
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError):
        return {}


def save_settings(data):
    try:
        with open(SETTINGS_FILE, "w", encoding="utf-8") as f:
            json.dump(data, f, ensure_ascii=False, indent=2)
    except OSError:
        pass  # không lưu được cài đặt thì bỏ qua, không làm phiền người dùng


def human_size(n):
    for unit in ("B", "KB", "MB"):
        if n < 1024:
            return f"{n:.0f} {unit}" if unit == "B" else f"{n:.1f} {unit}"
        n /= 1024
    return f"{n:.2f} GB"


def clean_path(text):
    """Bỏ khoảng trắng và dấu nháy (Explorer → "Copy as path" dán kèm dấu ")."""
    return text.strip().strip('"').strip("'").strip()


def shorten(name, limit=30):
    return name if len(name) <= limit else name[: limit - 12] + "…" + name[-11:]


class App(tk.Tk):
    def __init__(self):
        super().__init__()
        self.settings = load_settings()
        i18n.set_lang(self.settings.get("lang", i18n.DEFAULT_LANG))

        self.pdf = None              # PDF đã load: path, pages, size, has_text, png
        self.preview_img = None      # giữ tham chiếu để ảnh không bị thu hồi
        self.proc = None             # multiprocessing.Process đang chạy (None = rảnh)
        self.queue = None
        self.job = None
        self._poll_id = None         # lịch after() của poll, huỷ khi job kết thúc
        self.word_pids = set()       # WINWORD.EXE do job hiện tại mở (worker báo về)
        self.word_before = None      # WINWORD.EXE tự động hoá có sẵn trước job (None = job không dùng Word)
        self.warnings = []
        self.status = ("st_ready", {}, None, "")  # (khoá, tham số, %, màu)
        self.bar_mode = "determinate"
        self.done_path = None
        self.range_idx = 0           # 0 = tất cả, 1 = chọn khoảng
        self.out_dir_user_set = False
        self._tr_widgets = []        # (widget, khoá i18n) — để đổi ngôn ngữ tức thì

        style = ttk.Style(self)
        if "vista" in style.theme_names():
            style.theme_use("vista")
        self.scale = self.winfo_fpixels("1i") / 96.0

        self._build()
        self.apply_language()
        self._update_states()
        self.update_idletasks()
        self.minsize(self.winfo_reqwidth(), self.winfo_reqheight())
        self.resizable(True, False)
        self.protocol("WM_DELETE_WINDOW", self.on_close)

    # ------------------------------------------------------------------
    # Dựng giao diện
    # ------------------------------------------------------------------

    def _tr(self, widget, key):
        """Đăng ký widget có chữ lấy từ i18n."""
        self._tr_widgets.append((widget, key))
        return widget

    def _build(self):
        root = ttk.Frame(self, padding=(14, 10, 14, 12))
        root.grid(row=0, column=0, sticky="nsew")
        self.columnconfigure(0, weight=1)
        root.columnconfigure(1, weight=1)
        lbl = {"sticky": "w", "padx": (0, 10), "pady": 4}

        # --- Tiêu đề + ngôn ngữ ---
        head = ttk.Frame(root)
        head.grid(row=0, column=0, columnspan=3, sticky="ew", pady=(0, 8))
        head.columnconfigure(0, weight=1)
        self._tr(ttk.Label(head, font=("Segoe UI Semibold", 13)), "app_title").grid(row=0, column=0, sticky="w")
        self._tr(ttk.Label(head), "lang_label").grid(row=0, column=1, padx=(0, 6))
        langs = i18n.languages()
        self.lang_codes = [code for code, _ in langs]
        self.lang_cb = ttk.Combobox(head, state="readonly", width=12, values=[name for _, name in langs])
        self.lang_cb.current(self.lang_codes.index(i18n.get_lang()))
        self.lang_cb.bind("<<ComboboxSelected>>", self.on_lang_change)
        self.lang_cb.grid(row=0, column=2)

        # --- File PDF ---
        self._tr(ttk.Label(root), "pdf_label").grid(row=1, column=0, **lbl)
        self.pdf_var = tk.StringVar()
        self.pdf_entry = ttk.Entry(root, textvariable=self.pdf_var, width=54)
        self.pdf_entry.grid(row=1, column=1, sticky="ew", pady=4)
        self.pdf_entry.bind("<Return>", lambda e: self.load_pdf(self.pdf_var.get()))
        self.pdf_btn = self._tr(ttk.Button(root, command=self.browse_pdf), "browse")
        self.pdf_btn.grid(row=1, column=2, padx=(8, 0), pady=4)

        # --- Xem trước trang 1 + thông tin ---
        info = ttk.Frame(root)
        info.grid(row=2, column=1, columnspan=2, sticky="ew", pady=(4, 8))
        info.columnconfigure(1, weight=1)
        box = tk.Frame(info, width=round(PREVIEW_W * self.scale), height=round(PREVIEW_H * self.scale),
                       bg="white", highlightthickness=1, highlightbackground="#a0a0a0")
        box.grid(row=0, column=0, rowspan=5, sticky="nw")
        box.grid_propagate(False)
        self.preview = tk.Label(box, bg="white", fg="#9a9a9a", bd=0)
        self.preview.place(relx=0.5, rely=0.5, anchor="center")
        self.name_lbl = ttk.Label(info, font=("Segoe UI Semibold", 10), wraplength=round(340 * self.scale))
        self.pages_lbl = ttk.Label(info)
        self.size_lbl = ttk.Label(info)
        self.text_lbl = ttk.Label(info, wraplength=round(340 * self.scale))
        for r, w in enumerate((self.name_lbl, self.pages_lbl, self.size_lbl, self.text_lbl)):
            w.grid(row=r, column=1, sticky="nw", padx=(12, 0), pady=(0, 3))
        info.rowconfigure(4, weight=1)

        # --- Định dạng ---
        self._tr(ttk.Label(root), "format_label").grid(row=3, column=0, **lbl)
        self.fmt_var = tk.StringVar(value=self.settings.get("fmt") if self.settings.get("fmt") in converter.FORMATS
                                    else "docx")
        f = ttk.Frame(root)
        f.grid(row=3, column=1, columnspan=2, sticky="w")
        self.fmt_radios = []
        for i, (value, key) in enumerate((("docx", "fmt_docx"), ("doc", "fmt_doc"))):
            rb = self._tr(ttk.Radiobutton(f, variable=self.fmt_var, value=value, command=self.on_format_change), key)
            rb.grid(row=0, column=i, padx=(0, 18))
            self.fmt_radios.append(rb)

        # --- Engine ---
        # Nhớ lựa chọn lần trước (người dịch thường luôn dùng một chế độ)
        s = self.settings
        engine = s.get("engine") if s.get("engine") in converter.ENGINES else "pdf2docx"
        self._tr(ttk.Label(root), "engine_label").grid(row=4, column=0, **lbl)
        self.engine_var = tk.StringVar(value=engine)
        f = ttk.Frame(root)
        f.grid(row=4, column=1, columnspan=2, sticky="w")
        self.engine_radios = []
        engines = (("pdf2docx", "engine_pdf2docx"), ("reflow", "engine_reflow"), ("word", "engine_word"))
        for i, (value, key) in enumerate(engines):
            rb = self._tr(ttk.Radiobutton(f, variable=self.engine_var, value=value, command=self._update_states), key)
            rb.grid(row=0, column=i, padx=(0, 18))
            self.engine_radios.append(rb)

        # --- Tuỳ chọn ---
        self._tr(ttk.Label(root), "opts_label").grid(row=5, column=0, **lbl)
        self.strip_var = tk.BooleanVar(value=s.get("strip_running", True))
        self.exact_var = tk.BooleanVar(value=s.get("exact_layout", True))
        f = ttk.Frame(root)
        f.grid(row=5, column=1, columnspan=2, sticky="w")
        self.strip_chk = self._tr(ttk.Checkbutton(f, variable=self.strip_var), "strip_running")
        self.strip_chk.grid(row=0, column=0, padx=(0, 18))
        self.exact_chk = self._tr(ttk.Checkbutton(f, variable=self.exact_var), "exact_layout")
        self.exact_chk.grid(row=0, column=1)

        # --- Phạm vi trang ---
        self._tr(ttk.Label(root), "pages_label").grid(row=6, column=0, **lbl)
        f = ttk.Frame(root)
        f.grid(row=6, column=1, columnspan=2, sticky="w", pady=4)
        self.range_cb = ttk.Combobox(f, state="readonly", width=14)
        self.range_cb.bind("<<ComboboxSelected>>", self.on_range_change)
        self.range_cb.grid(row=0, column=0)
        self.from_lbl = self._tr(ttk.Label(f), "range_from")
        self.from_lbl.grid(row=0, column=1, padx=(12, 4))
        self.from_var = tk.StringVar(value="1")
        self.from_spin = ttk.Spinbox(f, from_=1, to=1, width=6, textvariable=self.from_var)
        self.from_spin.grid(row=0, column=2)
        self.to_lbl = self._tr(ttk.Label(f), "range_to")
        self.to_lbl.grid(row=0, column=3, padx=(10, 4))
        self.to_var = tk.StringVar(value="1")
        self.to_spin = ttk.Spinbox(f, from_=1, to=1, width=6, textvariable=self.to_var)
        self.to_spin.grid(row=0, column=4)
        self.word_note = self._tr(ttk.Label(f, foreground=NOTE_FG), "range_word_note")
        self.word_note.grid(row=0, column=5, padx=(12, 0))

        # --- Nơi lưu ---
        self._tr(ttk.Label(root), "outdir_label").grid(row=7, column=0, **lbl)
        self.out_dir_var = tk.StringVar(value=self.settings.get("last_out_dir", ""))
        self.out_dir_entry = ttk.Entry(root, textvariable=self.out_dir_var)
        self.out_dir_entry.grid(row=7, column=1, sticky="ew", pady=4)
        # người dùng tự sửa thư mục → giữ nguyên khi mở PDF khác
        self.out_dir_entry.bind("<Key>", lambda e: setattr(self, "out_dir_user_set", True))
        self.dir_btn = self._tr(ttk.Button(root, command=self.browse_dir), "browse")
        self.dir_btn.grid(row=7, column=2, padx=(8, 0), pady=4)

        self._tr(ttk.Label(root), "outname_label").grid(row=8, column=0, **lbl)
        self.out_name_var = tk.StringVar()
        self.out_name_entry = ttk.Entry(root, textvariable=self.out_name_var)
        self.out_name_entry.grid(row=8, column=1, sticky="ew", pady=4)

        # --- Nút ---
        f = ttk.Frame(root)
        f.grid(row=9, column=1, columnspan=2, sticky="w", pady=(10, 8))
        self.convert_btn = self._tr(ttk.Button(f, command=self.start_convert, default="active"), "convert")
        self.convert_btn.grid(row=0, column=0, padx=(0, 8))
        self.cancel_btn = self._tr(ttk.Button(f, command=self.cancel), "cancel")
        self.cancel_btn.grid(row=0, column=1, padx=(0, 8))
        self.open_btn = self._tr(ttk.Button(f, command=self.open_folder), "open_folder")
        self.open_btn.grid(row=0, column=2)
        self.open_btn.grid_remove()  # chỉ hiện khi chuyển xong

        # --- Dịch bằng Claude: xuất mỗi chương 1 file .md / nhập bản dịch về ---
        self._tr(ttk.Label(root), "tr_label").grid(row=10, column=0, **lbl)
        f = ttk.Frame(root)
        f.grid(row=10, column=1, columnspan=2, sticky="w", pady=(0, 8))
        self.export_btn = self._tr(ttk.Button(f, command=self.start_export), "tr_export")
        self.export_btn.grid(row=0, column=0, padx=(0, 8))
        self.import_btn = self._tr(ttk.Button(f, command=self.start_import), "tr_import")
        self.import_btn.grid(row=0, column=1, padx=(0, 8))
        self.auto_btn = self._tr(ttk.Button(f, command=self.start_auto), "tr_auto")
        self.auto_btn.grid(row=0, column=2, padx=(0, 8))
        self._tr(ttk.Label(f), "tr_model").grid(row=0, column=3, padx=(4, 4))
        model = self.settings.get("claude_model")
        self.model_cb = ttk.Combobox(f, state="readonly", width=8, values=autotranslate.MODELS)
        self.model_cb.current(autotranslate.MODELS.index(model) if model in autotranslate.MODELS else 0)
        self.model_cb.grid(row=0, column=4)

        # --- Thanh tiến trình + trạng thái ---
        f = ttk.Frame(root)
        f.grid(row=11, column=0, columnspan=3, sticky="ew")
        f.columnconfigure(0, weight=1)
        self.bar = ttk.Progressbar(f, mode="determinate", maximum=100)
        self.bar.grid(row=0, column=0, sticky="ew")
        self.status_lbl = ttk.Label(f, width=36, anchor="w")
        self.status_lbl.grid(row=0, column=1, sticky="w", padx=(10, 0))

    # ------------------------------------------------------------------
    # Ngôn ngữ, trạng thái hiển thị
    # ------------------------------------------------------------------

    def on_lang_change(self, _event=None):
        code = self.lang_codes[self.lang_cb.current()]
        i18n.set_lang(code)
        self.apply_language()
        self.settings["lang"] = code
        save_settings(self.settings)

    def apply_language(self):
        """Cập nhật toàn bộ chữ trên giao diện theo ngôn ngữ hiện tại (không cần khởi động lại)."""
        self.title(t("app_title"))
        for widget, key in self._tr_widgets:
            widget.configure(text=t(key))
        self.range_cb.configure(values=[t("range_all"), t("range_custom")])
        self.range_cb.current(self.range_idx)
        self.render_info()
        self.render_status()

    def render_info(self):
        if not self.pdf:
            self.preview.configure(image="", text=t("preview_none"))
            self.name_lbl.configure(text=t("no_file"))
            for w in (self.pages_lbl, self.size_lbl, self.text_lbl):
                w.configure(text="")
            return
        self.preview.configure(image=self.preview_img, text="")
        self.name_lbl.configure(text=os.path.basename(self.pdf["path"]))
        self.pages_lbl.configure(text=t("info_pages", n=self.pdf["pages"]))
        self.size_lbl.configure(text=t("info_size", size=human_size(self.pdf["size"])))
        if self.pdf["has_text"]:
            self.text_lbl.configure(text=t("info_text_ok"), foreground=OK_FG)
        else:
            self.text_lbl.configure(text=t("info_text_scan"), foreground=WARN_FG)

    def set_status(self, key, params=None, pct=None, fg=""):
        self.status = (key, params or {}, pct, fg)
        self.render_status()

    def render_status(self):
        key, params, pct, fg = self.status
        text = t(key, **params)
        if pct is not None:
            text = t("st_pct", text=text, pct=int(pct))
        self.status_lbl.configure(text=text, foreground=fg)

    def set_bar(self, pct):
        """pct = None → chạy dạng indeterminate (không đo được tiến độ)."""
        if pct is None:
            if self.bar_mode != "indeterminate":
                self.bar_mode = "indeterminate"
                self.bar.configure(mode="indeterminate", value=0)
                self.bar.start(15)
        else:
            if self.bar_mode != "determinate":
                self.bar.stop()
                self.bar_mode = "determinate"
                self.bar.configure(mode="determinate")
            self.bar.configure(value=pct)

    def _update_states(self):
        """Bật/tắt widget theo trạng thái: đang chạy, engine, phạm vi trang."""
        running = self.proc is not None
        engine = self.engine_var.get()
        word = engine == "word"
        normal = "disabled" if running else "normal"
        for w in (self.pdf_entry, self.out_dir_entry, self.out_name_entry, self.pdf_btn, self.dir_btn,
                  *self.fmt_radios, *self.engine_radios, self.strip_chk):
            w.configure(state=normal)
        # "Giữ bố cục sát PDF" chỉ có nghĩa với pdf2docx; engine Word không chọn được khoảng trang
        self.exact_chk.configure(state="normal" if engine == "pdf2docx" and not running else "disabled")
        self.range_cb.configure(state="disabled" if running or word or not self.pdf else "readonly")
        custom = self.range_idx == 1 and self.pdf is not None and not word and not running
        for w in (self.from_lbl, self.from_spin, self.to_lbl, self.to_spin):
            w.configure(state="normal" if custom else "disabled")
        if word:
            self.word_note.grid()
        else:
            self.word_note.grid_remove()
        self.convert_btn.configure(state="disabled" if running else "normal")
        self.export_btn.configure(state="disabled" if running or not self.pdf else "normal")
        self.import_btn.configure(state="disabled" if running else "normal")
        self.auto_btn.configure(state="disabled" if running else "normal")
        self.model_cb.configure(state="disabled" if running else "readonly")
        self.cancel_btn.configure(state="normal" if running else "disabled")

    def error(self, key, **params):
        messagebox.showerror(t("title_error"), t(key, **params), parent=self)

    # ------------------------------------------------------------------
    # Chọn file / thư mục
    # ------------------------------------------------------------------

    def browse_pdf(self):
        init = os.path.dirname(self.pdf["path"]) if self.pdf else self.settings.get("last_pdf_dir", "")
        path = filedialog.askopenfilename(
            parent=self, title=t("dlg_pick_pdf"), initialdir=init or os.path.expanduser("~"),
            filetypes=[(t("ft_pdf"), "*.pdf"), (t("ft_all"), "*.*")])
        if path:
            self.load_pdf(path)

    def browse_dir(self):
        init = clean_path(self.out_dir_var.get()) or self.settings.get("last_out_dir", "")
        folder = filedialog.askdirectory(parent=self, title=t("dlg_pick_dir"),
                                         initialdir=init or os.path.expanduser("~"), mustexist=True)
        if folder:
            self.out_dir_var.set(os.path.normpath(folder))
            self.out_dir_entry.xview_moveto(1.0)
            self.out_dir_user_set = True

    def _read_pdf(self, path):
        """Đọc thông tin PDF + render trang 1. Lỗi → ConvertError có khoá i18n."""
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
                raise ConvertError("err_pdf_broken", detail=t("err_pdf_empty"))
            # Lấy mẫu tối đa 12 trang rải đều cả cuốn (không chỉ vài trang đầu: light novel thường mở
            # đầu bằng nhiều trang tranh màu). Không trang nào có chữ → nhiều khả năng là PDF scan.
            sample = sorted({round(i * (n - 1) / 11) for i in range(12)}) if n > 12 else range(n)
            has_text = any(doc[i].get_text("text").strip() for i in sample)
            page = doc[0]
            zoom = min((PREVIEW_W * self.scale - 4) / page.rect.width,
                       (PREVIEW_H * self.scale - 4) / page.rect.height)
            png = page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), alpha=False).tobytes("png")
        except ConvertError:
            raise
        except Exception as e:
            raise ConvertError("err_pdf_broken", detail=str(e))
        finally:
            doc.close()
        return {"path": path, "pages": n, "size": os.path.getsize(path), "has_text": has_text, "png": png}

    def load_pdf(self, raw):
        if self.proc is not None:
            return
        path = clean_path(raw)
        if not path:
            return
        path = os.path.normpath(os.path.abspath(os.path.expandvars(path)))
        self.pdf_var.set(path)
        self.pdf_entry.xview_moveto(1.0)
        try:
            info = self._read_pdf(path)
        except ConvertError as e:
            self.pdf = None
            self.preview_img = None
            self.render_info()
            self._update_states()
            self.error(e.key, **e.params)
            return

        self.pdf = info
        self.preview_img = tk.PhotoImage(data=base64.b64encode(info["png"]))
        n = info["pages"]
        # Thư mục lưu mặc định = thư mục chứa PDF (trừ khi người dùng đã tự chọn)
        if not self.out_dir_user_set or not self.out_dir_var.get().strip():
            self.out_dir_var.set(os.path.dirname(path))
            self.out_dir_entry.xview_moveto(1.0)
        self.out_name_var.set(os.path.splitext(os.path.basename(path))[0] + "." + self.fmt_var.get())
        for spin in (self.from_spin, self.to_spin):
            spin.configure(to=n)
        self.from_var.set("1")
        self.to_var.set(str(n))
        self.range_idx = 0
        self.range_cb.current(0)
        self.done_path = None
        self.open_btn.grid_remove()
        self.set_bar(0)
        self.set_status("st_ready")
        self.render_info()
        self._update_states()
        self.settings["last_pdf_dir"] = os.path.dirname(path)
        save_settings(self.settings)

    def on_format_change(self):
        """Đổi DOCX/DOC → tự đổi đuôi tên file."""
        name = self.out_name_var.get().strip()
        stem, ext = os.path.splitext(name)
        if ext.lower() not in (".docx", ".doc"):
            stem = name
        if stem:
            self.out_name_var.set(f"{stem}.{self.fmt_var.get()}")

    def on_range_change(self, _event=None):
        self.range_idx = self.range_cb.current()
        self._update_states()

    # ------------------------------------------------------------------
    # Chuyển đổi
    # ------------------------------------------------------------------

    def _out_dir(self):
        """Thư mục lưu hợp lệ (tồn tại, ghi được) hoặc None nếu lỗi."""
        out_dir = clean_path(self.out_dir_var.get()) or os.path.dirname(self.pdf["path"])
        out_dir = os.path.normpath(os.path.abspath(os.path.expandvars(out_dir)))
        if not os.path.isdir(out_dir):
            self.error("err_outdir_missing", path=out_dir)
            return None
        try:
            with tempfile.TemporaryFile(dir=out_dir):
                pass
        except OSError as e:
            self.error("err_outdir_readonly", path=out_dir, detail=str(e))
            return None
        self.out_dir_var.set(out_dir)
        return out_dir

    def _output_path(self, fmt):
        """Kiểm tra thư mục + tên file, trả về đường dẫn đích hoặc None nếu lỗi."""
        out_dir = self._out_dir()
        if not out_dir:
            return None
        name = self.out_name_var.get().strip()
        stem, ext = os.path.splitext(name)
        if ext.lower() not in (".docx", ".doc"):
            stem = name
        stem = stem.rstrip(". ")
        if (not stem or any(c in INVALID_NAME_CHARS or ord(c) < 32 for c in stem)
                or stem.split(".")[0].upper() in RESERVED_NAMES):
            self.error("err_bad_name")
            return None
        name = f"{stem}.{fmt}"
        self.out_name_var.set(name)
        return os.path.join(out_dir, name)

    def _ready_pdf(self):
        """PDF đã chọn và còn tồn tại (người dùng dán đường dẫn nhưng chưa nhấn Enter → load luôn)."""
        typed = clean_path(self.pdf_var.get())
        if typed and (not self.pdf or os.path.normpath(os.path.abspath(typed)) != self.pdf["path"]):
            self.load_pdf(typed)
        if not self.pdf:
            if not typed:
                self.error("err_no_pdf")
            return False
        if not os.path.isfile(self.pdf["path"]):
            self.error("err_pdf_not_found", path=self.pdf["path"])
            return False
        return True

    def _page_range(self, engine):
        """(start, end) theo ô Trang; (None, None) = tất cả; False nếu khoảng không hợp lệ."""
        n = self.pdf["pages"]
        if engine == "word" or self.range_idx != 1:
            return None, None
        try:
            a, b = int(self.from_var.get()), int(self.to_var.get())
        except ValueError:
            a = b = 0
        if not 1 <= a <= b <= n:
            self.error("err_range", n=n)
            return False
        return (None, None) if (a, b) == (1, n) else (a, b)

    def _word_ready(self):
        if not converter.pywin32_available():
            self.error("err_no_pywin32")
            return False
        if not converter.word_installed():
            self.error("err_no_word")
            return False
        return True

    def _launch(self, job, uses_word):
        """Chạy job trong process con và bắt đầu đọc Queue."""
        self.job = job
        self.word_pids = set()
        self.warnings = []
        self.done_path = None
        # Ghi nhận các Word tự động hoá đang có, để khi Huỷ chỉ kill instance do job này mở
        self.word_before = converter.word_automation_pids() if uses_word else None
        self.queue = multiprocessing.Queue()
        self.proc = multiprocessing.Process(target=converter.run_job, args=(job, self.queue), daemon=True)
        self.proc.start()
        self.open_btn.grid_remove()
        self.set_bar(0)
        self.set_status("st_starting")
        self._update_states()
        self._poll_id = self.after(POLL_MS, self.poll)

    def start_convert(self):
        if self.proc is not None or not self._ready_pdf():
            return
        fmt = self.fmt_var.get()
        engine = self.engine_var.get()
        rng = self._page_range(engine)
        if rng is False:
            return
        uses_word = engine == "word" or fmt == "doc"
        if uses_word and not self._word_ready():
            return
        out = self._output_path(fmt)
        if not out:
            return
        if os.path.exists(out) and not messagebox.askyesno(
                t("title_confirm"), t("ask_overwrite", path=out), parent=self, icon="warning"):
            return
        converter.cleanup_partials(out)  # file tạm sót lại từ lần chạy bị gián đoạn trước (nếu có)
        job = {"kind": "convert", "pdf": self.pdf["path"], "out": out, "fmt": fmt, "engine": engine,
               "page_count": self.pdf["pages"], "start": rng[0], "end": rng[1],
               "exact_layout": bool(self.exact_var.get()),
               "strip_running": bool(self.strip_var.get())}
        self.settings.update(last_out_dir=os.path.dirname(out), engine=engine, fmt=fmt,
                             exact_layout=job["exact_layout"], strip_running=job["strip_running"])
        save_settings(self.settings)
        self._launch(job, uses_word)

    def start_export(self):
        """Xuất mỗi chương thành một file .md để dịch bằng Claude."""
        if self.proc is not None or not self._ready_pdf():
            return
        rng = self._page_range("reflow")
        if rng is False:
            return
        out_dir = self._out_dir()
        if not out_dir:
            return
        stem = os.path.splitext(os.path.basename(self.pdf["path"]))[0]
        folder = os.path.join(out_dir, f"{stem} - ban dich")
        if translate.is_export_folder(folder) and not messagebox.askyesno(
                t("title_confirm"), t("ask_reexport", path=folder), parent=self, icon="warning"):
            return
        converter.cleanup_partials(folder)
        job = {"kind": "export", "pdf": self.pdf["path"], "out": folder, "fmt": self.fmt_var.get(),
               "engine": "reflow", "page_count": self.pdf["pages"], "start": rng[0], "end": rng[1],
               "strip_running": bool(self.strip_var.get())}
        self.settings.update(last_out_dir=out_dir, last_export_dir=folder)
        save_settings(self.settings)
        self._launch(job, uses_word=False)

    def _pick_export_folder(self):
        """Hỏi thư mục đã xuất để dịch; trả về đường dẫn hợp lệ hoặc None."""
        init = self.settings.get("last_export_dir") or clean_path(self.out_dir_var.get())
        folder = filedialog.askdirectory(parent=self, title=t("dlg_pick_export"),
                                         initialdir=init or os.path.expanduser("~"), mustexist=True)
        if not folder:
            return None
        folder = os.path.normpath(folder)
        if not translate.is_export_folder(folder):
            self.error("err_tr_not_folder", path=folder)
            return None
        return folder

    def start_auto(self):
        """Dịch tự động các đoạn còn thiếu bằng Claude Code CLI, xong thì ghép file Word."""
        if self.proc is not None:
            return
        if not autotranslate.find_claude():
            self.error("err_cli_missing")
            return
        folder = self._pick_export_folder()
        if not folder:
            return
        fmt = self.fmt_var.get()
        if fmt == "doc" and not self._word_ready():
            return
        try:
            _, todo, missing, total = autotranslate.plan(folder)
        except (OSError, ValueError, KeyError) as e:
            self.error("err_tr_not_folder", path=f"{folder}\n\n{e}")
            return
        self.settings["last_export_dir"] = folder
        model = autotranslate.MODELS[self.model_cb.current()]
        self.settings["claude_model"] = model
        save_settings(self.settings)
        if not missing:
            messagebox.showinfo(t("app_title"), t("info_cli_nothing"), parent=self)
            return
        if not messagebox.askyesno(t("title_confirm"), t("ask_cli_start", model=model, path=folder,
                                                          missing=missing, total=total, chapters=len(todo)),
                                   parent=self):
            return
        converter.cleanup_partials(folder)
        self._launch({"kind": "translate", "out": folder, "fmt": fmt, "model": model}, uses_word=fmt == "doc")

    def start_import(self):
        """Ghép bản dịch Claude trả về (trong <thư mục xuất>/da-dich) thành file Word."""
        if self.proc is not None:
            return
        folder = self._pick_export_folder()
        if not folder:
            return
        fmt = self.fmt_var.get()
        if fmt == "doc" and not self._word_ready():
            return
        converter.cleanup_partials(folder)
        self.settings["last_export_dir"] = folder
        save_settings(self.settings)
        self._launch({"kind": "import", "out": folder, "fmt": fmt}, uses_word=fmt == "doc")

    def poll(self):
        """Đọc tin nhắn từ process con mỗi 100 ms."""
        if self.proc is None:
            return
        try:
            for _ in range(500):  # đọc dồn nhưng có giới hạn để GUI không bị đơ
                if self._handle(self.queue.get_nowait()):
                    return
        except queue.Empty:
            pass
        if not self.proc.is_alive():
            # Process đã thoát: đọc nốt tin nhắn còn trong ống rồi mới kết luận là chết bất thường
            try:
                while True:
                    if self._handle(self.queue.get(timeout=0.3)):
                        return
            except queue.Empty:
                pass
            self._finish_error("err_worker_died", {"code": self.proc.exitcode})
            return
        self._poll_id = self.after(POLL_MS, self.poll)

    def _handle(self, msg):
        """Xử lý 1 tin nhắn. Trả về True khi job kết thúc."""
        kind = msg[0]
        if kind == "progress":
            _, pct, key, params = msg
            self.set_bar(pct)
            self.set_status(key, params, pct)
        elif kind == "status":
            _, key, params = msg
            self.set_bar(None)
            self.set_status(key, params)
        elif kind == "warn":
            self.warnings.append((msg[1], msg[2]))
        elif kind == "word_pid":
            self.word_pids.add(msg[1])
        elif kind == "done":
            self._finish_ok(msg[1], *msg[2:])
            return True
        elif kind == "error":
            self._finish_error(msg[1], msg[2])
            return True
        return False

    def _stop_polling(self):
        if self._poll_id is not None:
            self.after_cancel(self._poll_id)
            self._poll_id = None

    def _end_process(self):
        self._stop_polling()
        proc, self.proc, self.queue = self.proc, None, None
        if proc is not None:
            proc.join(1)
            if proc.is_alive():
                proc.terminate()
                proc.join(1)

    def _kill_job_word(self, sweep):
        """Kill WINWORD.EXE của job. sweep=True: kill cả Word tự động hoá mới xuất hiện từ lúc
        bắt đầu job (Word có thể đang khởi động, worker chưa kịp báo PID)."""
        pids = set(self.word_pids)
        if sweep and self.word_before is not None:
            pids |= converter.word_automation_pids() - self.word_before
        if pids:
            converter.kill_word(pids)

    def _finish_ok(self, path, key="st_done", params=None):
        self._end_process()
        self.done_path = path
        self.set_bar(100)
        self.set_status(key, params or {"name": shorten(os.path.basename(path))}, fg=OK_FG)
        self.open_btn.grid()
        self._update_states()
        if self.warnings:
            items = list(dict.fromkeys(t(k, **p) for k, p in self.warnings))  # bỏ trùng, giữ thứ tự
            shown = ["• " + s for s in items[:8]]
            if len(items) > 8:
                shown.append(t("more_warnings", n=len(items) - 8))
            if self.job.get("kind") in ("import", "translate"):
                shown.append("\n" + t("tr_see_report", name=translate.REPORT_NAME))
            messagebox.showwarning(t("title_warning"),
                                   t("done_with_warnings", n=len(items), items="\n".join(shown)), parent=self)

    def _finish_error(self, key, params):
        crashed = key == "err_worker_died"
        self._end_process()
        self._kill_job_word(sweep=crashed)
        converter.cleanup_partials(self.job["out"])
        self.set_bar(0)
        self.set_status("st_failed", fg=ERR_FG)
        self._update_states()
        self.error(key, **params)

    def cancel(self):
        """Huỷ: terminate process con, kill Word do job mở, xoá file dở dang."""
        if self.proc is None:
            return
        self.set_status("st_cancelling")
        self.cancel_btn.configure(state="disabled")
        self.update_idletasks()
        # Đọc nốt tin nhắn trước khi kill (có thể có PID Word vừa báo, hoặc job vừa xong)
        try:
            while True:
                if self._handle(self.queue.get_nowait()):
                    return  # job đã kết thúc đúng lúc bấm Huỷ
        except (queue.Empty, OSError, EOFError):
            pass
        self._stop_polling()
        proc, self.proc, self.queue = self.proc, None, None
        if self.job.get("kind") == "translate":
            # Dịch tự động: process con đang chạy claude.exe — kill cả cây, không để claude chạy mồ côi
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(proc.pid)], capture_output=True,
                           creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        proc.terminate()
        proc.join(2)
        self._kill_job_word(sweep=True)
        failed = converter.cleanup_partials(self.job["out"])
        self.set_bar(0)
        self.set_status("st_cancelled")
        self._update_states()
        if failed:
            messagebox.showwarning(t("title_warning"), t("cleanup_failed", items="\n".join(failed)), parent=self)
        if self.word_before is not None:
            # DCOM có thể vẫn đang bật Word lúc kill → kiểm tra lại sau vài giây
            before = self.word_before
            self.after(3000, lambda: self._reap_orphan_word(before))

    def _reap_orphan_word(self, before):
        if self.proc is None:  # không đụng tới Word của job mới
            converter.kill_word(converter.word_automation_pids() - before)

    def open_folder(self):
        if self.done_path and os.path.isdir(self.done_path):
            os.startfile(self.done_path)
        elif self.done_path and os.path.exists(self.done_path):
            subprocess.Popen(f'explorer /select,"{os.path.normpath(self.done_path)}"')
        elif self.done_path and os.path.isdir(os.path.dirname(self.done_path)):
            os.startfile(os.path.dirname(self.done_path))

    def on_close(self):
        if self.proc is not None:
            if not messagebox.askyesno(t("title_confirm"), t("ask_quit_running"), parent=self, icon="warning"):
                return
            self.cancel()
            if self.word_before is not None:
                # Ẩn cửa sổ, chờ chút để chắc không còn WINWORD.EXE mồ côi rồi mới thoát
                before = self.word_before
                self.withdraw()
                self.after(3000, lambda: (self._reap_orphan_word(before), self.destroy()))
                return
        self.destroy()

    def report_callback_exception(self, exc, val, tb):
        """Lỗi không lường trước trong giao diện. Mặc định Tk in ra stderr — với .pyw không có
        console nên người dùng sẽ không thấy gì; hiện hộp thoại thay thế."""
        detail = "".join(traceback.format_exception_only(exc, val)).strip()
        messagebox.showerror(t("title_error"), t("err_unexpected", detail=detail), parent=self)


def missing_packages():
    """Thư viện bắt buộc chưa cài (pywin32 chỉ cần cho DOC/engine Word, kiểm tra lúc chuyển đổi)."""
    missing = [] if pymupdf is not None else ["pymupdf"]
    if importlib.util.find_spec("pdf2docx") is None:
        missing.append("pdf2docx")
    return missing


def main():
    converter.ensure_std_streams()
    try:
        ctypes.windll.shcore.SetProcessDpiAwareness(1)  # chữ sắc nét trên màn hình scale 125–150%
    except Exception:
        pass
    missing = missing_packages()
    if missing:
        i18n.set_lang(load_settings().get("lang", i18n.DEFAULT_LANG))
        root = tk.Tk()
        root.withdraw()
        messagebox.showerror(t("title_error"), t("err_missing_deps", names=", ".join(missing)), parent=root)
        root.destroy()
        return
    App().mainloop()


if __name__ == "__main__":
    # Bắt buộc với multiprocessing trên Windows (và khi đóng gói thành .exe)
    multiprocessing.freeze_support()
    main()
