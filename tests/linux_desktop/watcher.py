"""Small StatusNotifierWatcher service plus a client for the published SNI/DBusMenu endpoints."""
from gi.repository import Gio, GLib

WATCHER = "org.kde.StatusNotifierWatcher"
WATCHER_PATH = "/StatusNotifierWatcher"
ITEM = "org.kde.StatusNotifierItem"
DBUSMENU = "com.canonical.dbusmenu"
DBUS = "org.freedesktop.DBus"

INTERFACE = f"""
<node>
  <interface name="{WATCHER}">
    <method name="RegisterStatusNotifierItem"><arg type="s" direction="in"/></method>
    <property name="IsStatusNotifierHostRegistered" type="b" access="read"/>
    <property name="RegisteredStatusNotifierItems" type="as" access="read"/>
    <property name="ProtocolVersion" type="i" access="read"/>
    <signal name="StatusNotifierItemRegistered"><arg type="s"/></signal>
  </interface>
</node>"""


class Watcher:
    def __init__(self):
        self.items = []
        self.bus = Gio.bus_get_sync(Gio.BusType.SESSION)
        self.node = Gio.DBusNodeInfo.new_for_xml(INTERFACE)
        self.bus.register_object(WATCHER_PATH, self.node.interfaces[0], self.register, self.property, None)
        assert self.dbus("RequestName", "(su)", WATCHER, 4) == 1

    def register(self, connection, sender, path, interface, method, parameters, request):
        service, = parameters.unpack()
        endpoint = (sender, service) if service.startswith("/") else (service, "/StatusNotifierItem")
        self.items.append(endpoint)
        connection.emit_signal(None, path, interface, "StatusNotifierItemRegistered",
                               GLib.Variant("(s)", ("".join(endpoint),)))
        request.return_value(GLib.Variant("()", ()))

    def property(self, connection, sender, path, interface, key):
        return {
            "IsStatusNotifierHostRegistered": GLib.Variant("b", True),
            "ProtocolVersion": GLib.Variant("i", 0),
            "RegisteredStatusNotifierItems": GLib.Variant("as", ["".join(item) for item in self.items]),
        }[key]

    def call(self, name, path, interface, method, signature, *args):
        return self.bus.call_sync(name, path, interface, method, GLib.Variant(signature, args),
                                  None, Gio.DBusCallFlags.NONE, 5000, None).unpack()

    def dbus(self, method, signature, *args):
        return self.call(DBUS, "/org/freedesktop/DBus", DBUS, method, signature, *args)[0]

    def release(self):
        assert self.dbus("ReleaseName", "(s)", WATCHER) == 1

    def item_owner(self):
        return self.dbus("GetConnectionUnixProcessID", "(s)", self.items[0][0])

    def registered(self):
        return self.dbus("NameHasOwner", "(s)", self.items[0][0])

    def read(self, key):
        return self.call(*self.items[0], "org.freedesktop.DBus.Properties", "Get", "(ss)", ITEM, key)[0]

    def activate(self):
        self.call(*self.items[0], ITEM, "Activate", "(ii)", 0, 0)

    def actions(self):
        _, layout = self.call(self.items[0][0], self.read("Menu"), DBUSMENU, "GetLayout",
                              "(iias)", 0, -1, ["label", "enabled", "visible"])
        return {
            properties["label"]: key for key, properties, _ in layout[2]
            if properties.get("label") and properties.get("enabled", True) and properties.get("visible", True)
        }

    def click(self, item):
        self.call(self.items[0][0], self.read("Menu"), DBUSMENU, "Event",
                  "(isvu)", item, "clicked", GLib.Variant("i", 0), 0)
