"""Bug recorder for Battle of Ages: keeps the last seconds of the game window in memory.

    python tools/record_bug.py                 # buffer the last 20 s; F7 saves them, Ctrl+C quits
    python tools/record_bug.py --now 10        # record 10 s right away, save, quit
    python tools/record_bug.py --seconds 30 --fps 15 --width 1920
    python tools/record_bug.py --exe Unity.exe # the editor window instead of the built game

Each save is a folder (default %USERPROFILE%/Videos/BattleOfAges_bugs/<time>/) holding
clip.webp (animated, opens in a browser or Discord) and frames/*.jpg (single frames).
F7 is free in the game (F8 = dev panel, F9 = quick load). Only Pillow is needed.
"""
import argparse, collections, ctypes, ctypes.wintypes as wt, datetime, io, os, subprocess, sys, time

from PIL import Image

ctypes.windll.shcore.SetProcessDpiAwareness(2)  # real pixels on a scaled display
user32, gdi32 = ctypes.windll.user32, ctypes.windll.gdi32
VK_F7 = 0x76


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [("biSize", wt.DWORD), ("biWidth", ctypes.c_long), ("biHeight", ctypes.c_long),
                ("biPlanes", wt.WORD), ("biBitCount", wt.WORD), ("biCompression", wt.DWORD),
                ("biSizeImage", wt.DWORD), ("biXPelsPerMeter", ctypes.c_long),
                ("biYPelsPerMeter", ctypes.c_long), ("biClrUsed", wt.DWORD), ("biClrImportant", wt.DWORD)]


def find_window(exe):
    """Largest visible top-level window of a process with this exe name."""
    out = subprocess.run(["tasklist", "/FI", f"IMAGENAME eq {exe}", "/FO", "CSV", "/NH"],
                         capture_output=True, text=True).stdout
    pids = {int(l.split('","')[1]) for l in out.splitlines() if l.startswith('"')}
    best = [None, 0]

    @ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
    def each(hwnd, _):
        pid = wt.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        if pid.value in pids and user32.IsWindowVisible(hwnd):
            r = wt.RECT()
            user32.GetClientRect(hwnd, ctypes.byref(r))
            if r.right * r.bottom > best[1]:
                best[:] = [hwnd, r.right * r.bottom]
        return True

    user32.EnumWindows(each, 0)
    return best[0]


def grab(hwnd, max_width):
    """Client area of the window, shrunk to max_width while copying (cheaper than full size + resize).
    Screen copy when the window is in front, PrintWindow when it is behind others."""
    r = wt.RECT()
    user32.GetClientRect(hwnd, ctypes.byref(r))
    w, h = r.right, r.bottom
    if w <= 0 or h <= 0 or user32.IsIconic(hwnd):
        return None
    ow, oh = (w, h) if w <= max_width else (max_width, round(h * max_width / w))
    front = user32.GetForegroundWindow() == hwnd
    src = user32.GetDC(0 if front else hwnd)
    mdc = gdi32.CreateCompatibleDC(src)
    bmp = gdi32.CreateCompatibleBitmap(src, ow, oh)
    gdi32.SelectObject(mdc, bmp)
    gdi32.SetStretchBltMode(mdc, 4)  # HALFTONE: smooth shrink
    if front:
        pt = wt.POINT(0, 0)
        user32.ClientToScreen(hwnd, ctypes.byref(pt))
        gdi32.StretchBlt(mdc, 0, 0, ow, oh, src, pt.x, pt.y, w, h, 0x00CC0020)  # SRCCOPY
    else:
        full_dc = gdi32.CreateCompatibleDC(src)
        full = gdi32.CreateCompatibleBitmap(src, w, h)
        gdi32.SelectObject(full_dc, full)
        user32.PrintWindow(hwnd, full_dc, 3)  # PW_CLIENTONLY | PW_RENDERFULLCONTENT
        gdi32.StretchBlt(mdc, 0, 0, ow, oh, full_dc, 0, 0, w, h, 0x00CC0020)
        gdi32.DeleteObject(full)
        gdi32.DeleteDC(full_dc)
    bi = BITMAPINFOHEADER(biSize=ctypes.sizeof(BITMAPINFOHEADER), biWidth=ow, biHeight=-oh,
                          biPlanes=1, biBitCount=32)
    buf = ctypes.create_string_buffer(ow * oh * 4)
    gdi32.GetDIBits(mdc, bmp, 0, oh, buf, ctypes.byref(bi), 0)
    gdi32.DeleteObject(bmp)
    gdi32.DeleteDC(mdc)
    user32.ReleaseDC(0 if front else hwnd, src)
    return Image.frombuffer("RGB", (ow, oh), buf, "raw", "BGRX", 0, 1)


