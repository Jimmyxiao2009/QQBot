using QQBot.Core.Identity;

namespace QQBot.Core.Models;

public sealed record MessagePage(AccountId AccountId, ChatId ChatId)
{
    private IReadOnlyList<ChatMessage> _messages = Array.Empty<ChatMessage>();

    public AccountId AccountId { get; } = AccountId;
    public ChatId ChatId { get; } = ChatId;

    public IReadOnlyList<ChatMessage> Messages
    {
        get => _messages;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Any(message => message is null))
                throw new ArgumentException("Message pages cannot contain null entries.", nameof(value));
            if (value.Any(message => message.AccountId != AccountId || message.ChatId != ChatId))
                throw new ArgumentException("Every message must belong to the page account and chat.", nameof(value));
            _messages = Array.AsReadOnly(value.ToArray());
        }
    }

    public string? NextCursor { get; init; }
}
