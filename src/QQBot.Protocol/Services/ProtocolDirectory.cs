using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Protocol.Network;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Services;

/// <summary>
/// Stateless QQ classic-QQ directory commands. Requests and response fields are ported
/// from .upstream/QQWP RealQQService; this class never connects, logs in or caches state.
/// Callers own pagination limits and must surface incomplete/unsupported results honestly.
/// </summary>
public static class ProtocolDirectory
{
    public sealed record ProtocolFriendPage(
        IReadOnlyList<FriendContact> Items, int NextStart, int TotalCount,
        IReadOnlyDictionary<int, string> Categories);

    public sealed record ProtocolGroupListEntry(GroupInfo Info, ulong InternalUin, string Memo);

    public sealed record ProtocolGroupPage(IReadOnlyList<ProtocolGroupListEntry> Items, byte[] NextCookie);

    public sealed record ProtocolGroupDetail(GroupInfo Info, ulong InternalUin, string Memo);

    private const string FriendServant = "mqq.IMService.FriendListServiceServantObj";
    private const string ProfileServant = "KQQ.ProfileService.ProfileServantObj";

    public static async Task<ProtocolFriendPage> GetFriendPageAsync(
        ISsoTransport transport, AccountId account, int start = 0, bool extended = false,
        CancellationToken cancellationToken = default)
    {
        EnsureReady(transport);
        if (start < 0) throw new ArgumentOutOfRangeException(nameof(start));

        // Upstream FriendPageAsync: RealQQService.PreferenceProbe.cs:10-54.
        var body = new JceWriter();
        body.Int(0, 3);
        body.Int(1, start > 0 ? 1 : 0);
        body.Int(2, (long)transport.Uin);
        body.Int(3, start);
        body.Int(4, 100);
        body.Int(5, 0);
        body.Int(6, 1);
        body.Int(7, 0);
        body.Int(8, 127);
        body.Int(9, 0);
        body.Int(10, 1);
        body.Int(11, 27);
        body.Head(12, 9);
        body.Int(0, 0);
        for (byte tag = 13; tag <= 15; tag++) body.Int(tag, 0);
        var flags = new PbWriter();
        flags.Uint(1, 1002);
        flags.Uint(91001, 1);
        flags.Uint(101001, 1);
        flags.Uint(151001, 1);
        flags.Uint(181001, 1);
        body.Bytes(16, flags.ToArray());
        body.Bytes(17, []);
        body.Head(18, 9);
        body.Int(0, extended ? 8 : 5);
        body.Int(0, 13578);
        body.Int(0, 13579);
        for (int tag = 13580; tag <= 13582; tag++) body.Int(0, tag);
        if (extended)
            foreach (int tag in new[] { 13573, 13572, 13568 }) body.Int(0, tag);

        byte[] payload = await SendJceAsync(transport, FriendServant, "GetFriendListReq", "FL",
            "friendlist.getFriendGroupList", body, "FLRESP", 3, cancellationToken).ConfigureAwait(false);

        // Upstream parsing: RealQQService.cs:974-1017.
        JceReader.Find(payload, 5, out JceField totalField);
        int total = totalField.IsInt ? checked((int)totalField.IntValue) : 0;
        var categories = new Dictionary<int, string>();
        if (JceReader.Find(payload, 14, out JceField categoryList) && categoryList.Type == 9)
        {
            var reader = new JceReader(categoryList.BytesValue);
            for (int index = 0; index < categoryList.Count; index++)
            {
                if (!reader.Next(out JceField item) || item.Type != 10)
                    throw new InvalidDataException("Malformed friend category list.");
                if (JceReader.Find(item.BytesValue, 0, out JceField id) &&
                    JceReader.Find(item.BytesValue, 1, out JceField name))
                    categories[checked((int)id.IntValue)] = name.AsString();
            }
        }

        var items = new List<FriendContact>();
        int count = 0;
        if (JceReader.Find(payload, 7, out JceField list) && list.Type == 9)
        {
            count = list.Count;
            var reader = new JceReader(list.BytesValue);
            for (int index = 0; index < list.Count; index++)
            {
                if (!reader.Next(out JceField item) || item.Type != 10)
                    throw new InvalidDataException("Malformed friend list.");
                byte[] itemData = item.BytesValue ?? throw new InvalidDataException("Friend list entry has no body.");
                if (!JceReader.Find(itemData, 0, out JceField uinField) || !uinField.IsInt ||
                    uinField.IntValue <= 0 || uinField.IntValue > uint.MaxValue)
                    throw new InvalidDataException("Friend list entry has no valid QQ number.");
                string uin = uinField.IntValue.ToString(CultureInfo.InvariantCulture);
                string remark = Text(itemData, 3);
                string nickname = Text(itemData, 14);
                int categoryId = JceReader.Find(itemData, 1, out JceField categoryField)
                    ? checked((int)categoryField.IntValue) : 0;
                if (!categories.TryGetValue(categoryId, out string? category) || string.IsNullOrEmpty(category))
                    category = "我的好友";
                items.Add(new FriendContact(account, uin, string.IsNullOrEmpty(nickname) ? uin : nickname)
                {
                    Remark = remark == nickname ? string.Empty : remark,
                    Category = category
                });
            }
        }

        // An empty page before the advertised total is a partial/failed read, not an empty directory.
        if (count == 0 && start < total)
            throw new InvalidDataException("QQ returned an empty friend page before the advertised total.");
        int next = checked(start + count);
        return new ProtocolFriendPage(items, next < total ? next : total, total, categories);
    }

