using System;
using System.Collections.Generic;

namespace QQBot.Protocol.Messaging
{
    // Positions refer to UTF-16 offsets in the editor, including any leading spaces.
    public sealed class ChatMention
    {
        public string Uin { get; }
        public string Label { get; }
        public int Start { get; private set; }
        public int End => Start + Label.Length;

        public ChatMention(string uin, string label, int start)
        {
            Uin = uin;
            Label = label;
            Start = start;
        }

        public bool Matches(string text) => Start >= 0 && End <= text.Length &&
            string.CompareOrdinal(text, Start, Label, 0, Label.Length) == 0;

        public static void TrackEdit(List<ChatMention> mentions, string before, string after)
        {
            if (mentions.Count == 0 || before == after) return;
            int prefix = 0, suffix = 0;
            int length = Math.Min(before.Length, after.Length);
            while (prefix < length && before[prefix] == after[prefix]) prefix++;
            while (suffix < length - prefix && before[before.Length - suffix - 1] == after[after.Length - suffix - 1]) suffix++;
            for (int i = mentions.Count - 1; i >= 0; --i)
            {
                var mention = mentions[i];
                if (mention.End <= prefix) continue;
                if (mention.Start >= before.Length - suffix) mention.Start += after.Length - before.Length;
                else mentions.RemoveAt(i);
            }
        }
    }
}
