using System.Text;
using QQBot.Protocol.Media;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Messaging;

// One logical picture may have both a legacy element and an NT equivalent.
// Pair only different encodings, preserving repeated copies of the same picture.
public sealed class MessageImages
{
    sealed class Part
    {
        public readonly List<string> Urls = new List<string>();
        public byte[]? Md5, Node;
        public ulong FileId;
        public string? Resource;
        public bool Nt, Legacy;
    }

    readonly List<Part> _parts = new List<Part>();

    void Add(Part part)
    {
        if (part.Urls.Count == 0 && part.Node == null && part.Md5 == null && string.IsNullOrEmpty(part.Resource)) return;
        if (part.Nt || part.Legacy)
        {
            foreach (var other in _parts)
            {
                if (part.Nt ? !other.Legacy || other.Nt : !other.Nt || other.Legacy) continue;
                bool same = part.Md5 != null && other.Md5 != null
                    ? part.Md5.SequenceEqual(other.Md5)
                    : (part.FileId != 0 && part.FileId == other.FileId) ||
                      part.Urls.Select(ImageAddress.NormalizeCacheKey).Intersect(other.Urls.Select(ImageAddress.NormalizeCacheKey)).Any();
                if (!same) continue;
                foreach (var url in part.Urls) AddCandidate(other.Urls, url);
                other.Md5 = other.Md5 ?? part.Md5;
                other.Node = other.Node ?? part.Node;
                other.Resource = other.Resource ?? part.Resource;
                if (other.FileId == 0) other.FileId = part.FileId;
                other.Nt = other.Legacy = true;
                return;
            }
        }
        _parts.Add(part);
    }

    public void AddSticker(string url)
    {
        var part = new Part();
        AddCandidate(part.Urls, url);
        Add(part);
    }

    public void AddLegacy(byte[]? data, bool group)
    {
        var part = new Part { Legacy = true };
        if (group) CollectGroupImageUrls(data, part.Urls, ref part.Md5, ref part.FileId);
        else CollectFriendImageUrls(data, part.Urls, ref part.Md5, ref part.Resource);
        Add(part);
    }

    public void AddNt(byte[]? data, bool group)
    {
        var reader = new PbReader(data);
        PbField field;
        bool first = true;
        while (reader.Next(out field))
        {
            if (field.Tag != 1 || field.WireType != 2) continue;
            var part = new Part { Nt = true };
            CollectMultiMediaUrls(field.BytesValue, first ? PbReader.GetBytes(data, 2) : null, group,
                part.Urls, ref part.Node, ref part.Md5, ref part.FileId);
            first = false;
            Add(part);
        }
    }

    public List<ProtocolMessageImage> Build(string key)
    {
        var items = new List<ProtocolMessageImage>(_parts.Count);
        foreach (var part in _parts)
        {
            var urls = OrderImageCandidates(part.Urls);
            items.Add(new ProtocolMessageImage
            {
                Kind = MessageKind.Image,
                ImageUri = urls.FirstOrDefault() ?? "qqimage:" + key + "-" + items.Count,
                ImageFallbackUris = urls.Count > 1 ? urls.Skip(1).ToList() : null,
                ImageGroupFileId = part.FileId,
                ImageMd5 = part.Md5,
                ImageResId = part.Resource,
                ImageNtIndexNode = part.Node
            });
        }
        return items;
    }

    static bool TryParseHexMd5(byte[]? raw, out byte[]? md516, out string? hexUpper)
    {
        md516 = null;
        hexUpper = null;
        if (raw == null) return false;
        if (raw.Length == 16)
        {
            md516 = raw;
            hexUpper = BitConverter.ToString(raw).Replace("-", string.Empty).ToUpperInvariant();
            return true;
        }
        if (raw.Length == 32)
        {
            string s = Encoding.ASCII.GetString(raw).Trim();
            if (s.Length != 32) return false;
            var bytes = new byte[16];
            for (int i = 0; i < 16; i++)
            {
                byte hi, lo;
                if (!TryHexVal(s[i * 2], out hi) || !TryHexVal(s[i * 2 + 1], out lo)) return false;
                bytes[i] = (byte)((hi << 4) | lo);
            }
            md516 = bytes;
            hexUpper = s.ToUpperInvariant();
            return true;
        }
        return false;
    }

