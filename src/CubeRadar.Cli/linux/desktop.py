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
        dialog = Gtk.FileChooserDialog(title="Save export", transient_for=panel,
                                       action=Gtk.FileChooserAction.SAVE)
        dialog.add_buttons("Cancel", Gtk.ResponseType.CANCEL, "Save", Gtk.ResponseType.ACCEPT)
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


def place_hud_at_default(window, width, height, monitor):
    if monitor is None:
        return
    area = monitor.get_workarea()
    window.move(max(area.x, area.x + area.width - width - 24),
                area.y + max(0, min(300, area.height - height)))


def restore(window, name, width, height):
    saved = positions.get(name)
    valid = isinstance(saved, list) and len(saved) == 4 and all(
        type(value) is int and -100000 < value < 100000 for value in saved)
    if not valid:
        saved = [0, 0, width, height]
        if name == "panel":
            window.set_position(Gtk.WindowPosition.CENTER)
    x, y, width, height = saved
    monitor = (display.get_monitor_at_point(x + 48, y + 20) if valid else display.get_primary_monitor())
    monitor = monitor or display.get_monitor(0)
    if monitor is not None:
        area = monitor.get_workarea()
        width = max(200, min(width, area.width))
        height = max(160, min(height, area.height))
        if x11 and valid:
            # Keep some title/header area reachable, including on displays with negative origins.
            window.move(max(area.x - width + 100, min(x, area.x + area.width - 100)),
                        max(area.y, min(y, area.y + area.height - 40)))
        elif name == "hud":
            place_hud_at_default(window, width, height, monitor)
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
quit_button = Gtk.Button(label="Quit")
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
    hud.set_accept_focus(False)
    hud.set_app_paintable(True)
    visual = hud.get_screen().get_rgba_visual()
    if visual is not None:
        hud.set_visual(visual)
    save_hud = restore(hud, "hud", 310, 280)
    content = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
    grip = Gtk.EventBox()
    grip_label = Gtk.Label(label="Drag to move", margin_top=4, margin_bottom=4)
    grip.add(grip_label)
    grip_label.show()
    grip.add_events(Gdk.EventMask.BUTTON_PRESS_MASK | Gdk.EventMask.BUTTON_RELEASE_MASK |
                    Gdk.EventMask.BUTTON1_MOTION_MASK)
    drag_origin = None

    def start_drag(_widget, event):
        global drag_origin
        if event.button != 1:
            return False
        x, y = hud.get_position()
        drag_origin = (x - event.x_root, y - event.y_root)
        return True

    def move_drag(_widget, event):
        if drag_origin is None:
            return False
        x, y = drag_origin
        # Move directly so the window manager need not start an interactive move for this HUD type.
        hud.move(round(x + event.x_root), round(y + event.y_root))
        return True

    def end_drag(_widget, event):
        global drag_origin
        if event.button != 1 or drag_origin is None:
            return False
        drag_origin = None
        return True

    grip.connect("button-press-event", start_drag)
    grip.connect("motion-notify-event", move_drag)
    grip.connect("button-release-event", end_drag)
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

    edit = Gtk.ToggleButton(label="Move radar")
    edit.set_tooltip_text("Enable the drag handle. A fullscreen game can cover this dashboard.")
    reset = Gtk.Button(label="Reset radar position")

    def update_input_shape():
        region = cairo.Region()
        if edit.get_active():
            region.union(cairo.RectangleInt(0, 0, gdk_window.get_width(), gdk_window.get_height()))
        gdk_window.input_shape_combine_region(region, 0, 0)

    def set_edit(button):
        global drag_origin
        drag_origin = None
        editing = button.get_active()
        grip.set_visible(editing)
        update_input_shape()
        if not editing and hud.get_mapped():
            save_hud()

    def reset_position(_button):
        width, height = hud.get_size()
        place_hud_at_default(hud, width, height, display.get_primary_monitor() or display.get_monitor(0))

    hud.connect("size-allocate", lambda *_: update_input_shape())
    edit.connect("toggled", set_edit)
    reset.connect("clicked", reset_position)
    header.pack_start(edit)
    header.pack_start(reset)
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
