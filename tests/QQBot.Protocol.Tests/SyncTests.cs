using QQBot.Protocol.Sync;
using QQBot.Protocol.Wire;
using Xunit;

namespace QQBot.Protocol.Tests;

public sealed class SyncTests
{
    private static byte[] Pin(bool group, bool enabled)
    {
        var buffer = new PbWriter();
        buffer.Uint(group ? 2u : 1u, 12345);
        buffer.Bytes(400, item =>
        {
            item.Uint(1, group ? 13569u : 13578u);
            item.Bytes(2, enabled ? new byte[] { 1, 2, 3, 4 } : Array.Empty<byte>());
        });
        return buffer.ToArray();
    }

    [Fact]
    public void MissingReadPositionDiffersFromExplicitZero()
    {
        Assert.Null(ConversationSync.UnreadCount(200, ulong.MaxValue));
        Assert.Equal(50, ConversationSync.UnreadCount(200, 150));
        Assert.Equal(0, ConversationSync.UnreadCount(200, 201));
        Assert.Null(ConversationSync.GroupMask(new JceWriter().ToArray()));
        var group = new JceWriter();
        group.Int(30, 0);
        Assert.Equal(0, ConversationSync.GroupMask(group.ToArray()));
    }

    [Fact]
    public void GroupRulesPreserveUnknownAndUnrelatedKeys()
    {
        var masks = new Dictionary<string, long> { ["12"] = 2, ["34"] = 0, ["56"] = 8 };
        var muted = new HashSet<string> { "f:12", "g:34", "g:56", "g:78" };
        Assert.True(ConversationSync.ApplyGroupRules(masks, new Dictionary<long, bool> { [2] = true, [0] = false }, muted));
        Assert.True(muted.SetEquals(new[] { "f:12", "g:12", "g:56", "g:78" }));
        Assert.False(ConversationSync.ApplyGroupRules(masks, new Dictionary<long, bool> { [2] = true, [0] = false }, muted));
        masks["12"] = 0;
        Assert.True(ConversationSync.ApplyGroupRules(masks, new Dictionary<long, bool> { [2] = true, [0] = false }, muted));
        Assert.DoesNotContain("g:12", muted);
    }

    [Fact]
    public void FriendAndGroupPreferenceShapesStaySeparate()
    {
        var state = new ConversationSync.Changes();
        var friend = new JceWriter();
        friend.Bytes(55, Pin(false, true));
        state.ReadFriend("12345", friend.ToArray());
        Assert.True(state.Pins["f:12345"]);
        state.Read("f:12345", false, Pin(false, false));
        Assert.False(state.Pins["f:12345"]);
        state.Read("g:12345", true, Pin(false, true));
        Assert.False(state.Pins.ContainsKey("g:12345"));
        var malformed = new JceWriter();
        malformed.Bytes(55, new byte[] { 0x80 });
        state.ReadFriend("999", malformed.ToArray());
        Assert.False(state.Pins.ContainsKey("f:999"));
    }

    [Fact]
    public void PreferenceProbeReportsChangesWithoutRawIds()
    {
        var probe = new PreferenceProbe(true, 12345);
        foreach (int mask in new[] { 1, 4, 1 })
        {
            var row = new JceWriter();
            row.Int(1, 12345);
            row.Int(30, mask);
            row.Int(31, 98765);
            probe.Begin();
            probe.Observe(true, 12345, row.ToArray());
            Assert.True(probe.Finish());
        }
        string report = probe.Report();
        Assert.Contains("JCE.30 1 → 4 → 1", report);
        Assert.DoesNotContain("12345", report);
        Assert.DoesNotContain("98765", report);
        Assert.False(probe.Finish());
    }

    [Fact]
    public void GroupDirectoryKeepsServerOrderAndPagingContext()
    {
        var directory = new PbWriter();
        directory.Bytes(2, list =>
        {
            list.Bytes(5, entry => entry.Bytes(3, file => { file.String(1, "z"); file.String(2, "Z.txt"); }));
            list.Bytes(5, entry => entry.Bytes(2, folder => { folder.String(1, "sub"); folder.String(3, "A"); folder.Uint(8, 20); }));
            list.Uint(13, 60);
            list.Bytes(14, new byte[] { 123 });
        });
        var files = GroupDirectory.Parse(directory.ToArray(), 0);
        Assert.Equal(2, files.Items.Count);
        Assert.Equal("Z.txt", files.Items[0].Name);
        Assert.False(files.Items[0].IsFolder);
        Assert.True(files.Items[1].IsFolder);
        Assert.Equal(20, files.Items[1].FileCount);
        var request = PbReader.GetBytes(GroupDirectory.Request(123, files.Items[1].FileId, files.NextIndex, files.Context), 2)!;
        Assert.Equal("sub", PbReader.GetString(request, 3));
        Assert.Equal(60u, PbReader.GetUint(request, 13));
        Assert.Equal(new byte[] { 123 }, PbReader.GetBytes(request, 14));
        Assert.Equal(0u, GroupDirectory.Parse(directory.ToArray(), 60).NextIndex);
        var stats = new PbWriter();
        stats.Bytes(4, item => { item.Uint(4, 1048576); item.Uint(5, 1024); });
        Assert.Equal("已用 1 KB / 1 MB", GroupDirectory.StorageText(stats.ToArray(), 4));
        Assert.Null(GroupDirectory.StorageText(Array.Empty<byte>(), 4));
    }

    [Fact]
    public void FriendNotificationRecognizesEveryUpstreamPrefix()
    {
        foreach (int offset in new[] { 0, 4, 15 })
        {
            var notify = new JceWriter();
            notify.Int(5, 187);
            byte[] payload = JceWriter.BuildRequestDataV3(3, "MessageSvc", "PushNotify", "req", notify.ToArray());
            var packet = new byte[payload.Length + offset];
            Array.Copy(payload, 0, packet, offset, payload.Length);
            Assert.True(ConversationSync.IsFriendNotification(packet));
        }
        Assert.False(ConversationSync.IsFriendNotification(new byte[] { 0xff }));
    }

    [Fact]
    public void WrappedPushPreservesAccountIsolationAndProbeResults()
    {
        var mod = new PbWriter();
        mod.Bytes(1, f => f.Bytes(20, info =>
        {
            info.Bytes(1, Pin(true, true));
            info.Bytes(1, Pin(false, false));
        }));
        var data = new JceWriter();
        data.Int(0, 0x27);
        data.Bytes(10, mod.ToArray());
        var push = new JceWriter();
        push.Int(0, 50000);
        push.Head(2, 9);
        push.Int(0, 1);
        push.Head(0, 10);
        push.Int(2, 528);
        push.Bytes(6, data.ToArray());
        push.Head(0, 11);
        var probe = new PreferenceProbe(true, 12345);
        byte[] wrapped = JceWriter.BuildRequestDataV3(1, "OnlinePush", "ReqPush", "req", push.ToArray());
        var changes = ConversationSync.PushPreferences(wrapped, 50000, probe);
        Assert.True(changes.Pins["g:12345"]);
        Assert.False(changes.Pins["f:12345"]);
        Assert.Contains("SNS.13569", probe.Report());
        Assert.DoesNotContain("SNS.13578", probe.Report());
        Assert.Empty(ConversationSync.PushPreferences(wrapped, 999).Pins);
    }
}
