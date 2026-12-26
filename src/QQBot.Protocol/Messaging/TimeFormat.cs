using System;
using System.Globalization;

namespace QQBot.Protocol.Messaging
{
    public static class TimeFormat
    {
        static readonly string[] WeekDays = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };

        public static string Clock(DateTimeOffset time) => time == default(DateTimeOffset)
            ? string.Empty : time.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

        public static string ChatDay(DateTimeOffset time)
        {
            if (time == default(DateTimeOffset)) return string.Empty;
            var date = time.ToLocalTime();
            return date.ToString("yyyy年M月d日", CultureInfo.InvariantCulture) + "  " + WeekDays[(int)date.DayOfWeek];
        }

        /// <summary>Compact time for lists: 10:24, 昨天, 周三, 12/01.</summary>
        public static string Short(DateTimeOffset time)
        {
            if (time == default(DateTimeOffset)) return string.Empty;
            var local = time.ToLocalTime();
            var today = DateTimeOffset.Now.Date;
            var day = local.Date;
            if (day == today) return Clock(time);
            if (day == today.AddDays(-1)) return "昨天";
            if (day < today && day > today.AddDays(-7)) return WeekDays[(int)local.DayOfWeek];
            if (local.Year == today.Year) return local.ToString("M/d", CultureInfo.InvariantCulture);
            return local.ToString("yyyy/M/d", CultureInfo.InvariantCulture);
        }

        /// <summary>Time with date when it is not today: 10:24, 昨天 10:24, 12月1日 10:24.</summary>
        public static string Detail(DateTimeOffset time)
        {
            if (time == default(DateTimeOffset)) return string.Empty;
            var local = time.ToLocalTime();
            var today = DateTimeOffset.Now.Date;
            var day = local.Date;
            if (day == today) return Clock(time);
            if (day == today.AddDays(-1)) return "昨天 " + Clock(time);
            if (local.Year == today.Year) return local.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
            return local.ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);
        }

        public static string Size(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("0.#") + " MB";
            return (bytes / 1024.0 / 1024 / 1024).ToString("0.##") + " GB";
        }
    }
}
