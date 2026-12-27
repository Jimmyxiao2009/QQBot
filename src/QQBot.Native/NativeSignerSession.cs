using System.Security.Cryptography;
using System.Text;

namespace QQBot.Native;

/// <summary>
/// Explicit host persistence boundary. Implementations own atomic replacement,
/// permissions and storage location; the native library never accesses files.
/// </summary>
public interface IDeviceMaterialStore
{
    Task<byte[]?> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(ReadOnlyMemory<byte> guid, CancellationToken cancellationToken = default);
}

/// <summary>
/// Owns opaque native signer state. Both wall-clock access and GUID persistence
/// are injected, so this session has no UWP or ambient file-system dependency.
/// </summary>
public sealed class NativeSignerSession : IDisposable
{
    private readonly IDeviceMaterialStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly object _stateLock = new();
    private readonly byte[] _state = new byte[256];
    private byte[]? _guid;
    private DateTimeOffset _lastRefresh = DateTimeOffset.MinValue;
    private bool _disposed;

    public NativeSignerSession(IDeviceMaterialStore store, TimeProvider? timeProvider = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public byte[] Guid => _guid ?? throw new InvalidOperationException("Signer session is not initialized.");
    public string? Imei { get; private set; }

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_guid is not null)
            return;
        await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_guid is not null)
                return;
            byte[]? stored = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (stored is not null && stored.Length != 16)
                throw new InvalidDataException("Stored device GUID must contain exactly 16 bytes; refusing to overwrite it.");
            byte[] guid = stored ?? CreateGuid();
            if (stored is null)
                await _store.SaveAsync(guid, cancellationToken).ConfigureAwait(false);
            _guid = guid;
            Imei = ComputeImei(guid);
            RefreshMaterialIfDue();
        }
        finally
        {
            _initGate.Release();
        }
    }

    public byte[] BuildEnergy(uint uin, uint subcmd = 9)
    {
        EnsureInitialized();
        return NativeCryptoInterop.EnergySubcmd(CurrentSeconds(), uin, Guid, subcmd);
    }

    public byte[] BuildReserve(ulong uin, byte[]? body)
    {
        EnsureInitialized();
        lock (_stateLock)
        {
            RefreshMaterialIfDue();
            byte[] source = body ?? [];
            byte[] output = new byte[1024];
            byte[] seed = RandomNumberGenerator.GetBytes(4);
            uint randomSeed = Seed(seed, 0);
            uint maskSeed = Seed(seed, 2);
            int ok = NativeExports.BuildReserve(_state, uin, source, (uint)source.Length,
                randomSeed, CurrentSeconds(), maskSeed, output, (uint)output.Length, out uint written);
            if (ok == 0 || written == 0 || written > output.Length)
                throw new InvalidOperationException("qqwp_build_reserve failed.");
            return output[..(int)written];
        }
    }

    private void EnsureInitialized()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_guid is null)
            throw new InvalidOperationException("Call EnsureInitializedAsync before using the signer session.");
    }

    private void RefreshMaterialIfDue()
    {
        lock (_stateLock)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            if (_lastRefresh != DateTimeOffset.MinValue && now - _lastRefresh < TimeSpan.FromMinutes(55))
                return;
            _ = NativeLoader.EnsureLoaded();
            if (NativeExports.SignerPrepare(_state, Guid, CurrentSeconds(), RandomNumberGenerator.GetBytes(5)) == 0)
                throw new InvalidOperationException("qqwp_signer_prepare failed.");
            _lastRefresh = now;
        }
    }

    private uint CurrentSeconds()
    {
        long seconds = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
        return seconds < 0 || seconds > uint.MaxValue
            ? throw new InvalidOperationException("Current UTC time is outside the native uint32 ABI.")
            : (uint)seconds;
    }

    private static byte[] CreateGuid()
    {
        byte[] guid = RandomNumberGenerator.GetBytes(16);
        guid[6] = (byte)((guid[6] & 0x0F) | 0x40);
        guid[8] = (byte)((guid[8] & 0x3F) | 0x80);
        return guid;
    }

    private static uint Seed(byte[] seed, int offset)
        => (uint)(((seed[offset] << 8) | seed[offset + 1]) % 1000) * 1000;

    private static string ComputeImei(byte[] guid)
    {
        char[] chars = new char[15];
        int sum = 0;
        for (int i = 0; i < 14; i++)
        {
            int digit = guid[i] % 10;
            chars[i] = (char)('0' + digit);
            int value = (i & 1) != 0 ? digit * 2 : digit;
            sum += value > 9 ? value - 9 : value;
        }
        chars[14] = (char)('0' + (10 - sum % 10) % 10);
        return new string(chars);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _initGate.Dispose();
        CryptographicOperations.ZeroMemory(_state);
    }
}
