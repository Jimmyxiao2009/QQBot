using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace QQBot.Core.Identity;

/// <summary>Persistent protocol identity. The random value is never regenerated per process.</summary>
public sealed record ProtocolMessageKey
{
    public ProtocolMessageKey(AccountId accountId, PeerKind peerKind, string peerId, long sequence, long random, long unixTimestampSeconds)
    {
        AccountId = accountId ?? throw new ArgumentNullException(nameof(accountId));
        if (!Enum.IsDefined(peerKind))
            throw new ArgumentOutOfRangeException(nameof(peerKind));
        if (!ChatId.TryCreate(peerKind, peerId, out var chatId))
            throw new ArgumentException("Peer id must be a canonical positive decimal QQ number.", nameof(peerId));
        if (sequence <= 0)
            throw new ArgumentOutOfRangeException(nameof(sequence), "Sequence must be positive.");
        if (random <= 0)
            throw new ArgumentOutOfRangeException(nameof(random), "Random must be positive.");
        if (unixTimestampSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(unixTimestampSeconds), "Unix timestamp must be positive.");
        ChatId = chatId;
        Sequence = sequence;
        Random = random;
        UnixTimestampSeconds = unixTimestampSeconds;
    }

    public AccountId AccountId { get; }
    public ChatId ChatId { get; }
    public PeerKind PeerKind => ChatId.Kind;
    public string PeerId => ChatId.PeerId;
    public long Sequence { get; }
    public long Random { get; }
    public long UnixTimestampSeconds { get; }

    /// <summary>Stable collision-resistant key shared by history and realtime projections.</summary>
    public string EventKey => Join(AccountId.Value) + Join(ChatId.Value) + Join(Sequence.ToString(CultureInfo.InvariantCulture))
        + Join(Random.ToString(CultureInfo.InvariantCulture)) + UnixTimestampSeconds.ToString(CultureInfo.InvariantCulture);

    public static bool TryParse(string value, [NotNullWhen(true)] out ProtocolMessageKey? key)
    {
        key = null;
        if (value is null)
            return false;
        var parts = new List<string>(6);
        var start = 0;
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] != ':')
                continue;
            if (index == start || !int.TryParse(value[start..index], NumberStyles.None, CultureInfo.InvariantCulture, out var length)
                || length < 0 || length > value.Length - index - 1)
                return false;
            var end = index + 1 + length;
            parts.Add(value.Substring(index + 1, length));
            index = end - 1;
            start = end;
        }
        if ((parts.Count == 5 && start != value.Length) || parts.Count is < 4 or > 5 || !AccountId.TryParse(parts[0], out var accountId)
            || !ChatId.TryParse(parts[1], out var chatId)
            || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var sequence)
            || !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var random)
            || !long.TryParse(parts.Count == 5 ? parts[4] : value[start..], NumberStyles.None, CultureInfo.InvariantCulture, out var timestamp))
            return false;
        key = new ProtocolMessageKey(accountId, chatId.Kind, chatId.PeerId, sequence, random, timestamp);
        return true;
    }

    public static ProtocolMessageKey Parse(string value) => TryParse(value, out var key)
        ? key
        : throw new FormatException("Invalid protocol message key.");

    public override string ToString() => EventKey;

    private static string Join(string value) => value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value;
}