    public static async Task<IReadOnlyList<FriendContact>> GetFriendsAsync(
        ISsoTransport transport, AccountId account, CancellationToken cancellationToken = default)
    {
        var all = new List<FriendContact>();
        int start = 0;
        int total = 0;
        // Upstream read-only pagination uses at most 40 friend pages (PreferenceProbe.cs:96-123).
        for (int page = 0; page < 40; page++)
        {
            ProtocolFriendPage result = await GetFriendPageAsync(transport, account, start, false,
                cancellationToken).ConfigureAwait(false);
            total = result.TotalCount;
            all.AddRange(result.Items);
            if (result.Items.Count == 0 || result.NextStart <= start) break;
            start = result.NextStart;
            if (start >= result.TotalCount) break;
        }
        if (start < total)
            throw new ProtocolCapabilityException(QQBotProtocolCapability.Friends,
                "QQ friend pagination exceeded the upstream page limit; refresh the directory.");
        return all;
    }

    public static async Task<ProtocolGroupPage> GetGroupPageAsync(
        ISsoTransport transport, AccountId account, byte[]? cookie = null,
        CancellationToken cancellationToken = default)
    {
        EnsureReady(transport);
        // Upstream TroopPageAsync: RealQQService.PreferenceProbe.cs:56-85.
        var body = new JceWriter();
        body.Int(0, (long)transport.Uin);
        body.Int(1, 1);
        body.Bytes(2, cookie ?? []);
        body.Head(3, 9);
        body.Int(0, 0);
        body.Int(4, 1);
        body.Int(5, 7);
        body.Int(6, 0);
        body.Int(7, 1);
        body.Int(8, 1);
        byte[] payload = await SendJceAsync(transport, FriendServant, "GetTroopListReqV2Simplify",
            "GetTroopListReqV2Simplify", "friendlist.GetTroopListReqV2", body,
            "GetTroopListRespV2", 0, cancellationToken, fallbackToFirstPayload: true).ConfigureAwait(false);

        // Upstream parsing: RealQQService.cs:1072-1108.
        byte[] nextCookie = JceReader.Find(payload, 4, out JceField cookieField) && cookieField.Type == 13
            ? cookieField.BytesValue ?? [] : [];
        var items = new List<ProtocolGroupListEntry>();
        if (!JceReader.Find(payload, 5, out JceField list) || list.Type != 9)
            throw new InvalidDataException("QQ troop response has no troop list.");
        if (list.Count == 0 && nextCookie.Length != 0)
            throw new InvalidDataException("QQ returned an empty troop page with a continuation cookie.");
        if (list.Type == 9)
        {
            var reader = new JceReader(list.BytesValue);
            for (int index = 0; index < list.Count; index++)
            {
                if (!reader.Next(out JceField item) || item.Type != 10)
                    throw new InvalidDataException("Malformed troop list.");
                byte[] itemData = item.BytesValue ?? throw new InvalidDataException("Troop list entry has no body.");
                if (!JceReader.Find(itemData, 1, out JceField codeField) || !codeField.IsInt ||
                    codeField.IntValue <= 0)
                    throw new InvalidDataException("Troop list entry has no valid group code.");
                string code = codeField.IntValue.ToString(CultureInfo.InvariantCulture);
                ulong groupUin = Integer(itemData, 0);
                ulong owner = Integer(itemData, 23);
                string name = Text(itemData, 4);
                GroupInfo info = new(account, code, string.IsNullOrEmpty(name) ? code : name)
                {
                    OwnerUin = owner.ToString(CultureInfo.InvariantCulture),
                    MemberCount = checked((int)Integer(itemData, 19)),
                    MaxMemberCount = checked((int)Integer(itemData, 29)),
                    MyRole = owner == transport.Uin ? GroupRole.Owner : GroupRole.Member
                };
                items.Add(new ProtocolGroupListEntry(info, groupUin, Text(itemData, 5)));
            }
        }
        return new ProtocolGroupPage(items, nextCookie);
    }

