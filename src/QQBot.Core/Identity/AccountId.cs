using System.Diagnostics.CodeAnalysis;

namespace QQBot.Core.Identity;

/// <summary>A stable, configured account identifier. It is never a display name.</summary>
public sealed record AccountId
{
    public const int MaxLength = 64;

    private AccountId(string value) => Value = value;

    public string Value { get; }

    public static AccountId Create(string value)
    {
        if (!TryParse(value, out var id))
            throw new ArgumentException("Account id must be 1-64 ASCII letters, digits, dots, underscores, colons or hyphens, starting with a letter or digit.", nameof(value));
        return id;
    }

    public static bool TryParse(string? value, [NotNullWhen(true)] out AccountId? accountId)
    {
        accountId = null;
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxLength || value != value.Trim())
            return false;
        if (!IsAlphaNumeric(value[0]))
            return false;
        foreach (var character in value)
        {
            if (!IsAlphaNumeric(character) && character is not ('.' or '_' or ':' or '-'))
                return false;
        }
        accountId = new AccountId(value);
        return true;
    }

    private static bool IsAlphaNumeric(char character) =>
        character is >= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    public override string ToString() => Value;
}
