using System.Globalization;
using System.Net;
using System.Text;

namespace CubeRadar.Core.Capture;

public static partial class GameProcessLocator
{
    private static int[] FindLinuxProcessIds()
    {
        var ids = new List<int>();
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), out var pid)) continue;
            var args = ReadProc(() => Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "cmdline"))));
            var exe = ReadProc(() => new FileInfo(Path.Combine(directory, "exe")).LinkTarget);
            if (IsGameCommand(args, exe)) ids.Add(pid);
        }
        return ids.ToArray();
    }

    internal static bool IsGameCommand(string? command, string? exe)
    {
        static string Basename(string path) => Path.GetFileName(path.Replace('\\', '/'));
        static bool IsGame(string? path) => path is not null &&
            ProcessNames.Any(name => string.Equals(name + ".exe", Basename(path), StringComparison.OrdinalIgnoreCase));
        if (IsGame(exe)) return true;
        if (string.IsNullOrEmpty(command)) return false;
        var args = command.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (IsGame(args[0])) return true;

        // Wine may retain the loader as argv[0]. Only accept the executable operand, never arbitrary later arguments.
        var launcher = Basename(args[0]);
        return args.Length > 1 && (launcher is "wine" or "wine64" or "wine-preloader" or "wine64-preloader")
            && IsGame(args[1]);
    }

    private static List<GameConnection> FindLinuxConnections(IReadOnlyCollection<int> pids)
    {
        var connections = new HashSet<GameConnection>();
        foreach (var pid in pids)
        {
            var root = $"/proc/{pid}";
            // Adapters enumerated by the capture helper belong to its own network namespace.
            var ns = ReadProc(() => new FileInfo(root + "/ns/net").LinkTarget);
            var ownNamespace = ReadProc(() => new FileInfo("/proc/self/ns/net").LinkTarget);
            if (ns is not null && ownNamespace is not null && ns != ownNamespace) continue;
            var fds = ReadProc(() => Directory.GetFiles(root + "/fd"));
            if (fds is null) continue;
            var inodes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var fd in fds)
            {
                var target = ReadProc(() => new FileInfo(fd).LinkTarget);
                if (target is not null && target.StartsWith("socket:[", StringComparison.Ordinal) && target.EndsWith(']'))
                    inodes.Add(target[8..^1]);
            }

            foreach (var table in new[] { "tcp", "tcp6" })
            foreach (var line in ReadProc(() => File.ReadAllLines(root + "/net/" + table)) ?? [])
                if (TryReadLinuxConnection(line, inodes, out var connection))
                    connections.Add(connection);
        }
        return connections.ToList();
    }

    internal static bool TryReadLinuxConnection(string line, HashSet<string> inodes, out GameConnection connection)
    {
        connection = default;
        var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length <= 9 || fields[3] != "01" || !inodes.Contains(fields[9])) return false;
        if (!TryEndpoint(fields[1], out var local) || !TryEndpoint(fields[2], out var remote) || remote.Port is 80 or 443)
            return false;
        connection = new GameConnection(local.Address, (ushort)local.Port, remote.Address, (ushort)remote.Port);
        return true;
    }

    private static bool TryEndpoint(string value, out IPEndPoint endpoint)
    {
        endpoint = null!;
        var colon = value.IndexOf(':');
        if (colon is not (8 or 32) ||
            !ushort.TryParse(value.AsSpan(colon + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var port))
            return false;
        var bytes = new byte[colon / 2];
        for (var i = 0; i < bytes.Length; i++)
            if (!byte.TryParse(value.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
                return false;
        if (BitConverter.IsLittleEndian)
            for (var i = 0; i < bytes.Length; i += 4) Array.Reverse(bytes, i, 4);
        var address = new IPAddress(bytes);
        endpoint = new IPEndPoint(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address, port);
        return true;
    }

    private static T? ReadProc<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
