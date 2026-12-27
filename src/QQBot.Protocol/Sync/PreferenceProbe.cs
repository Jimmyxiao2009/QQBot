using System;
using System.Collections.Generic;
using System.Linq;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Sync
{
    // Session-local comparison of preference fields. Never retain packets, text or raw IDs in the report.
    public sealed class PreferenceProbe
    {
        readonly bool _group;
        readonly ulong _peer;
        readonly object _gate = new object();
        readonly List<string> _events = new List<string>();
        readonly List<Dictionary<string, string>> _samples = new List<Dictionary<string, string>>();
        Dictionary<string, string>? _pending;
        bool _reading;

        public PreferenceProbe(bool group, ulong peer) { _group = group; _peer = peer; }

        public void Begin()
        {
            lock (_gate) { _pending = null; _reading = true; }
        }

        static string Small(long value) => value >= 0 && value <= 15 ? value.ToString() : "*";

        static void ReadFlags(byte[]? data, Dictionary<string, string> fields)
        {
            var pb = new PbReader(data);
            PbField entry;
            while (pb.Next(out entry))
            {
                if (entry.Tag != 400 || entry.WireType != 2) continue;
                ulong tag = PbReader.GetUint(entry.BytesValue, 1);
                if (tag == 0 || tag > 65535) continue;
                var value = PbReader.GetBytes(entry.BytesValue, 2);
                if (value == null) continue;
                string shape = value.Length + "B";
                if (value.Length == 1) shape += "/" + Small(value[0]);
                if (value.Length == 4) shape += "/" + Small(BitConverter.ToUInt32(value, 0));
                fields["SNS." + tag] = shape;
            }
        }

        public void Observe(bool group, ulong peer, byte[]? row)
        {
            if (group != _group || peer != _peer) return;
            lock (_gate)
            {
                if (!_reading) return;
                try
                {
                    var fields = new Dictionary<string, string>();
                    var reader = new JceReader(row);
                    JceField field;
                    while (reader.Next(out field))
                    {
                        if (field.IsInt && field.Tag > 1)
                            fields["JCE." + field.Tag] = Small(field.IntValue);
                        if (!group && field.Tag == 55 && field.Type == 13)
                            ReadFlags(field.BytesValue, fields);
                    }
                    _pending = fields;
                }
                catch { _pending = null; }
            }
        }

        public void Push(bool group, ulong peer, byte[]? buffer)
        {
            if (group != _group || peer != _peer) return;
            lock (_gate)
            {
                if (_events.Count >= 24) return;
                try
                {
                    var flags = new Dictionary<string, string>();
                    ReadFlags(buffer, flags);
                    if (flags.Count > 0)
                        _events.Add("P" + _samples.Count + " " + string.Join(", ", flags.Take(12).Select(x => x.Key + "=" + x.Value)));
                }
                catch { }
            }
        }

        public bool Finish()
        {
            lock (_gate)
            {
                _reading = false;
                if (_pending == null || _samples.Count >= 3) return false;
                _samples.Add(_pending);
                _pending = null;
                return true;
            }
        }

        public string Report()
        {
            lock (_gate)
            {
                var lines = new List<string> { "QQWP 0.1.0.14 · " + (_group ? "群" : "好友") + " · " + _samples.Count + "/3" };
                foreach (string key in _samples.SelectMany(s => s.Keys).Distinct().OrderBy(x => x))
                {
                    var values = _samples.Select(s => s.ContainsKey(key) ? s[key] : "-").ToArray();
                    if (values.Distinct().Count() > 1 || key.StartsWith("SNS.") || (_group && key == "JCE.30"))
                        lines.Add(key + " " + string.Join(" → ", values));
                }
                lines.AddRange(_events);
                if (lines.Count == 1) lines.Add("未观察到相关字段变化");
                return string.Join(Environment.NewLine, lines);
            }
        }
    }
}
