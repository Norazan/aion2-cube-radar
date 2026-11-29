using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace CubeRadar.Cli;

internal sealed class LinuxLifecycle : IDisposable
{
    private readonly Socket _socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly FileStream _lock;
    private readonly CancellationTokenSource _closing = new();
    private readonly Task _listener;
    private static string Endpoint => Path.Combine(AppPaths.DataDir, "quit.sock");

    public LinuxLifecycle(Action stop)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        Directory.CreateDirectory(AppPaths.DataDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _lock = File.Open(Path.Combine(AppPaths.DataDir, "live.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        try
        {
            File.Delete(Endpoint);
            _socket.Bind(new UnixDomainSocketEndPoint(Endpoint));
            File.SetUnixFileMode(Endpoint, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            _socket.Listen(1);
            _listener = Listen(stop);
        }
        catch
        {
            _socket.Dispose();
            _lock.Dispose();
            throw;
        }
    }

    private async Task Listen(Action stop)
    {
        try
        {
            using var connection = await _socket.AcceptAsync(_closing.Token);
            stop();
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
    }

    public static int RequestQuit()
    {
        try
        {
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(Endpoint));
            return 0;
        }
        catch (SocketException ex)
        {
            Console.Error.WriteLine($"Could not contact the live radar: {ex.Message}");
            return 1;
        }
    }

    public static IDisposable OnTerminate(Action stop) =>
        PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            stop();
        });

    public void Dispose()
    {
        _closing.Cancel();
        _listener.GetAwaiter().GetResult();
        _socket.Dispose();
        File.Delete(Endpoint);
        _lock.Dispose();
        _closing.Dispose();
    }
}
