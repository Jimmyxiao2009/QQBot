namespace QQBot.Core.Storage;

/// <summary>
/// The stable, account-scoped identity supplied by the QQ protocol. Sender and
/// OneBot message content are deliberately not part of this key.
/// </summary>
public sealed record MessageIdKey(
    string AccountId,
    string ChatKind,
    string PeerId,
    long ProtocolSequence,
    long ProtocolRandom,
    long ProtocolTimestamp);

/// <summary>
/// A persisted OneBot message ID and the protocol data needed by get_msg,
/// recall and reply projection.
/// </summary>
public sealed record MessageIdRecord(
    long MessageId,
    MessageIdKey Key,
    string SenderId,
    string? Content,
    long CreatedAtUnixMilliseconds);
