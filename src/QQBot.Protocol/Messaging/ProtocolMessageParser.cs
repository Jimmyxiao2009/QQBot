using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using QQBot.Protocol.Wire;
using QQBot.Protocol.Sync;

namespace QQBot.Protocol.Messaging;

/// <summary>Pure protobuf message parser; callers supply names/history and own event delivery.</summary>
public sealed class ProtocolMessageParser
{
    public ulong SelfUin { get; }
    public string? SelfNickname { get; init; }
    public Func<string, bool, string, string?>? NameResolver { get; init; }
    public Func<string, bool, string, string>? TitleResolver { get; init; }
    public Func<string, IReadOnlyList<ProtocolMessage>>? HistoryResolver { get; init; }
    public MessageTimeline? Timeline { get; init; }

    public ProtocolMessageParser(ulong selfUin) => SelfUin = selfUin;

    string? ResolveName(string peerId, bool isGroup, string senderId) =>
        NameResolver?.Invoke(peerId, isGroup, senderId);

    string ResolveTargetTitle(string peerId, bool isGroup, string fallback) =>
        TitleResolver?.Invoke(peerId, isGroup, fallback) ?? fallback;

    public bool TryParse(byte[]? msgBytes, bool forceGroup, out ProtocolMessage? msg, out ProtocolChatTarget? target, out uint seq, out uint random)
    {
        msg = null;
        target = null;
        seq = 0;
        random = 0;

        byte[]? head = PbReader.GetBytes(msgBytes, 1);
        byte[]? body = PbReader.GetBytes(msgBytes, 3);
        byte[]? rich = body == null ? null : PbReader.GetBytes(body, 1);
        byte[]? msgContent = body == null ? null : PbReader.GetBytes(body, 2);
        if (head == null || (rich == null && msgContent == null)) return false;

        ulong sender = PbReader.GetUint(head, 1);
        ulong recipient = PbReader.GetUint(head, 2);
        uint msgType = (uint)PbReader.GetUint(head, 3);
        seq = (uint)PbReader.GetUint(head, 5);
        uint time = (uint)PbReader.GetUint(head, 6);
        ulong uid = PbReader.GetUint(head, 7);
        if (sender == 0) return false;

        if (!forceGroup && IsIgnoredSystemMsgType(msgType)) return false;

        byte[]? attr = rich == null ? null : PbReader.GetBytes(rich, 1);
        if (attr != null) random = (uint)PbReader.GetUint(attr, 3, 0);

        byte[]? groupInfo = PbReader.GetBytes(head, 9);
        ulong groupCode = groupInfo != null ? PbReader.GetUint(groupInfo, 1) : 0;
        bool isGroup = forceGroup || msgType == 82 || groupCode != 0;

        ulong peer;
        string? senderName = string.Empty;
        string groupNameFallback = string.Empty;
        if (isGroup)
        {
            if (groupCode == 0) return false;
            peer = groupCode;
            senderName = PbReader.GetString(groupInfo, 4);
            groupNameFallback = PbReader.GetString(groupInfo, 8);
            if (string.IsNullOrEmpty(groupNameFallback)) groupNameFallback = PbReader.GetString(head, 19);
        }
        else
        {
            peer = (SelfUin != 0 && sender == SelfUin) ? recipient : sender;
        }
        if (peer == 0) return false;

        ulong selfUin = SelfUin;
        bool isMine = selfUin != 0 && sender == selfUin;

        string peerId = peer.ToString(CultureInfo.InvariantCulture);
        string targetKey = (isGroup ? "g:" : "f:") + peerId;

        if (string.IsNullOrEmpty(senderName))
        {
            if (isMine && !string.IsNullOrEmpty(SelfNickname))
                senderName = SelfNickname;
            else
                senderName = PbReader.GetString(head, 14);
        }
        if (string.IsNullOrEmpty(senderName)) senderName = ResolveName(peerId, isGroup, sender.ToString(CultureInfo.InvariantCulture));
        if (string.IsNullOrEmpty(senderName)) senderName = sender.ToString(CultureInfo.InvariantCulture);

        var textBuilder = new StringBuilder();
        string? marketFaceName = null;
        string? replyText = null;
        bool mentionsMe = false;
        var pictures = new MessageImages();
        string? fileName = null;
        long fileSize = 0;
        string? fileId = null;
        byte[]? fileUuidBytes = null;
        int fileBusId = 0;
        string? cardSummary = null;

        if (msgContent != null && msgContent.Length > 0)
        {
            byte[]? nof = PbReader.GetBytes(msgContent, 1);
            if (nof != null)
                TryParseNotOnlineFile(nof, ref fileName, ref fileSize, ref fileId, ref fileUuidBytes);
            if (string.IsNullOrEmpty(fileName))
                TryParseNotOnlineFile(msgContent, ref fileName, ref fileSize, ref fileId, ref fileUuidBytes);
        }

        if (rich != null)
        {
            var rr = new PbReader(rich);
            PbField rf;
            while (rr.Next(out rf))
            {
                if (rf.Tag == 3 && rf.WireType == 2 && string.IsNullOrEmpty(fileName))
                {
                    TryParseNotOnlineFile(rf.BytesValue, ref fileName, ref fileSize, ref fileId, ref fileUuidBytes);
                    continue;
                }
                if (rf.Tag != 2 || rf.WireType != 2) continue;
                var er = new PbReader(rf.BytesValue);
                PbField ef;
                while (er.Next(out ef))
                {
                    if (ef.Tag == 1 && ef.WireType == 2)
                    {
                        string s = PbReader.GetString(ef.BytesValue, 1);
                        byte[]? attr6 = PbReader.GetBytes(ef.BytesValue, 3);
                        if (attr6 != null && attr6.Length >= 11 && selfUin != 0)
                        {
                            uint atUin = ((uint)attr6[7] << 24) | ((uint)attr6[8] << 16) | ((uint)attr6[9] << 8) | attr6[10];
                            uint atUinLe = ((uint)attr6[10] << 24) | ((uint)attr6[9] << 16) | ((uint)attr6[8] << 8) | attr6[7];
                            if (attr6[6] == 1 || atUin == selfUin || atUinLe == selfUin) mentionsMe = true;
                        }
                        if (!string.IsNullOrEmpty(s)) textBuilder.Append(s);
                    }
                    else if (ef.Tag == 2 && ef.WireType == 2)
                    {
                        int faceId = (int)PbReader.GetUint(ef.BytesValue, 1);
                        textBuilder.Append(Faces.GetToken(faceId));
                    }
                    else if (ef.Tag == 5 && ef.WireType == 2 && string.IsNullOrEmpty(fileName))
                    {
                        TryParseTransElemFile(ef.BytesValue, ref fileName, ref fileSize, ref fileId, ref fileBusId);
                    }
                    else if (ef.Tag == 6 && ef.WireType == 2)
                    {
                        string fName = PbReader.GetString(ef.BytesValue, 1);
                        byte[]? faceIdBytes = PbReader.GetBytes(ef.BytesValue, 4);
                        if (faceIdBytes != null && faceIdBytes.Length >= 16)
                        {
                            string hex = BitConverter.ToString(faceIdBytes, 0, 16).Replace("-", string.Empty).ToLowerInvariant();
                            pictures.AddSticker("https://gxh.vip.qq.com/club/item/parcel/item/" + hex.Substring(0, 2) + "/" + hex + "/300x300.png");
                            if (string.IsNullOrEmpty(marketFaceName)) marketFaceName = fName;
                        }
                        else if (!string.IsNullOrEmpty(fName))
                        {
                            textBuilder.Append(fName);
                        }
                    }
                    else if (ef.Tag == 8 && ef.WireType == 2)
                    {
                        pictures.AddLegacy(ef.BytesValue, true);
                    }
                    else if (ef.Tag == 4 && ef.WireType == 2)
                    {
                        pictures.AddLegacy(ef.BytesValue, false);
                    }
                    else if (ef.Tag == 12 && ef.WireType == 2)
                    {
                        string? xml = TryDecompressCardPayload(PbReader.GetBytes(ef.BytesValue, 1));
                        if (!string.IsNullOrEmpty(xml))
                        {
                            if (string.IsNullOrEmpty(fileName))
                                TryExtractFileFromRichXml(xml, ref fileName, ref fileSize, ref fileId);
                            if (string.IsNullOrEmpty(cardSummary))
                                cardSummary = ExtractRichXmlSummary(xml);
                        }
                    }
                    else if (ef.Tag == 13 && ef.WireType == 2 && string.IsNullOrEmpty(fileName))
                    {
                        TryParseGroupFileElem(ef.BytesValue, ref fileName, ref fileSize, ref fileId, ref fileBusId);
                    }
                    else if (ef.Tag == 45 && ef.WireType == 2 && replyText == null)
                    {
                        replyText = ExtractReplyPreview(ef.BytesValue, targetKey, isGroup, peerId);
                    }
                    else if (ef.Tag == 51 && ef.WireType == 2)
                    {
                        string? json = TryDecompressCardPayload(PbReader.GetBytes(ef.BytesValue, 1));
                        if (!string.IsNullOrEmpty(json))
                        {
                            if (string.IsNullOrEmpty(fileName))
                                TryExtractFileFromLightAppJson(json, ref fileName, ref fileSize, ref fileId, ref fileBusId);
                            if (string.IsNullOrEmpty(cardSummary))
                                cardSummary = ExtractLightAppSummary(json);
                        }
                    }
                    else if (ef.Tag == 53 && ef.WireType == 2)
                    {
                        uint srvType = (uint)PbReader.GetUint(ef.BytesValue, 1);
                        byte[]? pbElem = PbReader.GetBytes(ef.BytesValue, 2);
                        if (pbElem != null)
                        {
                            if (srvType == 3)
                            {
                                byte[]? troopPic = PbReader.GetBytes(pbElem, 1);
                                byte[]? c2cPic = PbReader.GetBytes(pbElem, 2);
                                if (troopPic != null) pictures.AddLegacy(troopPic, true);
                                else if (c2cPic != null) pictures.AddLegacy(c2cPic, false);
                            }
                            else if (srvType == 33)
                            {
                                int idx = (int)PbReader.GetUint(pbElem, 1);
                                string name = PbReader.GetString(pbElem, 2);
                                if (string.IsNullOrEmpty(name)) name = PbReader.GetString(pbElem, 3);
                                textBuilder.Append(Faces.GetToken(idx, name));
                            }
                            else if (srvType == 37)
                            {
                                int qsid = (int)PbReader.GetUint(pbElem, 3);
                                string name = PbReader.GetString(pbElem, 7);
                                textBuilder.Append(Faces.GetToken(qsid, name));
                            }
                            else if (srvType == 48)
                            {
                                ulong business = PbReader.GetUint(ef.BytesValue, 3);
                                if (business != 0 && business != 10 && business != 20) continue;
                                pictures.AddNt(pbElem, isGroup);
                            }
                        }
                    }
                }
            }
        }

        var images = pictures.Build(peerId + "-" + seq + "-" + uid + "-" + time);
        string? imageUri = images.Count > 0 ? images[0].ImageUri : null;
        string text = textBuilder.ToString();
        if (string.IsNullOrWhiteSpace(text)) text = string.Empty;
        if (imageUri != null && !string.IsNullOrEmpty(text))
        {
            string trimmed = text.Trim();
            if (trimmed == "[动画表情]" || trimmed == "[图片]" || trimmed == "[表情]" ||
                (!string.IsNullOrEmpty(marketFaceName) && string.Equals(trimmed, marketFaceName.Trim(), StringComparison.Ordinal)))
            {
                text = string.Empty;
            }
        }
        if (!string.IsNullOrEmpty(fileName) && string.IsNullOrEmpty(text))
        {
            // Leave Text null for clean file card bubble unless paired with actual message text.
        }
        else if (string.IsNullOrEmpty(text) && imageUri == null && string.IsNullOrEmpty(fileName))
        {
            text = !string.IsNullOrEmpty(cardSummary) ? cardSummary : "[非文字消息]";
        }

        string id = (isGroup && seq != 0)
            ? ("g-" + peerId + "-" + seq)
            : (uid != 0 ? "u-" + uid : "s-" + seq + "-" + time);

        msg = new ProtocolMessage
        {
            Id = id,
            PeerId = peerId,
            SenderId = sender.ToString(CultureInfo.InvariantCulture),
            SenderName = senderName,
            IsMine = isMine,
            InGroup = isGroup,
            GroupId = isGroup ? peerId : null,
            Time = time > 0 ? DateTimeOffset.FromUnixTimeSeconds(time).ToLocalTime() : DateTimeOffset.Now,
            Kind = !string.IsNullOrEmpty(fileName)
                ? MessageKind.File
                : (imageUri != null && string.IsNullOrEmpty(text) ? MessageKind.Image : MessageKind.Text),
            Text = string.IsNullOrEmpty(text) ? null : text,
            FileName = fileName,
            FileSize = fileSize,
            FileId = fileId,
            FileUuidBytes = fileUuidBytes,
            FileBusId = fileBusId,
            ReplyText = replyText,
            MentionsMe = mentionsMe
        };

        msg.SetImages(images);
        string fallback = isGroup
            ? (string.IsNullOrEmpty(groupNameFallback) ? "群 " + peerId : groupNameFallback)
            : (isMine ? peerId : senderName);
        string title = ResolveTargetTitle(peerId, isGroup, fallback);
        target = new ProtocolChatTarget(peerId, isGroup, title);
        return true;
    }

