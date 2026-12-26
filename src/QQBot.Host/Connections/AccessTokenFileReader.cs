using System.Text;

namespace QQBot.Host.Connections;

/// <summary>Reads a write-only access-token file without ever exposing its contents in errors.</summary>
internal static class AccessTokenFileReader
{
    internal static async Task<string?> ReadAsync(string? path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var fullPath = Path.GetFullPath(path);
        var attributes = File.GetAttributes(fullPath);
        if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
            throw new InvalidOperationException("Access token must be stored in a regular, non-symlink file.");

        // Unix permissions are the protection boundary for credential files. Windows uses ACLs;
        // File.GetUnixFileMode is not supported there, so do not invent a mode check on that platform.
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(fullPath);
            const UnixFileMode groupOrOtherAccess = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            if ((mode & groupOrOtherAccess) != 0)
                throw new InvalidOperationException("Access token file permissions must not grant group or other access (use chmod 600).");
            if ((mode & UnixFileMode.OwnerRead) == 0)
                throw new InvalidOperationException("Access token file must be readable by its owner (use chmod 600).");
        }

        var token = await File.ReadAllTextAsync(fullPath, cancellationToken).ConfigureAwait(false);
        token = token.TrimEnd('\r', '\n');
        if (token.Any(char.IsControl))
            throw new InvalidOperationException("Access token file must contain a single line without control characters.");
        return token.Length == 0 ? null : token;
    }
}
