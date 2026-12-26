using System.Security.Cryptography;
using QQBot.Native;

namespace QQBot.Protocol.Network;

/// <summary>
/// Native adapter. A process-wide semaphore intentionally serializes ECDH and signer calls:
/// the vendored ECDH C entry point has process-global RNG state, and per-session locks do not
/// protect different accounts. This is a conservative serialization, not a claim that every
/// native routine needs it.
/// </summary>
public sealed class NativeQqCrypto : IQqCrypto
{
    private static readonly SemaphoreSlim NativeCallGate = new(1, 1);
    private readonly NativeSignerSession _signer;

    public NativeQqCrypto(NativeSignerSession signer)
        => _signer = signer ?? throw new ArgumentNullException(nameof(signer));

    public byte[] Guid => (byte[])_signer.Guid.Clone();
    public async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        await NativeCallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _signer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            NativeCallGate.Release();
        }
    }
    public byte[] Md5(byte[] data) => NativeCryptoInterop.Md5(data);
    public byte[] Md5Ascii(string text) => NativeCryptoInterop.Md5Ascii(text);
    public byte[] TeaEncrypt(byte[] key, byte[] plain) => NativeCryptoInterop.TeaEncrypt(key, plain);
    public bool TryTeaDecrypt(byte[] key, byte[] cipher, out byte[]? plain)
        => NativeCryptoInterop.TryTeaDecrypt(key, cipher, out plain);
    public byte[] TeaDecrypt(byte[] key, byte[] cipher) => NativeCryptoInterop.TeaDecrypt(key, cipher);
    public byte[] RandomBytes(int count) => RandomNumberGenerator.GetBytes(count);

    public async Task<QqEcdhResult> EcdhAsync(byte[] serverPublicKey, CancellationToken cancellationToken)
    {
        await NativeCallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            NativeCryptoInterop.Ecdh(serverPublicKey, out byte[] clientPublicKey, out byte[] shareKey);
            return new QqEcdhResult(clientPublicKey, shareKey);
        }
        finally
        {
            NativeCallGate.Release();
        }
    }

    public async Task<byte[]> BuildReserveAsync(ulong uin, byte[] body, CancellationToken cancellationToken)
    {
        await NativeCallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _signer.BuildReserve(uin, body);
        }
        finally
        {
            NativeCallGate.Release();
        }
    }

    public async Task<byte[]> BuildEnergyAsync(uint uin, uint subcommand, CancellationToken cancellationToken)
    {
        await NativeCallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _signer.BuildEnergy(uin, subcommand);
        }
        finally
        {
            NativeCallGate.Release();
        }
    }
}
