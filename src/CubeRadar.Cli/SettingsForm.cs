using System.Drawing;
using System.Windows.Forms;

namespace CubeRadar.Cli;

/// <summary>What the overlay and its settings window can ask the radar to do.</summary>
internal sealed record OverlayActions(
    Action OpenWeb,
    Action Quit,
    Action TestSound,
    Func<string> GetNorth,
    Action<string> SetNorth,
    Action OpenCaptures,
    Updater? Updater = null,
    Func<string>? GetFaction = null,
    Action<string>? SetFaction = null,
    CubeActions? Cubes = null,
    Action<int>? SetCaptureKeepDays = null);

/// <summary>Hiding cubes the user cannot collect, and the automatic expiry (see RadarEngine.Hide / ExpireMinutes).</summary>
internal sealed record CubeActions(
    Func<uint, bool> Hide,
    Action HideTarget,
    Func<int> UnhideAll,
    Func<int> HiddenCount,
    Action<int> SetExpireMinutes);

/// <summary>
/// Settings opened from the overlay's gear button (or the tray). Every change applies at once and is saved; there is
/// no OK / Cancel. Runs on the overlay's UI thread.
/// </summary>
internal sealed class SettingsForm : Form
{
    private static readonly Color Bg = Color.FromArgb(22, 27, 33), Field = Color.FromArgb(32, 39, 47), Fg = Color.FromArgb(230, 235, 240),
        Muted = Color.FromArgb(139, 150, 163), Accent = Color.FromArgb(77, 163, 255), Danger = Color.FromArgb(255, 107, 91);

    private static readonly (string Value, string Text)[] Norths =
        [("-y", "−Y (default)"), ("+y", "+Y"), ("+x", "+X"), ("-x", "−X")];

    private bool _preview;

    /// <summary>The PNG preview must not steal the focus from the game.</summary>
    protected override bool ShowWithoutActivation => _preview;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE: dark title bar
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public SettingsForm(RadarSettings settings, OverlayActions actions, Action applied, Action resetPosition, Action confirmUpdate,
        MinimapHeading? heading = null, Action? resetArrowPosition = null)
    {
        Text = "Cube Radar Settings";
        Icon = OverlayWindow.AppIcon();
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        BackColor = Bg;
        ForeColor = Fg;
        Font = new Font("Segoe UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16, 12, 16, 12);

        void Save()
        {
            settings.Save();
            applied();
        }

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, BackColor = Bg };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        void Section(string title)
        {
            var l = new Label { Text = title, AutoSize = true, ForeColor = Accent, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 10, 0, 4) };
            grid.Controls.Add(l);
            grid.SetColumnSpan(l, 2);
        }

