"""autotask: mouse and keyboard automation for Python scripts run by AutoTask.

Pure ctypes, no pip installs. Works on Windows with Python 3.6 or newer.

    import autotask as at
    at.click(500, 300)
    at.type("Hello!")
    at.press("enter")
    at.sleep(250)          # all times are in milliseconds

Pause or Scroll Lock stops any script that is waiting in at.sleep() or sending input.
"""

import ctypes
import sys
import time
from ctypes import wintypes

__all__ = [
    "move", "position", "click", "double_click", "down", "up", "scroll", "hscroll",
    "key_down", "key_up", "press", "hotkey", "type", "sleep", "screen_size",
    "pixel", "is_pressed", "message", "StopRequested",
]

user32 = ctypes.WinDLL("user32", use_last_error=True)
gdi32 = ctypes.WinDLL("gdi32")

# Physical pixels everywhere, the same coordinates AutoTask records.
try:
    user32.SetThreadDpiAwarenessContext(ctypes.c_void_p(-4))
except (AttributeError, OSError):
    try:
        user32.SetProcessDPIAware()
    except (AttributeError, OSError):
        pass

ULONG_PTR = ctypes.c_size_t
MARK = 0x41544B31  # AutoTask's own input tag, so its recorder ignores these events.


class MOUSEINPUT(ctypes.Structure):
    _fields_ = [("dx", wintypes.LONG), ("dy", wintypes.LONG), ("mouseData", wintypes.DWORD),
                ("dwFlags", wintypes.DWORD), ("time", wintypes.DWORD), ("dwExtraInfo", ULONG_PTR)]


class KEYBDINPUT(ctypes.Structure):
    _fields_ = [("wVk", wintypes.WORD), ("wScan", wintypes.WORD), ("dwFlags", wintypes.DWORD),
                ("time", wintypes.DWORD), ("dwExtraInfo", ULONG_PTR)]


class HARDWAREINPUT(ctypes.Structure):
    _fields_ = [("uMsg", wintypes.DWORD), ("wParamL", wintypes.WORD), ("wParamH", wintypes.WORD)]


class _U(ctypes.Union):
    _fields_ = [("mi", MOUSEINPUT), ("ki", KEYBDINPUT), ("hi", HARDWAREINPUT)]


class INPUT(ctypes.Structure):
    _fields_ = [("type", wintypes.DWORD), ("u", _U)]


user32.SendInput.argtypes = (wintypes.UINT, ctypes.POINTER(INPUT), ctypes.c_int)
user32.SendInput.restype = wintypes.UINT
user32.GetAsyncKeyState.argtypes = (ctypes.c_int,)
user32.GetAsyncKeyState.restype = ctypes.c_short
user32.MapVirtualKeyW.argtypes = (wintypes.UINT, wintypes.UINT)
user32.MapVirtualKeyW.restype = wintypes.UINT
user32.VkKeyScanW.argtypes = (wintypes.WCHAR,)
user32.VkKeyScanW.restype = ctypes.c_short
user32.GetDC.restype = wintypes.HDC
user32.GetDC.argtypes = (wintypes.HWND,)
user32.ReleaseDC.argtypes = (wintypes.HWND, wintypes.HDC)
gdi32.GetPixel.argtypes = (wintypes.HDC, ctypes.c_int, ctypes.c_int)
gdi32.GetPixel.restype = wintypes.DWORD
user32.MessageBoxW.argtypes = (wintypes.HWND, wintypes.LPCWSTR, wintypes.LPCWSTR, wintypes.UINT)

_MOVE, _LDOWN, _LUP, _RDOWN, _RUP, _MDOWN, _MUP = 0x1, 0x2, 0x4, 0x8, 0x10, 0x20, 0x40
_XDOWN, _XUP, _WHEEL, _HWHEEL, _VDESK, _ABS = 0x80, 0x100, 0x800, 0x1000, 0x4000, 0x8000
_KEYUP, _EXT, _UNICODE = 0x2, 0x1, 0x4

_BUTTONS = {
    "left": (_LDOWN, _LUP, 0), "right": (_RDOWN, _RUP, 0), "middle": (_MDOWN, _MUP, 0),
    "x1": (_XDOWN, _XUP, 1), "x2": (_XDOWN, _XUP, 2),
}

