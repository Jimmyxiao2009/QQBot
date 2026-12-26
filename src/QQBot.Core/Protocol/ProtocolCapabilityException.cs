namespace QQBot.Core.Protocol;

/// <summary>Operations that a classic QQ protocol implementation may or may not support.</summary>
[Flags]
public enum QQBotProtocolCapability : long
{
    None = 0,
    Login = 1L << 0,
    AccountInfo = 1L << 1,
    Friends = 1L << 2,
    FriendRequests = 1L << 3,
    Groups = 1L << 4,
    GroupMembers = 1L << 5,
    GroupManagement = 1L << 6,
    History = 1L << 7,
    SendMessage = 1L << 8,
    RecallMessage = 1L << 9,
    GetMessage = 1L << 10,
    GetForwardedMessages = 1L << 11,
    MediaDownload = 1L << 12,
    MediaUpload = 1L << 13,
    MarkRead = 1L << 14,
    Poke = 1L << 15,
    GroupFiles = 1L << 16
}

/// <summary>Thrown instead of pretending an unsupported operation succeeded.</summary>
public sealed class ProtocolCapabilityException : NotSupportedException
{
    public ProtocolCapabilityException(QQBotProtocolCapability capability, string? message = null)
    {
        if (capability == QQBotProtocolCapability.None)
            throw new ArgumentOutOfRangeException(nameof(capability));
        Capability = capability;
        Message = message ?? $"The active QQ protocol does not support capability '{capability}'.";
    }

    public QQBotProtocolCapability Capability { get; }

    public override string Message { get; }
}
