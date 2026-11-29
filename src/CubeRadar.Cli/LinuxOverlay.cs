using System.Diagnostics;

namespace CubeRadar.Cli;

internal sealed class LinuxOverlay : IDisposable
{
    private readonly Process _process;
    private readonly Task _messages;

    private LinuxOverlay(Process process, Action quit)
    {
        _process = process;
        _messages = ReadMessages(process.StandardOutput, quit);
    }

    private static async Task ReadMessages(StreamReader output, Action quit)
    {
        while (await output.ReadLineAsync() is { } message)
            if (message == "quit") quit();
    }

    public static bool HasDisplay => HasVariable("DISPLAY") || HasVariable("WAYLAND_DISPLAY");
    private static bool HasVariable(string name) => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name));

    public static LinuxOverlay? Start(string url, bool panel, bool hud, bool software, Action quit)
    {
        if (!HasDisplay) return null;
        var x11 = HasVariable("DISPLAY");
        if (hud && !x11) Console.Error.WriteLine("The floating radar requires X11 or XWayland. The dashboard remains available.");
        hud &= x11;
        if (!panel && !hud) return null;

        var script = Path.Combine(AppContext.BaseDirectory, "linux", "desktop.py");
        var info = new ProcessStartInfo("/usr/bin/python3")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        foreach (var argument in new[] { script, url, Path.Combine(AppPaths.DataDir, "desktop.json"),
                     hud ? panel ? "both" : "hud" : "panel", software ? "software" : "default" })
            info.ArgumentList.Add(argument);
        if (hud) info.Environment["GDK_BACKEND"] = "x11";
        if (software) info.Environment["LIBGL_ALWAYS_SOFTWARE"] = "1";
        Directory.CreateDirectory(AppPaths.DataDir);
        Process? process = null;
        try
        {
            process = Process.Start(info) ?? throw new IOException("Could not launch the GTK desktop.");
            var ready = process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            if (ready != "ready") throw new IOException("GTK/WebKit could not start. See the Linux dependency list.");
            return new LinuxOverlay(process, quit);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            if (process is not null)
            {
                Close(process);
                process.Dispose();
            }
            Console.Error.WriteLine($"Desktop unavailable: {ex.Message}");
            return null;
        }
    }

    private static void Close(Process process)
    {
        process.StandardInput.Close();
        if (process.WaitForExit(1500)) return;
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        process.WaitForExit();
    }

    public void Dispose()
    {
        Close(_process);
        _messages.GetAwaiter().GetResult();
        _process.Dispose();
    }
}