def save(frames, out_root):
    """frames: list of (time, jpeg bytes). Writes clip.webp + frames/*.jpg, returns the folder."""
    folder = os.path.join(out_root, datetime.datetime.now().strftime("%Y-%m-%d_%H-%M-%S"))
    os.makedirs(os.path.join(folder, "frames"), exist_ok=True)
    images, durations = [], []
    for i, (t, data) in enumerate(frames):
        with open(os.path.join(folder, "frames", f"{i:04d}.jpg"), "wb") as f:
            f.write(data)
        images.append(Image.open(io.BytesIO(data)))
        nxt = frames[i + 1][0] if i + 1 < len(frames) else t + (t - frames[i - 1][0] if i else 0.1)
        durations.append(max(20, int((nxt - t) * 1000)))  # real gaps, so the clip plays at game speed
    images[0].save(os.path.join(folder, "clip.webp"), save_all=True, append_images=images[1:],
                   duration=durations, loop=0, quality=70, method=0)
    return folder


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--seconds", type=float, default=20, help="how much is kept and saved (default 20)")
    ap.add_argument("--fps", type=float, default=10, help="frames per second (default 10)")
    ap.add_argument("--width", type=int, default=1280, help="saved frame width (default 1280)")
    ap.add_argument("--exe", default="BattleOfAges.exe", help="process to record (default BattleOfAges.exe)")
    ap.add_argument("--out", default=os.path.join(os.path.expanduser("~"), "Videos", "BattleOfAges_bugs"))
    ap.add_argument("--now", type=float, metavar="SEC", help="record SEC seconds now, save, quit")
    a = ap.parse_args()

    # Below-normal priority: when the processor is busy the game always goes first.
    ctypes.windll.kernel32.SetPriorityClass(ctypes.windll.kernel32.GetCurrentProcess(), 0x4000)
    hwnd = find_window(a.exe)
    if not hwnd:
        sys.exit(f"No window of {a.exe} found: start the game first.")
    keep = collections.deque(maxlen=max(2, int(a.seconds * a.fps)))
    if a.now:
        keep = collections.deque()
        print(f"Recording {a.now:g} s...")
    else:
        print(f"Recording the last {a.seconds:g} s of {a.exe}. F7 = save the bug clip, Ctrl+C = quit.")

    step, start, n, slow = 1.0 / a.fps, time.time(), 0, 0
    f7_was = False
    try:
        while True:
            now = time.time()
            if a.now and now - start >= a.now:
                break
            if not user32.IsWindow(hwnd):
                print("The game window closed.")
                break
            im = grab(hwnd, a.width)
            if im is not None:
                b = io.BytesIO()
                im.save(b, "JPEG", quality=85)
                keep.append((now, b.getvalue()))
            f7 = bool(user32.GetAsyncKeyState(VK_F7) & 0x8000)
            if f7 and not f7_was and keep:
                print("Saved:", save(list(keep), a.out))
                ctypes.windll.kernel32.Beep(880, 120)
            f7_was = f7
            n += 1
            wait = start + n * step - time.time()
            if wait > 0:
                time.sleep(wait)
            else:
                slow += 1
                if slow == int(a.fps * 3):
                    print(f"Note: capture cannot keep {a.fps:g} fps here; the clip still plays at real speed.")
                start = time.time() - n * step  # do not try to catch up
    except KeyboardInterrupt:
        pass
    if a.now and keep:
        print("Saved:", save(list(keep), a.out))


if __name__ == "__main__":
    main()
