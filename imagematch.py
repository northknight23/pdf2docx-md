# -*- coding: utf-8 -*-
"""Nhận ra ảnh thay thế ứng với ảnh gốc nào bằng NỘI DUNG ảnh (không cần tên file).

Dùng "dấu vân tay" dHash 16×16 (256 bit): thu nhỏ ảnh xám rồi so độ sáng từng điểm với điểm bên phải.
Bền với đổi kích thước, nén JPG/PNG, chỉnh màu nhẹ và cả việc đổi chữ trên tranh (bản Việt hoá) — thử trên
Xa Tục vol 1: ảnh đúng giống 78–92%, ứng viên sai cao nhất 62%.
"""

import os

THRESHOLD = 0.70    # giống ít nhất chừng này mới gợi ý
MARGIN = 0.10       # và hơn ứng viên thứ hai ít nhất chừng này
SUSPICIOUS = 0.60   # ảnh đã gán mà giống ảnh gốc dưới mức này → có thể gán nhầm
_N = 16


def available():
    try:
        import cv2  # noqa: F401
        import numpy  # noqa: F401
        return True
    except ImportError:
        return False


def fingerprint(path):
    """Vân tay của một file ảnh, hoặc None nếu không đọc được."""
    import cv2
    import numpy as np
    try:
        data = np.fromfile(path, np.uint8)  # đọc kiểu này để đường dẫn tiếng Việt không lỗi
        img = cv2.imdecode(data, cv2.IMREAD_GRAYSCALE)
    except (OSError, ValueError):
        return None
    if img is None or img.size == 0:
        return None
    small = cv2.resize(img, (_N + 1, _N), interpolation=cv2.INTER_AREA)
    return (small[:, 1:] > small[:, :-1]).flatten()


def similarity(a, b):
    if a is None or b is None:
        return None
    import numpy as np
    return float(1 - np.count_nonzero(a != b) / a.size)


def best_matches(fp, originals):
    """[(độ giống, số ảnh)] xếp giảm dần. originals: {số ảnh: vân tay}."""
    scores = [(similarity(fp, h), no) for no, h in originals.items() if h is not None]
    return sorted(((s, no) for s, no in scores if s is not None), reverse=True)


def suggest(fp, originals):
    """(số ảnh, độ giống) nếu chắc chắn; None nếu không có ảnh nào đủ giống hoặc hai ứng viên quá sát nhau."""
    ranked = best_matches(fp, originals)
    if not ranked:
        return None
    best, no = ranked[0]
    second = ranked[1][0] if len(ranked) > 1 else 0.0
    if best >= THRESHOLD and best - second >= MARGIN:
        return no, best
    return None


def fingerprints(paths):
    """{khoá: vân tay} cho {khoá: đường dẫn}; file không có → None."""
    return {k: (fingerprint(p) if p and os.path.isfile(p) else None) for k, p in paths.items()}
