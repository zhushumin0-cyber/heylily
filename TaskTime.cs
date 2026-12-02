using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Heylily
{
    internal static class TaskTime
    {
        const string Digits = "[0-9零〇一二两三四五六七八九十]{1,3}";
        static readonly Regex clock = new Regex(@"(?<period>上午|下午|早上|晚上|中午|凌晨)?\s*(?:(?<h>\d{1,2})\s*[:：.]\s*(?<m>\d{1,2})(?:\s*[:：]\s*(?<s>\d{1,2}))?|(?<h>" + Digits + @")\s*点\s*(?<half>半)|(?<h>" + Digits + @")\s*[点時时]\s*(?:(?<m>" + Digits + @")\s*分|(?<m>" + Digits + @")(?![0-9零〇一二两三四五六七八九十秒]))?\s*(?:(?<s>" + Digits + @")\s*秒)?)");

        internal static Match Find(string text) { return clock.Match(text ?? ""); }

        internal static bool TryParse(Match match, out string time)
        {
            time = null;
            if (!match.Success) return false;
            int hours = Number(match.Groups["h"].Value), minutes = Number(match.Groups["m"].Value), seconds = Number(match.Groups["s"].Value);
            if (match.Groups["half"].Success) minutes = 30;
            string period = match.Groups["period"].Value;
            if (period.Length != 0)
            {
                if (hours < 1 || hours > 12) return false;
                if (period == "下午" || period == "晚上" || period == "中午" && hours < 7) hours = hours % 12 + 12;
                else if (hours == 12 && period != "中午") hours = 0;
            }
            if (hours < 0 || hours > 23 || minutes < 0 || minutes > 59 || seconds < 0 || seconds > 59) return false;
            time = new TimeSpan(hours, minutes, seconds).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
            return true;
        }

        static int Number(string text)
        {
            if (text.Length == 0) return 0;
            int number;
            if (Int32.TryParse(text, out number)) return number;
            text = text.Replace('〇', '零').Replace('两', '二');
            int ten = text.IndexOf('十');
            if (ten >= 0)
            {
                int before = ten == 0 ? 1 : "零一二三四五六七八九".IndexOf(text[0]);
                int after = ten == text.Length - 1 ? 0 : "零一二三四五六七八九".IndexOf(text[ten + 1]);
                return before < 0 || after < 0 ? -1 : before * 10 + after;
            }
            number = 0;
            foreach (char ch in text) { int digit = "零一二三四五六七八九".IndexOf(ch); if (digit < 0) return -1; number = number * 10 + digit; }
            return number;
        }

        internal static string Day(string due) { return String.IsNullOrEmpty(due) ? null : due.Length >= 10 ? due.Substring(0, 10) : due; }
        internal static string Time(string due) { return due != null && due.Length == 19 ? due.Substring(11) : null; }
        internal static string Combine(string day, string time) { return time == null ? day : day + " " + time; }
        internal static bool TryReadDue(string due, out DateTime at)
        {
            return DateTime.TryParseExact(due, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
        }
    }
}
