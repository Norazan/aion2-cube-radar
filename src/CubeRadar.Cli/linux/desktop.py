#!/usr/bin/python3
"""GTK shell for the shared Cube Radar web UI."""
import json
import os
from pathlib import Path
import subprocess
import sys

import cairo
import gi

gi.require_foreign("cairo")
gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
gi.require_version("WebKit2", "4.1")
from gi.repository import Gdk, Gio, GLib, Gtk, WebKit2

url, positions_path, mode, rendering = sys.argv[1:]
positions_path = Path(positions_path)
try:
    positions = json.loads(positions_path.read_text())
    if not isinstance(positions, dict):
        positions = {}
except (OSError, ValueError):
    positions = {}

display = Gdk.Display.get_default()
if display is None:
    sys.exit("No usable desktop display.")
x11 = "X11" in display.__gtype__.name
print(f"GTK display={display.__gtype__.name} session={os.getenv('XDG_SESSION_TYPE', '')} rendering={rendering}",
      file=sys.stderr, flush=True)
if not x11 and mode != "panel":
    sys.exit("The HUD requires X11 or XWayland.")

data_directory = str(positions_path.parent / "webkit-data")
cache_directory = str(positions_path.parent / "webkit-cache")
manager = WebKit2.WebsiteDataManager(base_data_directory=data_directory, base_cache_directory=cache_directory)
views = WebKit2.WebContext.new_with_website_data_manager(manager)


def download(_context, download):
    def choose_destination(item, suggested):
        dialog = Gtk.FileChooserDialog(title="Export speichern", transient_for=panel,
                                       action=Gtk.FileChooserAction.SAVE)
        dialog.add_buttons("Abbrechen", Gtk.ResponseType.CANCEL, "Speichern", Gtk.ResponseType.ACCEPT)
        dialog.set_current_name(suggested)
        dialog.set_do_overwrite_confirmation(True)
        if dialog.run() == Gtk.ResponseType.ACCEPT:
            item.set_destination(Gio.File.new_for_path(dialog.get_filename()).get_uri())
        else:
            item.cancel()
        dialog.destroy()
        return True

    download.connect("decide-destination", choose_destination)


views.connect("download-started", download)


def web_view(hud=False):
    view = WebKit2.WebView.new_with_context(views)
    if rendering == "software":
        view.get_settings().set_hardware_acceleration_policy(WebKit2.HardwareAccelerationPolicy.NEVER)
    if hud:
        color = Gdk.RGBA()
        color.parse("transparent")
        view.set_background_color(color)
    view.connect("load-failed", lambda _, event, uri, error: print(
        f"Web view load failed at {event.value_nick}: {uri}: {error.message}", file=sys.stderr, flush=True) or False)
    view.connect("web-process-terminated", lambda _, reason: print(
        f"Web process terminated: {reason.value_nick}", file=sys.stderr, flush=True))

    def decide(_view, decision, kind):
        if kind != WebKit2.PolicyDecisionType.NAVIGATION_ACTION:
            return False
        if not decision.get_navigation_action().get_request().get_uri().startswith(url):
            decision.ignore()
            return True
        return False

    view.connect("decide-policy", decide)
    view.load_uri(url + ("?hud=1" if hud else ""))
    return view


def restore(window, name, width, height):
    saved = positions.get(name)
    valid = isinstance(saved, list) and len(saved) == 4 and all(
        type(value) is int and -100000 < value < 100000 for value in saved)
    if not valid:
        saved = [0, 0, width, height]
        window.set_position(Gtk.WindowPosition.CENTER)
    x, y, width, height = saved
    monitor = display.get_monitor_at_point(x + 48, y + 20) or display.get_primary_monitor()
    if monitor is not None:
        area = monitor.get_workarea()
        width = max(200, min(width, area.width))
        height = max(160, min(height, area.height))
        if x11 and valid:
            # Keep some title/header area reachable, including on displays with negative origins.
            window.move(max(area.x - width + 100, min(x, area.x + area.width - 100)),
                        max(area.y, min(y, area.y + area.height - 40)))
    window.set_default_size(width, height)

    def save():
        if window.get_window().get_state() & (Gdk.WindowState.ICONIFIED | Gdk.WindowState.MAXIMIZED |
                                             Gdk.WindowState.FULLSCREEN):
            return
        x, y = window.get_position()
        width, height = window.get_size()
        positions[name] = [x, y, width, height]
        try:
            temporary = positions_path.with_suffix(f".{os.getpid()}.tmp")
            temporary.write_text(json.dumps(positions))
            temporary.replace(positions_path)
        except OSError as error:
            print(f"Could not save desktop position: {error}", file=sys.stderr, flush=True)

    pending = None

    def moved(*_args):
        nonlocal pending
        if pending is not None:
            GLib.source_remove(pending)

        def commit():
            nonlocal pending
            pending = None
            save()
            return GLib.SOURCE_REMOVE

        pending = GLib.timeout_add(350, commit)
        return False

    window.connect("configure-event", moved)
    return save