KEYS = {
    "backspace": 0x08, "tab": 0x09, "enter": 0x0D, "return": 0x0D, "shift": 0x10, "ctrl": 0x11,
    "control": 0x11, "alt": 0x12, "pause": 0x13, "capslock": 0x14, "esc": 0x1B, "escape": 0x1B,
    "space": 0x20, "pageup": 0x21, "pagedown": 0x22, "end": 0x23, "home": 0x24, "left": 0x25,
    "up": 0x26, "right": 0x27, "down": 0x28, "printscreen": 0x2C, "insert": 0x2D, "delete": 0x2E,
    "del": 0x2E, "win": 0x5B, "lwin": 0x5B, "rwin": 0x5C, "apps": 0x5D, "menu": 0x5D,
    "numlock": 0x90, "scrolllock": 0x91, "lshift": 0xA0, "rshift": 0xA1, "lctrl": 0xA2,
    "rctrl": 0xA3, "lalt": 0xA4, "ralt": 0xA5, "volumemute": 0xAD, "volumedown": 0xAE,
    "volumeup": 0xAF, "medianext": 0xB0, "mediaprev": 0xB1, "mediastop": 0xB2, "mediaplay": 0xB3,
}
KEYS.update({"f%d" % i: 0x6F + i for i in range(1, 25)})
KEYS.update({"num%d" % i: 0x60 + i for i in range(10)})
_EXTENDED = {0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0x5D, 0xA3, 0xA5, 0x90}


class StopRequested(SystemExit):
    """Raised when Pause or Scroll Lock is pressed."""


def _check_stop():
    if user32.GetAsyncKeyState(0x13) & 0x8000 or user32.GetAsyncKeyState(0x91) & 0x8000:
        raise StopRequested("Stopped with Pause or Scroll Lock.")


def _send(*inputs):
    _check_stop()
    arr = (INPUT * len(inputs))(*inputs)
    user32.SendInput(len(inputs), arr, ctypes.sizeof(INPUT))


def _mouse(flags, dx=0, dy=0, data=0):
    i = INPUT(type=0)
    i.u.mi = MOUSEINPUT(dx, dy, data & 0xFFFFFFFF, flags, 0, MARK)
    return i


def _key(vk, scan, up, ext=False, flags=0):
    i = INPUT(type=1)
    f = flags | (_KEYUP if up else 0) | (_EXT if ext else 0)
    i.u.ki = KEYBDINPUT(vk, scan, f, 0, MARK)
    return i


def _abs(x, y):
    vx, vy = user32.GetSystemMetrics(76), user32.GetSystemMetrics(77)
    vw, vh = max(1, user32.GetSystemMetrics(78)), max(1, user32.GetSystemMetrics(79))
    return ((x - vx) * 65536 + vw - 1) // vw, ((y - vy) * 65536 + vh - 1) // vh


def _move_input(x, y, extra=0, data=0):
    nx, ny = _abs(int(x), int(y))
    return _mouse(_MOVE | _ABS | _VDESK | extra, nx, ny, data)


# ---- Mouse ---------------------------------------------------------------------------------------------------------

def screen_size():
    """Width and height of the primary screen in pixels."""
    return user32.GetSystemMetrics(0), user32.GetSystemMetrics(1)


def position():
    """Current mouse position as (x, y)."""
    p = wintypes.POINT()
    user32.GetCursorPos(ctypes.byref(p))
    return p.x, p.y


def move(x, y, duration=0):
    """Moves the mouse to (x, y). With duration (ms) it glides there."""
    if duration and duration > 0:
        sx, sy = position()
        steps = max(1, int(duration / 10))
        for n in range(1, steps + 1):
            t = n / steps
            _send(_move_input(sx + (x - sx) * t, sy + (y - sy) * t))
            sleep(duration / steps)
    else:
        _send(_move_input(x, y))


def _button(name):
    try:
        return _BUTTONS[name.lower()]
    except KeyError:
        raise ValueError("Unknown mouse button %r. Use left, right, middle, x1 or x2." % name)


def down(button="left", x=None, y=None):
    """Presses a mouse button, optionally at (x, y)."""
    d, _, data = _button(button)
    _send(_move_input(x, y, d, data) if x is not None else _mouse(d, data=data))


