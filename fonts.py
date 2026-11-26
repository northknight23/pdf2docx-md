# -*- coding: utf-8 -*-
"""Font: ánh xạ font trong PDF sang font có sẵn trên Windows."""

import re

# Font hay gặp trong PDF nhưng Windows không cài sẵn (hoặc chỉ khác tên PostScript),
# ánh xạ sang font Windows có CÙNG kích thước ký tự (metric-compatible). Nếu để nguyên,
# Word thay bằng một font rộng hơn → mỗi trang dài ra, tràn sang trang mới
# (thực tế: Mushoku Tensei vol 23 thành 376 trang Word thay vì 220).
FONT_MAP = {
    "liberationserif": "Times New Roman",
    "liberationsans": "Arial",
    "liberationsansnarrow": "Arial Narrow",
    "liberationmono": "Courier New",
    "tinos": "Times New Roman",
    "arimo": "Arial",
    "cousine": "Courier New",
    "timesnewromanpsmt": "Times New Roman",
    "timesnewromanps": "Times New Roman",
    "timesroman": "Times New Roman",
    "times": "Times New Roman",
    "arialmt": "Arial",
    "helvetica": "Arial",
    "couriernewpsmt": "Courier New",
    "courier": "Courier New",
}
DEFAULT_FONT = "Times New Roman"
_STYLE_WORDS = r"(?:\s+(?:Bold|Italic|Oblique|Light|Semibold|SemiBold|Black|Medium|Regular|Condensed|Narrow))+$"


def font_key(name):
    """"AAAAAB+Liberation Serif,Bold" / "LiberationSerif-Italic" → "liberationserif"."""
    name = name.split("+", 1)[-1]
    name = re.split(r"[,-]", name)[0]
    return re.sub(r"\s+", "", name).lower()


def installed_fonts():
    """{khoá: tên họ font} của các font cài trên máy (cả cho mọi người lẫn riêng user).

    Khoá = tên bỏ khoảng trắng, chữ thường ("bookantiqua"); giá trị = tên Word hiểu ("Book Antiqua").
    """
    import winreg
    fonts = {}
    for hive in (winreg.HKEY_LOCAL_MACHINE, winreg.HKEY_CURRENT_USER):
        try:
            k = winreg.OpenKey(hive, r"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts")
        except OSError:
            continue
        with k:
            i = 0
            while True:
                try:
                    value_name = winreg.EnumValue(k, i)[0]
                except OSError:
                    break
                i += 1
                # "Times New Roman Bold (TrueType)", "MS Gothic & MS UI Gothic (TrueType)"
                value_name = re.sub(r"\s*\((TrueType|OpenType|All res)\)\s*$", "", value_name, flags=re.I)
                for part in value_name.split("&"):
                    # Lưu cả tên đầy đủ ("Yu Gothic Medium" — có font mà chữ chỉ kiểu là một phần
                    # của tên họ) lẫn tên đã bỏ chữ chỉ kiểu ("Times New Roman Bold" → "Times New Roman")
                    for name in (part.strip(), re.sub(_STYLE_WORDS, "", part.strip(), flags=re.I)):
                        if name:
                            fonts.setdefault(re.sub(r"\s+", "", name).lower(), name)
    return fonts


def is_installed(family, installed):
    key = re.sub(r"\s+", "", family).lower()
    return key in installed or any(k.startswith(key) for k in installed)


def windows_font(pdf_font, installed=None):
    """Tên font nên dùng trong Word cho một font lấy từ PDF.

    Có trong FONT_MAP → font tương đương; đã cài trên máy → tên họ font đúng như Word hiểu;
    còn lại → DEFAULT_FONT.
    """
    key = font_key(pdf_font)
    if key in FONT_MAP:
        return FONT_MAP[key]
    if installed:
        if key in installed:
            return installed[key]
        # "BookAntiquaPS" → "Book Antiqua": khoá font đã cài là tiền tố của tên trong PDF
        best = max((k for k in installed if len(k) >= 4 and key.startswith(k)), key=len, default=None)
        if best:
            return installed[best]
    return DEFAULT_FONT
