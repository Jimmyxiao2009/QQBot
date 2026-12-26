using System.Net;
using System.Net.Sockets;

namespace QQBot.Cli;

public sealed record ManagementAddress(string Listen, string? UnixPath, IPAddress? TcpAddress, int TcpPort);

public static class ManagementEndpoint
{
    public static ManagementAddress Parse(string listen)
    {
        if (listen.StartsWith("unix:", StringComparison.Ordinal))
        {
            var path = listen[5..];
            if (!Path.IsPathRooted(path) || path.Length > 100 || path.Any(char.IsControl))
                throw new ConfigurationCliException("management.listen unix path must be absolute and contain no control characters.");
            return new ManagementAddress(listen, path, null, 0);
        }
        if (listen.StartsWith("pipe:", StringComparison.Ordinal))
        {
            var name = listen[5..];
            if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || name.Any(x => !char.IsAsciiLetterOrDigit(x) && x is not '-' and not '_' and not '.'))
                throw new ConfigurationCliException("management.listen contains an invalid pipe name.");
            if (OperatingSystem.IsWindows())
                throw new UnavailableException("Named-pipe management transport is not implemented by the CLI; use tcp:127.0.0.1:PORT or a Unix socket.");
            return new ManagementAddress(listen, Path.Combine(Path.GetTempPath(), name + ".sock"), null, 0);
        }
        if (listen.StartsWith("tcp:", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate("tcp://" + listen[4..], UriKind.Absolute, out var uri) ||
                string.IsNullOrEmpty(uri.Host) || uri.Port is < 1 or > 65535 || !string.IsNullOrEmpty(uri.UserInfo) ||
                uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new ConfigurationCliException("management.listen must be tcp:127.0.0.1:PORT or tcp:[::1]:PORT.");
            if (!IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) || !IPAddress.IsLoopback(address))
                throw new ConfigurationCliException("Non-loopback management listeners are not supported.");
            return new ManagementAddress(listen, null, address, uri.Port);
        }
        throw new ConfigurationCliException("management.listen must be pipe:<name>, unix:<absolute-path>, or tcp:loopback:PORT.");
    }

    public static async Task<Stream> ConnectAsync(ManagementAddress address, CancellationToken cancellationToken)
    {
        if (address.UnixPath is not null)
        {
            if (!OperatingSystem.IsWindows() && File.Exists(address.UnixPath))
            {
                try
                {
                    var mode = File.GetUnixFileMode(address.UnixPath);
                    if ((mode & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
                        throw new AuthenticationException("Management socket permissions are not owner-only. Remove the unsafe socket manually.");
                }
                catch (IOException ex) { throw new AuthenticationException($"Cannot inspect management socket permissions: {ex.Message}"); }
                catch (UnauthorizedAccessException ex) { throw new AuthenticationException($"Cannot access management socket permissions: {ex.Message}"); }
            }
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(address.UnixPath), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        var tcp = new TcpClient(address.TcpAddress!.AddressFamily);
        try
        {
            await tcp.ConnectAsync(address.TcpAddress, address.TcpPort, cancellationToken);
            return tcp.GetStream();
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }
}