def up(button="left", x=None, y=None):
    """Releases a mouse button, optionally at (x, y)."""
    _, u, data = _button(button)
    _send(_move_input(x, y, u, data) if x is not None else _mouse(u, data=data))


def click(x=None, y=None, button="left", count=1, interval=0):
    """Clicks at (x, y), or where the mouse is. count=2 double clicks."""
    if x is not None and y is not None:
        move(x, y)
    d, u, data = _button(button)
    for n in range(max(1, int(count))):
        _send(_mouse(d, data=data), _mouse(u, data=data))
        if interval and n + 1 < count:
            sleep(interval)


def double_click(x=None, y=None, button="left"):
    click(x, y, button, 2)


def scroll(clicks=1):
    """Scrolls the wheel. Positive is up, negative is down."""
    _send(_mouse(_WHEEL, data=int(round(clicks * 120))))


def hscroll(clicks=1):
    """Scrolls sideways. Positive is right."""
    _send(_mouse(_HWHEEL, data=int(round(clicks * 120))))


def pixel(x, y):
    """Colour at (x, y) as an (r, g, b) tuple."""
    dc = user32.GetDC(None)
    try:
        c = gdi32.GetPixel(dc, int(x), int(y))
    finally:
        user32.ReleaseDC(None, dc)
    return c & 0xFF, (c >> 8) & 0xFF, (c >> 16) & 0xFF


# ---- Keyboard ------------------------------------------------------------------------------------------------------

def _vk(key):
    if isinstance(key, int):
        return key
    k = key.lower().replace(" ", "")
    if k in KEYS:
        return KEYS[k]
    if len(key) == 1:
        r = user32.VkKeyScanW(key)
        if r != -1:
            return r & 0xFF
    raise ValueError("Unknown key %r" % key)


def key_down(key, scan=None, extended=None):
    """Presses a key by name ("a", "enter", "f5") or virtual-key code."""
    vk = _vk(key)
    sc = user32.MapVirtualKeyW(vk, 0) if scan is None else scan
    _send(_key(vk, sc, False, vk in _EXTENDED if extended is None else extended))


def key_up(key, scan=None, extended=None):
    """Releases a key."""
    vk = _vk(key)
    sc = user32.MapVirtualKeyW(vk, 0) if scan is None else scan
    _send(_key(vk, sc, True, vk in _EXTENDED if extended is None else extended))


def press(key, times=1, interval=0):
    """Taps a key one or more times."""
    for n in range(max(1, int(times))):
        key_down(key)
        key_up(key)
        if interval and n + 1 < times:
            sleep(interval)


def hotkey(*keys):
    """Holds keys in order, then releases them: hotkey("ctrl", "shift", "esc")."""
    for k in keys:
        key_down(k)
    for k in reversed(keys):
        key_up(k)


def type(text, interval=0):
    """Types any text, including symbols and emoji, regardless of keyboard layout."""
    for ch in text:
        if ch == "\n":
            press("enter")
        else:
            units = ch.encode("utf-16-le")
            for i in range(0, len(units), 2):
                code = units[i] | (units[i + 1] << 8)
                _send(_key(0, code, False, flags=_UNICODE), _key(0, code, True, flags=_UNICODE))
        if interval:
            sleep(interval)


def is_pressed(key):
    """True while the key (or mouse button: "lbutton", "rbutton") is held down."""
    extra = {"lbutton": 0x01, "rbutton": 0x02, "mbutton": 0x04}
    vk = extra.get(key.lower(), None) if isinstance(key, str) else None
    return bool(user32.GetAsyncKeyState(vk if vk is not None else _vk(key)) & 0x8000)


# ---- Timing and misc -----------------------------------------------------------------------------------------------

def sleep(ms):
    """Waits ms milliseconds. Stops the script if Pause or Scroll Lock is pressed meanwhile."""
    end = time.perf_counter() + ms / 1000.0
    while True:
        _check_stop()
        left = end - time.perf_counter()
        if left <= 0:
            return
        time.sleep(min(left, 0.02))


def message(text, title="AutoTask"):
    """Shows a simple message box."""
    user32.MessageBoxW(None, str(text), str(title), 0x40040)


if __name__ == "__main__":
    print("autotask module. Import it from your script: import autotask as at")
    sys.exit(0)