    public static async Task<IReadOnlyList<GroupInfo>> GetGroupsAsync(
        ISsoTransport transport, AccountId account, CancellationToken cancellationToken = default)
    {
        var all = new List<GroupInfo>();
        byte[] cookie = [];
        // Upstream caps troop pagination at 10 pages (RealQQService.cs:1066-1109).
        for (int page = 0; page < 10; page++)
        {
            ProtocolGroupPage result = await GetGroupPageAsync(transport, account, cookie,
                cancellationToken).ConfigureAwait(false);
            foreach (ProtocolGroupListEntry entry in result.Items) all.Add(entry.Info);
            if (result.Items.Count == 0 || result.NextCookie.Length == 0) return all;
            if (result.NextCookie.AsSpan().SequenceEqual(cookie))
                throw new InvalidDataException("QQ repeated a troop pagination cookie.");
            cookie = result.NextCookie;
        }
        throw new ProtocolCapabilityException(QQBotProtocolCapability.Groups,
            "QQ troop pagination exceeded the upstream 10-page limit; the directory is incomplete.");
    }

    public static async Task<ProtocolGroupDetail?> GetGroupDetailAsync(
        ISsoTransport transport, AccountId account, string groupUin,
        CancellationToken cancellationToken = default)
    {
        EnsureReady(transport);
        ulong code = RequiredNumber(groupUin, nameof(groupUin), uint.MaxValue);
        // Upstream FetchGroupDetailAsync: RealQQService.cs:1162-1246.
        var request = new PbWriter();
        request.Uint(1, 16);
        request.Bytes(2, detailRequest =>
        {
            detailRequest.Uint(1, code);
            detailRequest.Bytes(2, mask =>
            {
                mask.Uint(1, 0);
                mask.Uint(5, 0);
                mask.Uint(6, 0);
                mask.Bytes(15, []);
                mask.Bytes(16, []);
                mask.Bytes(17, []);
                mask.Uint(21, 0);
                mask.Uint(22, 0);
                mask.Uint(23, 0);
                mask.Uint(45, 0);
                mask.Uint(53, 0);
            });
        });
        request.Uint(3, 0);
        byte[] response = await SendOidbAsync(transport, 0x88d, 0, request.ToArray(),
            cancellationToken).ConfigureAwait(false);
        var reader = new PbReader(response);
        while (reader.Next(out PbField field))
        {
            if (field.Tag != 1 || field.WireType != 2 || PbReader.GetUint(field.BytesValue, 1) != code)
                continue;
            if (PbReader.GetUint(field.BytesValue, 2) != 0)
                throw new InvalidOperationException("QQ did not return the requested group detail.");
            byte[]? detailBody = PbReader.GetBytes(field.BytesValue, 3)
                ?? throw new InvalidDataException("QQ group detail has no info body.");
            ulong owner = PbReader.GetUint(detailBody, 1);
            string name = PbReader.GetString(detailBody, 15);
            string memo = PbReader.GetString(detailBody, 16);
            if (string.IsNullOrEmpty(memo)) memo = PbReader.GetString(detailBody, 17);
            GroupInfo info = new(account, groupUin, string.IsNullOrEmpty(name) ? groupUin : name)
            {
                OwnerUin = owner.ToString(CultureInfo.InvariantCulture),
                MemberCount = checked((int)PbReader.GetUint(detailBody, 6)),
                MaxMemberCount = checked((int)PbReader.GetUint(detailBody, 5)),
                MyRole = owner == transport.Uin ? GroupRole.Owner : GroupRole.Member,
                IsMuteAll = PbReader.GetUint(detailBody, 45) > (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };
            return new ProtocolGroupDetail(info, PbReader.GetUint(detailBody, 21), memo);
        }
        return null;
    }

    public static async Task<GroupInfo?> GetGroupAsync(
        ISsoTransport transport, AccountId account, string groupUin,
        CancellationToken cancellationToken = default)
        => (await GetGroupDetailAsync(transport, account, groupUin, cancellationToken).ConfigureAwait(false))?.Info;

    /// <summary>
    /// groupCode is the directory key (group code); groupUin is the internal number returned by detail.
    /// When omitted, the code is resolved by reading the upstream troop directory; it is never guessed.
    /// </summary>
    public static async Task<IReadOnlyList<GroupMember>> GetGroupMembersAsync(
        ISsoTransport transport, AccountId account, string groupUin, string? groupCode = null,
        CancellationToken cancellationToken = default)
    {
        EnsureReady(transport);
        ulong internalUin = RequiredNumber(groupUin, nameof(groupUin), ulong.MaxValue);
        ulong code = groupCode is null ? 0 : RequiredNumber(groupCode, nameof(groupCode), uint.MaxValue);
        ulong owner = 0;
        if (code == 0)
        {
            byte[] cookie = [];
            for (int page = 0; page < 10 && code == 0; page++)
            {
                ProtocolGroupPage groups = await GetGroupPageAsync(transport, account, cookie,
                    cancellationToken).ConfigureAwait(false);
                foreach (ProtocolGroupListEntry entry in groups.Items)
                {
                    if (entry.InternalUin != internalUin) continue;
                    code = RequiredNumber(entry.Info.GroupUin, nameof(groupCode), uint.MaxValue);
                    break;
                }
                if (groups.Items.Count == 0 || groups.NextCookie.Length == 0) break;
                cookie = groups.NextCookie;
            }
            if (code == 0)
                throw new ProtocolCapabilityException(QQBotProtocolCapability.GroupMembers,
                    "The internal group number was not found in the QQ troop directory; supply its group code.");
        }
        ProtocolGroupDetail? detail = await GetGroupDetailAsync(transport, account, code.ToString(CultureInfo.InvariantCulture),
            cancellationToken).ConfigureAwait(false);
        if (detail is not null)
        {
            owner = NumberOrZero(detail.Info.OwnerUin);
            // Match upstream: detail's internal groupUin replaces the fallback, otherwise code is used.
            if (detail.InternalUin != 0) internalUin = detail.InternalUin;
        }

        var members = new List<GroupMember>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long nextUin = 0;
        bool complete = false;
        // Upstream member pagination: RealQQService.cs:1575-1640 (20-page cap).
        for (int page = 0; page < 20; page++)
        {
            var body = new JceWriter();
            body.Int(0, (long)transport.Uin);
            body.Int(1, (long)code);
            body.Int(2, nextUin);
            body.Int(3, (long)internalUin);
            body.Int(4, 2);
            body.Int(5, 0);
            body.Int(6, 0);
            body.Int(7, 0);
            byte[] payload = await SendJceAsync(transport, FriendServant, "GetTroopMemberListReq", "GTML",
                "friendlist.GetTroopMemberListReq", body, "GTMLRESP", 0, cancellationToken,
                fallbackToFirstPayload: true).ConfigureAwait(false);
            if (!JceReader.Find(payload, 3, out JceField list) || list.Type != 9)
                throw new InvalidDataException("QQ group member response has no member list.");
            if (list.Count == 0)
            {
                complete = nextUin == 0;
                break;
            }
            var reader = new JceReader(list.BytesValue);
            for (int index = 0; index < list.Count; index++)
            {
                if (!reader.Next(out JceField item) || item.Type != 10)
                    throw new InvalidDataException("Malformed group member list.");
                byte[] itemData = item.BytesValue ?? throw new InvalidDataException("Group member has no body.");
                if (!JceReader.Find(itemData, 0, out JceField uinField) || !uinField.IsInt ||
                    uinField.IntValue <= 0)
                    throw new InvalidDataException("Group member has no valid QQ number.");
                ulong memberUin = (ulong)uinField.IntValue;
                string uin = memberUin.ToString(CultureInfo.InvariantCulture);
                if (!seen.Add(uin)) continue;
                string nickname = Text(itemData, 4);
                if (string.IsNullOrEmpty(nickname)) nickname = Text(itemData, 6);
                if (string.IsNullOrEmpty(nickname)) nickname = uin;
                string card = Text(itemData, 8);
                long flags = SignedInteger(itemData, 18);
                long muteUntil = SignedInteger(itemData, 30);
                members.Add(new GroupMember(account,
                    ChatId.Group(code.ToString(CultureInfo.InvariantCulture)), uin, nickname)
                {
                    Card = card == nickname ? string.Empty : card,
                    Title = Text(itemData, 23),
                    Role = owner != 0 && memberUin == owner ? GroupRole.Owner
                        : (flags & 1) != 0 ? GroupRole.Admin : GroupRole.Member,
                    MutedUntil = muteUntil > 0 ? DateTimeOffset.FromUnixTimeSeconds(muteUntil) : null
                });
            }
            nextUin = JceReader.Find(payload, 4, out JceField nextField) && nextField.IsInt
                ? nextField.IntValue : 0;
            if (nextUin <= 0)
            {
                complete = true;
                break;
            }
        }
        if (!complete)
            throw new ProtocolCapabilityException(QQBotProtocolCapability.GroupMembers,
                "QQ group member pagination exceeded the upstream 20-page limit; the list is incomplete.");
        return members;
    }

    public static async Task SetFriendRemarkAsync(
        ISsoTransport transport, string uin, string remark, CancellationToken cancellationToken = default)
    {
        EnsureReady(transport);
        var body = new JceWriter();
        body.Int(0, checked((long)RequiredNumber(uin, nameof(uin), uint.MaxValue)));
        body.String(1, remark ?? string.Empty);
        // Upstream RealQQService.Friends.cs:92-104. Confirmation is a subsequent directory read.
        await SendJceAsync(transport, ProfileServant, "ChangeFriendName", "req",
            "ProfileService.ChangeFriendName", body, "req", 0, cancellationToken).ConfigureAwait(false);
    }

    public static async Task DeleteFriendAsync(
        ISsoTransport transport, string uin, CancellationToken cancellationToken = default)
    {
        EnsureReady(transport);
        var body = new JceWriter();
        body.Int(0, (long)transport.Uin);
        body.Int(1, checked((long)RequiredNumber(uin, nameof(uin), uint.MaxValue)));
        body.Int(2, 2);
        body.Int(3, 0);
        // Upstream RealQQService.Friends.cs:107-116.
        byte[] payload = await SendJceAsync(transport, FriendServant, "DelFriendReq", "DF",
            "friendlist.delFriend", body, "DF", 0, cancellationToken).ConfigureAwait(false);
        if (!JceReader.Find(payload, 2, out JceField result) || !result.IsInt)
            throw new InvalidDataException("QQ delete-friend response has no result code.");
        if (result.IntValue != 0)
            throw new InvalidOperationException("QQ did not confirm friend deletion (result " + result.IntValue + ").");
    }

    public static async Task SetMemberCardAsync(
        ISsoTransport transport, string groupCode, string memberUin, string card,
        CancellationToken cancellationToken = default)
    {
        EnsureReady(transport);
        var body = new JceWriter();
        body.Int(0, 0);
        body.Int(1, checked((long)RequiredNumber(groupCode, nameof(groupCode), uint.MaxValue)));
        body.Int(2, 0);
        body.Head(3, 9);
        body.Int(0, 1);
        body.Head(0, 10);
        body.Int(0, checked((long)RequiredNumber(memberUin, nameof(memberUin), uint.MaxValue)));
        body.Int(1, 31);
        body.String(2, card ?? string.Empty);
        body.Head(0, 11);
        // Upstream RealQQService.cs:2035-2057.
        await SendJceAsync(transport, FriendServant, "ModifyGroupCardReq", "MGCREQ",
            "friendlist.ModifyGroupCardReq", body, "MGCREQ", 0, cancellationToken).ConfigureAwait(false);
    }

    public static async Task SetMemberMuteAsync(
        ISsoTransport transport, string groupCode, string memberUin, TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        EnsureReady(transport);
        uint seconds = duration <= TimeSpan.Zero ? 0u
            : (uint)Math.Min(duration.TotalSeconds, 30 * 86400);
        var body = new ByteWriter();
        body.U32((uint)RequiredNumber(groupCode, nameof(groupCode), uint.MaxValue));
        body.U8(0x20);
        body.U16(1);
        body.U32((uint)RequiredNumber(memberUin, nameof(memberUin), uint.MaxValue));
        body.U32(seconds);
        // Upstream RealQQService.cs:1968-1983.
        await SendOidbAsync(transport, 0x570, 8, body.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    public static async Task SetGroupMuteAsync(
        ISsoTransport transport, string groupCode, bool mute, CancellationToken cancellationToken = default)
    {
        EnsureReady(transport);
        var body = new PbWriter();
        body.Uint(1, RequiredNumber(groupCode, nameof(groupCode), uint.MaxValue));
        body.Bytes(2, info => info.Uint(17, mute ? 268435455u : 0u));
        // Upstream RealQQService.cs:1986-1994.
        await SendOidbAsync(transport, 0x89a, 0, body.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    public static async Task KickMemberAsync(
        ISsoTransport transport, string groupCode, string memberUin, bool blockRejoin,
        CancellationToken cancellationToken = default)
    {
        EnsureReady(transport);
        var body = new PbWriter();
        body.Uint(1, RequiredNumber(groupCode, nameof(groupCode), uint.MaxValue));
        body.Bytes(2, kick =>
        {
            kick.Uint(1, 5);
            kick.Uint(2, RequiredNumber(memberUin, nameof(memberUin), uint.MaxValue));
            kick.Uint(3, blockRejoin ? 1u : 0u);
        });
        body.Bytes(5, []);
        // Upstream RealQQService.cs:2002-2017.
        await SendOidbAsync(transport, 0x8a0, 0, body.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    public static async Task SetMemberRoleAsync(
        ISsoTransport transport, string groupCode, string memberUin, GroupRole role,
        CancellationToken cancellationToken = default)
    {
        EnsureReady(transport);
        if (role == GroupRole.Owner)
            throw new ProtocolCapabilityException(QQBotProtocolCapability.GroupManagement,
                "Upstream only implements appointing/removing administrators; ownership transfer is not implemented.");
        if (role != GroupRole.Admin && role != GroupRole.Member)
            throw new ArgumentOutOfRangeException(nameof(role));
        var body = new ByteWriter();
        body.U32((uint)RequiredNumber(groupCode, nameof(groupCode), uint.MaxValue));
        body.U32((uint)RequiredNumber(memberUin, nameof(memberUin), uint.MaxValue));
        body.U8(role == GroupRole.Admin ? (byte)1 : (byte)0);
        // Upstream SetAdminAsync: RealQQService.cs:2020-2032.
        await SendOidbAsync(transport, 0x55c, 1, body.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    public static async Task LeaveGroupAsync(
        ISsoTransport transport, string groupCode, CancellationToken cancellationToken = default)
    {
        EnsureReady(transport);
        var raw = new ByteWriter();
        raw.U32((uint)transport.Uin);
        raw.U32((uint)RequiredNumber(groupCode, nameof(groupCode), uint.MaxValue));
        var body = new JceWriter();
        body.Int(0, 2);
        body.Int(1, (long)transport.Uin);
        body.Bytes(2, raw.ToArray());
        // Upstream QuitGroupAsync: RealQQService.cs:2070-2087.
        await SendJceAsync(transport, ProfileServant, "GroupMngReq", "GroupMngReq",
            "ProfileService.GroupMngReq", body, "GroupMngReq", 0, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<byte[]> SendJceAsync(
        ISsoTransport transport, string servant, string function, string key, string command,
        JceWriter body, string responseKey, int packetType, CancellationToken cancellationToken,
        bool fallbackToFirstPayload = false)
    {
        uint sequence = transport.NextSequence();
        byte[] request = JceWriter.BuildRequestDataV3(sequence, servant, function, key, body.ToArray(), packetType);
        SsoReply reply = await transport.SendRequestWithSeqAsync(sequence, command, request, 0, false,
            cancellationToken).ConfigureAwait(false);
        try
        {
            return JceReader.ExtractPayload(reply.Body, responseKey)
            ?? throw new InvalidDataException("QQ returned an empty JCE payload.");
        }
        catch (InvalidDataException) when (fallbackToFirstPayload)
        {
            return JceReader.ExtractPayload(reply.Body, null)
                ?? throw new InvalidDataException("QQ returned an empty JCE payload.");
        }
    }

    private static async Task<byte[]> SendOidbAsync(
        ISsoTransport transport, uint command, uint serviceType, byte[] body,
        CancellationToken cancellationToken)
    {
        // Upstream OidbSendAsync: RealQQService.cs:1270-1287.
        var packet = new PbWriter();
        packet.Uint(1, command);
        packet.Uint(2, serviceType);
        packet.Bytes(4, body);
        packet.String(6, "Android 9.0.1");
        string name = string.Format(CultureInfo.InvariantCulture, "OidbSvc.0x{0:x}_{1}", command, serviceType);
        SsoReply reply = await transport.SendRequestAsync(name, packet.ToArray(), 0, false,
            cancellationToken).ConfigureAwait(false);
        uint result = (uint)PbReader.GetUint(reply.Body, 3);
        if (result != 0)
        {
            string error = PbReader.GetString(reply.Body, 5);
            throw new InvalidOperationException(string.IsNullOrEmpty(error)
                ? name + " failed (" + result + ")." : error);
        }
        return PbReader.GetBytes(reply.Body, 4) ?? [];
    }

    private static void EnsureReady(ISsoTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        if (!transport.IsConnected || !transport.Authenticated)
            throw new InvalidOperationException("An authenticated, connected SSO transport is required.");
    }

    private static ulong RequiredNumber(string value, string parameter, ulong maximum)
    {
        if (string.IsNullOrEmpty(value) || value[0] == '0' ||
            !ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong number) ||
            number == 0 || number > maximum)
            throw new ArgumentException("A positive canonical decimal QQ number is required.", parameter);
        return number;
    }

    private static ulong Integer(byte[] data, byte tag)
        => JceReader.Find(data, tag, out JceField field) && field.IsInt ? (ulong)field.IntValue : 0;

    private static long SignedInteger(byte[] data, byte tag)
        => JceReader.Find(data, tag, out JceField field) && field.IsInt ? field.IntValue : 0;

    private static ulong NumberOrZero(string value)
        => ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong number) ? number : 0;

    private static string Text(byte[] data, byte tag)
        => JceReader.Find(data, tag, out JceField field) && field.IsString ? field.AsString() : string.Empty;
}