    static void TryParseNotOnlineFile(byte[]? nof, ref string? fileName, ref long fileSize, ref string? fileId, ref byte[]? fileUuidBytes)
    {
        if (nof == null || nof.Length == 0) return;
        string name = PbReader.GetString(nof, 5);
        if (string.IsNullOrEmpty(name)) return;

        fileName = name;
        fileSize = (long)PbReader.GetUint(nof, 6, 0);
        byte[]? uuid = PbReader.GetBytes(nof, 3);
        if (uuid != null && uuid.Length > 0)
        {
            fileUuidBytes = uuid;
            fileId = Encoding.UTF8.GetString(uuid);
        }
    }

    static void TryParseTransElemFile(byte[]? transElem, ref string? fileName, ref long fileSize, ref string? fileId, ref int busId)
    {
        uint elemType = (uint)PbReader.GetUint(transElem, 1, 0);
        if (elemType != 24) return;
        byte[]? val = PbReader.GetBytes(transElem, 2);
        if (val == null || val.Length < 4) return;

        byte[]? objBytes = null;
        if (val[0] == 1 && val.Length > 3)
        {
            int pbLen = (val[1] << 8) | val[2];
            int len = Math.Min(pbLen, val.Length - 3);
            if (len > 0)
            {
                objBytes = new byte[len];
                Buffer.BlockCopy(val, 3, objBytes, 0, len);
            }
        }
        if (objBytes == null) objBytes = val;

        byte[]? info = PbReader.GetBytes(objBytes, 7);
        if (info == null && val != objBytes) info = PbReader.GetBytes(val, 7);
        if (info == null) return;

        byte[]? msgFile = PbReader.GetBytes(info, 2);
        if (msgFile == null) return;

        string name = PbReader.GetString(msgFile, 4);
        if (string.IsNullOrEmpty(name)) return;

        busId = (int)PbReader.GetUint(msgFile, 1, 102);
        byte[]? fp = PbReader.GetBytes(msgFile, 2);
        if (fp != null && fp.Length > 0) fileId = Encoding.UTF8.GetString(fp);
        fileSize = (long)PbReader.GetUint(msgFile, 3, 0);
        fileName = name;
    }

