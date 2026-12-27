using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QQBot.Host.Configuration;
using QQBot.Core.Identity;

namespace QQBot.Host.Storage;

/// <summary>DPAPI, macOS Keychain, Secret Service, or an explicitly enabled encrypted Linux headless fallback.</summary>
public sealed class PlatformCredentialStore : ISecureCredentialStore, QQBot.Core.Security.ISecureCredentialStore
{
    private const string Service = "QQBot.Host";
    private readonly string _root;
    private readonly string _mode;
    private readonly bool _allowHeadless;
    private readonly SemaphoreSlim _gate = new(1, 1);

    Task<string?> QQBot.Core.Security.ISecureCredentialStore.GetAsync(AccountId accountId, string credentialName, CancellationToken cancellationToken) =>
        GetStringAsync(accountId.Value, credentialName, cancellationToken);
    Task QQBot.Core.Security.ISecureCredentialStore.SetAsync(AccountId accountId, string credentialName, string value, CancellationToken cancellationToken) =>
        SetBytesAsync(accountId.Value, credentialName, Encoding.UTF8.GetBytes(value), cancellationToken);
    Task QQBot.Core.Security.ISecureCredentialStore.DeleteAsync(AccountId accountId, string credentialName, CancellationToken cancellationToken) =>
        DeleteBytesAsync(accountId.Value, credentialName, cancellationToken);

    private async Task<string?> GetStringAsync(string accountId, string name, CancellationToken ct)
    {
        var bytes = await GetBytesAsync(accountId, name, ct);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }

    public PlatformCredentialStore(string rootDirectory, SecurityConfiguration security)
    {
        _root = Path.GetFullPath(rootDirectory);
        _mode = security.CredentialStore.ToLowerInvariant();
        _allowHeadless = security.AllowHeadlessKeyFile;
        if (_mode == "platform") _mode = OperatingSystem.IsWindows() ? "dpapi" : OperatingSystem.IsMacOS() ? "keychain" : "secret-service";
        if (_mode == "secret-service" && !File.Exists("/run/secrets/.headless") && !OperatingSystem.IsLinux())
            _mode = "keychain";
        Directory.CreateDirectory(_root);
        UnixSecureDirectory(_root);
    }

    public string Mode => _mode;

    public async Task SetAsync(string accountId, string name, byte[] value, CancellationToken cancellationToken = default)
        => await SetBytesAsync(accountId, name, value, cancellationToken);

    public async Task SetBytesAsync(string accountId, string name, byte[] value, CancellationToken cancellationToken = default)
    {
        ValidateKey(accountId, name);
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > 1024 * 1024) throw new SecureCredentialStoreException("Credential is too large.");
        cancellationToken.ThrowIfCancellationRequested();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var key = $"{Service}:{accountId}:{name}";
            switch (_mode)
            {
                case "dpapi":
                    var protectedBytes = DpapiProtect(value);
                    await WriteProtectedFileAsync(accountId, name, protectedBytes, cancellationToken);
                    break;
                case "keychain":
                    await RunSecurityAsync("delete-generic-password", key, [], cancellationToken, allowMissing: true);
                    await RunSecurityAsync("add-generic-password", key, value, cancellationToken);
                    break;
                case "secret-service":
                    await RunSecretToolAsync("store", key, value, cancellationToken);
                    break;
                case "linux-keyfile":
                    if (!_allowHeadless) throw new SecureCredentialStoreException("Linux headless key-file storage requires security.allowHeadlessKeyFile=true.");
                    await WriteEncryptedAsync(accountId, name, value, cancellationToken);
                    break;
                default: throw new SecureCredentialStoreException($"Unsupported credential store '{_mode}'.");
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<byte[]?> GetAsync(string accountId, string name, CancellationToken cancellationToken = default)
        => await GetBytesAsync(accountId, name, cancellationToken);

    public async Task<byte[]?> GetBytesAsync(string accountId, string name, CancellationToken cancellationToken = default)
    {
        ValidateKey(accountId, name);
        cancellationToken.ThrowIfCancellationRequested();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var key = $"{Service}:{accountId}:{name}";
            switch (_mode)
            {
                case "dpapi":
                    var path = ProtectedPath(accountId, name);
                    if (!File.Exists(path)) return null;
                    var payload = await File.ReadAllBytesAsync(path, cancellationToken);
                    var header = Encoding.ASCII.GetBytes("QQBD1");
                    if (payload.Length <= header.Length || !payload.AsSpan(0, header.Length).SequenceEqual(header))
                        throw new SecureCredentialStoreException("DPAPI credential file has an invalid header.");
                    return DpapiUnprotect(payload[header.Length..]);
                case "keychain":
                    return await ReadSecurityAsync(key, cancellationToken);
                case "secret-service":
                    return await ReadSecretToolAsync(key, cancellationToken);
                case "linux-keyfile":
                    if (!_allowHeadless) throw new SecureCredentialStoreException("Linux headless key-file storage requires security.allowHeadlessKeyFile=true.");
                    return await ReadEncryptedAsync(accountId, name, cancellationToken);
                default: throw new SecureCredentialStoreException($"Unsupported credential store '{_mode}'.");
            }
        }
        finally { _gate.Release(); }
    }

