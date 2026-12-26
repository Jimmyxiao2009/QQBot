using System.Security.Cryptography;
using System.Text;

namespace QQBot.Host.Management;

/// <summary>Generates and persists one installation token with owner-only permissions.</summary>
public sealed class ManagementTokenProvider
{
    private readonly string _path;
    private readonly byte[] _hash;

    public ManagementTokenProvider(string path)
    {
        _path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        if (File.Exists(_path))
        {
            ValidatePermissions(_path);
            var token = File.ReadAllText(_path).Trim();
            if (token.Length is < 32 or > 512) throw new InvalidOperationException("Management token file has invalid contents.");
            _hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        }
        else
        {
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, PrivateFileOptions()))
                {
                    stream.Write(Encoding.ASCII.GetBytes(token + "\n"));
                    stream.Flush(true);
                }
                ValidatePermissions(temp);
                File.Move(temp, _path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            _hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        }
    }

    public bool Matches(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 512) return false;
        return CryptographicOperations.FixedTimeEquals(_hash, SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    private static void ValidatePermissions(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(path);
            if ((mode & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
                throw new InvalidOperationException("Management token file permissions must be owner read/write only.");
        }
    }

    private static FileStreamOptions PrivateFileOptions() => OperatingSystem.IsWindows()
        ? new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 4096, Options = FileOptions.WriteThrough }
        : new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 4096, Options = FileOptions.WriteThrough, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite };
}
