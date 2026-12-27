using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QQBot.Core.Identity;
using QQBot.Core.State;
using QQBot.Protocol.Network;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Login;

public enum QrPollStatus { WaitingScan, WaitingConfirm, Confirmed, Expired, Cancelled }

/// <summary>Classic wtlogin challenge, ticket exchange and StatSvc.register implementation.</summary>
public sealed class WtLoginClient : IQrLoginFlow, IDisposable
{
    private static readonly byte[] QrFallbackKey =
    [
        0x25, 0x34, 0x3B, 0x37, 0x74, 0x3E, 0x3B, 0x32,
        0x38, 0x3C, 0x66, 0x63, 0x2E, 0x35, 0x2A, 0x36
    ];
    private static readonly string[] PskeyDomains =
    [
        "tenpay.com", "openmobile.qq.com", "docs.qq.com", "connect.qq.com",
        "qzone.qq.com", "vip.qq.com", "qun.qq.com", "game.qq.com",
        "qqweb.qq.com", "office.qq.com", "ti.qq.com", "mail.qq.com",
        "gamecenter.qq.com", "mma.qq.com"
    ];
    private static readonly byte[] Tlv542Bytes = [0x4A, 0x02, 0x60, 0x01];
    private const int MaximumHandshakeBytes = 64 * 1024;

    private readonly IQqCrypto _crypto;
    private readonly ISsoTransport _transport;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeProvider _timeProvider;
    private ushort _keyVersion;
    private byte[] _clientPubKey = [];
    private byte[] _shareKey = [];
    private byte[] _randomKey = [];
    private uint _codeSequence;
    private byte[]? _qrSig;
    private byte[] _tmpPwd = [];
    private byte[] _tmpSig = [];
    private byte[] _tgtgtKey = [];
    private byte[] _qrTicket = [];
    private byte[] _wtKey = [];
    private bool _disposed;