    public async Task DeleteAsync(string accountId, string name, CancellationToken cancellationToken = default)
        => await DeleteBytesAsync(accountId, name, cancellationToken);

    public async Task DeleteBytesAsync(string accountId, string name, CancellationToken cancellationToken = default)
    {
        ValidateKey(accountId, name);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var key = $"{Service}:{accountId}:{name}";
            switch (_mode)
            {
                case "dpapi": File.Delete(ProtectedPath(accountId, name)); break;
                case "keychain": await RunSecurityAsync("delete-generic-password", key, [], cancellationToken, allowMissing: true); break;
                case "secret-service": await RunSecretToolAsync("clear", key, [], cancellationToken, allowMissing: true); break;
                case "linux-keyfile": File.Delete(EncryptedPath(accountId, name)); break;
                default: throw new SecureCredentialStoreException($"Unsupported credential store '{_mode}'.");
            }
        }
        finally { _gate.Release(); }
    }

    private async Task WriteEncryptedAsync(string accountId, string name, byte[] value, CancellationToken ct)
    {
        var key = await GetOrCreateKeyAsync(ct);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[value.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, value, cipher, tag, Encoding.UTF8.GetBytes($"{accountId}:{name}"));
        var header = Encoding.ASCII.GetBytes("QQBK1");
        var payload = new byte[header.Length + 12 + cipher.Length + 16];
        header.CopyTo(payload, 0);
        nonce.CopyTo(payload, header.Length);
        cipher.CopyTo(payload, header.Length + 12);
        tag.CopyTo(payload, header.Length + 12 + cipher.Length);
        await WriteAtomicAsync(EncryptedPath(accountId, name), payload, ct);
    }

    private async Task<byte[]?> ReadEncryptedAsync(string accountId, string name, CancellationToken ct)
    {
        var path = EncryptedPath(accountId, name);
        if (!File.Exists(path)) return null;
        if (!OperatingSystem.IsWindows())
        {
            UnixValidateUserFile(path);
            if (new FileInfo(path).LinkTarget is not null) throw new SecureCredentialStoreException("Encrypted credential files cannot be symbolic links.");
        }
        var payload = await File.ReadAllBytesAsync(path, ct);
        var header = Encoding.ASCII.GetBytes("QQBK1");
        if (payload.Length < header.Length + 28 || !payload.AsSpan(0, header.Length).SequenceEqual(header))
            throw new SecureCredentialStoreException("Encrypted credential file has an invalid header.");
        var plain = new byte[payload.Length - header.Length - 28];
        var tag = payload.AsSpan(payload.Length - 16).ToArray();
        using var aes = new AesGcm(await GetOrCreateKeyAsync(ct), 16);
        aes.Decrypt(payload.AsSpan(header.Length, 12), payload.AsSpan(header.Length + 12, plain.Length), tag, plain, Encoding.UTF8.GetBytes($"{accountId}:{name}"));
        return plain;
    }

    private async Task<byte[]> GetOrCreateKeyAsync(CancellationToken ct)
    {
        var keyPath = Path.Combine(_root, "credential.key");
        if (!File.Exists(keyPath))
        {
            var created = RandomNumberGenerator.GetBytes(32);
            await WriteAtomicAsync(keyPath, created, ct);
        }
        UnixValidateUserFile(keyPath);
        var bytes = await File.ReadAllBytesAsync(keyPath, ct);
        if (bytes.Length != 32) throw new SecureCredentialStoreException("Credential encryption key is invalid.");
        return bytes;
    }

    private async Task WriteProtectedFileAsync(string accountId, string name, byte[] value, CancellationToken ct)
    {
        var path = ProtectedPath(accountId, name);
        var header = Encoding.ASCII.GetBytes("QQBD1");
        await WriteAtomicAsync(path, [.. header, .. value], ct);
    }

    private string ProtectedPath(string accountId, string name)
    {
        var path = Path.Combine(_root, "dpapi", Hash(accountId), Hash(name) + ".bin");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        UnixSecureDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    private string EncryptedPath(string accountId, string name)
    {
        var path = Path.Combine(_root, "linux-keyfile", Hash(accountId), Hash(name) + ".bin");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        UnixSecureDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    private async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken ct)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temp, PrivateFileOptions(FileOptions.WriteThrough)))
            {
                await stream.WriteAsync(bytes, ct);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, true);
            UnixValidateUserFile(path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private async Task RunSecurityAsync(string command, string key, byte[] value, CancellationToken ct, bool allowMissing = false)
    {
        var start = new System.Diagnostics.ProcessStartInfo("security")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        if (command == "add-generic-password")
        {
            start.ArgumentList.Add("-i"); start.ArgumentList.Add(key);
            start.ArgumentList.Add("-s"); start.ArgumentList.Add(Service);
            start.ArgumentList.Add("-a"); start.ArgumentList.Add(key);
            start.ArgumentList.Add("-w");
        }
        else if (command == "delete-generic-password")
        {
            start.ArgumentList.Add("-s"); start.ArgumentList.Add(Service);
            start.ArgumentList.Add("-a"); start.ArgumentList.Add(key);
        }
        else throw new InvalidOperationException(command);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new SecureCredentialStoreException("Could not start security.");
        var stderr = process.StandardError.ReadToEndAsync(ct);
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        if (command == "add-generic-password")
        {
            await process.StandardInput.BaseStream.WriteAsync(value, ct);
            await process.StandardInput.FlushAsync(ct);
        }
        process.StandardInput.Close();
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0 && !(allowMissing && process.ExitCode == 44))
            throw new SecureCredentialStoreException($"macOS Keychain command failed (exit {process.ExitCode}): {await stderr}");
    }

    private async Task<byte[]?> ReadSecurityAsync(string key, CancellationToken ct)
    {
        var start = new System.Diagnostics.ProcessStartInfo("security") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("find-generic-password"); start.ArgumentList.Add("-s"); start.ArgumentList.Add(Service);
        start.ArgumentList.Add("-a"); start.ArgumentList.Add(key); start.ArgumentList.Add("-w");
        using var process = System.Diagnostics.Process.Start(start) ?? throw new SecureCredentialStoreException("Could not start security.");
        using var buffer = new MemoryStream();
        var output = process.StandardOutput.BaseStream.CopyToAsync(buffer, ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        if (process.ExitCode == 44) return null;
        if (process.ExitCode != 0) throw new SecureCredentialStoreException($"macOS Keychain read failed: {await error}");
        await output;
        var bytes = buffer.ToArray();
        return bytes;
    }

    private Task RunSecretToolAsync(string command, string key, byte[] value, CancellationToken ct, bool allowMissing = false)
    {
        var start = new System.Diagnostics.ProcessStartInfo("secret-tool") { RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(command);
        if (command == "store") { start.ArgumentList.Add("--label=QQBot credential"); }
        start.ArgumentList.Add("account");
        start.ArgumentList.Add(key);
        return RunProcessAsync(start, value, ct, allowMissing);
    }

    private async Task<byte[]?> ReadSecretToolAsync(string key, CancellationToken ct)
    {
        var start = new System.Diagnostics.ProcessStartInfo("secret-tool") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("lookup"); start.ArgumentList.Add("account"); start.ArgumentList.Add(key);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new SecureCredentialStoreException("secret-tool is unavailable.");
        using var buffer = new MemoryStream();
        var output = process.StandardOutput.BaseStream.CopyToAsync(buffer, ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0)
        {
            var errorText = await error;
            if (errorText.Contains("not found", StringComparison.OrdinalIgnoreCase) || errorText.Contains("no matching", StringComparison.OrdinalIgnoreCase)) return null;
            throw new SecureCredentialStoreException($"Secret Service lookup failed (exit {process.ExitCode}): {errorText}");
        }
        await output; return buffer.ToArray();
    }

    private static async Task RunProcessAsync(System.Diagnostics.ProcessStartInfo start, byte[] input, CancellationToken ct, bool allowMissing)
    {
        using var process = System.Diagnostics.Process.Start(start) ?? throw new SecureCredentialStoreException("Could not start secret-tool.");
        var error = process.StandardError.ReadToEndAsync(ct);
        if (input.Length > 0) await process.StandardInput.BaseStream.WriteAsync(input, ct);
        process.StandardInput.Close();
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0 && !(allowMissing && process.ExitCode == 1))
            throw new SecureCredentialStoreException($"Secret Service command failed: {await error}");
    }

    private static void ValidateKey(string accountId, string name)
    {
        if (string.IsNullOrWhiteSpace(accountId) || accountId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_' and not '.' and not ':'))
            throw new SecureCredentialStoreException("Invalid account id.");
        if (string.IsNullOrWhiteSpace(name) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_' and not '.'))
            throw new SecureCredentialStoreException("Invalid credential name.");
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, out DataBlob output);
    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, out DataBlob output);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    private static byte[] DpapiProtect(byte[] plain)
    {
        var input = new DataBlob { Size = plain.Length, Data = Marshal.AllocHGlobal(plain.Length) };
        Marshal.Copy(plain, 0, input.Data, plain.Length);
        try
        {
            if (!CryptProtectData(ref input, "QQBot credential", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var output))
                throw new SecureCredentialStoreException("DPAPI protection failed.", Marshal.GetExceptionForHR(Marshal.GetHRForLastWin32Error()));
            var result = new byte[output.Size]; Marshal.Copy(output.Data, result, 0, result.Length); LocalFree(output.Data); return result;
        }
        finally { Marshal.FreeHGlobal(input.Data); }
    }

    private static byte[] DpapiUnprotect(byte[] cipher)
    {
        var input = new DataBlob { Size = cipher.Length, Data = Marshal.AllocHGlobal(cipher.Length) };
        Marshal.Copy(cipher, 0, input.Data, cipher.Length);
        try
        {
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var output))
                throw new SecureCredentialStoreException("DPAPI unprotection failed.", Marshal.GetExceptionForHR(Marshal.GetHRForLastWin32Error()));
            var result = new byte[output.Size]; Marshal.Copy(output.Data, result, 0, result.Length); LocalFree(output.Data); return result;
        }
        finally { Marshal.FreeHGlobal(input.Data); }
    }

    private static void UnixSecureDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        UnixValidateUserFile(path);
    }

    private static FileStreamOptions PrivateFileOptions(FileOptions options) => OperatingSystem.IsWindows()
        ? new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 4096, Options = options }
        : new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 4096, Options = options, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite };

    private static void UnixValidateUserFile(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        var mode = File.GetUnixFileMode(path);
        var allowed = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        if (Directory.Exists(path)) allowed |= UnixFileMode.UserExecute;
        if ((mode & ~allowed) != 0) throw new SecureCredentialStoreException($"Security file/directory permissions are too broad: {path}. Use chmod 600 (files) or 700 (directories).");
    }
}
