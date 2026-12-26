using Xunit;

namespace QQBot.Native.Tests;

public sealed class NativeSignerSessionTests
{
    [NativeFact]
    public async Task SessionGeneratesPersistsAndReloadsDeviceGuid()
    {
        NativeTestSupport.RequireNative();
        var time = new MutableTimeProvider(new DateTimeOffset(2024, 12, 13, 12, 0, 0, TimeSpan.Zero));
        var store = new MemoryDeviceStore();
        using (var session = new NativeSignerSession(store, time))
        {
            await session.EnsureInitializedAsync();
            Assert.Equal(16, session.Guid.Length);
            Assert.Equal(4, (session.Guid[6] >> 4) & 0xF);
            Assert.True(session.Imei is { Length: 15 });
            Assert.Equal(1, store.SaveCount);
            byte[] first = session.BuildReserve(100000001, [0x08, 0x01]);
            Assert.True(first.Length > 68);
        }

        using var reloaded = new NativeSignerSession(store, time);
        await reloaded.EnsureInitializedAsync();
        Assert.Equal(store.Stored, reloaded.Guid);
        Assert.Equal(1, store.SaveCount);
    }

    [NativeFact]
    public async Task CorruptStoredGuidIsNotSilentlyOverwritten()
    {
        NativeTestSupport.RequireNative();
        var store = new MemoryDeviceStore { Stored = new byte[15] };
        using var session = new NativeSignerSession(store);
        await Assert.ThrowsAsync<InvalidDataException>(() => session.EnsureInitializedAsync());
        Assert.Equal(0, store.SaveCount);
    }

    [NativeFact]
    public async Task RefreshUsesInjectedClockWithoutExtraPersistence()
    {
        NativeTestSupport.RequireNative();
        var time = new MutableTimeProvider(new DateTimeOffset(2024, 12, 13, 12, 0, 0, TimeSpan.Zero));
        var store = new MemoryDeviceStore();
        using var session = new NativeSignerSession(store, time);
        await session.EnsureInitializedAsync();
        time.UtcNow += TimeSpan.FromMinutes(54);
        _ = session.BuildEnergy(100000001);
        Assert.Equal(1, store.SaveCount);
        time.UtcNow += TimeSpan.FromMinutes(2);
        Assert.True(session.BuildReserve(100000001, []).Length > 68);
        Assert.Equal(1, store.SaveCount);
    }

    private sealed class MemoryDeviceStore : IDeviceMaterialStore
    {
        public byte[]? Stored { get; set; }
        public int SaveCount { get; private set; }

        public Task<byte[]?> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(Stored?.ToArray());

        public Task SaveAsync(ReadOnlyMemory<byte> guid, CancellationToken cancellationToken = default)
        {
            Stored = guid.ToArray();
            SaveCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
