using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Heylily
{
    internal sealed class TaskConversation
    {
        static readonly Regex dateWords = new Regex(@"今天|明天|后天|下(?:周|星期)[一二三四五六日天]|\d{4}-\d{1,2}-\d{1,2}|\d{1,2}\s*月\s*\d{1,2}\s*[日号]");
        readonly TaskDesk store;
        string lastId;
        List<string> shown = new List<string>();
        internal TaskConversation(TaskDesk store) { this.store = store; }

        internal string Remember(string title, DateTime today)
        {
            if (String.IsNullOrWhiteSpace(title) || title.Length > 800) return "请告诉我一条明确的待办，内容最多 800 字。";
            string date, remaining;
            if (!ReadDeadline(title, today, out date, out remaining)) return InvalidTime;
            if (date != null)
            {
                title = Regex.Replace(remaining, "^(?:需要|要|必须)\\s*", "").Trim();
                if (String.IsNullOrWhiteSpace(title)) return "你想在 " + date + " 做什么？请带上待办内容。";
            }
            var existing = store.Read().FirstOrDefault(item => item.Source == "聊天" && Active(item) && item.Title == title && (item.DueDate ?? "") == (date ?? ""));
            var task = existing ?? store.Add(title, "聊天", dueDate: date);
            lastId = task.Id;
            return (existing == null ? "已记下待办「" : "这条已经在待办里「") + task.Title + "」。" + (date == null ? "" : "待办时间是 " + date + "。") + "你可以说「我还有哪些待办」来查。";
        }

        internal const string InvalidTime = "这个时间无效。请说清楚时、分、秒，例如 15:35:20。";

        internal static bool ReadDeadline(string title, DateTime today, out string date, out string remaining)
        {
            date = ResolveDate(title, today, true);
            remaining = title;
            if (date != null)
            {
                var prefix = dateWords.Match(title);
                remaining = title.Substring(prefix.Index + prefix.Length).TrimStart(' ', '，', ',', '：', ':');
            }
            var clock = TaskTime.Find(remaining);
            if (clock.Success && clock.Index <= 1)
            {
                string time;
                if (!TaskTime.TryParse(clock, out time)) return false;
                date = TaskTime.Combine(date ?? today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), time);
                remaining = remaining.Substring(clock.Index + clock.Length).TrimStart(' ', '，', ',', '：', ':');
            }
            return true;
        }

        internal static bool IsRequest(string text)
        {
            return Parse(text) != null;
        }

        internal static string FromReminder(string text)
        {
            string clean = text.Trim().TrimEnd('。', '？', '?', '！', '!');
            int start = clean.IndexOf("提醒我", StringComparison.Ordinal);
            if (start < 0 || new[] { "不要提醒", "不用提醒", "不想", "别提醒", "怎么提醒", "为什么", "如何", "能不能不" }.Any(clean.Contains)) return null;
            string before = clean.Substring(0, start);
            string action = clean.Substring(start + 3).TrimStart(' ', '，', ',', '：', ':');
            action = Regex.Replace(action, "(?:可以吗|好不好|行不行|吗|吧)$", "").Trim();
            if (action.Length < 2 || action == "一下" || new[] { "怎么", "什么", "哪些", "是怎么" }.Any(action.StartsWith)) return null;
            var day = dateWords.Match(before); var clock = TaskTime.Find(before);
            if (!clock.Success)
            {
                var trailingClock = TaskTime.Find(action);
                if (trailingClock.Success && String.IsNullOrWhiteSpace(action.Substring(trailingClock.Index + trailingClock.Length)))
                {
                    var trailingDay = dateWords.Match(action);
                    bool includesDay = trailingDay.Success && trailingDay.Index + trailingDay.Length <= trailingClock.Index
                        && String.IsNullOrWhiteSpace(action.Substring(trailingDay.Index + trailingDay.Length, trailingClock.Index - trailingDay.Index - trailingDay.Length));
                    string task = action.Substring(0, includesDay ? trailingDay.Index : trailingClock.Index).TrimEnd();
                    if (task.Length > 1 && (includesDay || task.EndsWith("在", StringComparison.Ordinal) || task.EndsWith("，", StringComparison.Ordinal) || task.EndsWith(",", StringComparison.Ordinal)))
                    {
                        action = task.TrimEnd('在', ' ', '，', ',');
                        if (includesDay) day = trailingDay;
                        clock = trailingClock;
                    }
                }
            }
            string time;
            if (!day.Success && !clock.Success) return action;
            string prefix = (day.Success ? day.Value : "") + (clock.Success && TaskTime.TryParse(clock, out time) ? " " + time : clock.Success ? " " + clock.Value.Trim() : "");
            return (prefix.Trim() + " " + action).Trim();
        }

        internal string Handle(string text, DateTime today)
        {
            var command = Parse(text);
            if (command == null) return null;
            var all = store.Read();
            if (command.Kind == "list")
            {
                var items = all.Where(command.State == "已完成" ? (Func<DeskItem, bool>)(task => task.Status == "已完成") : Active).ToList();
                if (command.Target == "今天" || command.Target == "明天" || command.Target == "后天")
                {
                    var day = ResolveDate(command.Target, today, false);
                    items = items.Where(task => TaskTime.Day(task.DueDate) == day).ToList();
                }
                return List(items);
            }

            var candidates = Match(all, command.Target, command.Kind == "show" || command.State == "待处理");
            if (candidates.Count == 0) return "我没找到这条任务。可以说一下任务标题，或先问「我还有哪些待办」。";
            if (candidates.Count > 1) return "找到了多条可能的任务。请说任务标题，或说「把第 2 条标记完成」。\n" + List(candidates);
            var item = candidates[0]; lastId = item.Id;
            if (command.Kind == "show") return Describe(item);
            if (command.Kind == "note") return "已给「" + store.Amend(item.Id, null, null, command.Value).Title + "」补充备注。";
            if (command.Kind == "due")
            {
                string day = ResolveDate(command.Value, today, false);
                var clock = TaskTime.Find(command.Value);
                string time = null;
                if (clock.Success && !TaskTime.TryParse(clock, out time)) return "这个时间无效。请说清楚时、分、秒，例如 15:35:20。";
                if (day == null && time == null) return "请说明具体日期或时间，例如「把这条任务改到明天下午三点三十五分二十秒」。";
                day = day ?? TaskTime.Day(item.DueDate) ?? today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string due = TaskTime.Combine(day, time ?? TaskTime.Time(item.DueDate));
                return "已把「" + store.Amend(item.Id, null, due, null).Title + "」的时间改为 " + due + "。";
            }
            store.Amend(item.Id, command.State, null, null);
            return "已将「" + item.Title + "」标记为" + command.State + "。";
        }

        List<DeskItem> Match(List<DeskItem> items, string target, bool includeFinished)
        {
            target = target.Trim().Trim('「','」','“','”','"');
            var ordinal = Regex.Match(target, @"^第\s*([1-8一二三四五六七八])\s*(?:条|个)(?:任务|待办)?$");
            if (ordinal.Success)
            {
                char value = ordinal.Groups[1].Value[0]; int index = value >= '1' && value <= '8' ? value-'1' : "一二三四五六七八".IndexOf(value);
                return index >= 0 && index < shown.Count ? items.Where(item => item.Id == shown[index]).ToList() : new List<DeskItem>();
            }
            if (target == "这条任务" || target == "这条待办" || target == "这条" || target == "刚才那条" || target == "刚才的任务" || target == "刚才那个任务")
            {
                var last = items.FirstOrDefault(item => item.Id == lastId);
                if (last != null) return new List<DeskItem> { last };
                return items.Where(Active).ToList();
            }
            var allowed = items.Where(item => includeFinished || Active(item)).ToList();
            var exact = allowed.Where(item => item.Title == target).ToList();
            if (exact.Count != 0) return exact;
            target = Regex.Replace(target, "(?:那条|那个|这条|的)?(?:任务|待办)$", "").Trim();
            return target.Length == 0 ? new List<DeskItem>() : allowed.Where(item => item.Title.IndexOf(target, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
        }

        static bool Active(DeskItem task) { return task.Status == "待处理" || task.Status == "暂停"; }

        string List(List<DeskItem> items)
        {
            shown = items.Take(8).Select(item => item.Id).ToList();
            if (items.Count == 0) return "没有找到符合条件的任务。";
            return "找到 " + items.Count + " 条任务。\n" + String.Join("\n", items.Take(8).Select((item,index) => (index+1) + ". " + item.Title + "（" + item.Status + (String.IsNullOrWhiteSpace(item.DueDate) ? "" : "，" + item.DueDate) + "）"))
                + (items.Count > 8 ? "\n更多记录可以在任务面板查看。" : "");
        }

        static string Describe(DeskItem task)
        {
            return "「" + task.Title + "」目前是" + task.Status + "。" + (String.IsNullOrWhiteSpace(task.DueDate) ? "" : "日期是 " + task.DueDate + "。")
                + (String.IsNullOrWhiteSpace(task.Notes) ? "" : "备注：" + task.Notes);
        }

        sealed class Command { internal string Kind, Target, State, Value; }

        static Command Parse(string input)
        {
            string text = input.Trim().TrimEnd('？','?','。','！','!');
            var list = Regex.Match(text, @"^(?:帮我)?(?:看看|查查|列出)?(?:我)?(?:今天|明天|后天)?(?:还有什么|还有哪些|有哪些|有什么|的)?(?:未完成的)?(?:待办|任务)(?:列表|还有哪些|都有哪些)?$");
            if (list.Success || Regex.IsMatch(text, @"^(?:我)?(?:今天|明天|后天)(?:我)?(?:要做什么|有什么事要做)$")
                || new[] { "我之前交代过哪些任务", "我之前让你记的任务有哪些", "我还有什么没做", "我还有哪些事没处理" }.Contains(text)) return new Command { Kind = "list", Target = dateWords.Match(text).Value };
            if (new[] { "已完成的任务", "有哪些任务做完了", "我完成了哪些任务", "查看所有已完成任务" }.Contains(text)) return new Command { Kind = "list", State = "已完成" };
            var show = Regex.Match(text, @"^(?:看看|查看|查一下|查查)(.+?)(?:的详情|是什么)?$");
            if (show.Success && (show.Groups[1].Value.Contains("任务") || show.Groups[1].Value.Contains("待办") || show.Groups[1].Value.StartsWith("第"))) return new Command { Kind = "show", Target = show.Groups[1].Value };
            var note = Regex.Match(text, @"^给(.+?)(?:加上备注|补充备注|加个备注|备注)[：:，, ]*(.+)$");
            if (note.Success) return new Command { Kind = "note", Target = note.Groups[1].Value, Value = note.Groups[2].Value };
            var due = Regex.Match(text, @"^(?:请)?把(.+?)(?:的日期)?(?:改到|推迟到|改成)(.+)$");
            if (due.Success && (dateWords.IsMatch(due.Groups[2].Value) || TaskTime.Find(due.Groups[2].Value).Success)) return new Command { Kind = "due", Target = due.Groups[1].Value, Value = due.Groups[2].Value };
            var status = Regex.Match(text, @"^(?:请)?把(.+?)(?:的状态)?(?:标记为|标为|标记|改为)?(已完成|完成了|完成|暂停|取消|恢复|待处理)$");
            if (status.Success)
            {
                string state = status.Groups[2].Value;
                return new Command { Kind = "state", Target = status.Groups[1].Value, State = state.StartsWith("完成") || state == "已完成" ? "已完成" : state == "恢复" ? "待处理" : state };
            }
            return null;
        }

        internal static string ResolveDate(string text, DateTime today, bool initial)
        {
            var match = dateWords.Match(text);
            if (!match.Success || initial && match.Index > 1) return null;
            string value = Regex.Replace(match.Value, @"\s+", ""); DateTime day;
            if (value == "今天" || value == "明天" || value == "后天") day = today.Date.AddDays(value == "今天" ? 0 : value == "明天" ? 1 : 2);
            else if (value.StartsWith("下"))
            {
                int offset = "一二三四五六日天".IndexOf(value[value.Length-1]);
                day = today.Date.AddDays(7 - ((int)today.DayOfWeek + 6) % 7 + Math.Min(offset, 6));
            }
            else if (value.Contains("月"))
            {
                string complete = today.Year + "年" + value;
                if (!DateTime.TryParseExact(complete, new[] { "yyyy年M月d日", "yyyy年M月d号" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out day)) return null;
                if (day.Date < today.Date && !DateTime.TryParseExact((today.Year+1) + "年" + value, new[] { "yyyy年M月d日", "yyyy年M月d号" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out day)) return null;
            }
            else if (!DateTime.TryParseExact(value, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)) return null;
            return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        internal static bool SelfTest()
        {
            string file = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "task-memory-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var today = new DateTime(2026,12,2);
                System.IO.File.WriteAllText(file, "[{\"Id\":\"old\",\"Title\":\"迁移旧任务\",\"Source\":\"任务面板\",\"Status\":\"取消\"}]");
                if (new TaskDesk(file).Read().Single().DueDate != null) return false;
                var first = new TaskConversation(new TaskDesk(file));
                if (!first.Remember("明天检查合同", today).Contains("2026-12-03")) return false;
                if (!first.Remember("明天检查合同", today).Contains("已经")) return false;
                if (!first.Handle("把这条任务改到 12 月 5 日", today).Contains("2026-12-05")) return false;
                if (!first.Handle("给这条任务补充备注：重点看付款条款", today).Contains("补充备注")) return false;
                var resumed = new TaskConversation(new TaskDesk(file));
                if (!resumed.Handle("我还有哪些待办？", today).Contains("检查合同") || !resumed.Handle("查看第 1 条", today).Contains("付款条款")) return false;
                if (!resumed.Handle("把第 1 条标记完成", today).Contains("已完成") || !resumed.Handle("我还有哪些待办", today).Contains("没有找到")) return false;
                if (!resumed.Remember("明天下午三点三十五分二十秒处理文件", today).Contains("2026-12-03 15:35:20")) return false;
                if (!resumed.Handle("明天我要做什么", today).Contains("处理文件") || !resumed.Handle("把这条任务改到 09:15:05", today).Contains("2026-12-03 09:15:05")) return false;
                if (!resumed.Handle("把这条任务改到下午三点半", today).Contains("15:30:00")) return false;
                string fromReminder = FromReminder("你可以在今天下午三点三十五分二十秒提醒我处理文件吗？");
                if (fromReminder != "今天 15:35:20 处理文件" || FromReminder("为什么没有提醒我？") != null || FromReminder("别提醒我整理桌面") != null) return false;
                if (FromReminder("提醒我检查合同") != "检查合同") return false;
                if (FromReminder("提醒我处理微信消息在今天下午三点半") != "今天 15:30:00 处理微信消息") return false;
                string due, title;
                if (!ReadDeadline(FromReminder("提醒我处理微信消息在下午设定的时候"), today, out due, out title) || due != null) return false;
                if (!resumed.Remember(fromReminder, today).Contains("2026-12-02 15:35:20")) return false;
                return resumed.Handle("我完成了哪些任务", today).Contains("检查合同") && !IsRequest("我还在考虑要不要检查合同");
            }
            finally { System.IO.File.Delete(file); System.IO.File.Delete(file + ".next"); }
        }
    }
}