panel = Gtk.Window(title="Cube Radar")
save_panel = restore(panel, "panel", 1080, 760)
header = Gtk.HeaderBar(show_close_button=True, title="Cube Radar")
panel.set_titlebar(header)
panel.add(web_view())
panel.connect("delete-event", lambda window, _: window.iconify() or True)
quit_button = Gtk.Button(label="Beenden")
quit_button.connect("clicked", lambda *_: (print("quit", flush=True), Gtk.main_quit()))
header.pack_end(quit_button)

if mode != "panel":
    gi.require_version("GdkX11", "3.0")
    from gi.repository import GdkX11

    hud = Gtk.Window(title="Cube Radar HUD", decorated=False)
    hud.set_keep_above(True)
    hud.set_skip_taskbar_hint(True)
    hud.set_skip_pager_hint(True)
    hud.set_focus_on_map(False)
    hud.set_app_paintable(True)
    visual = hud.get_screen().get_rgba_visual()
    if visual is not None:
        hud.set_visual(visual)
    save_hud = restore(hud, "hud", 310, 280)
    content = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
    grip = Gtk.EventBox()
    grip.add(Gtk.Label(label="Radar verschieben"))
    grip.add_events(Gdk.EventMask.BUTTON_PRESS_MASK)

    def drag(_widget, event):
        if event.button != 1:
            return False
        hud.begin_move_drag(event.button, int(event.x_root), int(event.y_root), event.time)
        return True

    grip.connect("button-press-event", drag)
    content.pack_start(grip, False, False, 0)
    content.pack_start(web_view(hud=True), True, True, 0)
    hud.add(content)
    hud.connect("delete-event", lambda *_: True)
    hud.realize()
    gdk_window = hud.get_window()
    desktop = os.getenv("XDG_CURRENT_DESKTOP", "").split(":")
    if any(name.casefold() == "kde" for name in desktop):
        try:
            subprocess.run(["xprop", "-id", hex(GdkX11.X11Window.get_xid(gdk_window)),
                            "-f", "_NET_WM_WINDOW_TYPE", "32a", "-set", "_NET_WM_WINDOW_TYPE",
                            "_KDE_NET_WM_WINDOW_TYPE_CRITICAL_NOTIFICATION"],
                           timeout=1, check=True)
        except (OSError, subprocess.SubprocessError) as error:
            print(f"KDE HUD stacking hint unavailable: {error}", file=sys.stderr, flush=True)

    edit = Gtk.ToggleButton(label="Radar verschieben")
    edit.set_tooltip_text("Normales Fenster: Ein fokussiertes Vollbildspiel kann es verdecken.")

    def set_edit(button):
        editing = button.get_active()
        grip.set_visible(editing)
        gdk_window.input_shape_combine_region(None if editing else cairo.Region(), 0, 0)
        if not editing and hud.is_active() and panel.get_visible():
            panel.present()

    edit.connect("toggled", set_edit)
    header.pack_start(edit)
    grip.set_no_show_all(True)
    content.show_all()
    set_edit(edit)
    hud.show()

if mode != "hud":
    panel.show_all()

# EOF also closes the shell when the radar is killed without a graceful shutdown.
GLib.io_add_watch(sys.stdin, GLib.PRIORITY_DEFAULT, GLib.IO_IN | GLib.IO_HUP | GLib.IO_ERR,
                  lambda *_: Gtk.main_quit() or GLib.SOURCE_REMOVE)
print("ready", flush=True)
Gtk.main()
if panel.get_mapped():
    save_panel()
if mode != "panel" and hud.get_mapped():
    save_hud()