    static void TryParseGroupFileElem(byte[]? groupFile, ref string? fileName, ref long fileSize, ref string? fileId, ref int busId)
    {
        string name = PbReader.GetString(groupFile, 1);
        if (string.IsNullOrEmpty(name)) return;
        fileName = name;
        fileSize = (long)PbReader.GetUint(groupFile, 2, 0);
        byte[]? fid = PbReader.GetBytes(groupFile, 3);
        if (fid != null && fid.Length > 0) fileId = Encoding.UTF8.GetString(fid);
        busId = 102;
    }

    static string? TryDecompressCardPayload(byte[]? data)
    {
        if (data == null || data.Length < 2) return null;
        try
        {
            if (data[0] == 0)
            {
                return Encoding.UTF8.GetString(data, 1, data.Length - 1).Trim('\0', ' ');
            }
            if (data[0] == 1)
            {
                int offset = data.Length > 3 && (data[1] & 0x0F) == 8 ? 3 : 1;
                using (var src = new MemoryStream(data, offset, data.Length - offset))
                using (var df = new DeflateStream(src, CompressionMode.Decompress))
                using (var dst = new MemoryStream())
                {
                    df.CopyTo(dst);
                    return Encoding.UTF8.GetString(dst.ToArray()).Trim('\0', ' ');
                }
            }
            return Encoding.UTF8.GetString(data).Trim('\0', ' ');
        }
        catch
        {
            return null;
        }
    }