    public WtLoginClient(IQqCrypto crypto, ISsoTransport transport, HttpClient? http = null, TimeProvider? timeProvider = null)
    {
        _crypto = crypto ?? throw new ArgumentNullException(nameof(crypto));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _timeProvider = timeProvider ?? TimeProvider.System;
        if (http is null)
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.None
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            _ownsHttp = true;
        }
        else
        {
            _http = http;
        }
    }

    public ulong Uin { get; private set; }
    public string Nickname { get; private set; } = string.Empty;
    public byte[] WtKey => (byte[])_wtKey.Clone();
    public byte[] Skey { get; private set; } = [];
    public byte[] EncryptedA1 { get; private set; } = [];
    public byte[] A1Key { get; private set; } = [];
    public byte[] TgtKey { get; private set; } = [];
    public byte[] NoPicSig { get; private set; } = [];
    public DateTimeOffset TicketUpdatedUtc { get; private set; }
    public Dictionary<string, string> Pskeys { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool CanRefreshTickets => Uin != 0 && EncryptedA1.Length > 0 && A1Key.Length == 16;

    public SecretValue QrToken => _qrSig is { Length: > 0 }
        ? new SecretValue(Convert.ToBase64String(_qrSig))
        : throw new InvalidOperationException("No QR challenge is active.");

    public async Task PrepareHandshakeAsync(CancellationToken ct, bool preserveUin = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        await _crypto.EnsureInitializedAsync(ct).ConfigureAwait(false);
        string json = await GetHandshakeJsonAsync(ct).ConfigureAwait(false);
        ushort keyVersion;
        byte[] serverPublicKey;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("PubKeyMeta", out JsonElement meta) ||
                meta.ValueKind != JsonValueKind.Object ||
                !meta.TryGetProperty("KeyVer", out JsonElement version) ||
                !version.TryGetUInt16(out keyVersion) ||
                !meta.TryGetProperty("PubKey", out JsonElement publicKey) ||
                publicKey.ValueKind != JsonValueKind.String ||
                publicKey.GetString() is not string hex)
                throw new InvalidDataException("Invalid QQ key rotation response.");
            serverPublicKey = HexToBytes(hex);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Invalid QQ key rotation JSON.", exception);
        }
        if (serverPublicKey.Length != 65 || serverPublicKey[0] != 4)
            throw new InvalidDataException("Invalid QQ ECDH server public key.");

        QqEcdhResult ecdh = await _crypto.EcdhAsync(serverPublicKey, ct).ConfigureAwait(false);
        _keyVersion = keyVersion;
        _clientPubKey = ecdh.ClientPublicKey;
        _shareKey = ecdh.ShareKey;
        _randomKey = _crypto.RandomBytes(16);
        if (!preserveUin)
        {
            byte[] seed = _crypto.RandomBytes(2);
            _transport.Sequence = (uint)(10000 + ((seed[0] << 8) | seed[1]) % 20000);
            _codeSequence = 0;
            _qrSig = null;
            Uin = 0;
        }
    }

    private async Task<string> GetHandshakeJsonAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri("https://keyrotate.qq.com/rotate_key?cipher_suite_ver=305&uin=0", UriKind.Absolute));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("QQ key rotation endpoint returned a non-success status.", null, response.StatusCode);
        if (response.Content.Headers.ContentLength is > MaximumHandshakeBytes)
            throw new InvalidDataException("QQ key rotation response is too large.");
        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0) break;
            if (buffer.Length + read > MaximumHandshakeBytes)
                throw new InvalidDataException("QQ key rotation response is too large.");
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    public async Task<byte[]> FetchQrCodeAsync(CancellationToken ct)
    {
        byte[] payload = BuildFetchQrPayload();
        byte[] oicq = WrapQrOicq(0x31, payload);
        SsoReply reply = await _transport.SendRequestAsync("wtlogin.trans_emp", oicq, 1, false, ct).ConfigureAwait(false);
        _codeSequence++;
        DecodeQrClearReply(OpenOicq(reply.Body), out uint command, out uint status, out byte[]? sig, out byte[]? png);
        if (command != 0x31 || status != 0 || png is null || sig is null || png.Length == 0)
            throw new InvalidDataException("QQ did not return a QR image.");
        _qrSig = (byte[])sig.Clone();
        return png;
    }

    Task<byte[]> IQrLoginFlow.BeginAsync(CancellationToken cancellationToken)
        => BeginLoginAsync(cancellationToken);

    SecretValue IQrLoginFlow.Token => QrToken;

    Task<QrPollStatus> IQrLoginFlow.PollAsync(CancellationToken cancellationToken)
        => QueryQrStatusAsync(cancellationToken);

    public async Task<byte[]> BeginLoginAsync(CancellationToken ct)
    {
        await PrepareHandshakeAsync(ct).ConfigureAwait(false);
        return await FetchQrCodeAsync(ct).ConfigureAwait(false);
    }

    private byte[] BuildFetchQrPayload()
    {
        var payload = new ByteWriter();
        payload.U16(0);
        payload.U32(16);
        payload.Zeros(8);
        payload.U8(8);
        payload.U16(0);
        payload.U16(6);
        payload.Tlv(0x16, w =>
        {
            w.U32(QqProfile.SsoVersion);
            w.U32(16);
            w.U32(QqProfile.SubAppId);
            w.Bytes(_crypto.Guid);
            w.ShortAscii(QqProfile.ApkId);
            w.ShortAscii(QqProfile.Version);
            w.Short(QqProfile.ApkSignature);
        });
        payload.Tlv(0x1B, w =>
        {
            w.U32(0); w.U32(0); w.U32(8); w.U32(4);
            w.U32(72); w.U32(2); w.U32(2); w.U16(0);
        });
        payload.Tlv(0x1D, w => { w.U8(1); w.U32(QqProfile.MiscBitmap); w.Zeros(9); });
        payload.Tlv(0x1F, w =>
        {
            w.U8(0);
            w.ShortAscii("android");
            w.ShortAscii("7.1.2");
            w.U16(2);
            w.ShortAscii("China Mobile GSM");
            w.U16(0);
            w.ShortAscii("wifi");
        });
        payload.Tlv(0x33, w => w.Bytes(_crypto.Guid));
        payload.Tlv(0x35, w => w.U32(QqProfile.DeviceType));
        return payload.ToArray();
    }

    public async Task<QrPollStatus> QueryQrStatusAsync(CancellationToken ct)
    {
        if (_qrSig is null) throw new InvalidOperationException("QR challenge has not been fetched.");
        var payload = new ByteWriter();
        payload.U16(5);
        payload.U8(1);
        payload.U32(QqProfile.DeviceType);
        payload.U32(16);
        payload.Short(_qrSig);
        payload.Zeros(8);
        payload.U8(8);
        payload.U16(0);
        payload.U16(0);
        SsoReply reply = await _transport.SendRequestAsync("wtlogin.trans_emp", WrapQrOicq(0x12, payload.ToArray()), 1, false, ct).ConfigureAwait(false);
        _codeSequence++;
        DecodeQrClearReply(OpenOicq(reply.Body), out uint command, out uint status, out _, out _);
        if (command != 0x12) throw new InvalidDataException("Unexpected QR poll command.");
        return status switch
        {
            0x30 => QrPollStatus.WaitingScan,
            0x35 => QrPollStatus.WaitingConfirm,
            0x11 => QrPollStatus.Expired,
            0x36 => QrPollStatus.Cancelled,
            0 => await ConfirmQrAsync(reply.Body, ct).ConfigureAwait(false),
            _ => throw new SsoRejectedException("wtlogin.trans_emp", (int)status)
        };
    }

    private Task<QrPollStatus> ConfirmQrAsync(byte[] packet, CancellationToken ct)
    {
        byte[] clear = OpenOicq(packet);
        ParseQrCredentials(clear);
        UnwrapQrTmpPwd();
        return Task.FromResult(QrPollStatus.Confirmed);
    }

    public async Task LoginAsync(CancellationToken ct)
    {
        if (Uin == 0 || _tmpPwd.Length == 0 || _tgtgtKey.Length != 16)
            throw new InvalidOperationException("QR credentials are incomplete.");
        _transport.Uin = Uin;
        uint sequence = _transport.NextSequence();
        uint now = CurrentSeconds();
        byte[] entropy = _crypto.RandomBytes(32);
        byte[] energy = await _crypto.BuildEnergyAsync((uint)Uin, 9, ct).ConfigureAwait(false);
        byte[] body = BuildLoginBody(sequence, now, entropy, energy);
        SsoReply reply = await _transport.SendRequestWithSeqAsync(sequence, "wtlogin.login", WrapLoginOicq(0x810, body), 1, true, ct).ConfigureAwait(false);
        ApplyLoginResponse(reply.Body, _tgtgtKey, fromFullLogin: true);
    }

    public async Task CompleteAsync(CancellationToken ct)
    {
        await LoginAsync(ct).ConfigureAwait(false);
        await RegisterOnlineAsync(ct).ConfigureAwait(false);
    }

    public async Task RefreshTicketsAsync(CancellationToken ct)
    {
        if (!CanRefreshTickets)
            throw new InvalidOperationException("A1 refresh credentials are incomplete.");
        if (_shareKey.Length == 0 || _clientPubKey.Length == 0 || _randomKey.Length == 0)
            await PrepareHandshakeAsync(ct, preserveUin: true).ConfigureAwait(false);
        _transport.Uin = Uin;
        uint sequence = _transport.NextSequence();
        uint now = CurrentSeconds();
        byte[] entropy = _crypto.RandomBytes(32);
        byte[] energy = await _crypto.BuildEnergyAsync((uint)Uin, 15, ct).ConfigureAwait(false);
        byte[] body = BuildExchangeEmpBody(sequence, now, entropy, energy);
        SsoReply reply = await _transport.SendRequestWithSeqAsync(sequence, "wtlogin.exchange_emp",
            WrapLoginOicq(0x810, body), 1, true, ct, forceEmptyCrypt: true).ConfigureAwait(false);

        byte[] clear = OpenOicq(reply.Body);
        if (clear.Length < 5) throw new InvalidDataException("Ticket refresh response is too short.");
        byte status = clear[2];
        byte[] records = Slice(clear, 5, clear.Length - 5);
        if (status != 0)
            throw new SsoRejectedException("wtlogin.exchange_emp", status);
        if (!ByteReader.FindTlv(records, 0x119, out byte[]? t119) || t119 is not { Length: > 0 })
            throw new InvalidDataException("Ticket refresh response is missing TLV 0x119.");

        byte[]? decrypted = null;
        foreach (byte[] key in new[] { A1Key, TgtKey, _tgtgtKey, _wtKey })
            if (key.Length == 16 && _crypto.TryTeaDecrypt(key, t119, out decrypted) && decrypted is { Length: >= 2 })
                break;
        if (decrypted is not { Length: >= 2 })
            throw new InvalidDataException("Unable to decrypt refreshed tickets.");
        ApplyTlv119Records(Slice(decrypted, 2, decrypted.Length - 2), fromFullLogin: false);
    }

    public async Task RegisterOnlineAsync(CancellationToken ct)
    {
        var body = new JceWriter();
        body.Int(0, (long)Uin);
        body.Int(1, 7);
        body.Int(2, 0);
        body.String(3, string.Empty);
        body.Int(4, 11);
        for (byte i = 5; i <= 10; i++) body.Int(i, 0);
        body.Int(11, 25);
        body.Int(12, 1);
        body.String(13, string.Empty);
        body.Int(14, 0);
        body.Bytes(15, []);
        body.Bytes(16, _crypto.Guid);
        body.Int(17, 2052);
        body.Int(18, 0);
        body.String(19, "H1");
        body.String(20, "H1");
        body.String(21, "7.1.2");
        body.Int(22, 1);
        body.Int(23, 1551);
        body.Int(24, 0);
        body.Int(26, 0);
        body.Int(27, 31806887127679168L);
        body.String(28, string.Empty);
        body.Int(29, 0);
        body.String(30, "BBK");
        body.String(31, "android");
        body.String(32, string.Empty);
        body.Bytes(33, [10, 4, 8, 46, 16, 0, 10, 5, 8, 0x9B, 2, 16, 0]);
        body.Int(34, 0);
        body.Bytes(35, []);
        body.Int(36, 0);
        body.Int(38, 0);
        body.Int(39, 0);

        uint sequence = _transport.NextSequence();
        byte[] request = JceWriter.BuildRequestDataV3(sequence, "PushService", "SvcReqRegister", "SvcReqRegister", body.ToArray(), 0);
        SsoReply reply = await _transport.SendRequestWithSeqAsync(sequence, "StatSvc.register", request, 1, false, ct).ConfigureAwait(false);
        byte[] payload = JceReader.ExtractPayload(reply.Body, "SvcRespRegister")
            ?? throw new InvalidDataException("QQ returned an empty online registration response.");
        if (!JceReader.Find(payload, 2, out JceField codeField) || !codeField.IsInt)
            throw new InvalidDataException("Invalid online registration response.");
        string error = JceReader.Find(payload, 3, out JceField messageField) && messageField.IsString ? messageField.AsString() : string.Empty;
        if (codeField.IntValue != 0 || !string.IsNullOrEmpty(error))
            throw new SsoRejectedException("StatSvc.register", (int)codeField.IntValue);
        _transport.StartHeartbeat();
    }

    private void ApplyLoginResponse(byte[] packet, byte[] key, bool fromFullLogin)
    {
        byte[] clear = OpenOicq(packet);
        if (clear.Length < 5) throw new InvalidDataException("wtlogin response is too short.");
        byte status = clear[2];
        byte[] records = Slice(clear, 5, clear.Length - 5);
        if (status != 0) throw new SsoRejectedException("wtlogin.login", status);
        if (!ByteReader.FindTlv(records, 0x119, out byte[]? t119) || t119 is not { Length: > 0 })
            throw new InvalidDataException("Login response is missing TLV 0x119.");
        byte[] decrypted = _crypto.TeaDecrypt(key, t119);
        if (decrypted.Length < 2) throw new InvalidDataException("Invalid TLV 0x119 payload.");
        ApplyTlv119Records(Slice(decrypted, 2, decrypted.Length - 2), fromFullLogin);
    }

    private void ApplyTlv119Records(byte[] inner, bool fromFullLogin)
    {
        bool hasTgt = ByteReader.FindTlv(inner, 0x10A, out byte[]? tgt) && tgt is { Length: > 0 };
        bool hasD2 = ByteReader.FindTlv(inner, 0x143, out byte[]? d2) && d2 is { Length: > 0 };
        bool hasD2Key = ByteReader.FindTlv(inner, 0x305, out byte[]? d2Key) && d2Key is { Length: 16 };
        if (fromFullLogin && (!hasTgt || !hasD2 || !hasD2Key))
            throw new InvalidDataException("Login tickets are incomplete.");
        if (ByteReader.FindTlv(inner, 0x10A, out tgt) && tgt is { Length: > 0 }) _transport.Tgt = tgt;
        if (ByteReader.FindTlv(inner, 0x143, out d2) && d2 is { Length: > 0 }) _transport.D2 = d2;
        if (ByteReader.FindTlv(inner, 0x305, out d2Key) && d2Key is { Length: 16 }) _transport.D2Key = d2Key;
        if (ByteReader.FindTlv(inner, 0x108, out byte[]? ksid) && ksid is { Length: > 0 }) _transport.Ksid = ksid;
        if (ByteReader.FindTlv(inner, 0x134, out byte[]? wtKey) && wtKey is { Length: 16 }) _wtKey = wtKey;
        if (ByteReader.FindTlv(inner, 0x11A, out byte[]? t11a) && t11a is { Length: >= 5 })
        {
            int nicknameLength = t11a[4];
            if (nicknameLength <= t11a.Length - 5)
                Nickname = Encoding.UTF8.GetString(t11a, 5, nicknameLength);
        }
        if (ByteReader.FindTlv(inner, 0x120, out byte[]? skey) && skey is { Length: > 0 }) Skey = skey;
        if (ByteReader.FindTlv(inner, 0x512, out byte[]? t512) && t512 is not null) ParseT512(t512);
        if (ByteReader.FindTlv(inner, 0x106, out byte[]? a1) && a1 is { Length: > 0 }) EncryptedA1 = a1;
        else if (fromFullLogin && _tmpPwd.Length > 0) EncryptedA1 = _tmpPwd;
        if (ByteReader.FindTlv(inner, 0x10C, out byte[]? a1Key) && a1Key is { Length: 16 }) A1Key = a1Key;
        else if (fromFullLogin && _tgtgtKey.Length == 16) A1Key = _tgtgtKey;
        if (ByteReader.FindTlv(inner, 0x10D, out byte[]? tgtKey) && tgtKey is { Length: 16 }) TgtKey = tgtKey;
        if (ByteReader.FindTlv(inner, 0x16A, out byte[]? noPic) && noPic is { Length: > 0 }) NoPicSig = noPic;
        else if (fromFullLogin && _tmpSig.Length > 0) NoPicSig = _tmpSig;
        TicketUpdatedUtc = _timeProvider.GetUtcNow();
        _transport.Uin = Uin;
        _transport.Authenticated = _transport.Tgt.Length > 0 && _transport.D2.Length > 0 && _transport.D2Key.Length == 16;
    }

    public TicketBundle CreateTicketBundle() => new()
    {
        Uin = Uin,
        Nickname = Nickname,
        WtKey = WtKey,
        Tgt = (byte[])_transport.Tgt.Clone(),
        D2 = (byte[])_transport.D2.Clone(),
        D2Key = (byte[])_transport.D2Key.Clone(),
        Ksid = (byte[])_transport.Ksid.Clone(),
        SessionId = (byte[])_transport.SessionId.Clone(),
        Skey = (byte[])Skey.Clone(),
        Pskeys = new Dictionary<string, string>(Pskeys, StringComparer.OrdinalIgnoreCase),
        EncryptedA1 = (byte[])EncryptedA1.Clone(),
        A1Key = (byte[])A1Key.Clone(),
        TgtKey = (byte[])TgtKey.Clone(),
        NoPicSig = (byte[])NoPicSig.Clone(),
        TicketUpdatedUtc = TicketUpdatedUtc
    };

    public void RestoreSession(TicketBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (bundle.Uin == 0) throw new InvalidDataException("Ticket bundle identity is missing.");
        TicketBundleValidator.Validate(bundle);
        Uin = bundle.Uin;
        Nickname = bundle.Nickname ?? string.Empty;
        _wtKey = (byte[])bundle.WtKey.Clone();
        _transport.Tgt = (byte[])bundle.Tgt.Clone();
        _transport.D2 = (byte[])bundle.D2.Clone();
        _transport.D2Key = (byte[])bundle.D2Key.Clone();
        _transport.Ksid = (byte[])bundle.Ksid.Clone();
        _transport.SessionId = (byte[])bundle.SessionId.Clone();
        Skey = (byte[])bundle.Skey.Clone();
        EncryptedA1 = (byte[])bundle.EncryptedA1.Clone();
        A1Key = (byte[])bundle.A1Key.Clone();
        TgtKey = (byte[])bundle.TgtKey.Clone();
        NoPicSig = (byte[])bundle.NoPicSig.Clone();
        TicketUpdatedUtc = bundle.TicketUpdatedUtc;
        Pskeys.Clear();
        foreach (var pair in bundle.Pskeys) Pskeys[pair.Key] = pair.Value;
        byte[] seed = _crypto.RandomBytes(2);
        _transport.Sequence = (uint)(10000 + ((seed[0] << 8) | seed[1]) % 20000);
        _transport.Uin = Uin;
        _transport.Authenticated = _transport.Tgt.Length > 0 && _transport.D2.Length > 0 && _transport.D2Key.Length == 16;
    }

    private byte[] WrapQrOicq(ushort command, byte[] payload)
    {
        var code = new ByteWriter();
        code.U8(2);
        code.U16(0);
        code.U16(command);
        code.Zeros(21);
        code.U8(3);
        code.U16(0);
        code.U16(50);
        code.U32(_codeSequence);
        code.Zeros(8);
        code.Bytes(payload);
        code.U8(3);
        byte[] codeBytes = code.ToArray();
        codeBytes[1] = (byte)(codeBytes.Length >> 8);
        codeBytes[2] = (byte)codeBytes.Length;

        var inner = new ByteWriter();
        inner.U8(0);
        inner.U16((ushort)(codeBytes.Length + 4));
        inner.U32(16);
        inner.U32(0x72);
        inner.Zeros(3);
        inner.U32(CurrentSeconds());
        inner.Bytes(codeBytes);
        byte[] encrypted = _crypto.TeaEncrypt(_shareKey, inner.ToArray());

        var oicq = new ByteWriter();
        oicq.U8(2);
        oicq.U16(0);
        oicq.U16(8001);
        oicq.U16(0x812);
        oicq.U16(1);
        oicq.U32(0);
        oicq.U8(3);
        oicq.U8(0x87);
        oicq.U8(0);
        oicq.U32(2);
        oicq.Zeros(8);
        oicq.U8(2);
        oicq.U8(1);
        oicq.Bytes(_randomKey);
        oicq.U16(0x131);
        oicq.U16(_keyVersion);
        oicq.Short(_clientPubKey);
        oicq.Bytes(encrypted);
        oicq.U8(3);
        byte[] result = oicq.ToArray();
        result[1] = (byte)(result.Length >> 8);
        result[2] = (byte)result.Length;
        return result;
    }

    private byte[] WrapLoginOicq(ushort command, byte[] innerPlain)
    {
        byte[] encrypted = _crypto.TeaEncrypt(_shareKey, innerPlain);
        var oicq = new ByteWriter();
        oicq.U8(2);
        oicq.U16(0);
        oicq.U16(8001);
        oicq.U16(command);
        oicq.U16(1);
        oicq.U32((uint)Uin);
        oicq.U8(3);
        oicq.U8(0x87);
        oicq.U8(0);
        oicq.U32(2);
        oicq.Zeros(8);
        oicq.U8(2);
        oicq.U8(1);
        oicq.Bytes(_randomKey);
        oicq.U16(0x131);
        oicq.U16(_keyVersion);
        oicq.Short(_clientPubKey);
        oicq.Bytes(encrypted);
        oicq.U8(3);
        byte[] result = oicq.ToArray();
        result[1] = (byte)(result.Length >> 8);
        result[2] = (byte)result.Length;
        return result;
    }

    private byte[] OpenOicq(byte[] packet)
    {
        if (packet is not { Length: >= 18 } || packet[0] != 2 || packet[^1] != 3)
            throw new InvalidDataException("Invalid OICQ packet.");
        byte type = packet[14];
        byte[] encrypted = Slice(packet, 16, packet.Length - 17);
        if (type == 0)
        {
            if (_crypto.TryTeaDecrypt(_shareKey, encrypted, out byte[]? plain)) return plain!;
            if (_crypto.TryTeaDecrypt(_randomKey, encrypted, out plain)) return plain!;
            throw new InvalidDataException("OICQ decryption failed.");
        }
        if (type == 3 && _wtKey.Length == 16) return _crypto.TeaDecrypt(_wtKey, encrypted);
        throw new InvalidDataException("Unknown OICQ crypt mode.");
    }

    private void DecodeQrClearReply(byte[] plain, out uint command, out uint status, out byte[]? sig, out byte[]? png)
    {
        if (plain.Length < 49) throw new InvalidDataException("QR response is too short.");
        var reader = new ByteReader(plain);
        reader.Skip(8);
        command = reader.U16();
        reader.Skip(38);
        sig = null;
        png = null;
        status = 0;
        if (command == 0x31)
        {
            reader.Skip(6);
            status = reader.U8();
            if (status != 0) return;
            sig = reader.Short();
            ushort count = reader.U16();
            for (int i = 0; i < count; i++)
            {
                ushort tag = reader.U16();
                byte[] value = reader.Short();
                if (tag == 0x17) png = value;
            }
            return;
        }
        if (command == 0x12)
        {
            ushort skip = reader.U16();
            if (skip > 0)
            {
                skip--;
                if (reader.U8() == 2)
                {
                    if (skip < 8) throw new InvalidDataException("Malformed QR poll skip.");
                    reader.Skip(8);
                    skip -= 8;
                }
                reader.Skip(skip);
            }
            reader.Skip(4);
            status = reader.U8();
            return;
        }
        throw new InvalidDataException("Unknown QR response command.");
    }

    private void ParseQrCredentials(byte[] plain)
    {
        if (plain.Length < 49 || plain[8] != 0 || plain[9] != 0x12)
            throw new InvalidDataException("Invalid QR credential packet.");
        var reader = new ByteReader(plain, 48);
        ushort skip = reader.U16();
        if (skip > 0)
        {
            skip--;
            if (reader.U8() == 2)
            {
                if (skip < 8) throw new InvalidDataException("Malformed QR credential skip.");
                reader.Skip(8);
                skip -= 8;
            }
            reader.Skip(skip);
        }
        reader.Skip(4);
        if (reader.U8() != 0) throw new InvalidDataException("QR credential status is nonzero.");
        Uin = reader.U64();
        reader.Skip(6);
        byte[] records = reader.Take(reader.Remaining);
        if (!ByteReader.FindTlv(records, 0x18, out byte[]? tmpPwd) || tmpPwd is not { Length: > 0 } ||
            !ByteReader.FindTlv(records, 0x19, out byte[]? tmpSig) || tmpSig is not { Length: > 0 } ||
            !ByteReader.FindTlv(records, 0x1E, out byte[]? tgtgtKey) || tgtgtKey is not { Length: 16 })
            throw new InvalidDataException("QR credentials are missing required TLVs.");
        _tmpPwd = tmpPwd;
        _tmpSig = tmpSig;
        _tgtgtKey = tgtgtKey;
        _qrTicket = ByteReader.FindTlv(records, 0x65, out byte[]? ticket) && ticket is not null ? ticket : [];
    }

    private void UnwrapQrTmpPwd()
    {
        byte[] joined = new byte[_tmpPwd.Length + 16];
        Buffer.BlockCopy(_tmpPwd, 0, joined, 0, _tmpPwd.Length);
        Buffer.BlockCopy(_tgtgtKey, 0, joined, _tmpPwd.Length, 16);
        byte[] plain;
        if (_crypto.TryTeaDecrypt(_crypto.Guid, joined, out byte[]? candidate)) plain = candidate!;
        else if (_crypto.TryTeaDecrypt(QrFallbackKey, joined, out candidate)) plain = candidate!;
        else plain = joined;
        if (plain.Length < 17) throw new InvalidDataException("Unable to unwrap QR temporary ticket.");
        _tmpPwd = Slice(plain, 0, plain.Length - 16);
        _tgtgtKey = Slice(plain, plain.Length - 16, 16);
    }

    private byte[] BuildDeviceTlvs(byte[] teaKey)
    {
        string deviceId = QqProfile.DeviceIdHex(_crypto.Guid);
        var protobuf = new PbWriter();
        string[] values =
        [
            "unknown", "Linux version 3.0.0", "REL", "5891938",
            "BBK/H1/H1:7.1.2/REL/5891938:user/release-keys",
            deviceId, deviceId, string.Empty, "5891938"
        ];
        for (uint i = 0; i < values.Length; i++) protobuf.String(i + 1, values[i]);
        var inner = new ByteWriter();
        inner.U16(5);
        inner.Tlv(0x109, _crypto.Md5Ascii(deviceId));
        inner.Tlv(0x52D, protobuf.ToArray());
        inner.Tlv(0x124, w =>
        {
            w.ShortAscii("android");
            w.ShortAscii("7.1.2");
            w.U16(2);
            w.ShortAscii("China Mobile GSM");
            w.Short(null);
            w.ShortAscii("wifi");
        });
        inner.Tlv(0x128, w =>
        {
            w.U16(0); w.U8(0); w.U8(1); w.U8(0);
            w.U32(0x01000000);
            w.ShortAscii("H1");
            w.Short(_crypto.Guid);
            w.ShortAscii("BBK");
        });
        inner.Tlv(0x16E, ProtocolAscii.Bytes("H1"));
        return _crypto.TeaEncrypt(teaKey, inner.ToArray());
    }

    private byte[] BuildTlv400(uint now)
    {
        byte[] randomKey = _crypto.RandomBytes(16);
        byte[] randomSeed = _crypto.RandomBytes(8);
        var inner = new ByteWriter();
        inner.U16(1);
        inner.U64(Uin);
        inner.Bytes(_crypto.Guid);
        inner.Bytes(randomKey);
        inner.U32(16);
        inner.U32(1);
        inner.U32(now);
        inner.Bytes(randomSeed);
        return _crypto.TeaEncrypt(_crypto.Guid, inner.ToArray());
    }

    private byte[] BuildExchangeEmpBody(uint sequence, uint now, byte[] entropy, byte[] energy)
    {
        byte[] encodedDevice = BuildDeviceTlvs(A1Key);
        string deviceId = QqProfile.DeviceIdHex(_crypto.Guid);
        bool hasNoPic = NoPicSig.Length > 0;
        var writer = new ByteWriter();
        writer.U16(15);
        writer.U16((ushort)(hasNoPic ? 24 : 23));
        writer.Tlv(0x18, t => { t.U16(1); t.U32(1536); t.U32(16); t.U32(0); t.U32((uint)Uin); t.U32(0); });
        writer.Tlv(0x01, t => { t.U16(1); t.Bytes(Slice(entropy, 0, 4)); t.U32((uint)Uin); t.U32(now); t.U32(0); t.U16(0); });
        writer.Tlv(0x106, EncryptedA1);
        writer.Tlv(0x116, t => { t.U8(0); t.U32(QqProfile.MiscBitmap); t.U32(0x10400); t.U8(0); });
        writer.Tlv(0x100, t => { t.U16(1); t.U32(QqProfile.SsoVersion); t.U32(16); t.U32(QqProfile.SubAppId); t.U32(0); t.U32(QqProfile.MainSigmap); });
        writer.Tlv(0x107, t => { t.Zeros(5); t.U8(1); });
        writer.Tlv(0x144, encodedDevice);
        writer.Tlv(0x142, t => { t.U16(0); t.ShortAscii(QqProfile.ApkId); });
        writer.Tlv(0x145, _crypto.Guid);
        if (hasNoPic) writer.Tlv(0x16A, NoPicSig);
        writer.Tlv(0x154, t => t.U32(sequence));
        writer.Tlv(0x141, t => { t.U16(1); t.ShortAscii("China Mobile GSM"); t.U16(2); t.ShortAscii("wifi"); });
        writer.Tlv(0x08, t => { t.U16(0); t.U32(2052); t.U16(0); });
        writer.Tlv(0x511, t =>
        {
            t.U16((ushort)PskeyDomains.Length);
            foreach (string domain in PskeyDomains) { t.U8(1); t.ShortAscii(domain); }
        });
        writer.Tlv(0x147, t => { t.U32(16); t.ShortAscii(QqProfile.Version); t.Short(QqProfile.ApkSignature); });
        writer.Tlv(0x177, t => { t.U8(1); t.U32(QqProfile.BuildTime); t.ShortAscii(QqProfile.SdkVersion); });
        writer.Tlv(0x400, BuildTlv400(now));
        writer.Tlv(0x187, _crypto.Md5Ascii("02:00:00:00:00:00"));
        writer.Tlv(0x188, _crypto.Md5Ascii(deviceId));
        writer.Tlv(0x516, t => t.U32(0));
        writer.Tlv(0x521, t => { t.U32(QqProfile.DeviceType); t.U16(0); });
        writer.Tlv(0x525, t => { t.U16(1); t.Tlv(0x536, [0x02, 0x01, 0x00]); });
        writer.Tlv(0x544, energy);
        writer.Tlv(0x545, []);
        return writer.ToArray();
    }

    private byte[] BuildLoginBody(uint sequence, uint now, byte[] entropy, byte[] energy)
    {
        byte[] encodedDevice = BuildDeviceTlvs(_tgtgtKey);
        string deviceId = QqProfile.DeviceIdHex(_crypto.Guid);
        var writer = new ByteWriter();
        writer.U16(9);
        writer.U16(25);
        writer.Tlv(0x18, t => { t.U16(1); t.U32(1536); t.U32(16); t.U32(0); t.U32((uint)Uin); t.U32(0); });
        writer.Tlv(0x01, t => { t.U16(1); t.Bytes(Slice(entropy, 0, 4)); t.U32((uint)Uin); t.U32(now); t.U32(0); t.U16(0); });
        writer.Tlv(0x106, _tmpPwd);
        writer.Tlv(0x116, t => { t.U8(0); t.U32(QqProfile.MiscBitmap); t.U32(0x10400); t.U8(0); });
        writer.Tlv(0x100, t => { t.U16(1); t.U32(QqProfile.SsoVersion); t.U32(16); t.U32(QqProfile.SubAppId); t.U32(0); t.U32(QqProfile.MainSigmap); });
        writer.Tlv(0x107, t => { t.Zeros(5); t.U8(1); });
        writer.Tlv(0x142, t => { t.U16(0); t.ShortAscii(QqProfile.ApkId); });
        writer.Tlv(0x144, encodedDevice);
        writer.Tlv(0x145, _crypto.Guid);
        writer.Tlv(0x147, t => { t.U32(16); t.ShortAscii(QqProfile.Version); t.Short(QqProfile.ApkSignature); });
        writer.Tlv(0x16A, _tmpSig);
        writer.Tlv(0x154, t => t.U32(sequence));
        writer.Tlv(0x141, t => { t.U16(1); t.ShortAscii("China Mobile GSM"); t.U16(2); t.ShortAscii("wifi"); });
        writer.Tlv(0x08, t => { t.U16(0); t.U32(2052); t.U16(0); });
        writer.Tlv(0x511, t =>
        {
            t.U16((ushort)PskeyDomains.Length);
            foreach (string domain in PskeyDomains) { t.U8(1); t.ShortAscii(domain); }
        });
        writer.Tlv(0x187, _crypto.Md5Ascii("02:00:00:00:00:00"));
        writer.Tlv(0x188, _crypto.Md5Ascii(deviceId));
        writer.Tlv(0x191, t => t.U8(0x82));
        writer.Tlv(0x177, t => { t.U8(1); t.U32(QqProfile.BuildTime); t.ShortAscii(QqProfile.SdkVersion); });
        writer.Tlv(0x516, t => t.U32(0));
        writer.Tlv(0x521, t => { t.U32(QqProfile.DeviceType); t.U16(0); });
        writer.Tlv(0x318, _qrTicket);
        writer.Tlv(0x544, energy);
        writer.Tlv(0x545, []);
        writer.Tlv(0x542, Tlv542Bytes);
        return writer.ToArray();
    }

    private void ParseT512(byte[] data)
    {
        Pskeys.Clear();
        var reader = new ByteReader(data);
        if (reader.Remaining < 2) return;
        ushort count = reader.U16();
        for (int i = 0; i < count && reader.Remaining >= 6; i++)
        {
            string domain = Encoding.UTF8.GetString(reader.Short());
            string pskey = Encoding.UTF8.GetString(reader.Short());
            _ = reader.Short();
            if (!string.IsNullOrEmpty(domain) && !string.IsNullOrEmpty(pskey)) Pskeys[domain] = pskey;
        }
    }

    private static byte[] HexToBytes(string hex)
    {
        if (string.IsNullOrEmpty(hex) || (hex.Length & 1) != 0) return [];
        byte[] bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return bytes;
    }

    private static byte[] Slice(byte[] source, int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > source.Length - length)
            throw new EndOfStreamException();
        byte[] result = new byte[length];
        if (length > 0) Buffer.BlockCopy(source, offset, result, 0, length);
        return result;
    }

    private uint CurrentSeconds()
    {
        long seconds = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
        return seconds is < 0 or > uint.MaxValue
            ? throw new InvalidOperationException("Current time is outside the QQ uint32 ABI.")
            : (uint)seconds;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttp) _http.Dispose();
        ZeroSecrets();
    }

    private void ZeroSecrets()
    {
        foreach (byte[] secret in new[] { _shareKey, _randomKey, _tmpPwd, _tmpSig, _tgtgtKey, _qrTicket, _wtKey, Skey, A1Key, TgtKey, NoPicSig, EncryptedA1 })
            CryptographicOperations.ZeroMemory(secret);
        if (_qrSig is not null) CryptographicOperations.ZeroMemory(_qrSig);
        Pskeys.Clear();
    }
}
