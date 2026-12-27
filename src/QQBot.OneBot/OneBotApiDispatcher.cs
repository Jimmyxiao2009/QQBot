using System.Text.Json;
using QQBot.OneBot.Api;
using QQBot.OneBot.Operations;

namespace QQBot.OneBot;

/// <summary>Validates every public OneBot 11 action before invoking the Host capability boundary.</summary>
public sealed class OneBotApiDispatcher
{
    private readonly IOneBotOperations? _operations;
    private readonly IOneBotBackgroundQueue? _backgroundQueue;

    public OneBotApiDispatcher(IOneBotOperations? operations = null, IOneBotBackgroundQueue? backgroundQueue = null)
    {
        _operations = operations;
        _backgroundQueue = backgroundQueue;
    }

    public async ValueTask<OneBotResponse> HandleAsync(OneBotRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        request.CancellationToken.ThrowIfCancellationRequested();
        var echo = request.Echo?.Clone();
        try
        {
            if (request.Action.EndsWith("_rate_limited", StringComparison.Ordinal))
                throw OneBotOperationException.Unsupported("Queued _rate_limited actions are not implemented.");
            var isAsync = request.Action.EndsWith("_async", StringComparison.Ordinal);
            var baseAction = isAsync ? request.Action[..^"_async".Length] : request.Action;
            var definition = ApiCatalog.Find(baseAction) ??
                throw new ApiValidationException(OneBotRetCodes.UnsupportedApi, $"Unknown or unsupported OneBot action '{request.Action}'.");
            var call = OneBotApiValidator.Validate(definition, request.Params);
            if (_operations is null)
                throw OneBotOperationException.Unsupported($"The Host has not implemented OneBot action '{baseAction}'.");
            if (isAsync)
            {
                if (_backgroundQueue is null)
                    throw OneBotOperationException.Unsupported($"The Host has not configured a background queue for action '{request.Action}'.");
                await _backgroundQueue.EnqueueAsync(async ct =>
                    await ExecuteValidatedAsync(baseAction, call, ct).ConfigureAwait(false), request.CancellationToken).ConfigureAwait(false);
                request.CancellationToken.ThrowIfCancellationRequested();
                return OneBotResponse.Async(echo, request.HasEcho);
            }
            var data = await ExecuteValidatedAsync(baseAction, call, request.CancellationToken).ConfigureAwait(false);
            request.CancellationToken.ThrowIfCancellationRequested();
            return baseAction == "set_restart"
                ? OneBotResponse.Async(echo, request.HasEcho)
                : OneBotResponse.Ok(data, echo, hasEcho: request.HasEcho);
        }
        catch (OperationCanceledException) when (request.CancellationToken.IsCancellationRequested || cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ApiValidationException exception)
        {
            return OneBotResponse.Fail(exception.Retcode, exception.Message, echo, request.HasEcho);
        }
        catch (OneBotOperationException exception)
        {
            return OneBotResponse.Fail(exception.Retcode, exception.Message, echo, request.HasEcho);
        }
        catch (Exception)
        {
            return OneBotResponse.Fail(OneBotRetCodes.InternalError, "The OneBot operation failed unexpectedly.", echo, request.HasEcho);
        }
    }

