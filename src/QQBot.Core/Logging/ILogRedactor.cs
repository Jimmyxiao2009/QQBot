namespace QQBot.Core.Logging;

/// <summary>Redacts credentials, message bodies and other sensitive values before any log sink.</summary>
public interface ILogRedactor
{
    string Redact(string text);
    string RedactUrl(string url);
}
