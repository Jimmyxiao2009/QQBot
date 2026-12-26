using System.Security.Cryptography;
using QQBot.Protocol.Network;

namespace QQBot.Protocol.Tests.Network;

internal sealed class TestCrypto : IQqCrypto
{
    public byte[] Guid { get; } = Enumerable.Range(1, 16).Select(static x => (byte)x).ToArray();
    public Task EnsureInitializedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public byte[] Md5(byte[] data) => MD5.HashData(data);
    public byte[] Md5Ascii(string text) => MD5.HashData(System.Text.Encoding.ASCII.GetBytes(text));
    public byte[] TeaEncrypt(byte[] key, byte[] plain) => (byte[])plain.Clone();
    public bool TryTeaDecrypt(byte[] key, byte[] cipher, out byte[]? plain)
    {
        plain = (byte[])cipher.Clone();
        return true;
    }
    public byte[] TeaDecrypt(byte[] key, byte[] cipher) => (byte[])cipher.Clone();
    public Task<QqEcdhResult> EcdhAsync(byte[] serverPublicKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new QqEcdhResult(new byte[65], new byte[16]));
    }
    public Task<byte[]> BuildReserveAsync(ulong uin, byte[] body, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new byte[] { 0xAA });
    }
    public Task<byte[]> BuildEnergyAsync(uint uin, uint subcommand, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new byte[68]);
    }
    public byte[] RandomBytes(int count) => Enumerable.Range(0, count).Select(static x => (byte)x).ToArray();
}
