namespace QQBot.Protocol.Network;

/// <summary>
/// Narrow cryptographic boundary used by the protocol. Native calls are asynchronous here so
/// their process-global RNG can be serialized without blocking a synchronization context.
/// </summary>
public interface IQqCrypto
{
    byte[] Guid { get; }
    Task EnsureInitializedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    byte[] Md5(byte[] data);
    byte[] Md5Ascii(string text);
    byte[] TeaEncrypt(byte[] key, byte[] plain);
    bool TryTeaDecrypt(byte[] key, byte[] cipher, out byte[]? plain);
    byte[] TeaDecrypt(byte[] key, byte[] cipher);
    Task<QqEcdhResult> EcdhAsync(byte[] serverPublicKey, CancellationToken cancellationToken);
    Task<byte[]> BuildReserveAsync(ulong uin, byte[] body, CancellationToken cancellationToken);
    Task<byte[]> BuildEnergyAsync(uint uin, uint subcommand, CancellationToken cancellationToken);
    byte[] RandomBytes(int count);
}

/// <summary>Result of an ECDH operation, returned through the caller-owned crypto implementation.</summary>
public sealed record QqEcdhResult(byte[] ClientPublicKey, byte[] ShareKey);
