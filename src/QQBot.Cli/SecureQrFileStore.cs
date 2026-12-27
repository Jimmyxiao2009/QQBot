namespace QQBot.Cli;

/// <summary>QR images are sensitive login material: bounded PNG, private directory, owner-only atomic file.</summary>
public static class SecureQrFileStore
{
    public const int MaximumPngBytes = 1024 * 1024;
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static string Write(string dataDirectory, string accountId, ReadOnlySpan<byte> png)
    {
        if (string.IsNullOrWhiteSpace(accountId) || accountId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_' and not '.'))
            throw new UnavailableException("Account id cannot be used safely as a QR file name.");
        if (png.Length is 0 or > MaximumPngBytes) throw new UnavailableException("QR image is empty or exceeds the 1 MiB safety limit.");
        if (!png.StartsWith(PngSignature)) throw new UnavailableException("Host did not return a valid PNG login challenge.");

        var directory = Path.Combine(dataDirectory, "login-qrcodes");
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = Path.Combine(directory, accountId + ".png");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(png);
                stream.Flush(true);
            }
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                if ((File.GetUnixFileMode(temporary) & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
                    throw new UnavailableException("Could not enforce owner-only QR file permissions.");
            }
            File.Move(temporary, path, true);
            return path;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
