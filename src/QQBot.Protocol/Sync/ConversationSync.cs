using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Sync
{
    // Keep missing fields distinct from explicit zero / empty values.
    public static class ConversationSync
    {
        public static bool IsFriendNotification(byte[]? body)
        {
            if (body == null) return false;
            foreach (int offset in new[] { 4, 15, 0 })
            {
                if (body.Length <= offset) continue;
                try
                {
                    var packet = new byte[body.Length - offset];
                    Array.Copy(body, offset, packet, 0, packet.Length);
                    JceField type;
                    if (JceReader.Find(JceReader.ExtractPayload(packet, null), 5, out type) && type.IsInt)
                        return type.IntValue == 187 || type.IntValue == 191;
                }
                catch (Exception ex) when (ex is InvalidDataException || ex is EndOfStreamException ||
                    ex is IndexOutOfRangeException || ex is ArgumentException || ex is OverflowException)
                { }
            }
            return false;
        }

        // An absent read position is not the same as the start of the group.
        public static int? UnreadCount(ulong latest, ulong read)
        {
            if (latest == 0 || read == ulong.MaxValue) return null;
            if (read >= latest) return 0;
            return (int)Math.Min((ulong)int.MaxValue, latest - read);
        }

        public static long? GroupMask(byte[]? troop)
        {
            JceField field;
            if (JceReader.Find(troop, 30, out field) && field.IsInt && field.IntValue >= 0)
                return field.IntValue;
            return null;
        }

        // Match the notification effect only. We do not block the underlying message stream.
        public static Dictionary<long, bool> PhoneRules() => new Dictionary<long, bool>
        {
            [1] = false,
            [2] = true,
            [3] = true
        };

        public static string GroupStateLabel(long value)
        {
            switch (value)
            {
                case 1: return "正常提醒";
                case 2: return "群助手 · 免打扰";
                case 3: return "免打扰";
                default: return "未知状态";
            }
        }

        public static bool UpdateAssistant(Dictionary<string, long> masks, HashSet<string> keys, bool follow)
        {
            if (!follow)
            {
                bool any = keys.Count > 0;
                keys.Clear();
                return any;
            }
            bool changed = false;
            foreach (var pair in masks)
            {
                string key = "g:" + pair.Key;
                if (pair.Value == 2) changed |= keys.Add(key);
                else if (pair.Value == 1 || pair.Value == 3) changed |= keys.Remove(key);
            }
            return changed;
        }

        public static bool ApplyGroupRules(Dictionary<string, long> masks, Dictionary<long, bool> rules, HashSet<string> mutedKeys)
        {
            bool changed = false;
            foreach (var pair in masks)
            {
                bool muted;
                if (!rules.TryGetValue(pair.Value, out muted)) continue;
                string key = "g:" + pair.Key;
                changed |= muted ? mutedKeys.Add(key) : mutedKeys.Remove(key);
            }
            return changed;
        }

        static IEnumerable<byte[]?> Children(byte[]? data, uint tag)
        {
            var reader = new PbReader(data);
            PbField field;
            while (reader.Next(out field))
                if (field.Tag == tag && field.WireType == 2) yield return field.BytesValue;
        }

        public sealed class Changes
        {
            public readonly Dictionary<string, bool> Pins = new Dictionary<string, bool>();
            public readonly Dictionary<string, bool> Mutes = new Dictionary<string, bool>();

            public void Read(string key, bool group, byte[]? buffer)
            {
                foreach (var item in Children(buffer, 400))
                {
                    ulong flag = PbReader.GetUint(item, 1);
                    bool pin = flag == (group ? 13569u : 13578u);
                    if (!pin && (group || flag != 13579u)) continue;
                    var value = PbReader.GetBytes(item, 2);
                    if (value == null) continue;
                    if (value.Length != 0 && value.Length != (pin ? 4 : 8)) continue;
                    if (pin) Pins[key] = group ? value.Length == 4 && BitConverter.ToUInt32(value, 0) != 0 : value.Length == 4;
                    else Mutes[key] = value.Length == 8;
                }
            }

            public void ReadFriend(string uin, byte[]? friend)
            {
                try
                {
                    JceField sns;
                    if (JceReader.Find(friend, 55, out sns) && sns.Type == 13)
                        Read("f:" + uin, false, sns.BytesValue);
                }
                catch (InvalidDataException) { }
                catch (EndOfStreamException) { }
                catch (IndexOutOfRangeException) { }
            }
        }

        // OnlinePush.ReqPush -> 0x210 / 0x27 -> ModSnsGeneralInfo
        internal static Changes PushPreferences(byte[]? body, ulong account, PreferenceProbe? probe = null)
        {
            var changes = new Changes();
            JceField list, entry, type, data, owner;
            if (!JceReader.Find(body, 2, out list) || list.Type != 9)
            {
                body = JceReader.ExtractPayload(body, "req");
                if (!JceReader.Find(body, 2, out list) || list.Type != 9) return changes;
            }
            if (!JceReader.Find(body, 0, out owner) || (ulong)owner.IntValue != account) return changes;
            var reader = new JceReader(list.BytesValue);
            while (reader.Next(out entry))
            {
                if (entry.Type != 10 || !JceReader.Find(entry.BytesValue, 2, out type) || type.IntValue != 528 ||
                    !JceReader.Find(entry.BytesValue, 6, out data) || data.Type != 13) continue;
                var nested = data.BytesValue;
                if (JceReader.Find(nested, 0, out type) && type.Type == 10) nested = type.BytesValue;
                if (!JceReader.Find(nested, 0, out type) || type.IntValue != 0x27 ||
                    !JceReader.Find(nested, 10, out data) || data.Type != 13) continue;
                foreach (var forward in Children(data.BytesValue, 1))
                    foreach (var info in Children(forward, 20))
                        foreach (var buffer in Children(info, 1))
                        {
                            if (PbReader.GetUint(buffer, 3) != 0) continue;
                            ulong code = PbReader.GetUint(buffer, 2);
                            bool group = code != 0;
                            ulong id = group ? code : PbReader.GetUint(buffer, 1);
                            probe?.Push(group, id, buffer);
                            if (id != 0)
                                changes.Read((group ? "g:" : "f:") + id.ToString(CultureInfo.InvariantCulture), group, buffer);
                        }
            }
            return changes;
        }
    }
}
