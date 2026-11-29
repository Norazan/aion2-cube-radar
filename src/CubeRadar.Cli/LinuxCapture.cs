using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using CubeRadar.Core.Capture;
using PacketDotNet;
using SharpPcap;

namespace CubeRadar.Cli;

internal sealed class LinuxCapture(string? device) : IDisposable
{
    private const string DefaultHelper = "/opt/cuberadar-capture/cuberadar-capture";
    private readonly CancellationTokenSource _closing = new();
    private Task? _monitor;

    public event Action<RawCapture, string, string>? PacketArrived;
    public event Action<string>? StatusChanged;
    public event Action? Exited;
    public bool Failed { get; private set; }
    public string Status { get; private set; } = "starting";
    public string? DeviceDescription { get; private set; }

    public void Start() => _monitor ??= Task.Run(Monitor);
    public CaptureHealth? Health() => null;

    public void Stop()
    {
        _closing.Cancel();
        _monitor?.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        Stop();
        _closing.Dispose();
    }

    private async Task Monitor()
    {
        var helper = Environment.GetEnvironmentVariable("CUBERADAR_CAPTURE_HELPER") ?? DefaultHelper;
        try
        {
            if (!Path.IsPathFullyQualified(helper) || !File.Exists(helper))
                throw new IOException($"Capture helper unavailable at {helper}. Install it as documented or set CUBERADAR_CAPTURE_HELPER to its absolute path.");

            string? currentDevice = null;
            string[] currentEndpoints = [];
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            using var active = new CaptureProcess();
            do
            {
                if (active.Reader is { IsCompleted: true }) await active.Reader;
                var processes = GameProcessLocator.FindGameProcessIds();
                var connections = GameProcessLocator.FindConnections(processes);
                var adapter = device ?? SelectInterface(connections) ?? currentDevice;
                var endpoints = connections.Where(c => c.RemotePort != StreamTracker.GamePort)
                    .Select(c => (c.RemoteIp, c.RemotePort)).Distinct()
                    .OrderBy(c => c.RemoteIp.ToString(), StringComparer.Ordinal).ThenBy(c => c.RemotePort)
                    .Take(32).SelectMany(c => new[] { c.RemoteIp.ToString(), c.RemotePort.ToString() }).ToArray();
                if (adapter is null)
                {
                    SetStatus(processes.Length == 0 ? "AION 2 is not running" :
                        "No visible game connection. Check the game's network namespace or specify --device.");
                }
                else if (adapter != currentDevice || !endpoints.SequenceEqual(currentEndpoints))
                {
                    active.Stop();
                    var info = new ProcessStartInfo(helper)
                    {
                        UseShellExecute = false,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    info.ArgumentList.Add(adapter);
                    foreach (var endpoint in endpoints) info.ArgumentList.Add(endpoint);
                    var process = Process.Start(info) ?? throw new IOException("Could not launch the capture helper.");
                    active.Start(process, () => ReadCapture(process, adapter));
                    currentDevice = adapter;
                    currentEndpoints = endpoints;
                }

                var tick = timer.WaitForNextTickAsync(_closing.Token).AsTask();
                if (active.Reader is { } reader && await Task.WhenAny(tick, reader) == reader)
                    await reader;
                await tick;
            } while (!_closing.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or NetworkInformationException)
        {
            Failed = !_closing.IsCancellationRequested;
            if (Failed) SetStatus($"Capture error: {ex.Message}");
        }
        finally
        {
            if (Failed) Exited?.Invoke();
        }
    }

    private async Task ReadCapture(Process process, string adapter)
    {
        var errors = process.StandardError.ReadToEndAsync();
        var stream = process.StandardOutput.BaseStream;
        var header = new byte[24];
        try
        {
            // pcap_dump writes classic pcap in the same byte order as the local helper.
            await stream.ReadExactlyAsync(header, _closing.Token);
            if (BitConverter.ToUInt32(header) != 0xa1b2c3d4)
                throw new IOException("Invalid pcap header from capture helper.");
            var link = (LinkLayers)(BitConverter.ToUInt32(header, 20) & 0xffff);
            DeviceDescription = adapter;
            SetStatus($"capturing on {adapter}");
            var packet = new byte[16];
            while (!_closing.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(packet, _closing.Token);
                var length = BitConverter.ToUInt32(packet, 8);
                if (length > 262144) throw new IOException("Invalid packet length from capture helper.");
                var data = new byte[length];
                await stream.ReadExactlyAsync(data, _closing.Token);
                var timestamp = new PosixTimeval(BitConverter.ToUInt32(packet), BitConverter.ToUInt32(packet, 4));
                PacketArrived?.Invoke(new RawCapture(link, timestamp, data), adapter, adapter);
            }
        }
        catch (EndOfStreamException)
        {
            var message = (await errors).Trim();
            throw new IOException(message.Length == 0 ? "Capture helper exited." : message);
        }
    }

    private static string? SelectInterface(IEnumerable<GameConnection> connections)
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces();
        foreach (var connection in connections.OrderByDescending(c => c.RemotePort == StreamTracker.GamePort))
        {
            var match = IPAddress.IsLoopback(connection.LocalIp) || IPAddress.IsLoopback(connection.RemoteIp)
                ? interfaces.FirstOrDefault(i => i.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                : interfaces.FirstOrDefault(i => i.GetIPProperties().UnicastAddresses.Any(a =>
                    a.Address.Equals(connection.LocalIp) ||
                    (a.Address.AddressFamily == connection.LocalIp.AddressFamily &&
                     a.Address.GetAddressBytes().SequenceEqual(connection.LocalIp.GetAddressBytes()))));
            if (match is not null) return match.Name;
        }
        return null;
    }

    private void SetStatus(string status)
    {
        if (Status == status) return;
        Status = status;
        StatusChanged?.Invoke(status);
    }

    private sealed class CaptureProcess : IDisposable
    {
        private Process? _process;
        public Task? Reader { get; private set; }

        public void Start(Process process, Func<Task> read)
        {
            _process = process;
            Reader = read();
        }

        public void Stop()
        {
            if (_process is null) return;
            try
            {
                _process.StandardInput.Close();
                if (!_process.WaitForExit(1500))
                {
                    try { _process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { }
                    _process.WaitForExit();
                }
                try { Reader?.GetAwaiter().GetResult(); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            }
            finally
            {
                _process.Dispose();
                _process = null;
                Reader = null;
            }
        }

        public void Dispose() => Stop();
    }
}
