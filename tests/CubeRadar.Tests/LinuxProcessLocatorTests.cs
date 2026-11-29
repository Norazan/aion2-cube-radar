using System.Net;
using CubeRadar.Core.Capture;

namespace CubeRadar.Tests;

public sealed class LinuxProcessLocatorTests
{
    [Theory]
    [InlineData("C:\\Games\\AION2-Win64-Shipping.exe\0-arg\0", null, true)]
    [InlineData("/opt/wine/bin/wine64\0Z:\\Games\\Aion2.exe\0", null, true)]
    [InlineData("/opt/wine/bin/wine64\0launcher.exe\0AION2.exe\0", null, false)]
    [InlineData("/usr/bin/python3\0AION2.exe\0", null, false)]
    [InlineData(null, "/games/Aion2-Win64-Shipping.exe", true)]
    [InlineData("not-Aion2.exe\0", null, false)]
    public void Game_matching_uses_executable_basenames(string? command, string? exe, bool expected)
    {
        Assert.Equal(expected, GameProcessLocator.IsGameCommand(command, exe));
    }

    [Theory]
    [InlineData("0100007F:C350", "0200007F:3410", "127.0.0.1", "127.0.0.2")]
    [InlineData("0000000000000000FFFF00000100007F:C350", "00000000000000000000000001000000:3410", "127.0.0.1", "::1")]
    public void Proc_tcp_rows_require_an_owned_established_socket(string local, string remote, string localIp, string remoteIp)
    {
        if (!BitConverter.IsLittleEndian) return;
        var row = $"0: {local} {remote} 01 00000000:00000000 00:00000000 00000000 1000 0 42";
        Assert.False(GameProcessLocator.TryReadLinuxConnection(row, ["41"], out _));
        Assert.False(GameProcessLocator.TryReadLinuxConnection(row.Replace(" 01 ", " 0A "), ["42"], out _));
        Assert.True(GameProcessLocator.TryReadLinuxConnection(row, ["42"], out var connection));
        Assert.Equal(new GameConnection(IPAddress.Parse(localIp), 50000, IPAddress.Parse(remoteIp), 13328), connection);
    }
}
