# -*- coding: utf-8 -*-
"""Dịch tự động thư mục đã xuất (.md theo chương) bằng Claude Code CLI (`claude -p`).

Dùng tài khoản claude.ai đã đăng nhập trong Claude Code (không cần API key) — tính vào hạn mức
của gói claude.ai. Mỗi lần gọi dịch một phần (~CHUNK_WORDS từ) các đoạn CHƯA có bản dịch trong
da-dich/, lưu ngay thành một file da-dich/auto-….md, nên dừng giữa chừng rồi chạy lại sẽ dịch tiếp.

System prompt = sổ tay dịch của thư mục (_so-tay-dich.md) + phần quy tắc cho chế độ tự động.
Kèm vài đoạn đã dịch ngay trước làm ngữ cảnh để giữ mạch xưng hô.
"""

import json
import os
import re
import shutil
import subprocess
import tempfile
import time

import translate

CHUNK_WORDS = 2000      # số từ tiếng Anh mỗi lần gọi
CHUNK_MAX_PARAS = 150
CONTEXT_PARAS = 15      # số đoạn đã dịch ngay trước, gửi kèm làm ngữ cảnh
RETRY_ROUNDS = 2        # dịch lại các đoạn bị sót tối đa bao nhiêu lượt
CALL_TIMEOUT = 20 * 60  # giây, mỗi lần gọi
LIMIT_WAIT = 15 * 60    # hết hạn mức mà không rõ giờ mở lại → chờ chừng này rồi thử lại
ERROR_RETRIES = 3
MODELS = ("opus", "sonnet")
AUTO_PREFIX = "auto-"

AUTO_RULES = """

## Chế độ dịch tự động (ưu tiên hơn mọi quy tắc định dạng ở trên)

- Bạn đang được gọi tự động bởi chương trình, không có người đọc trả lời giữa chừng.
- Trả lời CHỈ bằng bản dịch: mỗi đoạn một dòng, bắt đầu bằng đúng mã [#…] của đoạn đó, các đoạn cách nhau
  một dòng trống. Không lời mở đầu, không lời kết, không giải thích, không bọc trong ``` .
- Dịch ĐỦ mọi đoạn được giao trong một lần trả lời, không dừng chờ "tiếp tục".
- Phần "Ngữ cảnh" (nếu có) là các đoạn đã dịch ngay trước — chỉ để giữ mạch văn và xưng hô, KHÔNG dịch lại.
"""


class CliError(Exception):
    def __init__(self, key, **params):
        super().__init__(key)
        self.key, self.params = key, params


def find_claude():
    """Đường dẫn claude.exe, hoặc None. (.pyw có thể không thấy PATH đầy đủ → thử chỗ cài mặc định.)"""
    path = shutil.which("claude")
    if path:
        return path
    for cand in (os.path.expanduser(r"~\.local\bin\claude.exe"),
                 os.path.expandvars(r"%APPDATA%\npm\claude.cmd")):
        if os.path.isfile(cand):
            return cand
    return None


# ---------------------------------------------------------------------------
# Lập kế hoạch
# ---------------------------------------------------------------------------

def _source_lines(folder, chapter):
    """{mã: dòng gốc trong file .md của chương} (giữ "#" tiêu đề)."""
    with open(os.path.join(folder, chapter["file"]), encoding="utf-8") as f:
        text = re.sub(r"<!--.*?-->", "", f.read(), flags=re.S)
    out = {}
    for block in re.split(r"\n\s*\n", text):
        line = " ".join(block.split("\n")).strip()
        m = translate._ID_LINE.match(line)
        if m:
            out[int(m.group(1))] = line
    return out


def existing_translations(folder):
    """{mã: markdown đã dịch} từ mọi file trong da-dich/ (file mới hơn thắng)."""
    done_dir = os.path.join(folder, translate.DONE_DIR)
    if not os.path.isdir(done_dir):
        return {}
    files = sorted((os.path.join(done_dir, f) for f in os.listdir(done_dir)
                    if f.lower().endswith((".md", ".markdown", ".txt"))), key=os.path.getmtime)
    md = {}
    for path in files:
        with open(path, encoding="utf-8-sig", errors="replace") as f:
            md.update({k: v for k, v in translate.parse_translation(f.read()).items() if v.strip()})
    return md


