using System;
using System.Collections.Generic;
using QQBot.Protocol.Messaging;

namespace QQBot.Protocol.Sync
{
    // The caller holds the service lock. Each list belongs to exactly one chat.
    public sealed class MessageTimeline
    {
        public readonly Dictionary<string, uint> Sequences = new Dictionary<string, uint>();
        public readonly Dictionary<string, uint> Randoms = new Dictionary<string, uint>();

        public bool Merge(List<ProtocolMessage> list, ProtocolMessage msg, uint seq, uint random,
            Action<ProtocolMessage, ProtocolMessage> upgradeImages)
        {
            var existing = FindDuplicate(list, msg, seq, random);
            var current = existing ?? msg;
            uint previous;
            if (seq != 0 && (!Sequences.TryGetValue(current.Id, out previous) || previous == 0 ||
                (msg.InGroup && current.Id.StartsWith("s-", StringComparison.Ordinal) && previous != seq)))
            {
                Sequences[current.Id] = seq;
                if (existing != null)
                {
                    list.Remove(existing);
                    Insert(list, existing);
                }
            }
            if (random != 0 && !Randoms.ContainsKey(current.Id)) Randoms[current.Id] = random;
            if (existing == null)
            {
                Insert(list, msg);
                return true;
            }
            if ((msg.ImageItems?.Count ?? (msg.HasImage ? 1 : 0)) > (existing.ImageItems?.Count ?? (existing.HasImage ? 1 : 0)))
                upgradeImages(existing, msg);
            return false;
        }

        public uint Sequence(ProtocolMessage m)
        {
            uint value;
            return Sequences.TryGetValue(m.Id, out value) ? value : 0;
        }

        // Upper bound preserves insertion order for equal timestamps and sequence numbers.
        public void Insert(List<ProtocolMessage> list, ProtocolMessage msg)
        {
            int lo = 0, hi = list.Count;
            uint seq = Sequence(msg);
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                var other = list[mid];
                if (other.Time < msg.Time || (other.Time == msg.Time && Sequence(other) <= seq))
                    lo = mid + 1;
                else hi = mid;
            }
            list.Insert(lo, msg);
        }

        public ProtocolMessage? FindDuplicate(List<ProtocolMessage> list, ProtocolMessage msg, uint seq, uint random)
        {
            foreach (var m in list)
            {
                if (m.Id == msg.Id) return m;

                uint mSeq = 0;
                Sequences.TryGetValue(m.Id, out mSeq);
                uint mRand = 0;
                Randoms.TryGetValue(m.Id, out mRand);

                if (msg.InGroup && m.InGroup && seq != 0 && mSeq != 0 && mSeq == seq)
                    return m;

                double dtSec = Math.Abs((m.Time - msg.Time).TotalSeconds);
                if (m.SenderId == msg.SenderId && random != 0 && mRand != 0 && mRand == random && dtSec <= 10)
                    return m;

                if (!msg.InGroup && !m.InGroup && m.SenderId == msg.SenderId && seq != 0 && mSeq != 0 && mSeq == seq && dtSec <= 10)
                    return m;

            }
            return null;
        }
    }
}
