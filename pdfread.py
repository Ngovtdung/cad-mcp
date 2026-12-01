"""Đọc PDF KHÔNG TIN CẬY trong tiến trình con riêng (tool read_pdf của server.py). Spec: docs\\spec-multi-provider.md §2.5, §5.6; review M3.
Gọi (server.py _run_pdfread): <python.exe của server> -I -S -B -X utf8 pdfread.py   (không nhận đường dẫn / tham số)
  stdin : 1 dòng JSON {"v":1,"pages":[1,2],"long_edge":2000,"text_max":20000} + "\\n" + byte PDF (<= 8 MB)
  stdout: 1 dòng JSON {"ok":true,"page_count":N,"pages":[{"n":1,"text":"...","jpeg":"<base64>","note":null}]}
Mã thoát: 0 ok (trang quá cuối PDF bị bỏ qua); 2 tệp hỏng / không mở được / quá lớn; 3 watchdog (treo); 4 có mật khẩu; 5 quá 2000 trang. Không in gì khác ra stdout.
KHÔNG BAO GIỜ: init_forms, FPDF_LoadXFA, FORM_*, FPDF_FFLDraw, vẽ form (may_draw_forms=False): bề mặt tấn công của JS/XFA/form."""
import base64
import io
import json
import math
import os
import sys
import threading

_wd = threading.Timer(40, os._exit, (3,))  # tự huỷ nếu treo (server còn kill ở 30 s)
_wd.daemon = True
_wd.start()

MAX_BYTES = 8 * 1024 * 1024
MAX_PAGES = 2000
MAX_PT = 14400          # cạnh trang > 14 400 pt: chỉ lấy chữ
MAX_PIXELS = 4000000    # trần w*h của ảnh, tính TRƯỚC khi vẽ
MAX_EDGE = 2000


def done(code):
    try:
        sys.stdout.flush()
    except Exception:
        pass
    os._exit(code)


def plan_scale(w, h, long_edge):
    """Hệ số vẽ: <= 150 dpi, cạnh dài <= long_edge px, w*h <= MAX_PIXELS. None = không vẽ (kích thước không hợp lệ). Tính bằng số học, trước khi render."""
    if not (isinstance(w, float) and isinstance(h, float) and math.isfinite(w) and math.isfinite(h) and w > 0 and h > 0):
        return None, "kích thước trang không hợp lệ"
    if max(w, h) > MAX_PT:
        return None, "trang quá lớn (chỉ lấy chữ)"
    long_edge = max(16, min(int(long_edge), MAX_EDGE))
    s = min(150 / 72, long_edge / max(w, h))
    px = (w * s) * (h * s)
    if px > MAX_PIXELS:
        s *= math.sqrt(MAX_PIXELS / px) * 0.98
    if s <= 0 or not math.isfinite(s) or math.ceil(w * s) * math.ceil(h * s) > MAX_PIXELS or max(math.ceil(w * s), math.ceil(h * s)) > MAX_EDGE + 1:
        return None, "trang quá lớn (chỉ lấy chữ)"
    return s, None


def main():
    head = sys.stdin.buffer.readline(4096)
    try:
        hd = json.loads(head)
        pages = [int(p) for p in hd["pages"]]
        long_edge, text_max = int(hd.get("long_edge", MAX_EDGE)), int(hd.get("text_max", 20000))
        assert hd.get("v") == 1 and len(pages) <= 8 and 0 <= text_max <= 100000
    except Exception:
        done(2)
    data = sys.stdin.buffer.read(MAX_BYTES + 1)
    if not data or len(data) > MAX_BYTES:
        done(2)
    import pypdfium2 as pdfium  # sau khi nhận đủ đầu vào
    try:
        pdf = pdfium.PdfDocument(data)
    except pdfium.PdfiumError as e:
        done(4 if "password" in str(e).lower() else 2)
    except Exception:
        done(2)
    n = len(pdf)
    if n > MAX_PAGES:
        done(5)
    out = []
    for p in pages:
        if not 1 <= p <= n:
            continue  # trang quá cuối PDF: bỏ qua (server báo "ngoài phạm vi" nếu không trang nào hợp lệ), không phải PDF hỏng
        page = pdf[p - 1]
        try:
            w, h = page.get_size()
        except Exception:
            w = h = float("nan")
        item = {"n": p, "text": "", "jpeg": None, "note": None}
        try:
            tp = page.get_textpage()
            item["text"] = (tp.get_text_bounded() or "")[:text_max]
        except Exception:
            item["note"] = "không lấy được chữ"
        s, note = plan_scale(w, h, long_edge)
        if s is None:
            item["note"] = note
        else:
            try:
                img = page.render(scale=s, may_draw_forms=False, draw_annots=True).to_pil().convert("RGB")
                if img.width * img.height > MAX_PIXELS:
                    raise ValueError
                buf = io.BytesIO()
                img.save(buf, "JPEG", quality=80)
                item["jpeg"] = base64.b64encode(buf.getvalue()).decode("ascii")
            except Exception:
                item["note"] = "không dựng được ảnh trang"
        out.append(item)
    sys.stdout.write(json.dumps({"ok": True, "page_count": n, "pages": out}, ensure_ascii=True) + "\n")
    done(0)


if __name__ == "__main__":
    main()