    static void TryExtractFileFromLightAppJson(string json, ref string? fileName, ref long fileSize, ref string? fileId, ref int busId)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException) { return; }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            var target = root;
            var meta = CardJson.GetObject(root, "meta");
            if (meta is JsonElement m)
                target = CardJson.GetObject(m, "file") ?? CardJson.GetObject(m, "detail_1") ?? target;
            string? name = CardJson.GetString(target, "fileName") ?? CardJson.GetString(target, "filename") ?? CardJson.GetString(target, "name");
            string? fId = CardJson.GetString(target, "fileId") ?? CardJson.GetString(target, "fileid") ?? CardJson.GetString(target, "uuid");
            long fSize = CardJson.GetLong(target, "fileSize") ?? CardJson.GetLong(target, "size") ?? 0;
            if (string.IsNullOrEmpty(name) || (string.IsNullOrEmpty(fId) && fSize <= 0)) return;
            fileName = name;
            fileSize = fSize;
            if (!string.IsNullOrEmpty(fId)) fileId = fId;
            long b = CardJson.GetLong(target, "busId") ?? CardJson.GetLong(target, "busid") ?? 0;
            if (b > 0) busId = (int)b;
        }
    }

    static string? ExtractLightAppSummary(string json)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException) { return null; }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? prompt = CardJson.GetString(root, "prompt");
            if (!string.IsNullOrWhiteSpace(prompt)) return prompt.Trim();
            string? desc = CardJson.GetString(root, "desc");
            if (!string.IsNullOrWhiteSpace(desc)) return desc.Trim();
            if (CardJson.GetObject(root, "meta") is JsonElement meta)
                foreach (var sub in meta.EnumerateObject())
                {
                    if (sub.Value.ValueKind != JsonValueKind.Object) continue;
                    string? title = CardJson.GetString(sub.Value, "title") ?? CardJson.GetString(sub.Value, "desc");
                    if (!string.IsNullOrWhiteSpace(title)) return "[卡片] " + title.Trim();
                }
            return null;
        }
    }

    static void TryExtractFileFromRichXml(string xml, ref string? fileName, ref long fileSize, ref string? fileId)
    {
        var m = System.Text.RegularExpressions.Regex.Match(xml, @"brief=""\[文件\]\s*([^""]+)""");
        if (!m.Success) return;
        fileName = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
        var sm = System.Text.RegularExpressions.Regex.Match(xml, @"size=""(\d+)""");
        if (sm.Success) long.TryParse(sm.Groups[1].Value, out fileSize);
        var im = System.Text.RegularExpressions.Regex.Match(xml, @"(?:uuid|fileid|id)=""([^""]+)""");
        if (im.Success) fileId = System.Net.WebUtility.HtmlDecode(im.Groups[1].Value);
    }

    static string? ExtractRichXmlSummary(string xml)
    {
        var m = System.Text.RegularExpressions.Regex.Match(xml, @"brief=""([^""]+)""");
        if (m.Success && !string.IsNullOrWhiteSpace(m.Groups[1].Value))
            return System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
        m = System.Text.RegularExpressions.Regex.Match(xml, @"<title>([^<]+)</title>");
        if (m.Success && !string.IsNullOrWhiteSpace(m.Groups[1].Value))
            return "[卡片] " + System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
        return null;
    }

    static bool IsIgnoredSystemMsgType(uint msgType)
    {
        switch (msgType)
        {
            case 33:
            case 34:
            case 44:
            case 84:
            case 85:
            case 86:
            case 87:
            case 187:
            case 188:
            case 191:
            case 528:
            case 732:
                return true;
            default:
                return false;
        }
    }

    string? ExtractReplyPreview(byte[]? srcMsg, string targetKey, bool isGroup, string peerId)
    {
        uint origSeq = (uint)PbReader.GetUint(srcMsg, 1);
        ulong rSender = PbReader.GetUint(srcMsg, 2);

        if (origSeq != 0 && !string.IsNullOrEmpty(targetKey))
        {
            {
                var list = HistoryResolver?.Invoke(targetKey) ?? Array.Empty<ProtocolMessage>();
                foreach (var m in list)
                {
                    uint mSeq = 0;
                    if (Timeline is not null && Timeline.Sequences.TryGetValue(m.Id, out mSeq) && mSeq == origSeq)
                    {
                        string p = Faces.ToPlain(m.Preview).Trim();
                        if (!string.IsNullOrEmpty(p))
                            return m.SenderName + "：" + p;
                        break;
                    }
                }
            }
        }

        string senderStr = rSender.ToString(CultureInfo.InvariantCulture);
        string? rName = ResolveName(peerId, isGroup, senderStr);
        if (string.IsNullOrEmpty(rName)) rName = senderStr;

        var sb = new StringBuilder();
        var sr = new PbReader(srcMsg);
        PbField sf;
        while (sr.Next(out sf))
        {
            if (sf.Tag != 5 || sf.WireType != 2) continue;
            var er = new PbReader(sf.BytesValue);
            PbField ef;
            while (er.Next(out ef))
            {
                if (ef.Tag == 1 && ef.WireType == 2) sb.Append(PbReader.GetString(ef.BytesValue, 1));
                else if (ef.Tag == 2 && ef.WireType == 2)
                {
                    int fid = (int)PbReader.GetUint(ef.BytesValue, 1);
                    sb.Append(Faces.GetToken(fid));
                }
                else if (ef.Tag == 6 && ef.WireType == 2)
                {
                    string fn = PbReader.GetString(ef.BytesValue, 1);
                    sb.Append(string.IsNullOrEmpty(fn) ? "[表情]" : fn);
                }
                else if (ef.Tag == 4 || ef.Tag == 8)
                {
                    sb.Append("[图片]");
                }
                else if (ef.Tag == 53 && ef.WireType == 2)
                {
                    uint st = (uint)PbReader.GetUint(ef.BytesValue, 1);
                    byte[]? pbe = PbReader.GetBytes(ef.BytesValue, 2);
                    if (pbe != null)
                    {
                        if (st == 33)
                        {
                            int idx = (int)PbReader.GetUint(pbe, 1);
                            string name = PbReader.GetString(pbe, 2);
                            if (string.IsNullOrEmpty(name)) name = PbReader.GetString(pbe, 3);
                            sb.Append(Faces.GetToken(idx, name));
                        }
                        else if (st == 37)
                        {
                            int qsid = (int)PbReader.GetUint(pbe, 3);
                            string name = PbReader.GetString(pbe, 7);
                            sb.Append(Faces.GetToken(qsid, name));
                        }
                        else if (st == 48 || st == 3)
                        {
                            sb.Append("[图片]");
                        }
                    }
                }
            }
        }

        string preview = sb.ToString().Trim();
        return rName + "：" + (string.IsNullOrEmpty(preview) ? "引用消息" : preview);
    }
}