        void Row(string label, Control control)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = Fg, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) });
            control.Margin = new Padding(0, 3, 0, 3);
            grid.Controls.Add(control);
        }

        void Full(Control control)
        {
            grid.Controls.Add(control);
            grid.SetColumnSpan(control, 2);
        }

        // ---- sound
        Section("New cube sound");
        var sound = Check("Play sound", settings.SoundEnabled);
        sound.CheckedChanged += (_, _) => { settings.SoundEnabled = sound.Checked; Save(); };
        var test = Btn("Test");
        test.Click += (_, _) => actions.TestSound();
        Full(Flow(sound, test));

        var volume = new TrackBar { Minimum = 5, Maximum = 100, TickFrequency = 10, SmallChange = 5, LargeChange = 10, Width = 200,
            Value = Math.Clamp(settings.SoundVolumePct, 5, 100), BackColor = Bg };
        var volumeText = new Label { AutoSize = true, ForeColor = Muted, Text = $"{volume.Value} %", Margin = new Padding(6, 8, 0, 0) };
        // Play the sound at the new volume once the slider rests (not on every step while dragging).
        var preview = new System.Windows.Forms.Timer { Interval = 200 };
        preview.Tick += (_, _) => { preview.Stop(); actions.TestSound(); };
        Disposed += (_, _) => preview.Dispose();
        volume.ValueChanged += (_, _) =>
        {
            settings.SoundVolumePct = volume.Value;
            volumeText.Text = $"{volume.Value} %";
            Save();
            preview.Stop();
            preview.Start();
        };
        Row("Volume", Flow(volume, volumeText));

        var file = new TextBox { Width = 230, ReadOnly = true, BackColor = Field, ForeColor = Fg, BorderStyle = BorderStyle.FixedSingle, Text = settings.SoundFile ?? "" };
        var browse = Btn("Browse…");
        browse.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "WAV files (*.wav)|*.wav", Title = "Sound for new cubes" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            settings.SoundFile = file.Text = dlg.FileName;
            Save();
        };
        var clear = Btn("Default beep");
        clear.Click += (_, _) => { settings.SoundFile = null; file.Text = ""; Save(); };
        Row("Custom WAV (optional)", Flow(file, browse, clear));

        // ---- cubes nobody collects
        if (actions.Cubes is { } cubes)
        {
            Section("Hide cubes");
            var minutes = new List<int> { 0, 5, 10, 20, 30 };
            if (!minutes.Contains(settings.CubeExpireMinutes)) minutes.Add(settings.CubeExpireMinutes); // set by hand in settings.json
            minutes.Sort();
            var expire = Combo(minutes.Select(m => m switch { 0 => "Never", 10 => "After 10 min (default)", _ => $"After {m} min" }),
                minutes.IndexOf(settings.CubeExpireMinutes));
            expire.Width = 200;
            expire.SelectedIndexChanged += (_, _) => cubes.SetExpireMinutes(minutes[expire.SelectedIndex]);
            Row("Hide automatically", expire);
            Full(new Label { Text = "A cube expires after this long without an opening or a new sighting. If it comes back into " +
                                    "view, it appears again.",
                AutoSize = true, ForeColor = Muted, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 4) });

            var unhide = Btn("Show hidden cubes");
            unhide.Click += (_, _) => cubes.UnhideAll();
            void RefreshHidden()
            {
                var n = cubes.HiddenCount();
                unhide.Text = n > 0 ? $"Show hidden cubes ({n})" : "No hidden cubes";
                unhide.Enabled = n > 0;
            }
            RefreshHidden();
            var hiddenPoll = new System.Windows.Forms.Timer { Interval = 500 };
            hiddenPoll.Tick += (_, _) => RefreshHidden();
            hiddenPoll.Start();
            Disposed += (_, _) => hiddenPoll.Dispose();
            Full(unhide);
            Full(new Label { Text = "Press Ctrl+Shift+Delete to hide the nearest cube. You can also " +
                                    "click a cube on the mini radar (hold Alt in game) or select Hide in the dashboard. " +
                                    "It stays hidden until it despawns or you show it again.",
                AutoSize = true, ForeColor = Muted, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 4) });
        }

        Section("Enemies");
        var enemies = Check("Show enemy factions and PvP ranks", settings.ShowEnemies);
        enemies.CheckedChanged += (_, _) => { settings.ShowEnemies = enemies.Checked; Save(); };
        Full(enemies);
        if (actions.SetFaction is { } setFaction)
        {
            string[] values = ["Auto", "Elyos", "Asmodian"];
            var faction = Combo(["Automatic (your character)", "Elyos", "Asmodian"],
                Math.Max(0, Array.IndexOf(values, actions.GetFaction?.Invoke() ?? settings.OwnFaction)));
            faction.SelectedIndexChanged += (_, _) => setFaction(values[faction.SelectedIndex]);
            Row("My faction", faction);
        }
        Full(new Label { Text = "Shows confirmed enemies only. Rank codes 19, 17, 16, 15, and 14 were verified from screenshots. Asterisks mark assumed ranks. " +
                                "If you start mid-session, you may need to select your faction.",
            AutoSize = true, ForeColor = Muted, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 4) });

        // ---- overlay look
        Section("Overlay");
        var mode = Combo(OverlayWindow.Modes.Select(m => m.Text), Array.FindIndex(OverlayWindow.Modes, m => m.Value == settings.OverlayMode));
        mode.Width = 200;
        mode.SelectedIndexChanged += (_, _) => { settings.OverlayMode = OverlayWindow.Modes[mode.SelectedIndex].Value; Save(); };
        Row("Display", mode);
        var range = Combo(OverlayWindow.Ranges.Select(r => $"{r} m"), Array.IndexOf(OverlayWindow.Ranges, settings.OverlayRangeM));
        range.SelectedIndexChanged += (_, _) => { settings.OverlayRangeM = OverlayWindow.Ranges[range.SelectedIndex]; Save(); };
        Row("Zoom (mouse wheel)", range);

        int[] scales = [75, 100, 125, 150];
        var scale = Combo(scales.Select(s => $"{s} %"), Array.IndexOf(scales, settings.OverlayScalePct));
        scale.SelectedIndexChanged += (_, _) => { settings.OverlayScalePct = scales[scale.SelectedIndex]; Save(); };
        Row("Size", scale);

        TrackBar Opacity(string label, int value, Action<int> set)
        {
            var bar = new TrackBar { Minimum = 40, Maximum = 100, TickFrequency = 10, SmallChange = 5, LargeChange = 10, Width = 200,
                Value = Math.Clamp(value, 40, 100), BackColor = Bg };
            var text = new Label { AutoSize = true, ForeColor = Muted, Text = $"{bar.Value} %", Margin = new Padding(6, 8, 0, 0) };
            bar.ValueChanged += (_, _) => { set(bar.Value); text.Text = $"{bar.Value} %"; Save(); };
            Row(label, Flow(bar, text));
            return bar;
        }
        Opacity("Radar opacity", settings.OverlayOpacityPct, v => settings.OverlayOpacityPct = v);
        var listOpacity = Opacity("Enemy list opacity", settings.OverlayListOpacityPct ?? settings.OverlayOpacityPct,
            v => settings.OverlayListOpacityPct = v);
        listOpacity.Enabled = enemies.Checked; // without enemies there is no list below the radar
        enemies.CheckedChanged += (_, _) => listOpacity.Enabled = enemies.Checked;

        var north = Combo(Norths.Select(n => n.Text), Math.Max(0, Array.FindIndex(Norths, n => n.Value == actions.GetNorth())));
        north.SelectedIndexChanged += (_, _) => actions.SetNorth(Norths[north.SelectedIndex].Value);
        Row("North", north);
        Full(new Label { Text = "If north differs from the minimap, adjust it here. This setting also applies to the dashboard and arrow.",
            AutoSize = true, ForeColor = Muted, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 4) });

        // ---- arrow over the character
        Section("Arrow above your character");
        int[] arrowScales = [75, 100, 125, 150, 200];
        var arrowScale = Combo(arrowScales.Select(s => $"{s} %"), Array.IndexOf(arrowScales, settings.ArrowScalePct));
        arrowScale.SelectedIndexChanged += (_, _) => { settings.ArrowScalePct = arrowScales[arrowScale.SelectedIndex]; Save(); };
        Row("Size", arrowScale);
        Opacity("Arrow opacity", settings.ArrowOpacityPct, v => settings.ArrowOpacityPct = v);
        if (heading is not null)
        {
            var status = new Label { AutoSize = true, ForeColor = Muted, MaximumSize = new Size(420, 0), Margin = new Padding(0, 4, 0, 2),
                Text = heading.Status };
            var poll = new System.Windows.Forms.Timer { Interval = 300 };
            var calibrating = false;
            poll.Tick += (_, _) => { if (!calibrating) status.Text = heading.Status; };
            poll.Start();
            Disposed += (_, _) => poll.Dispose();
            var find = Btn("Find minimap");
            find.Click += async (_, _) =>
            {
                calibrating = true;
                find.Enabled = false;
                status.Text = "Looking for the minimap in the top-right corner…";
                try
                {
                    status.Text = await heading.CalibrateAsync();
                }
                finally
                {
                    find.Enabled = true;
                    await Task.Delay(4_000); // leave the result readable before the live status takes over again
                    calibrating = false;
                }
            };
            var standard = Btn("Default position");
            standard.Click += (_, _) => { heading.ResetCalibration(); status.Text = "Minimap reset to the default Aion 2 position"; };
            var resetArrow = Btn("Reset arrow position");
            resetArrow.Click += (_, _) => resetArrowPosition?.Invoke();
            Full(status);
            Full(Flow(find, standard, resetArrow));
        }
        Full(new Label { Text = "The arrow points to the nearest cube. Cube Radar reads the camera direction from the minimap's view cone " +
                                "in the top-right corner using screenshot pixels. While these settings are open, " +
                                "you can drag the arrow. When you close settings, clicks pass through it.",
            AutoSize = true, ForeColor = Muted, MaximumSize = new Size(420, 0), Margin = new Padding(0, 4, 0, 4) });

        // ---- visibility
        Section("Overlay visibility");
        var focus = Check("Show only when Aion 2 is in focus", settings.OverlayOnlyWhenGameFocused);
        focus.CheckedChanged += (_, _) => { settings.OverlayOnlyWhenGameFocused = focus.Checked; Save(); };
        Full(focus);
        var menus = Check("Hide in menus (while the mouse pointer is visible)", settings.OverlayHideInMenus);
        menus.CheckedChanged += (_, _) => { settings.OverlayHideInMenus = menus.Checked; Save(); };
        Full(menus);
        var admin = Check("Run as administrator to detect Alt", settings.OverlayAdminRights);
        admin.CheckedChanged += (_, _) => { settings.OverlayAdminRights = admin.Checked; Save(); };
        admin.Enabled = menus.Checked;
        menus.CheckedChanged += (_, _) => admin.Enabled = menus.Checked;
        admin.Margin = new Padding(20, 3, 0, 0);
        Full(admin);
        Full(new Label { Text = "Holding Alt in Aion 2 shows the mouse pointer. Cube Radar needs administrator privileges to detect Alt " +
                                "because the game runs elevated. With standard privileges, showing the pointer with Alt hides the overlay. " +
                                "Windows will ask for permission the next time Cube Radar starts." +
                                (Elevation.IsElevated ? "" : "\nCube Radar is currently running with standard privileges."),
            AutoSize = true, ForeColor = Muted, MaximumSize = new Size(400, 0), Margin = new Padding(20, 0, 0, 4) });

        // ---- updates (single exe only)
        if (actions.Updater is { } updater)
        {
            Section("Updates");
            var auto = Check("Check GitHub for updates at startup and every 6 hours", settings.UpdateCheckEnabled);
            auto.CheckedChanged += (_, _) => updater.SetEnabled(auto.Checked);
            Full(auto);
            var state = new Label { AutoSize = true, ForeColor = Muted, MaximumSize = new Size(420, 0), Margin = new Padding(0, 2, 0, 2) };
            var check = Btn("Check now");
            check.Click += (_, _) => _ = updater.CheckAsync();
            var install = Btn("Update now");
            install.Click += (_, _) => confirmUpdate();
            var page = Btn("GitHub releases");
            page.Click += (_, _) => updater.OpenPage();
            void Refresh()
            {
                state.Text = $"Installed: {Updater.Current.ToString(3)} · {updater.State}";
                check.Enabled = !updater.Installing;
                install.Enabled = updater.Available is not null && !updater.Installing;
            }
            void OnChanged()
            {
                try
                {
                    if (IsHandleCreated) BeginInvoke(Refresh);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                {
                    // the window is closing
                }
            }
            Refresh();
            updater.Changed += OnChanged;
            Disposed += (_, _) => updater.Changed -= OnChanged;
            Full(state);
            Full(Flow(check, install, page));
        }

        // ---- actions
        Section("Other settings");
        var reset = Btn("Reset position");
        reset.Click += (_, _) => resetPosition();
        var web = Btn("Open dashboard");
        web.Click += (_, _) => actions.OpenWeb();
        var captures = Btn("Open captures folder");
        captures.Click += (_, _) => actions.OpenCaptures();
        Full(Flow(reset, web, captures));
        if (actions.SetCaptureKeepDays is { } setKeepDays)
        {
            var days = new List<int> { 0, 3, 7, 14, 30 };
            if (!days.Contains(settings.CaptureKeepDays)) days.Add(settings.CaptureKeepDays); // set by hand in settings.json
            days.Sort((a, b) => (a == 0 ? int.MaxValue : a).CompareTo(b == 0 ? int.MaxValue : b)); // "Never" last
            var keep = Combo(days.Select(d => d switch { 0 => "Never", 7 => "After 7 days (default)", _ => $"After {d} days" }),
                days.IndexOf(settings.CaptureKeepDays));
            keep.Width = 200;
            keep.SelectedIndexChanged += (_, _) => setKeepDays(days[keep.SelectedIndex]);
            Row("Delete captures", keep);
            Full(new Label { Text = "Cube Radar deletes older capture sessions (recording and log, typically 100–700 MB per evening) at " +
                                    "startup and every 6 hours. The cube database is kept.",
                AutoSize = true, ForeColor = Muted, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 4) });
        }
        Full(new Label { Text = "The overlay stays visible while settings are open. Drag to move it and scroll over it to zoom." +
                                "\nShortcuts (Ctrl+Shift): F10 = Toggle overlay · F11 = Toggle settings · " +
                                "F12 = Zoom · Delete = Hide cube",
            AutoSize = true, ForeColor = Muted, MaximumSize = new Size(420, 0), Margin = new Padding(0, 8, 0, 0) });

        var quit = Btn("Quit Cube Radar");
        quit.ForeColor = Danger;
        quit.FlatAppearance.BorderColor = Danger;
        quit.Click += (_, _) => { Close(); actions.Quit(); };
        var close = Btn("Close");
        close.Click += (_, _) => Close();
        var bottom = Flow(quit, close);
        bottom.Margin = new Padding(0, 14, 0, 0);
        Full(bottom);

        Controls.Add(grid);
        _content = grid;
    }

    private TableLayoutPanel? _content;

    /// <summary>Taller than the screen (1080p, large DPI): fixed height with a scroll bar instead of buttons off-screen.</summary>
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var area = Screen.FromControl(this).WorkingArea;
        if (_preview || _content is null || Height <= area.Height) return;
        var width = Width + SystemInformation.VerticalScrollBarWidth;
        AutoSize = false;
        _content.Dock = DockStyle.Top;
        AutoScroll = true;
        Size = new Size(width, area.Height);
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top);
    }

    /// <summary>Renders the window to a PNG without showing it (for checking the layout).</summary>
    public static void SavePng(string path, RadarSettings settings, OverlayActions actions)
    {
        var t = new Thread(() =>
        {
            // Controls are only created when the window is shown: show it far off-screen, without taking the focus.
            using var heading = new MinimapHeading(settings);
            using var form = new SettingsForm(settings, actions, () => { }, () => { }, () => { }, heading, () => { })
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-30_000, -30_000),
                ShowInTaskbar = false,
                _preview = true,
            };
            form.Show();
            Application.DoEvents();
            using var bmp = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
    }

    private static CheckBox Check(string text, bool value) =>
        new() { Text = text, Checked = value, AutoSize = true, ForeColor = Fg, Margin = new Padding(0, 3, 0, 3) };

    private static Button Btn(string text)
    {
        var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Field, ForeColor = Fg, Padding = new Padding(6, 1, 6, 1) };
        b.FlatAppearance.BorderColor = Color.FromArgb(60, 70, 82);
        return b;
    }

    private static ComboBox Combo(IEnumerable<string> items, int selected)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140, BackColor = Field, ForeColor = Fg, FlatStyle = FlatStyle.Flat };
        c.Items.AddRange(items.Cast<object>().ToArray());
        c.SelectedIndex = Math.Max(0, selected);
        return c;
    }

    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Bg, Margin = new Padding(0) };
        foreach (var c in controls)
        {
            c.Margin = new Padding(0, 3, 8, 3);
            f.Controls.Add(c);
        }
        return f;
    }
}
