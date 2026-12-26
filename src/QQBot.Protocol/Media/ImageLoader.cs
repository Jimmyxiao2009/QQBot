using QQBot.Protocol.Messaging;
using QQBot.Protocol.Network;

namespace QQBot.Protocol.Media;

public sealed record LoadedImage(byte[] Bytes, byte[] Md5, uint? Width, uint? Height, uint ImageType, string Extension);

/// <summary>Optional host-provided image inspector/transcoder. The protocol package does not bundle a UI image stack.</summary>
public interface IImageProcessor
{
    Task<LoadedImage> ProcessAsync(byte[] bytes, CancellationToken cancellationToken);
}

/// <summary>
/// Bounded image loading without UWP StorageFile/BitmapDecoder. WebP conversion and resizing are
/// explicit host capabilities; unsupported input is rejected rather than silently uploaded raw.
/// </summary>
public sealed class ImageLoader
{
    public const int MaximumImageBytes = 25 * 1024 * 1024;
    private readonly IQqCrypto _crypto;
    private readonly IImageProcessor? _processor;

    public ImageLoader(IQqCrypto crypto, IImageProcessor? processor = null)
    {
        _crypto = crypto ?? throw new ArgumentNullException(nameof(crypto));
        _processor = processor;
    }

    public async Task<LoadedImage> LoadAsync(Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = await content.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            if (buffer.Length + read > MaximumImageBytes)
                throw new InvalidDataException("Image exceeds the 25 MiB limit; use file upload instead.");
            buffer.Write(chunk, 0, read);
        }
        byte[] bytes = buffer.ToArray();
        if (bytes.Length == 0) throw new InvalidDataException("Image content is empty.");
        return await NormalizeAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    public async Task<LoadedImage> LoadAsync(Uri uri, SafeHttpDownloader downloader, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(downloader);
        DownloadedMedia download = await downloader.DownloadAsync(uri, MaximumImageBytes, cancellationToken).ConfigureAwait(false);
        return await NormalizeAsync(download.Bytes, cancellationToken).ConfigureAwait(false);
    }

    private async Task<LoadedImage> NormalizeAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        string? extension = PictureFormat.Extension(bytes);
        if (extension is null) throw new InvalidDataException("Unsupported or unrecognized image format.");
        if (extension == ".webp")
        {
            if (_processor is null)
                throw new InvalidOperationException("WebP images require an IImageProcessor implementation.");
            return await _processor.ProcessAsync(bytes, cancellationToken).ConfigureAwait(false);
        }

        bool gif = extension == ".gif";
        (uint Width, uint Height)? dimensions = ReadDimensions(bytes, extension);
        uint? width = dimensions?.Width;
        uint? height = dimensions?.Height;
        if (!gif && (width is > 2560 || height is > 2560))
        {
            if (_processor is null)
                throw new InvalidOperationException("Oversized images require an IImageProcessor implementation.");
            return await _processor.ProcessAsync(bytes, cancellationToken).ConfigureAwait(false);
        }
        return new LoadedImage(bytes, _crypto.Md5(bytes), width, height, gif ? 2000u : 1000u, extension);
    }

    private static (uint Width, uint Height)? ReadDimensions(byte[] bytes, string extension)
    {
        if (extension == ".png" && bytes.Length >= 24)
            return (ReadU32BigEndian(bytes, 16), ReadU32BigEndian(bytes, 20));
        if (extension == ".gif" && bytes.Length >= 10)
            return (ReadU16LittleEndian(bytes, 6), ReadU16LittleEndian(bytes, 8));
        if (extension == ".bmp" && bytes.Length >= 26)
        {
            int width = ReadInt32LittleEndian(bytes, 18);
            int height = ReadInt32LittleEndian(bytes, 22);
            return width > 0 && height != 0 ? ((uint)Math.Abs(width), (uint)Math.Abs(height)) : null;
        }
        return null;
    }

    private static uint ReadU32BigEndian(byte[] bytes, int offset)
        => ((uint)bytes[offset] << 24) | ((uint)bytes[offset + 1] << 16) | ((uint)bytes[offset + 2] << 8) | bytes[offset + 3];
    private static ushort ReadU16LittleEndian(byte[] bytes, int offset)
        => (ushort)(bytes[offset] | (bytes[offset + 1] << 8));
    private static int ReadInt32LittleEndian(byte[] bytes, int offset)
        => bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16) | (bytes[offset + 3] << 24);
}