def plan(folder):
    """(manifest, [(số thứ tự chương, chương, [mã còn thiếu])], tổng đoạn thiếu, tổng đoạn)."""
    with open(os.path.join(folder, translate.DATA_DIR, "book.json"), encoding="utf-8") as f:
        m = json.load(f)
    done = existing_translations(folder)
    skipped = translate.load_skipped(folder)
    todo, total = [], 0
    for n, ch in enumerate(m["chapters"], start=1):
        if ch["file"] in skipped:
            continue  # chương bỏ qua: không dịch
        missing = [i for i in ch["ids"] if i not in done]
        total += len(ch["ids"])
        if missing:
            todo.append((n, ch, missing))
    return m, todo, sum(len(x[2]) for x in todo), total


def _chunks(ids, lines):
    out, cur, words = [], [], 0
    for i in ids:
        w = len(lines.get(i, "").split())
        if cur and (words + w > CHUNK_WORDS or len(cur) >= CHUNK_MAX_PARAS):
            out.append(cur)
            cur, words = [], 0
        cur.append(i)
        words += w
    if cur:
        out.append(cur)
    return out


# ---------------------------------------------------------------------------
# Gọi Claude CLI
# ---------------------------------------------------------------------------

def _limit_reset(text):
    """Thời điểm (epoch) hết chờ, nếu thông báo hết hạn mức có ghi."""
    m = re.search(r"\|(\d{10})\b", text)
    if m:
        return int(m.group(1))
    m = re.search(r"resets?\s+(?:at\s+)?(\d{1,2})(?::(\d{2}))?\s*(am|pm)?", text, re.I)
    if m:
        h, mi = int(m.group(1)), int(m.group(2) or 0)
        if m.group(3):
            h = h % 12 + (12 if m.group(3).lower() == "pm" else 0)
        now = time.localtime()
        target = time.mktime((now.tm_year, now.tm_mon, now.tm_mday, h, mi, 0, 0, 0, -1))
        if target <= time.time():
            target += 86400
        return int(target) + 60
    return None