    private async ValueTask<JsonElement?> ExecuteValidatedAsync(string action, ValidatedApiCall call, CancellationToken ct)
    {
        var data = await InvokeAsync(action, call, ct).ConfigureAwait(false);
        if (call.Definition.ResultShape is "null" or "async:null")
        {
            if (data.HasValue)
                throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "The Host returned data for a no-data OneBot operation.");
        }
        else
        {
            if (!data.HasValue)
                throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "The Host returned no data for a data-bearing OneBot operation.");
            var expectedKind = call.Definition.ResultShape.StartsWith("array", StringComparison.Ordinal)
                ? JsonValueKind.Array : JsonValueKind.Object;
            if (data.Value.ValueKind != expectedKind)
                throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "The Host returned a JSON shape that does not match the OneBot API result.");
        }
        return data;
    }

    private async ValueTask<JsonElement?> InvokeAsync(string action, ValidatedApiCall call, CancellationToken ct)
    {
        var operations = _operations!;
        var p = call.NormalizedParams;
        OneBotSendMessageParameters send = call.SendMessage!;
        return action switch
        {
            "send_private_msg" => await operations.SendPrivateMsgAsync(send, ct).ConfigureAwait(false),
            "send_group_msg" => await operations.SendGroupMsgAsync(send, ct).ConfigureAwait(false),
            "send_msg" => await operations.SendMsgAsync(send, ct).ConfigureAwait(false),
            "delete_msg" => await operations.DeleteMsgAsync(new OneBotMessageIdParameters(I64(p, "message_id")), ct).ConfigureAwait(false),
            "get_msg" => await operations.GetMsgAsync(new OneBotMessageIdParameters(I64(p, "message_id")), ct).ConfigureAwait(false),
            "get_forward_msg" => await operations.GetForwardMsgAsync(new OneBotForwardIdParameters(S(p, "id")), ct).ConfigureAwait(false),
            "send_like" => await operations.SendLikeAsync(new OneBotLikeParameters(I64(p, "user_id"), I32(p, "times")), ct).ConfigureAwait(false),
            "set_group_kick" => await operations.SetGroupKickAsync(new OneBotGroupKickParameters(I64(p, "group_id"), I64(p, "user_id"), B(p, "reject_add_request")), ct).ConfigureAwait(false),
            "set_group_ban" => await operations.SetGroupBanAsync(new OneBotGroupBanParameters(I64(p, "group_id"), I64(p, "user_id"), I32(p, "duration")), ct).ConfigureAwait(false),
            "set_group_anonymous_ban" => await operations.SetGroupAnonymousBanAsync(new OneBotAnonymousBanParameters(
                I64(p, "group_id"), OptionalObject(p, "anonymous"), OptionalString(p, "anonymous_flag") ?? OptionalString(p, "flag"), I32(p, "duration")), ct).ConfigureAwait(false),
            "set_group_whole_ban" => await operations.SetGroupWholeBanAsync(new OneBotGroupToggleParameters(I64(p, "group_id"), B(p, "enable")), ct).ConfigureAwait(false),
            "set_group_admin" => await operations.SetGroupAdminAsync(new OneBotGroupAdminParameters(I64(p, "group_id"), I64(p, "user_id"), B(p, "enable")), ct).ConfigureAwait(false),
            "set_group_anonymous" => await operations.SetGroupAnonymousAsync(new OneBotGroupToggleParameters(I64(p, "group_id"), B(p, "enable")), ct).ConfigureAwait(false),
            "set_group_card" => await operations.SetGroupCardAsync(new OneBotGroupCardParameters(I64(p, "group_id"), I64(p, "user_id"), S(p, "card")), ct).ConfigureAwait(false),
            "set_group_name" => await operations.SetGroupNameAsync(new OneBotGroupNameParameters(I64(p, "group_id"), S(p, "group_name")), ct).ConfigureAwait(false),
            "set_group_leave" => await operations.SetGroupLeaveAsync(new OneBotGroupLeaveParameters(I64(p, "group_id"), B(p, "is_dismiss")), ct).ConfigureAwait(false),
            "set_group_special_title" => await operations.SetGroupSpecialTitleAsync(new OneBotGroupSpecialTitleParameters(I64(p, "group_id"), I64(p, "user_id"), S(p, "special_title"), I32(p, "duration")), ct).ConfigureAwait(false),
            "set_friend_add_request" => await operations.SetFriendAddRequestAsync(new OneBotFriendAddRequestParameters(S(p, "flag"), B(p, "approve"), S(p, "remark")), ct).ConfigureAwait(false),
            "set_group_add_request" => await operations.SetGroupAddRequestAsync(new OneBotGroupAddRequestParameters(S(p, "flag"), S(p, "sub_type"), B(p, "approve"), S(p, "reason")), ct).ConfigureAwait(false),
            "get_login_info" => await operations.GetLoginInfoAsync(ct).ConfigureAwait(false),
            "get_stranger_info" => await operations.GetStrangerInfoAsync(new OneBotUserInfoParameters(I64(p, "user_id"), B(p, "no_cache")), ct).ConfigureAwait(false),
            "get_friend_list" => await operations.GetFriendListAsync(ct).ConfigureAwait(false),
            "get_group_info" => await operations.GetGroupInfoAsync(new OneBotGroupInfoParameters(I64(p, "group_id"), B(p, "no_cache")), ct).ConfigureAwait(false),
            "get_group_list" => await operations.GetGroupListAsync(ct).ConfigureAwait(false),
            "get_group_member_info" => await operations.GetGroupMemberInfoAsync(new OneBotGroupMemberInfoParameters(I64(p, "group_id"), I64(p, "user_id"), B(p, "no_cache")), ct).ConfigureAwait(false),
            "get_group_member_list" => await operations.GetGroupMemberListAsync(new OneBotGroupIdParameters(I64(p, "group_id")), ct).ConfigureAwait(false),
            "get_group_honor_info" => await operations.GetGroupHonorInfoAsync(new OneBotHonorInfoParameters(I64(p, "group_id"), S(p, "type")), ct).ConfigureAwait(false),
            "get_cookies" => await operations.GetCookiesAsync(new OneBotDomainParameters(S(p, "domain")), ct).ConfigureAwait(false),
            "get_csrf_token" => await operations.GetCsrfTokenAsync(ct).ConfigureAwait(false),
            "get_credentials" => await operations.GetCredentialsAsync(new OneBotDomainParameters(S(p, "domain")), ct).ConfigureAwait(false),
            "get_record" => await operations.GetRecordAsync(new OneBotRecordParameters(S(p, "file"), S(p, "out_format")), ct).ConfigureAwait(false),
            "get_image" => await operations.GetImageAsync(new OneBotMediaFileParameters(S(p, "file")), ct).ConfigureAwait(false),
            "can_send_image" => await operations.CanSendImageAsync(ct).ConfigureAwait(false),
            "can_send_record" => await operations.CanSendRecordAsync(ct).ConfigureAwait(false),
            "get_status" => await operations.GetStatusAsync(ct).ConfigureAwait(false),
            "get_version_info" => await operations.GetVersionInfoAsync(ct).ConfigureAwait(false),
            "set_restart" => await operations.SetRestartAsync(new OneBotRestartParameters(I32(p, "delay")), ct).ConfigureAwait(false),
            "clean_cache" => await operations.CleanCacheAsync(ct).ConfigureAwait(false),
            _ => throw OneBotOperationException.Unsupported($"Unsupported action '{action}'.")
        };
    }

    private static long I64(JsonElement p, string name) => p.GetProperty(name).GetInt64();
    private static int I32(JsonElement p, string name) => p.GetProperty(name).GetInt32();
    private static bool B(JsonElement p, string name) => p.GetProperty(name).GetBoolean();
    private static string S(JsonElement p, string name) => p.GetProperty(name).GetString()!;
    private static JsonElement? OptionalObject(JsonElement p, string name) => p.TryGetProperty(name, out var value) ? value.Clone() : null;
    private static string? OptionalString(JsonElement p, string name) => p.TryGetProperty(name, out var value) ? value.GetString() : null;
}
