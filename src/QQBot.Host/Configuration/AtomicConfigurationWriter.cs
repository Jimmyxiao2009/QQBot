using System.Text;
using System.Text.Json;

namespace QQBot.Host.Configuration;

/// <summary>Writes non-sensitive configuration through a same-directory temporary file and atomic rename.</summary>
public sealed class AtomicConfigurationWriter
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public void Write(HostConfiguration configuration, string path)
    {
        ConfigurationLoader.Validate(configuration);
        path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(configuration, Options);
                stream.Write(bytes);
                stream.Write(Encoding.UTF8.GetBytes("\n"));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
