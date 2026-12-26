namespace QQBot.Core.Identity;

/// <summary>A credential wrapper whose string representation never contains the secret.</summary>
public sealed class SecretValue
{
    private readonly string _value;

    public SecretValue(string value)
    {
        if (string.IsNullOrEmpty(value))
            throw new ArgumentException("A secret cannot be empty.", nameof(value));
        _value = value;
    }

    public string Extract() => _value;

    public override string ToString() => "[redacted]";
}
