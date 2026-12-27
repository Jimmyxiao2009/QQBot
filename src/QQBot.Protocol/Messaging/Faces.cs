using System;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using System.Globalization;

namespace QQBot.Protocol.Messaging
{
    public sealed class Face
    {
        public Face(int id, string name, string glyph, bool bundled = true)
        {
            Id = id;
            Name = name;
            Glyph = glyph;
        }

        /// <summary>QQ face index carried in the Face elem (msg elem 2, field 1).</summary>
        public int Id { get; }
        public string Name { get; }
        public string Glyph { get; }
        public string Token => "[" + Name + "]";
    }

    /// <summary>
    /// Classic QQ small faces (id -> Assets\Faces\{id}.png). Ids follow the classic QQ / MiraiGo
    /// face map (0 惊讶 … 14 微笑 … 76 赞 77 踩, 178 滑稽, 277 狗头).
    /// </summary>
    public static class Faces
    {
        static readonly List<Face> Bundled = new List<Face>
        {
            new Face(14, "微笑", "\U0001F642"), new Face(1, "撇嘴", "\U0001F612"), new Face(2, "色", "\U0001F60D"),
            new Face(3, "发呆", "\U0001F633"), new Face(4, "得意", "\U0001F60E"), new Face(5, "流泪", "\U0001F622"),
            new Face(6, "害羞", "\U0001F60A"), new Face(7, "闭嘴", "\U0001F636"), new Face(8, "睡", "\U0001F634"),
            new Face(9, "大哭", "\U0001F62D"), new Face(10, "尴尬", "\U0001F605"), new Face(11, "发怒", "\U0001F621"),
            new Face(12, "调皮", "\U0001F61C"), new Face(13, "呲牙", "\U0001F601"), new Face(0, "惊讶", "\U0001F62E"),
            new Face(15, "难过", "\U0001F61E"), new Face(96, "冷汗", "\U0001F630"), new Face(18, "抓狂", "\U0001F62B"),
            new Face(19, "吐", "\U0001F637"), new Face(20, "偷笑", "\U0001F606"), new Face(21, "可爱", "\U0001F61A"),
            new Face(22, "白眼", "\U0001F611"), new Face(23, "傲慢", "\U0001F624"), new Face(24, "饥饿", "\U0001F60B"),
            new Face(25, "困", "\U0001F62A"), new Face(26, "惊恐", "\U0001F631"), new Face(27, "流汗", "\U0001F613"),
            new Face(28, "憨笑", "\U0001F604"), new Face(30, "奋斗", "\U0001F4AA"), new Face(31, "咒骂", "\U0001F620"),
            new Face(32, "疑问", "\u2753"), new Face(33, "嘘", "\U0001F64A"), new Face(34, "晕", "\U0001F635"),
            new Face(38, "敲打", "\U0001F528"), new Face(39, "再见", "\U0001F44B"), new Face(178, "滑稽", "\U0001F60F"),
            new Face(277, "狗头", "\U0001F436"), new Face(53, "蛋糕", "\U0001F382"), new Face(59, "便便", "\U0001F4A9"),
            new Face(60, "咖啡", "\u2615"), new Face(63, "玫瑰", "\U0001F339"), new Face(66, "爱心", "\u2764"),
            new Face(67, "心碎", "\U0001F494"), new Face(69, "礼物", "\U0001F381"), new Face(74, "太阳", "\u2600"),
            new Face(75, "月亮", "\U0001F319"), new Face(76, "赞", "\U0001F44D"), new Face(77, "踩", "\U0001F44E"),
            new Face(79, "胜利", "\u270C"),
        };

