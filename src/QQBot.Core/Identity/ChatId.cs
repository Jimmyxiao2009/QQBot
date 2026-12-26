using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace QQBot.Core.Identity;

public enum PeerKind { Private, Group }

/// <summary>Canonical peer identity: private:&lt;uin&gt; or group:&lt;groupUin&gt;.</summary>
public sealed record ChatId
{
    private ChatId(PeerKind kind, string peerId)
    {
        Kind = kind;
        PeerId = peerId;
        Value = (kind == PeerKind.Private ? "private:" : "group:") + peerId;
    }

    public PeerKind Kind { get; }
    public string PeerId { get; }
    public string Value { get; }
    public bool IsGroup => Kind == PeerKind.Group;

    public static ChatId Private(string uin) => Create(PeerKind.Private, uin);
    public static ChatId Group(string uin) => Create(PeerKind.Group, uin);

    public static ChatId Create(PeerKind kind, string peerId)
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (!TryCreate(kind, peerId, out var chatId))
            throw new ArgumentException("Peer id must be a canonical positive decimal QQ number without leading zeroes.", nameof(peerId));
        return chatId;
    }

    public static bool TryParse(string? value, [NotNullWhen(true)] out ChatId? chatId)
    {
        chatId = null;
        if (value is null)
            return false;
        if (value.StartsWith("private:", StringComparison.Ordinal))
            return TryCreate(PeerKind.Private, value["private:".Length..], out chatId);
        if (value.StartsWith("group:", StringComparison.Ordinal))
            return TryCreate(PeerKind.Group, value["group:".Length..], out chatId);
        return false;
    }

    public static ChatId Parse(string value) => TryParse(value, out var id)
        ? id
        : throw new FormatException("Chat id must have the form private:<uin> or group:<groupUin>.");

    public static bool TryCreate(PeerKind kind, string? peerId, [NotNullWhen(true)] out ChatId? chatId)
    {
        chatId = null;
        if (!Enum.IsDefined(kind) || string.IsNullOrEmpty(peerId) || peerId.Length > 20 || peerId[0] == '0')
            return false;
        foreach (var character in peerId)
        {
            if (character is < '0' or > '9')
                return false;
        }
        if (!ulong.TryParse(peerId, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number == 0)
            return false;
        chatId = new ChatId(kind, peerId);
        return true;
    }

    public override string ToString() => Value;
}
