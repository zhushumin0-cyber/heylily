using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

namespace Heylily
{
    public sealed class DeskItem
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Source { get; set; }
        public string Result { get; set; }
        public string Notes { get; set; }
        public string Status { get; set; }
        public DateTime Created { get; set; }
        public string DueDate { get; set; }
        public string RemindedDueDate { get; set; }
        public override string ToString() { return Status + " · " + Title; }
    }

    internal sealed class TaskDesk
    {
        readonly string path;
        readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 8000000 };
        internal TaskDesk(string file = null) { path = file ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Heylily", "tasks.json"); }

        internal List<DeskItem> Read()
        {
            if (!File.Exists(path)) return new List<DeskItem>();
            var value = serializer.Deserialize<List<DeskItem>>(File.ReadAllText(path));
            return value ?? new List<DeskItem>();
        }

        internal DeskItem Add(string title, string source, string result = null, string dueDate = null, string notes = null)
        {
            var tasks = Read();
            var item = new DeskItem { Id = Guid.NewGuid().ToString("N"), Title = title, Source = source, Result = result, Status = result == null ? "待处理" : "已完成", Created = DateTime.UtcNow, DueDate = dueDate, Notes = notes };
            tasks.Insert(0, item);
            Save(tasks);
            return item;
        }

        internal List<DeskItem> TakeDueReminders(DateTime started, DateTime now)
        {
            var tasks = Read();
            var due = new List<DeskItem>();
            foreach (var task in tasks)
            {
                DateTime at;
                if (task.Status != "待处理" || task.DueDate == task.RemindedDueDate
                    || !TaskTime.TryReadDue(task.DueDate, out at) || at < started || at > now) continue;
                task.RemindedDueDate = task.DueDate;
                due.Add(task);
            }
            if (due.Count != 0) Save(tasks);
            return due.OrderBy(task => task.DueDate, StringComparer.Ordinal).ToList();
        }

        internal void Change(string id, string state)
        {
            var tasks = Read();
            var item = tasks.SingleOrDefault(row => row.Id == id);
            if (item == null) return;
            if (state == "删除") tasks.Remove(item); else item.Status = state;
            Save(tasks);
        }

        void Update(string id, string title, string notes, string due = null, bool changeDue = false)
        {
            var tasks = Read();
            var item = tasks.SingleOrDefault(row => row.Id == id);
            if (item == null) throw new InvalidOperationException("该任务已经被删除。");
            item.Title = title; item.Notes = notes;
            if (changeDue) SetDue(item, due);
            Save(tasks);
        }

        internal DeskItem Amend(string id, string state, string due, string note)
        {
            var tasks = Read();
            var item = tasks.SingleOrDefault(row => row.Id == id);
            if (item == null) throw new InvalidOperationException("该任务已经被删除。");
            if (state != null) item.Status = state;
            if (due != null) SetDue(item, due);
            if (note != null)
            {
                string previous = item.Notes ?? "";
                if (previous.Length + note.Length > 3999) throw new InvalidOperationException("备注已达长度上限。");
                item.Notes = previous.Length == 0 ? note : previous + "\n" + note;
            }
            Save(tasks);
            return item;
        }

        static void SetDue(DeskItem item, string due)
        {
            if (item.DueDate == due) return;
            item.DueDate = due;
            item.RemindedDueDate = null;
        }

        void Save(List<DeskItem> items)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string staged = path + ".next";
            File.WriteAllText(staged, serializer.Serialize(items));
            if (File.Exists(path)) File.Replace(staged, path, null); else File.Move(staged, path);
        }

        internal bool Offer(Window owner, string initial, string source, bool notify = true)
        {
            bool added = EditDialog(owner, initial, "", null, "新建本地待办", "创建待办", delegate(string title, string notes, string due)
            {
                Add(title, source, dueDate: due, notes: notes);
            });
            if (added && notify) MessageBox.Show(owner, "已加入本地任务列表。", "Lily");
            return added;
        }

        static bool EditDialog(Window owner, string initial, string initialNotes, string initialDue, string title, string action, Action<string, string, string> save)
        {
            var dialog = new Window { Owner = owner, Title = title, Width = 465, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
            var content = new StackPanel { Margin = new Thickness(14) };
            string text = initial ?? "";
            var goal = new TextBox { Text = text.Length > 800 ? text.Substring(0, 800) : text, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Height = 70, MaxLength = 800, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var notesBox = new TextBox { Text = initialNotes ?? "", TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Height = 90, MaxLength = 4000, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var duePicker = new DatePicker { HorizontalAlignment = HorizontalAlignment.Left };
            DateTime parsed;
            if (DateTime.TryParseExact(TaskTime.Day(initialDue), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)) duePicker.SelectedDate = parsed;
            var dueClock = new TextBox { Text = TaskTime.Time(initialDue) ?? "", Width = 108, MaxLength = 8, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(4), ToolTip = "例如 15:35:20，可留空" };
            var submit = new Button { Content = action, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 7, 0, 0) };
            content.Children.Add(new TextBlock { Text = "任务内容（由你处理）", Margin = new Thickness(0, 0, 0, 7) });
            content.Children.Add(goal);
            content.Children.Add(new TextBlock { Text = "日期（可留空）", Margin = new Thickness(0, 8, 0, 5) });
            content.Children.Add(duePicker);
            content.Children.Add(new TextBlock { Text = "时间 HH:mm:ss（可留空）", Margin = new Thickness(0, 8, 0, 5) });
            content.Children.Add(dueClock);
            if (initialNotes != null)
            {
                content.Children.Add(new TextBlock { Text = "备注", Margin = new Thickness(0, 8, 0, 5) });
                content.Children.Add(notesBox);
            }
            content.Children.Add(submit);
            goal.TextChanged += delegate { submit.IsEnabled = !String.IsNullOrWhiteSpace(goal.Text); };
            submit.IsEnabled = !String.IsNullOrWhiteSpace(goal.Text);
            dialog.Loaded += delegate { goal.Focus(); goal.CaretIndex = goal.Text.Length; };
            submit.Click += delegate
            {
                if (String.IsNullOrWhiteSpace(goal.Text) || goal.Text.Length > 800) return;
                string day = duePicker.SelectedDate.HasValue ? duePicker.SelectedDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
                string time = null;
                if (!String.IsNullOrWhiteSpace(dueClock.Text))
                {
                    var value = dueClock.Text.Trim(); var match = TaskTime.Find(value);
                    if (day == null || !match.Success || match.Index != 0 || match.Length != value.Length || !TaskTime.TryParse(match, out time))
                    { MessageBox.Show(dialog, "请在填写时间前选择日期，并按 15:35:20 的格式填写时间。", "Lily"); return; }
                }
                try { save(goal.Text.Trim(), notesBox.Text.Trim(), TaskTime.Combine(day, time)); dialog.DialogResult = true; }
                catch (Exception) { MessageBox.Show(dialog, "无法保存本地任务，请检查记录和存储权限。", "Lily"); }
            };
            dialog.Content = content;
            return dialog.ShowDialog() == true;
        }

        internal void Show(Window owner)
        {
            var dialog = new Window { Owner = owner, Title = "Lily · 任务", Width = 590, Height = 430, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
            var panel = new DockPanel { Margin = new Thickness(13) };
            var list = new ListBox { Height = 170, Margin = new Thickness(0, 0, 0, 6) };
            var detail = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var row = new WrapPanel();
            DockPanel.SetDock(list, Dock.Top); panel.Children.Add(list); DockPanel.SetDock(row, Dock.Bottom); panel.Children.Add(row); panel.Children.Add(detail);
            var create = new Button { Content = "新建待办", Margin = new Thickness(0, 5, 6, 0), Padding = new Thickness(8, 4, 8, 4) };
            var edit = new Button { Content = "编辑内容和备注", IsEnabled = false, Margin = new Thickness(0, 5, 6, 0), Padding = new Thickness(8, 4, 8, 4) };
            row.Children.Add(create); row.Children.Add(edit);
            var states = new[] { "暂停", "待处理", "已完成", "取消", "删除" };
            var buttons = new List<Button>();
            Action<string> refresh = delegate(string selectedId)
            {
                var tasks = Read();
                list.ItemsSource = tasks;
                list.SelectedItem = tasks.FirstOrDefault(item => item.Id == selectedId);
            };
            create.Click += delegate
            {
                if (!Offer(dialog, "", "任务面板", false)) return;
                try { refresh(null); list.SelectedIndex = 0; }
                catch (Exception) { detail.Text = "本地任务暂不可读取。"; }
            };
            edit.Click += delegate
            {
                var item = list.SelectedItem as DeskItem;
                if (item == null || !EditDialog(dialog, item.Title, item.Notes ?? "", item.DueDate, "编辑任务", "保存修改", delegate(string title, string notes, string due)
                {
                    Update(item.Id, title, notes, due, true);
                })) return;
                try { refresh(item.Id); }
                catch (Exception) { detail.Text = "本地任务暂不可读取。"; }
            };
            foreach (var state in states)
            {
                var button = new Button { Content = state == "待处理" ? "恢复为待处理" : state == "已完成" ? "标记完成" : state, IsEnabled = false, Margin = new Thickness(0, 5, 6, 0), Padding = new Thickness(8, 4, 8, 4) };
                row.Children.Add(button); buttons.Add(button);
                button.Click += delegate
                {
                    var item = list.SelectedItem as DeskItem;
                    if (item == null) return;
                    if (state == "删除" && MessageBox.Show(dialog, "删除这条任务记录？", "删除任务", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                    try { Change(item.Id, state); refresh(item.Id); }
                    catch (Exception) { MessageBox.Show(dialog, "无法更新本地任务。", "Lily"); }
                };
            }
            list.SelectionChanged += delegate
            {
                var item = list.SelectedItem as DeskItem;
                edit.IsEnabled = item != null;
                foreach (var button in buttons) button.IsEnabled = item != null;
                detail.Text = item == null ? "" : item.Title + "\n\n来源：" + item.Source
                    + (String.IsNullOrWhiteSpace(item.DueDate) ? "" : "\n\n待办时间：" + item.DueDate)
                    + (String.IsNullOrWhiteSpace(item.Notes) ? "" : "\n\n备注：" + item.Notes)
                    + (String.IsNullOrWhiteSpace(item.Result) ? "" : "\n\n" + item.Result);
            };
            try { refresh(null); }
            catch (Exception) { detail.Text = "本地任务暂不可读取。"; }
            dialog.Content = panel; dialog.ShowDialog();
        }

        internal static bool SelfTest()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "desk-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var store = new TaskDesk(path); store.Add("补充兼容性测试", "会议");
                var id = store.Read().Single().Id;
                store.Change(id, "暂停");
                store.Update(id, "补充 Office 兼容性测试", "从样例开始");
                var edited = store.Read().Single();
                store.Add("网页整理", "网页", "整理结果");
                var generated = store.Read().First();
                store.Update(generated.Id, "网页笔记", "补充细节");
                return edited.Status == "暂停" && edited.Title == "补充 Office 兼容性测试" && edited.Notes == "从样例开始"
                    && store.Read().First().Result == "整理结果" && store.Read().First().Status == "已完成"
                    && CheckReminders(store, path);
            }
            finally { File.Delete(path); File.Delete(path + ".next"); }
        }

        static bool CheckReminders(TaskDesk store, string path)
        {
            var started = new DateTime(2026, 12, 2, 15, 35, 0);
            var firstDue = started.AddSeconds(20);
            var task = store.Add("处理微信消息", "聊天", dueDate: "2026-12-02 15:35:20");
            store.Add("只有日期", "任务面板", dueDate: "2026-12-02");
            store.Add("启动前已过期", "任务面板", dueDate: "2026-12-02 15:34:59");
            var inactive = store.Add("暂停任务", "任务面板", dueDate: task.DueDate);
            store.Change(inactive.Id, "暂停");
            var finished = store.Add("完成任务", "任务面板", dueDate: task.DueDate);
            store.Change(finished.Id, "已完成");
            var cancelled = store.Add("取消任务", "任务面板", dueDate: task.DueDate);
            store.Change(cancelled.Id, "取消");
            if (store.TakeDueReminders(started, firstDue.AddSeconds(-1)).Count != 0
                || !store.TakeDueReminders(started, firstDue).Select(item => item.Id).SequenceEqual(new[] { task.Id })) return false;
            var reopened = new TaskDesk(path);
            if (reopened.TakeDueReminders(started, firstDue.AddSeconds(1)).Count != 0) return false;
            reopened.Amend(task.Id, null, "2026-12-02 15:35:30", null);
            return reopened.TakeDueReminders(started, firstDue.AddSeconds(15)).Select(item => item.Id).SequenceEqual(new[] { task.Id });
        }
    }
}