        public static IReadOnlyList<Face> All { get; } = Bundled.Concat(new Face[]
        {
            new Face(16, "酷", "😎", false),
            new Face(29, "悠闲", "😌", false),
            new Face(35, "折磨", "😫", false),
            new Face(36, "衰", "😞", false),
            new Face(37, "骷髅", "💀", false),
            new Face(41, "发抖", "😖", false),
            new Face(42, "爱情", "💑", false),
            new Face(43, "跳跳", "💃", false),
            new Face(46, "猪头", "🐷", false),
            new Face(49, "拥抱", "🤗", false),
            new Face(54, "闪电", "⚡", false),
            new Face(55, "炸弹", "💣", false),
            new Face(56, "刀", "🔪", false),
            new Face(57, "足球", "⚽", false),
            new Face(61, "饭", "🍚", false),
            new Face(64, "凋谢", "🥀", false),
            new Face(78, "握手", "🤝", false),
            new Face(85, "飞吻", "😘", false),
            new Face(86, "怄火", "😡", false),
            new Face(89, "西瓜", "🍉", false),
            new Face(97, "擦汗", "😅", false),
            new Face(98, "抠鼻", "👃", false),
            new Face(99, "鼓掌", "👏", false),
            new Face(100, "糗大了", "😓", false),
            new Face(101, "坏笑", "😏", false),
            new Face(102, "左哼哼", "😤", false),
            new Face(103, "右哼哼", "😤", false),
            new Face(104, "哈欠", "😪", false),
            new Face(105, "鄙视", "👎", false),
            new Face(106, "委屈", "😢", false),
            new Face(107, "快哭了", "😥", false),
            new Face(108, "阴险", "😈", false),
            new Face(109, "亲亲", "😘", false),
            new Face(110, "吓", "😱", false),
            new Face(111, "可怜", "🥺", false),
            new Face(112, "菜刀", "🔪", false),
            new Face(113, "啤酒", "🍺", false),
            new Face(114, "篮球", "🏀", false),
            new Face(115, "乒乓", "🏓", false),
            new Face(116, "示爱", "💌", false),
            new Face(117, "瓢虫", "🐞", false),
            new Face(118, "抱拳", "🙏", false),
            new Face(119, "勾引", "☝", false),
            new Face(120, "拳头", "👊", false),
            new Face(121, "差劲", "👎", false),
            new Face(122, "爱你", "💕", false),
            new Face(123, "NO", "🙅", false),
            new Face(124, "OK", "👌", false),
            new Face(125, "转圈", "💫", false),
            new Face(126, "磕头", "🙇", false),
            new Face(127, "回头", "👀", false),
            new Face(128, "跳绳", "🏃", false),
            new Face(129, "挥手", "👋", false),
            new Face(130, "激动", "😁", false),
            new Face(131, "街舞", "💃", false),
            new Face(132, "献吻", "💋", false),
            new Face(133, "左太极", "☯", false),
            new Face(134, "右太极", "☯", false),
            new Face(136, "双喜", "囍", false),
            new Face(137, "鞭炮", "🎉", false),
            new Face(138, "灯笼", "🏮", false),
            new Face(140, "K歌", "🎤", false),
            new Face(144, "喝彩", "🎉", false),
            new Face(145, "祈祷", "🙏", false),
            new Face(146, "爆筋", "💢", false),
            new Face(147, "棒棒糖", "🍭", false),
            new Face(148, "喝奶", "🍼", false),
            new Face(151, "飞机", "✈", false),
            new Face(158, "钞票", "💵", false),
            new Face(168, "药", "💊", false),
            new Face(169, "手枪", "🔫", false),
            new Face(171, "茶", "🍵", false),
            new Face(172, "眨眼睛", "😉", false),
            new Face(173, "泪奔", "😭", false),
            new Face(174, "无奈", "😓", false),
            new Face(175, "卖萌", "😋", false),
            new Face(176, "小纠结", "😖", false),
            new Face(177, "喷血", "😳", false),
            new Face(179, "doge", "🐶", false),
            new Face(180, "惊喜", "😃", false),
            new Face(181, "骚扰", "👻", false),
            new Face(182, "笑哭", "😂", false),
            new Face(183, "我最美", "💅", false),
            new Face(184, "河蟹", "🦀", false),
            new Face(185, "羊驼", "🐑", false),
            new Face(187, "幽灵", "👻", false),
            new Face(188, "蛋", "🍳", false),
            new Face(190, "菊花", "🌼", false),
            new Face(192, "红包", "🧧", false),
            new Face(193, "大笑", "😆", false),
            new Face(194, "不开心", "😞", false),
            new Face(197, "冷漠", "😐", false),
            new Face(198, "呃", "😅", false),
            new Face(199, "好棒", "👍", false),
            new Face(200, "拜托", "🙏", false),
            new Face(201, "点赞", "👍", false),
            new Face(202, "无聊", "😑", false),
            new Face(203, "托脸", "😌", false),
            new Face(204, "吃", "😋", false),
            new Face(205, "送花", "🌷", false),
            new Face(206, "害怕", "😨", false),
            new Face(207, "花痴", "😍", false),
            new Face(208, "小样儿", "😏", false),
            new Face(210, "飙泪", "😭", false),
            new Face(211, "我不看", "🙈", false),
            new Face(212, "托腮", "🤔", false),
            new Face(214, "啵啵", "😘", false),
            new Face(215, "糊脸", "😵", false),
            new Face(216, "拍头", "👋", false),
            new Face(217, "扯一扯", "👂", false),
            new Face(218, "舔一舔", "😛", false),
            new Face(219, "蹭一蹭", "😽", false),
            new Face(220, "拽炸天", "😎", false),
            new Face(221, "顶呱呱", "👍", false),
            new Face(222, "抱抱", "🤗", false),
            new Face(223, "暴击", "💥", false),
            new Face(224, "开枪", "🔫", false),
            new Face(225, "撩一撩", "😉", false),
            new Face(226, "拍桌", "💢", false),
            new Face(227, "拍手", "👏", false),
            new Face(228, "恭喜", "🎉", false),
            new Face(229, "干杯", "🍻", false),
            new Face(230, "嘲讽", "😏", false),
            new Face(231, "哼", "😤", false),
            new Face(232, "佛系", "😌", false),
            new Face(233, "掐一掐", "👌", false),
            new Face(234, "惊呆", "😲", false),
            new Face(235, "颤抖", "😨", false),
            new Face(236, "啃头", "😬", false),
            new Face(237, "偷看", "👀", false),
            new Face(238, "扇脸", "✋", false),
            new Face(239, "原谅", "🍃", false),
            new Face(240, "喷脸", "💦", false),
            new Face(241, "生日快乐", "🎂", false),
            new Face(242, "头撞击", "💥", false),
            new Face(243, "甩头", "😵", false),
            new Face(244, "扔狗", "🐕", false),
            new Face(245, "加油必胜", "✌", false),
            new Face(246, "加油抱抱", "🤗", false),
            new Face(247, "口罩护体", "😷", false),
            new Face(260, "搬砖中", "👷", false),
            new Face(261, "忙到飞起", "💨", false),
            new Face(262, "脑阔疼", "😣", false),
            new Face(263, "沧桑", "😩", false),
            new Face(264, "捂脸", "🤦", false),
            new Face(265, "辣眼睛", "🙈", false),
            new Face(266, "哦哟", "😯", false),
            new Face(267, "头秃", "👴", false),
            new Face(268, "问号脸", "❓", false),
            new Face(269, "暗中观察", "👀", false),
            new Face(270, "emm", "😶", false),
            new Face(271, "吃瓜", "🍉", false),
            new Face(272, "呵呵哒", "😅", false),
            new Face(273, "我酸了", "🍋", false),
            new Face(274, "太南了", "😩", false),
            new Face(276, "辣椒酱", "🌶", false),
            new Face(278, "汗", "😓", false),
            new Face(279, "打脸", "✋", false),
            new Face(280, "击掌", "🙌", false),
            new Face(281, "无眼笑", "😆", false),
            new Face(282, "敬礼", "敬礼", false),
            new Face(283, "狂笑", "🤣", false),
            new Face(284, "面无表情", "😐", false),
            new Face(285, "摸鱼", "🐟", false),
            new Face(286, "魔鬼笑", "😈", false),
            new Face(287, "哦", "😮", false),
            new Face(288, "请", "💁", false),
            new Face(289, "睁眼", "👀", false),
            new Face(290, "敲开心", "😄", false),
            new Face(291, "震惊", "😱", false),
            new Face(292, "让我康康", "👀", false),
            new Face(293, "摸锦鲤", "🐟", false),
            new Face(294, "期待", "😍", false),
            new Face(295, "拿到红包", "🧧", false),
            new Face(296, "真好", "😊", false),
            new Face(297, "拜谢", "🙏", false),
            new Face(298, "元宝", "💰", false),
            new Face(299, "牛啊", "🐮", false),
            new Face(300, "胖三斤", "🐷", false),
            new Face(305, "右亲亲", "😘", false),
            new Face(306, "牛气冲天", "🐂", false),
            new Face(307, "喵喵", "🐱", false),
            new Face(310, "新年烟花", "🎆", false),
            new Face(311, "打call", "📣", false),
            new Face(312, "变形", "🤖", false),
            new Face(313, "嗑到了", "💕", false),
            new Face(314, "仔细分析", "🔍", false),
            new Face(315, "加油", "💪", false),
            new Face(316, "我没事", "😅", false),
            new Face(317, "菜汪", "🐶", false),
            new Face(318, "崇拜", "😍", false),
            new Face(319, "比心", "💕", false),
            new Face(320, "庆祝", "🎉", false),
            new Face(321, "老色痞", "😏", false),
            new Face(322, "拒绝", "🙅", false),
            new Face(323, "嫌弃", "😒", false),
            new Face(324, "吃糖", "🍬", false),
            new Face(325, "惊吓", "😱", false),
            new Face(326, "生气", "😡", false),
            new Face(327, "加一", "➕", false),
            new Face(328, "错号", "❌", false),
            new Face(329, "对号", "✔", false),
            new Face(330, "完成", "✅", false),
            new Face(331, "明白", "👌", false),
            new Face(332, "举牌", "📋", false),
            new Face(333, "烟花", "🎆", false),
            new Face(334, "虎虎生威", "🐯", false),
            new Face(335, "绿马护体", "🐴", false),
            new Face(336, "豹富", "🐆", false),
            new Face(337, "花朵脸", "🌸", false),
            new Face(338, "我想开了", "😁", false),
            new Face(339, "舔屏", "😋", false),
            new Face(340, "热化了", "😓", false),
            new Face(341, "打招呼", "👋", false),
            new Face(342, "酸Q", "😅", false),
            new Face(343, "我方了", "😳", false),
            new Face(344, "大怨种", "😫", false),
            new Face(345, "红包多多", "🧧", false),
            new Face(346, "你真棒棒", "👍", false),
            new Face(347, "大展宏兔", "🐰", false),
            new Face(348, "福萝卜", "🥕", false),
            new Face(350, "贴贴", "💞", false),
            new Face(351, "敲敲", "🔨", false),
            new Face(352, "咦", "😯", false),
            new Face(353, "拜托啦", "🙏", false),
            new Face(355, "耶", "✌", false),
            new Face(356, "666", "666", false),
            new Face(357, "裂开", "💔", false),
        }).ToArray();

