using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace QQBot.Protocol.Wire
{
    public sealed class ByteWriter
    {
        readonly MemoryStream _ms = new MemoryStream();

        public int Length => (int)_ms.Length;

        public void U8(byte v) => _ms.WriteByte(v);

        public void U16(ushort v)
        {
            _ms.WriteByte((byte)(v >> 8));
            _ms.WriteByte((byte)v);
        }

        public void U32(uint v)
        {
            _ms.WriteByte((byte)(v >> 24));
            _ms.WriteByte((byte)(v >> 16));
            _ms.WriteByte((byte)(v >> 8));
            _ms.WriteByte((byte)v);
        }

        public void U64(ulong v)
        {
            for (int i = 7; i >= 0; i--) _ms.WriteByte((byte)(v >> (i * 8)));
        }

        public void Bytes(byte[]? data)
        {
            if (data != null && data.Length > 0) _ms.Write(data, 0, data.Length);
        }

        public void Zeros(int count)
        {
            for (int i = 0; i < count; i++) _ms.WriteByte(0);
        }

        public void Short(byte[]? data)
        {
            int n = data == null ? 0 : data.Length;
            U16((ushort)n);
            if (data != null && n > 0) _ms.Write(data, 0, n);
        }

        public void ShortAscii(string s) => Short(Encoding.ASCII.GetBytes(s ?? string.Empty));

        public void Long(byte[]? data)
        {
            int n = data == null ? 0 : data.Length;
            U32((uint)(n + 4));
            if (data != null && n > 0) _ms.Write(data, 0, n);
        }

        public void LongAscii(string s) => Long(Encoding.ASCII.GetBytes(s ?? string.Empty));

        public void Tlv(ushort tag, byte[]? body)
        {
            U16(tag);
            Short(body);
        }

        public void Tlv(ushort tag, Action<ByteWriter> build)
        {
            var inner = new ByteWriter();
            build(inner);
            Tlv(tag, inner.ToArray());
        }

        public byte[] ToArray() => _ms.ToArray();
    }

    public sealed class ByteReader
    {
        readonly byte[] _data;
        readonly int _end;
        int _pos;

        public ByteReader(byte[]? data, int offset = 0, int count = -1)
        {
            _data = data ?? new byte[0];
            _pos = offset;
            _end = count < 0 ? _data.Length : Math.Min(_data.Length, offset + count);
        }

        public int Remaining => Math.Max(0, _end - _pos);
        public int Position => _pos;
        public bool Eof => _pos >= _end;

        public bool CanRead(int n) => n >= 0 && _end - _pos >= n;

        void Require(int count)
        {
            if (!CanRead(count)) throw new EndOfStreamException();
        }

        public byte U8()
        {
            Require(1);
            return _data[_pos++];
        }

        public ushort U16()
        {
            Require(2);
            ushort v = (ushort)((_data[_pos] << 8) | _data[_pos + 1]);
            _pos += 2;
            return v;
        }

        public uint U32()
        {
            Require(4);
            uint v = ((uint)_data[_pos] << 24) | ((uint)_data[_pos + 1] << 16) |
                     ((uint)_data[_pos + 2] << 8) | _data[_pos + 3];
            _pos += 4;
            return v;
        }

        public ulong U64()
        {
            Require(8);
            ulong v = 0;
            for (int i = 0; i < 8; i++) v = (v << 8) | _data[_pos++];
            return v;
        }

        public byte[] Take(int n)
        {
            if (n < 0 || !CanRead(n)) throw new EndOfStreamException();
            var buf = new byte[n];
            if (n > 0) Buffer.BlockCopy(_data, _pos, buf, 0, n);
            _pos += n;
            return buf;
        }

        public void Skip(int n)
        {
            if (n < 0 || !CanRead(n)) throw new EndOfStreamException();
            _pos += n;
        }

        public byte[] Short() => Take(U16());

        public byte[] Long()
        {
            uint len = U32();
            if (len < 4) throw new InvalidDataException("Invalid long-prefixed length");
            return Take((int)(len - 4));
        }

        public static bool FindTlv(byte[]? data, ushort targetTag, out byte[]? value)
        {
            var r = new ByteReader(data);
            while (r.Remaining >= 4)
            {
                ushort tag = r.U16();
                ushort len = r.U16();
                if (!r.CanRead(len)) break;
                var bytes = r.Take(len);
                if (tag == targetTag)
                {
                    value = bytes;
                    return true;
                }
            }
            value = null;
            return false;
        }
    }

    public sealed class PbWriter
    {
        readonly MemoryStream _ms = new MemoryStream();

        void Varint(ulong n)
        {
            do
            {
                byte c = (byte)(n & 0x7F);
                n >>= 7;
                if (n != 0) c |= 0x80;
                _ms.WriteByte(c);
            } while (n != 0);
        }

        public void Uint(uint tag, ulong val)
        {
            Varint(((ulong)tag << 3) | 0u);
            Varint(val);
        }

        public void Bytes(uint tag, byte[]? data)
        {
            var src = data ?? new byte[0];
            Varint(((ulong)tag << 3) | 2u);
            Varint((ulong)src.Length);
            if (src.Length > 0) _ms.Write(src, 0, src.Length);
        }

        public void Bytes(uint tag, Action<PbWriter> build)
        {
            var inner = new PbWriter();
            build(inner);
            Bytes(tag, inner.ToArray());
        }

        public void String(uint tag, string s) => Bytes(tag, Encoding.UTF8.GetBytes(s ?? string.Empty));

        public byte[] ToArray() => _ms.ToArray();
    }

    public struct PbField
    {
        public uint Tag;
        public uint WireType;
        public ulong UintValue;
        public byte[]? BytesValue;

        public string AsString() => BytesValue == null ? string.Empty : Encoding.UTF8.GetString(BytesValue);
    }

    public sealed class PbReader
    {
        readonly byte[] _data;
        readonly int _end;
        int _pos;

        public PbReader(byte[]? data)
        {
            _data = data ?? new byte[0];
            _end = _data.Length;
        }

        ulong ReadVarint()
        {
            ulong x = 0;
            for (int i = 0; i < 10; i++)
            {
                if (_pos >= _end) throw new EndOfStreamException();
                byte c = _data[_pos++];
                x |= (ulong)(c & 0x7F) << (i * 7);
                if ((c & 0x80) == 0) return x;
            }
            throw new InvalidDataException("Malformed varint");
        }

        public bool Next(out PbField field)
        {
            field = default(PbField);
            if (_pos >= _end) return false;
            ulong h = ReadVarint();
            field.Tag = (uint)(h >> 3);
            field.WireType = (uint)(h & 7);
            if (field.Tag == 0) throw new InvalidDataException("Zero protobuf tag");
            switch (field.WireType)
            {
                case 0:
                    field.UintValue = ReadVarint();
                    break;
                case 1:
                    if (_end - _pos < 8) throw new EndOfStreamException();
                    for (int i = 0; i < 8; i++) field.UintValue |= (ulong)_data[_pos++] << (i * 8);
                    break;
                case 2:
                    int len = (int)ReadVarint();
                    if (len < 0 || _end - _pos < len) throw new EndOfStreamException();
                    field.BytesValue = new byte[len];
                    if (len > 0) Buffer.BlockCopy(_data, _pos, field.BytesValue, 0, len);
                    _pos += len;
                    break;
                case 5:
                    if (_end - _pos < 4) throw new EndOfStreamException();
                    for (int i = 0; i < 4; i++) field.UintValue |= (ulong)_data[_pos++] << (i * 8);
                    break;
                default:
                    throw new InvalidDataException("Unsupported protobuf wire type " + field.WireType);
            }
            return true;
        }

        public static bool Find(byte[]? data, uint tag, out PbField field)
        {
            var r = new PbReader(data);
            while (r.Next(out field))
            {
                if (field.Tag == tag) return true;
            }
            field = default(PbField);
            return false;
        }

        public static ulong GetUint(byte[]? data, uint tag, ulong fallback = 0)
        {
            PbField f;
            return Find(data, tag, out f) && f.WireType == 0 ? f.UintValue : fallback;
        }

        public static byte[]? GetBytes(byte[]? data, uint tag)
        {
            PbField f;
            return Find(data, tag, out f) && f.WireType == 2 ? f.BytesValue : null;
        }

        public static string GetString(byte[]? data, uint tag)
        {
            var b = GetBytes(data, tag);
            return b == null ? string.Empty : Encoding.UTF8.GetString(b);
        }
    }

    public sealed class JceWriter
    {
        readonly ByteWriter _w = new ByteWriter();

        public void Head(byte tag, byte type)
        {
            if (tag < 15) _w.U8((byte)((tag << 4) | (type & 0x0F)));
            else { _w.U8((byte)(0xF0 | (type & 0x0F))); _w.U8(tag); }
        }

        public void Int(byte tag, long x)
        {
            if (x == 0) { Head(tag, 12); return; }
            if (x >= sbyte.MinValue && x <= sbyte.MaxValue) { Head(tag, 0); _w.U8((byte)(sbyte)x); }
            else if (x >= short.MinValue && x <= short.MaxValue) { Head(tag, 1); _w.U16((ushort)(short)x); }
            else if (x >= int.MinValue && x <= int.MaxValue) { Head(tag, 2); _w.U32((uint)(int)x); }
            else { Head(tag, 3); _w.U64((ulong)x); }
        }

        public void String(byte tag, string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s ?? string.Empty);
            if (bytes.Length < 256) { Head(tag, 6); _w.U8((byte)bytes.Length); }
            else { Head(tag, 7); _w.U32((uint)bytes.Length); }
            _w.Bytes(bytes);
        }

        public void Bytes(byte tag, byte[]? data)
        {
            var src = data ?? new byte[0];
            Head(tag, 13);
            Head(0, 0);
            Int(0, src.Length);
            _w.Bytes(src);
        }

        public void Raw(byte[]? raw) => _w.Bytes(raw);

        public byte[] ToArray() => _w.ToArray();

        public static byte[] BuildRequestDataV3(uint seq, string servant, string function, string key, byte[]? body, int packetType = 0)
        {
            var wrapped = new JceWriter();
            wrapped.Head(0, 10);
            wrapped.Raw(body);
            wrapped.Head(0, 11);

            var map = new JceWriter();
            map.Head(0, 8);
            map.Int(0, 1);
            map.String(0, key);
            map.Bytes(1, wrapped.ToArray());

            var pkt = new JceWriter();
            pkt.Int(1, 3);
            pkt.Int(2, packetType);
            pkt.Int(3, 0);
            pkt.Int(4, seq);
            pkt.String(5, servant);
            pkt.String(6, function);
            pkt.Bytes(7, map.ToArray());
            pkt.Int(8, 0);
            pkt.Head(9, 8); pkt.Int(0, 0);
            pkt.Head(10, 8); pkt.Int(0, 0);
            return pkt.ToArray();
        }
    }

    public struct JceField
    {
        public byte Tag;
        public byte Type;
        public int Count;
        public long IntValue;
        public byte[]? BytesValue;

        public string AsString() => BytesValue == null ? string.Empty : Encoding.UTF8.GetString(BytesValue);
        public bool IsInt => Type <= 3 || Type == 12;
        public bool IsString => Type == 6 || Type == 7;
    }

    public sealed class JceReader
    {
        readonly byte[] _data;
        readonly int _end;
        int _pos;

        public JceReader(byte[]? data)
        {
            _data = data ?? new byte[0];
            _end = _data.Length;
        }

        public bool Next(out JceField field, int depth = 0)
        {
            field = default(JceField);
            if (_pos >= _end) return false;
            if (depth > 16) throw new InvalidDataException("JCE depth exceeded");

            byte h = _data[_pos++];
            field.Type = (byte)(h & 0x0F);
            field.Tag = (byte)(h >> 4);
            if (field.Tag == 15) field.Tag = _data[_pos++];

            switch (field.Type)
            {
                case 0:
                    field.IntValue = (sbyte)_data[_pos++];
                    break;
                case 1:
                    field.IntValue = (short)((_data[_pos] << 8) | _data[_pos + 1]);
                    _pos += 2;
                    break;
                case 2:
                    field.IntValue = (int)((_data[_pos] << 24) | (_data[_pos + 1] << 16) | (_data[_pos + 2] << 8) | _data[_pos + 3]);
                    _pos += 4;
                    break;
                case 3:
                    ulong u = 0;
                    for (int i = 0; i < 8; i++) u = (u << 8) | _data[_pos++];
                    field.IntValue = (long)u;
                    break;
                case 4:
                    _pos += 4;
                    break;
                case 5:
                    _pos += 8;
                    break;
                case 6:
                case 7:
                    int slen = field.Type == 6 ? _data[_pos++] : (int)(((uint)_data[_pos] << 24) | ((uint)_data[_pos + 1] << 16) | ((uint)_data[_pos + 2] << 8) | _data[_pos + 3]);
                    if (field.Type == 7) _pos += 4;
                    if (slen < 0 || _pos + slen > _end) throw new EndOfStreamException();
                    field.BytesValue = new byte[slen];
                    if (slen > 0) Buffer.BlockCopy(_data, _pos, field.BytesValue, 0, slen);
                    _pos += slen;
                    break;
                case 8:
                case 9:
                case 13:
                    if (field.Type == 13 && _data[_pos++] != 0) throw new InvalidDataException("Invalid JCE simple list");
                    JceField cnt;
                    int maxCount = field.Type == 13 ? 4 * 1024 * 1024 : 262144;
                    if (!Next(out cnt, depth + 1) || !cnt.IsInt || cnt.IntValue < 0 || cnt.IntValue > maxCount)
                        throw new InvalidDataException("Invalid JCE container count");
                    field.Count = (int)cnt.IntValue;
                    int start = _pos;
                    if (field.Type == 13)
                    {
                        if (_pos + field.Count > _end) throw new EndOfStreamException();
                        _pos += field.Count;
                    }
                    else
                    {
                        int n = field.Count * (field.Type == 8 ? 2 : 1);
                        for (int i = 0; i < n; i++)
                        {
                            JceField child;
                            if (!Next(out child, depth + 1)) throw new EndOfStreamException();
                        }
                    }
                    field.BytesValue = Slice(start, _pos - start);
                    break;
                case 10:
                    int sStart = _pos;
                    bool ended = false;
                    while (_pos < _end)
                    {
                        int before = _pos;
                        JceField child;
                        if (!Next(out child, depth + 1)) break;
                        if (child.Type == 11)
                        {
                            field.BytesValue = Slice(sStart, before - sStart);
                            ended = true;
                            break;
                        }
                    }
                    if (!ended) throw new InvalidDataException("Unterminated JCE struct");
                    break;
                case 11:
                case 12:
                    break;
                default:
                    throw new InvalidDataException("Unknown JCE type " + field.Type);
            }
            return true;
        }

        byte[] Slice(int start, int len)
        {
            var buf = new byte[len];
            if (len > 0) Buffer.BlockCopy(_data, start, buf, 0, len);
            return buf;
        }

        public static bool Find(byte[]? data, byte tag, out JceField field)
        {
            var r = new JceReader(data);
            while (r.Next(out field))
            {
                if (field.Tag == tag) return true;
            }
            field = default(JceField);
            return false;
        }

        public static byte[]? ExtractPayload(byte[]? packet, string? key)
        {
            JceField f;
            if (!Find(packet, 7, out f) || f.Type != 13)
            {
                int len = packet == null ? 0 : packet.Length;
                int show = Math.Min(24, len);
                string hex = packet == null || show == 0 ? string.Empty : BitConverter.ToString(packet, 0, show).Replace("-", string.Empty);
                throw new InvalidDataException("Missing JCE payload field 7 (len=" + len + ", hex=" + hex + ")");
            }
            byte[]? data = f.BytesValue;
            if (!Find(data, 0, out f) || f.Type != 8) throw new InvalidDataException("Missing JCE map");

            var r = new JceReader(f.BytesValue);
            bool found = false;
            for (int i = 0; i < f.Count; i++)
            {
                JceField k, v;
                if (!r.Next(out k) || !r.Next(out v)) throw new InvalidDataException("Malformed JCE map entry");
                if (string.IsNullOrEmpty(key) || k.AsString() == key)
                {
                    f = v;
                    found = true;
                    break;
                }
            }
            if (!found) throw new InvalidDataException("JCE key not found: " + key);
            if (f.Type == 13)
            {
                var inner = new JceReader(f.BytesValue);
                JceField body;
                if (inner.Next(out body) && body.Type == 10) return body.BytesValue;
                return f.BytesValue;
            }
            if (f.Type != 8) throw new InvalidDataException("Unexpected JCE map value type");

            var nested = new JceReader(f.BytesValue);
            JceField nk, nv;
            if (f.Count == 0 || !nested.Next(out nk) || !nested.Next(out nv) || nv.Type != 13)
                throw new InvalidDataException("Malformed nested JCE map");
            var inner2 = new JceReader(nv.BytesValue);
            JceField body2;
            if (inner2.Next(out body2) && body2.Type == 10) return body2.BytesValue;
            return nv.BytesValue;
        }
    }
}
