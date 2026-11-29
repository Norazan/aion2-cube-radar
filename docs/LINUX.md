# Cube Radar on Linux

Cube Radar runs natively on Linux. Aion 2 can run separately under Wine or Proton. Cube Radar captures and decodes packets passively and serves its dashboard on IPv4 loopback. The dashboard also works in an ordinary browser.

1. Install the build and desktop dependencies. On Debian 13 and Ubuntu 24.04, install `build-essential pkg-config libpcap-dev libcap2-bin python3-gi python3-gi-cairo gir1.2-gtk-3.0 gir1.2-webkit2-4.1 x11-utils`. Install the .NET 10 SDK from your distribution or Microsoft. The packaged desktop includes .NET and uses the system Python, GTK 3, WebKitGTK 4.1, and libpcap.
2. Run `./tools/package-linux.sh` from the checkout and extract the resulting archive from `dist/`. Build on the target architecture and on the oldest distribution you intend to support. The build host's glibc and libpcap ABI affect portability.
3. Install only the dedicated capture executable as an administrator. Replay can skip this step.

   ```bash
   sudo install -d -o root -g root -m 0755 /opt/cuberadar-capture
   sudo install -o root -g "$(id -gn)" -m 0750 helper/cuberadar-capture /opt/cuberadar-capture/cuberadar-capture
   sudo setcap cap_net_raw=ep /opt/cuberadar-capture/cuberadar-capture
   getcap /opt/cuberadar-capture/cuberadar-capture
   ```

4. As your normal desktop user, run `./desktop/cuberadar radar`. To inspect a recording, run `./desktop/cuberadar radar --replay path/to/raw.pcapng`. The panel can be minimized from its close button. Use **Beenden** to stop the radar, or use Ctrl+C or `./desktop/cuberadar --quit` for a live session.

The helper links to system libpcap and drops its capabilities after opening the capture interface. Install it on a persistent filesystem that supports file capabilities, with administrator-owned directories and no group or other write permissions. Use a group that contains only users authorized to capture packets. Reapply its capability after every replacement. `CUBERADAR_CAPTURE_HELPER` can select a different absolute path. Keep its directory independent of the desktop package. Never grant capabilities to the desktop executable or Python. If a tunnel genuinely requires additional permission, verify that with its administrator before considering `cap_net_admin`.

## Desktop and capture

- The GTK panel uses an ordinary title bar and can move independently of the floating radar. The X11 desktop saves both positions and recovers windows whose monitor was disconnected. Use **Radar verschieben** to enable HUD input and drag its header, then toggle the button off to restore click-through.
- The HUD requires X11 or XWayland. On KDE it requests the critical-notification window type before it maps, provided `xprop` is installed. The normal panel can be covered by an active fullscreen game. `--software-rendering` disables WebKit hardware acceleration. `--no-overlay` disables the HUD, and `--no-browser` suppresses the panel. Use both for headless operation.
- `cuberadar devices` lists capture interfaces and `cuberadar conns` shows recognized game processes and connections. Use `--device INTERFACE` when discovery cannot choose an adapter. A sandboxed game may need access to the host network namespace. Replay uses system libpcap without capture privileges.
- Linux keeps data in `${XDG_DATA_HOME:-$HOME/.local/share}/cuberadar`. The `config/` subdirectory accepts configuration overrides. Updates are manual.
- Windows retains its WinForms UI, tray, global hotkeys, arrow/minimap mode, and updater. Linux does not currently provide the arrow/minimap mode, global shortcuts, or the Windows settings dialog. The dashboard provides radar, map, faction selection, exports, and browser audio alerts. Wine/Proton and anti-cheat compatibility depend on the game and its environment.

On Fedora, the equivalent packages include `libpcap-devel`, `libcap`, `python3-gobject`, `python3-cairo`, `gtk3`, `webkit2gtk4.1`, and `xprop`. On Arch, look for `libpcap`, `libcap`, `python-gobject`, `python-cairo`, `gtk3`, `webkit2gtk-4.1`, and `xorg-xprop`.
