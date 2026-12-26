using QQBot.Native;

namespace QQBot.Cli;

/// <summary>Persistent 16-byte native signer GUID; the file is not a login credential.</summary>
internal sealed class FileDeviceMaterialStore(string path) : IDeviceMaterialStore
{
    public async Task<byte[]?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) return null;
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        if (bytes.Length != 16) throw new InvalidDataException("Stored device GUID must contain exactly 16 bytes; refusing to overwrite it.");
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(path);
            if ((mode & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
                throw new UnauthorizedAccessException("Device material file permissions must be owner read/write only.");
        }
        return bytes;
    }

    public async Task SaveAsync(ReadOnlyMemory<byte> guid, CancellationToken cancellationToken = default)
    {
        if (guid.Length != 16) throw new InvalidDataException("Device GUID must contain exactly 16 bytes.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.GetDirectoryName(path)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.WriteThrough };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var stream = new FileStream(temporary, options))
            {
                await stream.WriteAsync(guid, cancellationToken);
                stream.Flush(true);
            }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
