"""Window-manager events for the private Xvfb display. No window manager is required."""
import ctypes as c
import re
import subprocess


class ClientMessage(c.Structure):
    _fields_ = [
        ("type", c.c_int), ("serial", c.c_ulong), ("send_event", c.c_int),
        ("display", c.c_void_p), ("window", c.c_ulong), ("message_type", c.c_ulong),
        ("format", c.c_int), ("data", c.c_long * 5),
    ]


class Event(c.Union):
    _fields_ = [("client", ClientMessage), ("pad", c.c_long * 24)]


CLIENT_MESSAGE = 33
SUBSTRUCTURE_NOTIFY = 1 << 19
ICONIC_STATE = 3


class Display:
    def __init__(self):
        self.x = c.CDLL("libX11.so.6")
        self.xtest = c.CDLL("libXtst.so.6")
        self.x.XOpenDisplay.restype = c.c_void_p
        self.x.XInternAtom.restype = c.c_ulong
        self.display = c.c_void_p(self.x.XOpenDisplay(None))
        assert self.display, "Cannot open the disposable X11 display"
        # Avalonia looks these up at startup. Bare Xvfb has no shell to define them.
        self.atoms = {
            name: self.x.XInternAtom(self.display, name.encode(), False)
            for name in ("WM_PROTOCOLS", "WM_DELETE_WINDOW", "WM_CHANGE_STATE",
                         "WM_TAKE_FOCUS", "_NET_WM_PID", "UTF8_STRING", "CLIPBOARD", "TARGETS")
        }
        root = self.x.XDefaultRootWindow(self.display)
        self.x.XSelectInput(self.display, root, SUBSTRUCTURE_NOTIFY)
        self.x.XSync(self.display, False)

    def close_window(self, window):
        event = Event()
        event.client.type = CLIENT_MESSAGE
        event.client.display = self.display
        event.client.window = window
        event.client.message_type = self.atoms["WM_PROTOCOLS"]
        event.client.format = 32
        event.client.data[0] = self.atoms["WM_DELETE_WINDOW"]
        assert self.x.XSendEvent(self.display, window, False, 0, c.byref(event))
        self.x.XSync(self.display, False)

    def minimize_requested(self, window):
        event = Event()
        while self.x.XCheckTypedEvent(self.display, CLIENT_MESSAGE, c.byref(event)):
            if (event.client.message_type == self.atoms["WM_CHANGE_STATE"]
                    and event.client.window == window and event.client.data[0] == ICONIC_STATE):
                return True
        return False

    def click_exit(self, window):
        # Without a WM, the minimize request leaves the client mapped. Its Exit
        # button is in the lower right of the station footer.
        info = subprocess.check_output(["xwininfo", "-id", hex(window)], text=True)

        def field(name):
            return int(re.search(name + r":\s+(-?\d+)", info).group(1))

        x = field("Absolute upper-left X") + field("Width") - 58
        y = field("Absolute upper-left Y") + field("Height") - 31
        self.x.XSetInputFocus(self.display, window, 2, 0)
        self.xtest.XTestFakeMotionEvent(self.display, 0, x, y, 0)
        self.xtest.XTestFakeButtonEvent(self.display, 1, True, 100)
        self.xtest.XTestFakeButtonEvent(self.display, 1, False, 50)
        self.x.XSync(self.display, False)


def windows():
    tree = subprocess.check_output(["xwininfo", "-root", "-tree"], text=True)
    visible = []
    for address, title in re.findall(r'(?m)^\s*(0x[0-9a-f]+)\s+"([^"]+)"', tree):
        if "F5" in title:
            # One of the windows can disappear during the launcher-to-agent transition.
            info = subprocess.run(["xwininfo", "-id", address], capture_output=True, text=True)
            if "Map State: IsViewable" in info.stdout:
                visible.append((int(address, 16), title))
    return visible