        static readonly Dictionary<string, Face> ByName = All.ToDictionary(f => f.Name);
        static readonly Dictionary<int, Face> ById = All.ToDictionary(f => f.Id);

        public static Face? Find(string? name)
        {
            if (name == "汪汪") name = "狗头";
            if (name == "斜眼笑") name = "滑稽";
            return name != null && ByName.TryGetValue(name, out var face) ? face : null;
        }

        public static Face? FindById(int id) => ById.TryGetValue(id, out var face) ? face : null;

        public static int BackspaceStart(string text, int cursor)
        {
            if (cursor <= 0) return 0;
            if (text[cursor - 1] == ']')
            {
                int open = text.LastIndexOf('[', cursor - 1);
                if (open >= 0 && Find(text.Substring(open + 1, cursor - open - 2)) != null) return open;
            }
            var offsets = StringInfo.ParseCombiningCharacters(text.Substring(0, cursor));
            return offsets[offsets.Length - 1];
        }

        public static string? GetName(int id, string? fallbackName = null)
        {
            var face = FindById(id);
            if (face != null) return face.Name;
            if (!string.IsNullOrWhiteSpace(fallbackName))
            {
                string clean = fallbackName.Trim().TrimStart('/').Trim('[', ']');
                if (clean.Length > 0) return clean;
            }
            return null;
        }

        public static string GetToken(int id, string? fallbackName = null)
        {
            string? name = GetName(id, fallbackName);
            return string.IsNullOrEmpty(name) ? "[表情]" : "[" + name + "]";
        }

        /// <summary>Keeps face tokens readable for one-line previews.</summary>
        public static string ToPlain(string? text)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains("[")) return text ?? string.Empty;
            var result = new StringBuilder();
            foreach (var part in Split(text)) result.Append(part.Face?.Glyph ?? part.Text);
            return result.ToString();
        }

        public readonly struct Part
        {
            public readonly string? Text;
            public readonly Face? Face;

            public Part(string? text, Face? face)
            {
                Text = text;
                Face = face;
            }
        }

        public static IEnumerable<Part> Split(string text)
        {
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '[') continue;
                int end = text.IndexOf(']', i + 1, Math.Min(10, text.Length - i - 1));
                if (end < 0 || end - i > 10) continue;
                var face = Find(text.Substring(i + 1, end - i - 1));
                if (face == null) continue;
                if (i > start) yield return new Part(text.Substring(start, i - start), null);
                yield return new Part(null, face);
                start = end + 1;
                i = end;
            }
            if (start < text.Length) yield return new Part(text.Substring(start), null);
        }
    }

}