    static bool TryHexVal(char c, out byte v)
    {
        if (c >= '0' && c <= '9') { v = (byte)(c - '0'); return true; }
        if (c >= 'a' && c <= 'f') { v = (byte)(c - 'a' + 10); return true; }
        if (c >= 'A' && c <= 'F') { v = (byte)(c - 'A' + 10); return true; }
        v = 0;
        return false;
    }

    static void AddCandidate(List<string> list, string url)
    {
        if (!SafeHttpUriPolicy.IsSafeHttpUrl(url)) return;
        if (!list.Contains(url, StringComparer.Ordinal)) list.Add(url);
    }

    static List<string> OrderImageCandidates(List<string> raw)
    {
        return raw
            .Select((u, idx) => new { Url = u, Score = ScoreImageUrl(u), Index = idx })
            .OrderBy(x => x.Score)
            .ThenBy(x => x.Index)
            .Select(x => x.Url)
            .ToList();
    }

    static int ScoreImageUrl(string url)
    {
        if (url.IndexOf("rkey=", StringComparison.OrdinalIgnoreCase) >= 0) return 0;
        if (url.IndexOf("gxh.vip.qq.com", StringComparison.OrdinalIgnoreCase) >= 0) return 1;
        if ((url.IndexOf("gchat.qpic.cn", StringComparison.OrdinalIgnoreCase) >= 0 ||
             url.IndexOf("c2cpicdw.qpic.cn", StringComparison.OrdinalIgnoreCase) >= 0) &&
            url.IndexOf("0-0-", StringComparison.OrdinalIgnoreCase) < 0 &&
            url.IndexOf("/offpic_new/", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return 2;
        }
        if (url.IndexOf("multimedia.nt.qq.com.cn/download", StringComparison.OrdinalIgnoreCase) >= 0) return 3;
        return 4;
    }

    static void CollectGroupImageUrls(byte[]? customFace, List<string> list, ref byte[]? imageMd5, ref ulong groupFileId)
    {
        ulong fid = PbReader.GetUint(customFace, 7, 0);
        if (fid != 0 && groupFileId == 0) groupFileId = fid;

        byte[]? pbResv = PbReader.GetBytes(customFace, 34);
        if (pbResv != null)
        {
            string rUrl = PbReader.GetString(pbResv, 30);
            if (!string.IsNullOrEmpty(rUrl))
            {
                if (rUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                    AddCandidate(list, "https://" + rUrl.Substring(7));
                else if (rUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    AddCandidate(list, rUrl);
                else
                {
                    string rHost = rUrl.StartsWith("/download?", StringComparison.OrdinalIgnoreCase)
                        ? "https://multimedia.nt.qq.com.cn"
                        : "https://gchat.qpic.cn";
                    string u = rHost + (rUrl.StartsWith("/", StringComparison.Ordinal) ? rUrl : "/" + rUrl);
                    if (u.IndexOf("/download?", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        u.IndexOf("spec=", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        u = ImageUrl.AppendQuery(u, "spec=0");
                    }
                    AddCandidate(list, u);
                }
            }
        }

        foreach (uint tag in new uint[] { 16, 15, 31, 14 })
        {
            string url = PbReader.GetString(customFace, tag);
            if (string.IsNullOrEmpty(url)) continue;
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                AddCandidate(list, "https://" + url.Substring(7));
            else if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                AddCandidate(list, url);
            else if (url.StartsWith("/download?", StringComparison.OrdinalIgnoreCase))
                AddCandidate(list, "https://multimedia.nt.qq.com.cn" + url);
            else
                AddCandidate(list, "https://gchat.qpic.cn" + (url.StartsWith("/", StringComparison.Ordinal) ? url : "/" + url));
        }
        byte[]? md5 = PbReader.GetBytes(customFace, 13);
        if (md5 != null && md5.Length == 16)
        {
            if (imageMd5 == null) imageMd5 = md5;
            string hex = BitConverter.ToString(md5).Replace("-", string.Empty).ToUpperInvariant();
            AddCandidate(list, "https://gchat.qpic.cn/gchatpic_new/0/0-0-" + hex + "/0?term=2");
            AddCandidate(list, "https://gchat.qpic.cn/gchatpic_new/0/0-0-" + hex + "/0?term=3");
        }
    }

    static void CollectMultiMediaUrls(byte[]? elem1, byte[]? elem2, bool isGroup, List<string> list, ref byte[]? ntIndexNode, ref byte[]? imageMd5, ref ulong groupFileId)
    {
        byte[]? idxNode = elem1 == null ? null : PbReader.GetBytes(elem1, 1);
        if (idxNode != null && idxNode.Length > 0 && ntIndexNode == null)
            ntIndexNode = idxNode;

        byte[]? picInfo = elem1 == null ? null : PbReader.GetBytes(elem1, 2);
        if (picInfo != null)
        {
            string urlPath = PbReader.GetString(picInfo, 1);
            byte[]? extInfo = PbReader.GetBytes(picInfo, 2);
            string origParam = extInfo == null ? string.Empty : PbReader.GetString(extInfo, 1);
            string bigParam = extInfo == null ? string.Empty : PbReader.GetString(extInfo, 2);
            string thumbParam = extInfo == null ? string.Empty : PbReader.GetString(extInfo, 3);
            string domain = PbReader.GetString(picInfo, 3);

            if (!string.IsNullOrEmpty(domain) && !string.IsNullOrEmpty(urlPath))
            {
                if (domain.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) domain = domain.Substring(7);
                else if (domain.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) domain = domain.Substring(8);

                string full = "https://" + domain + (urlPath.StartsWith("/", StringComparison.Ordinal) ? urlPath : "/" + urlPath);
                string extParam = !string.IsNullOrEmpty(origParam) ? origParam : (!string.IsNullOrEmpty(bigParam) ? bigParam : thumbParam);
                if (!string.IsNullOrEmpty(extParam))
                    full = ImageUrl.AppendPathOrQuery(full, extParam);
                if (full.IndexOf("/download?", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    full.IndexOf("spec=", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    full = ImageUrl.AppendQuery(full, "spec=0");
                }
                AddCandidate(list, full);
            }
        }

        byte[]? picBiz = elem2 == null ? null : PbReader.GetBytes(elem2, 1);
        if (picBiz != null)
        {
            ulong oldFileId = PbReader.GetUint(picBiz, 1003, 0);
            if (oldFileId != 0 && groupFileId == 0) groupFileId = oldFileId;

            byte[]? pbResv = PbReader.GetBytes(picBiz, isGroup ? 12u : 11u);
            if (pbResv == null) pbResv = PbReader.GetBytes(picBiz, isGroup ? 11u : 12u);
            string rUrl = pbResv == null ? string.Empty : PbReader.GetString(pbResv, 30);
            if (!string.IsNullOrEmpty(rUrl))
            {
                if (rUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                    AddCandidate(list, "https://" + rUrl.Substring(7));
                else if (rUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    AddCandidate(list, rUrl);
                else
                {
                    string rHost = rUrl.StartsWith("/download?", StringComparison.OrdinalIgnoreCase)
                        ? "https://multimedia.nt.qq.com.cn"
                        : (isGroup ? "https://gchat.qpic.cn" : "https://c2cpicdw.qpic.cn");
                    string u = rHost + (rUrl.StartsWith("/", StringComparison.Ordinal) ? rUrl : "/" + rUrl);
                    if (u.IndexOf("/download?", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        u.IndexOf("spec=", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        u = ImageUrl.AppendQuery(u, "spec=0");
                    }
                    AddCandidate(list, u);
                }
            }
        }

        byte[]? mData = idxNode == null ? null : PbReader.GetBytes(idxNode, 1);
        byte[]? rawHash = mData == null ? null : PbReader.GetBytes(mData, 2);
        byte[]? md516;
        string? hexUpper;
        if (TryParseHexMd5(rawHash, out md516, out hexUpper))
        {
            if (imageMd5 == null) imageMd5 = md516;
            if (isGroup)
            {
                AddCandidate(list, "https://gchat.qpic.cn/gchatpic_new/0/0-0-" + hexUpper + "/0?term=2");
                AddCandidate(list, "https://gchat.qpic.cn/gchatpic_new/0/0-0-" + hexUpper + "/0?term=3");
            }
        }
    }

    static void CollectFriendImageUrls(byte[]? notOnlineImage, List<string> list, ref byte[]? imageMd5, ref string? resId)
    {
        byte[]? noiMd5 = PbReader.GetBytes(notOnlineImage, 7);
        if (noiMd5 != null && noiMd5.Length == 16 && imageMd5 == null) imageMd5 = noiMd5;
        string rid = PbReader.GetString(notOnlineImage, 10);
        if (string.IsNullOrEmpty(rid)) rid = PbReader.GetString(notOnlineImage, 3);
        if (!string.IsNullOrEmpty(rid) && string.IsNullOrEmpty(resId)) resId = rid;

        byte[]? pbResv = PbReader.GetBytes(notOnlineImage, 29);
        if (pbResv != null)
        {
            string rUrl = PbReader.GetString(pbResv, 30);
            if (!string.IsNullOrEmpty(rUrl))
            {
                if (rUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                    AddCandidate(list, "https://" + rUrl.Substring(7));
                else if (rUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    AddCandidate(list, rUrl);
                else
                {
                    string rHost = rUrl.StartsWith("/download?", StringComparison.OrdinalIgnoreCase)
                        ? "https://multimedia.nt.qq.com.cn"
                        : "https://c2cpicdw.qpic.cn";
                    string u = rHost + (rUrl.StartsWith("/", StringComparison.Ordinal) ? rUrl : "/" + rUrl);
                    if (u.IndexOf("spec=", StringComparison.OrdinalIgnoreCase) < 0) u = ImageUrl.AppendQuery(u, "spec=0");
                    if (u.IndexOf("rf=", StringComparison.OrdinalIgnoreCase) < 0) u = ImageUrl.AppendQuery(u, "rf=naio");
                    AddCandidate(list, u);
                }
            }
        }

        foreach (uint tag in new uint[] { 15, 14, 26, 12 })
        {
            string url = PbReader.GetString(notOnlineImage, tag);
            if (string.IsNullOrEmpty(url)) continue;
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                AddCandidate(list, "https://" + url.Substring(7));
            else if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                AddCandidate(list, url);
            else if (url.StartsWith("/download?", StringComparison.OrdinalIgnoreCase))
                AddCandidate(list, "https://multimedia.nt.qq.com.cn" + url);
            else
                AddCandidate(list, "https://c2cpicdw.qpic.cn" + (url.StartsWith("/", StringComparison.Ordinal) ? url : "/" + url));
        }

        foreach (uint tag in new uint[] { 3, 10 })
        {
            string path = PbReader.GetString(notOnlineImage, tag);
            if (string.IsNullOrEmpty(path)) continue;
            if (!path.StartsWith("/", StringComparison.Ordinal)) path = "/" + path;
            AddCandidate(list, "https://c2cpicdw.qpic.cn/offpic_new/0" + path + "/0?term=3");
            AddCandidate(list, "https://c2cpicdw.qpic.cn/offpic_new/0" + path + "/0?term=2");
        }
    }
}