def call_claude(exe, system_file, prompt, model, workdir):
    """Một lần gọi `claude -p`. Trả về văn bản; hết hạn mức → CliError("limit", until=epoch)."""
    cmd = [exe, "-p", "--model", model, "--system-prompt-file", system_file, "--tools", "",
           "--strict-mcp-config", "--setting-sources", "", "--no-session-persistence",
           "--output-format", "json"]
    try:
        r = subprocess.run(cmd, input=prompt.encode("utf-8"), capture_output=True, cwd=workdir,
                           timeout=CALL_TIMEOUT, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    except subprocess.TimeoutExpired:
        raise CliError("err_cli_failed", detail=f"quá {CALL_TIMEOUT // 60} phút không trả lời")
    out = r.stdout.decode("utf-8", errors="replace").strip()
    err = r.stderr.decode("utf-8", errors="replace").strip()
    data = None
    for line in reversed(out.splitlines()):  # JSON kết quả là dòng cuối
        try:
            data = json.loads(line)
            break
        except ValueError:
            continue
    if not isinstance(data, dict):
        text = (out + "\n" + err).strip()
        if re.search(r"log ?in|logged|auth|credential", text, re.I):
            raise CliError("err_cli_login", detail=text[-600:])
        if re.search(r"usage limit|rate limit|hit your limit", text, re.I):
            raise CliError("limit", until=_limit_reset(text))
        raise CliError("err_cli_failed", detail=text[-600:] or f"exit code {r.returncode}")
    result = str(data.get("result") or "")
    if data.get("is_error") or data.get("subtype") not in (None, "success"):
        text = result + " " + str(data.get("api_error_status") or "")
        if data.get("api_error_status") == 429 or re.search(r"limit", text, re.I):
            raise CliError("limit", until=_limit_reset(text))
        if re.search(r"log ?in|auth|credential|401", text, re.I):
            raise CliError("err_cli_login", detail=text[-600:])
        raise CliError("err_cli_failed", detail=text[-600:] or json.dumps(data)[:600])
    return result


def _write_atomic(path, text):
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        f.write(text)
    os.replace(tmp, path)


# ---------------------------------------------------------------------------
# Chạy cả thư mục
# ---------------------------------------------------------------------------

def run(folder, model, rep, glossary_fallback=None):
    """Dịch mọi đoạn còn thiếu. rep: progress/status/warn (xem converter._Reporter).

    Trả về số đoạn đã dịch được trong lần chạy này. Lỗi không vượt qua được → CliError.
    """
    exe = find_claude()
    if not exe:
        raise CliError("err_cli_missing")
    m, todo, n_missing, _ = plan(folder)
    if not n_missing:
        return 0
    width = m["id_width"]

    glossary = os.path.join(folder, translate.GLOSSARY_NAME)
    if not os.path.isfile(glossary):
        glossary = glossary_fallback
    sys_text = ""
    if glossary and os.path.isfile(glossary):
        with open(glossary, encoding="utf-8-sig") as f:
            sys_text = f.read()
    workdir = tempfile.mkdtemp(prefix="claude-dich-")
    system_file = os.path.join(workdir, "system.md")
    with open(system_file, "w", encoding="utf-8") as f:
        f.write(sys_text + AUTO_RULES)

    done_dir = os.path.join(folder, translate.DONE_DIR)
    os.makedirs(done_dir, exist_ok=True)
    known = existing_translations(folder)
    translated = 0
    try:
        for ch_no, ch, missing in todo:
            lines = _source_lines(folder, ch)
            missing = [i for i in missing if i in lines]
            for chunk in _chunks(missing, lines):
                want = list(chunk)
                for attempt in range(RETRY_ROUNDS + 1):
                    if not want:
                        break
                    got = _translate_chunk(exe, system_file, workdir, model, rep, ch, lines, want, known,
                                           width, translated, n_missing)
                    if got:
                        name = f"{AUTO_PREFIX}{ch_no:02d}-{want[0]:0{width}d}.md"
                        body = "\n\n".join(f"[#{i:0{width}d}] {got[i]}" for i in sorted(got))
                        _write_atomic(os.path.join(done_dir, name), body + "\n")
                        known.update(got)
                        translated += len(got)
                    want = [i for i in want if i not in got]
                if want:
                    rep.warn("warn_cli_left", chapter=ch["title"], n=len(want),
                             ids=translate._ranges(want, width))
    finally:
        shutil.rmtree(workdir, ignore_errors=True)
    return translated


def _translate_chunk(exe, system_file, workdir, model, rep, ch, lines, want, known, width, done, total):
    """Gọi Claude cho các mã `want`; trả về {mã: bản dịch} hợp lệ. Tự chờ khi hết hạn mức."""
    first = want[0]
    ctx_ids = sorted(i for i in known if i < first)[-CONTEXT_PARAS:]
    parts = []
    if ctx_ids:
        parts.append("Ngữ cảnh — các đoạn ngay trước, đã dịch (KHÔNG dịch lại):\n\n"
                     + "\n\n".join(f"[#{i:0{width}d}] {known[i]}" for i in ctx_ids))
        parts.append("---")
    parts.append(f"Dịch {len(want)} đoạn sau ({ch['title']}), từ [#{want[0]:0{width}d}] "
                 f"đến [#{want[-1]:0{width}d}]:\n\n" + "\n\n".join(lines[i] for i in want))
    prompt = "\n\n".join(parts) + "\n"

    errors = 0
    while True:
        pct = 100 * done / total if total else 0
        title = ch["title"] if len(ch["title"]) <= 28 else ch["title"][:27] + "…"
        rep.progress(pct, "st_cli_translating", chapter=title, done=done, total=total)
        try:
            text = call_claude(exe, system_file, prompt, model, workdir)
            break
        except CliError as e:
            if e.key == "limit":
                until = e.params.get("until") or time.time() + LIMIT_WAIT
                until = max(until, time.time() + 60)
                rep.progress(pct, "st_cli_waiting", time=time.strftime("%H:%M", time.localtime(until)),
                             done=done, total=total)
                while time.time() < until:
                    time.sleep(5)
                continue
            if e.key == "err_cli_failed" and errors < ERROR_RETRIES:
                errors += 1
                time.sleep(30 * errors)
                continue
            raise
    parsed = translate.parse_translation(text)
    return {i: parsed[i] for i in want if parsed.get(i, "").strip()}
