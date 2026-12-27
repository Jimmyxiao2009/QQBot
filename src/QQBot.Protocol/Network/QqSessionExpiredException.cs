using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Network;

/// <summary>A server-authoritative logout/kick, not a transient socket failure.</summary>
public sealed class QqSessionExpiredException : InvalidOperationException
{
    public QqSessionExpiredException(string command, string reason)
        : base($"QQ session was terminated by the server ({command}): {reason}")
    {
        Command = command;
        Reason = reason;
    }

    public string Command { get; }
    public string Reason { get; }
}

/// <summary>Decodes only non-sensitive status text from the two upstream offline push shapes.</summary>
public static class OfflinePushParser
{
    public static bool IsOfflineCommand(string command)
        => command is "MessageSvc.PushForceOffline" or "StatSvc.ReqMSFOffline";

    public static string ExtractReason(byte[]? body)
    {
        if (body is { Length: > 0 })
        {
            byte[]? payload = null;
            try { payload = JceReader.ExtractPayload(body, null); }
            catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or
                IndexOutOfRangeException or ArgumentException or OverflowException)
            { }

            if (payload is { Length: > 0 })
            {
                try
                {
                    string title = JceReader.Find(payload, 1, out var f1) && f1.IsString ? f1.AsString() : string.Empty;
                    string tips = JceReader.Find(payload, 2, out var f2) && f2.IsString ? f2.AsString() : string.Empty;
                    string combined = string.IsNullOrWhiteSpace(title)
                        ? tips
                        : string.IsNullOrWhiteSpace(tips) ? title : title + "：" + tips;
                    if (!string.IsNullOrWhiteSpace(combined))
                        return combined.Trim();
                }
                catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or
                    IndexOutOfRangeException or ArgumentException or OverflowException)
                { }
            }

            try
            {
                string reason = PbReader.GetString(body, 2);
                if (string.IsNullOrWhiteSpace(reason)) reason = PbReader.GetString(body, 3);
                if (string.IsNullOrWhiteSpace(reason)) reason = PbReader.GetString(body, 1);
                if (!string.IsNullOrWhiteSpace(reason)) return reason.Trim();
            }
            catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or
                IndexOutOfRangeException or ArgumentException or OverflowException)
            { }
        }
        return "账号已在其他设备登录或被强制下线，请重新扫码登录";
    }
}
