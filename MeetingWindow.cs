using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Heylily
{
    internal sealed class MeetingWindow : Window
    {
        readonly MeetingArchive archive;
        readonly MeetingTranscription transcriber = new MeetingTranscription();
        readonly ChatService chat;
        readonly Action<bool> quiet;
        readonly Stopwatch clock = new Stopwatch();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly TextBox name = new TextBox { MinWidth = 145, MaxLength = 100, Padding = new Thickness(5) };
        readonly TextBox query = new TextBox { MinWidth = 145, MaxLength = 80, Padding = new Thickness(5) };
        readonly TextBox notes = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 120, Padding = new Thickness(6) };
        readonly ListBox history = new ListBox { MinHeight = 82, MaxHeight = 110 };
        readonly ListBox lines = new ListBox { MinHeight = 110 };
        readonly CheckBox online = new CheckBox { Content = "同时录电脑声音", Margin = new Thickness(9, 5, 9, 0) };
        readonly CheckBox cloudLive = new CheckBox { Content = "会中云端转写", Margin = new Thickness(0, 5, 9, 0) };
        readonly Button record = Button("开始录制"), pause = Button("暂停"), stop = Button("结束"), final = Button("校正转写"), save = Button("保存纪要");
        readonly TextBlock state = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
        readonly MediaElement audio = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Height = 0, Volume = 0.8 };
        MeetingItem live, shown;
        MeetingAudio microphone, system;
        CancellationTokenSource liveCancellation;
        bool stopping, processing, fetching, usingCloud;
        int ticks;
        TimeSpan seek;

        internal MeetingWindow(ChatService chat, Action<bool> quiet, MeetingArchive localArchive = null)
        {
            this.chat = chat; this.quiet = quiet;
            archive = localArchive ?? new MeetingArchive();
            Title = "Lily · 会议"; Width = 820; Height = 650; MinWidth = 660; MinHeight = 490;
            Background = new SolidColorBrush(Color.FromRgb(246, 250, 246));
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
            var root = new DockPanel();
            DockTop(root, new TextBlock { Text = "会议记录", FontSize = 23, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
            name.ToolTip = "会议标题"; query.ToolTip = "搜索标题、转写和纪要";
            cloudLive.IsEnabled = transcriber.Configured;
            DockTop(root, Row(name, online, cloudLive, record, pause, stop)); DockTop(root, state);
            Button search = Button("搜索"), now = Button("返回当前会议"), cleanup = Button("删除所选会议"), sample = Button("载入示例会议");
            DockTop(root, Row(query, search, now, cleanup, sample)); DockTop(root, history);
            Button playback = Button("回听选中片段"), stopPlayback = Button("停止播放"), edit = Button("修改片段"), export = Button("导出 Word"), copy = Button("复制纪要"), pdf = Button("打印 / PDF"), summary = Button("生成纪要"), assign = Button("将选中文字交办");
            DockTop(root, Row(playback, stopPlayback, edit, final, summary, save, copy, export, pdf, assign));
            root.Children.Add(audio);
            var blocks = new Grid(); blocks.ColumnDefinitions.Add(new ColumnDefinition()); blocks.ColumnDefinitions.Add(new ColumnDefinition());
            blocks.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); blocks.RowDefinitions.Add(new RowDefinition());
            var transcriptLabel = new TextBlock { Text = "转写与回听", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
            var notesLabel = new TextBlock { Text = "可编辑纪要", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
            blocks.Children.Add(transcriptLabel); Grid.SetColumn(notesLabel, 1); blocks.Children.Add(notesLabel);
            lines.Margin = new Thickness(0, 5, 7, 0); notes.Margin = new Thickness(0, 5, 0, 0);
            Grid.SetRow(lines, 1); blocks.Children.Add(lines); Grid.SetColumn(notes, 1); Grid.SetRow(notes, 1); blocks.Children.Add(notes); root.Children.Add(blocks);
            Content = new Border { Background = Background, Padding = new Thickness(16), Child = root };
            record.Click += delegate { Start(); }; stop.Click += async delegate { await Stop(); }; pause.Click += async delegate
            {
                try { TogglePause(); return; }
                catch (Exception) { }
                await Stop(true); state.Text = "暂停时出现写入异常，请在归档中检查已保存的录音。";
            };
            search.Click += delegate { RefreshHistory(); }; now.Click += delegate { if (live != null) ShowItem(live); };
            cleanup.Click += delegate { DeleteShown(); };
            sample.Click += delegate
            {
                if (Busy) return;
                try
                {
                    var example = archive.Find("版本评审（示例）").FirstOrDefault(item => item.State == "示例资料");
                    if (example == null)
                    {
                        example = archive.Create("版本评审（示例）", false);
                        example.State = "示例资料";
                        example.Lines.Add(new MeetingLine { Start = 4, Speaker = "A", Track = "麦克风", Text = "先验证 Windows 版本在两台电脑上的启动和对话。" });
                        example.Lines.Add(new MeetingLine { Start = 21, Speaker = "B", Track = "麦克风", Text = "我负责整理兼容性测试清单。具体截止时间下次确认。" });
                        example.Notes = "摘要\n讨论 Windows 版本的本地验收。\n\n已确认结论\n先验证启动与对话。[00:00:04]\n\n待办\nB 整理兼容性测试清单，截止日待确认。[00:00:21]";
                        archive.Save(example);
                    }
                    RefreshHistory(); ShowItem(example); state.Text = "已载入示例转写和纪要。示例无音频，可搜索、编辑、导出或交办。";
                }
                catch (Exception) { state.Text = "无法载入示例会议，请检查本地存储。"; }
            };
            history.SelectionChanged += delegate { var item = history.SelectedItem as MeetingItem; if (item != null) ShowItem(live != null && live.Id == item.Id ? live : item); };
            final.Click += async delegate { await FinalTranscription(); }; summary.Click += async delegate { await Summarize(); };
            save.Click += delegate { if (shown != null) SaveNotes(shown); };
            edit.Click += delegate { EditLine(); }; playback.Click += delegate { Play(); }; stopPlayback.Click += delegate { audio.Stop(); };
            copy.Click += delegate { if (!String.IsNullOrWhiteSpace(notes.Text)) Clipboard.SetText(notes.Text); };
            export.Click += delegate { Export(); }; pdf.Click += delegate { Print(); };
            assign.Click += delegate
            {
                string selection = notes.SelectedText.Trim();
                if (shown == null || String.IsNullOrWhiteSpace(selection) || selection.Length > 800) { state.Text = "请在纪要里选中一条待办（不超过 800 字）。"; return; }
                new TaskDesk().Offer(this, selection, "会议 · " + shown.Title);
            };
            timer.Tick += async delegate
            {
                if (live == null) return;
                state.Text = (clock.IsRunning ? "录制中" : "已暂停") + " · " + clock.Elapsed.ToString(@"hh\:mm\:ss") + (usingCloud ? " · 已授权云端转写" : " · 音频仅保存在本机");
                if (usingCloud && clock.IsRunning && ++ticks % 10 == 0) await LiveUpdate();
            };
            audio.MediaOpened += delegate { audio.Position = seek; audio.Play(); };
            audio.MediaFailed += delegate { state.Text = "无法回听这段音频，请检查本地录音。"; };
            Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (live != null || processing || stopping) { e.Cancel = true; state.Text = "请结束录制或等待当前处理结束后再关闭。"; }
            };
            Closed += delegate { timer.Stop(); audio.Close(); };
            state.Text = "开始录制前请选择声音范围，也可以先载入示例会议。";
            RefreshHistory(); SetButtons();
        }

        internal bool Busy { get { return live != null || processing || stopping; } }

        internal void RequestStopBeforeExit()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            state.Text = live != null && !stopping ? "请先点「结束」保存这场会议，然后再退出 Lily。" : "会议资料正在处理，请等处理结束后再退出 Lily。";
        }

        static Button Button(string text) { return new Button { Content = text, Padding = new Thickness(7, 5, 7, 5), Margin = new Thickness(0, 0, 6, 3) }; }
        static void DockTop(DockPanel panel, UIElement value) { DockPanel.SetDock(value, Dock.Top); panel.Children.Add(value); }
        static WrapPanel Row(params UIElement[] items) { var row = new WrapPanel(); foreach (var item in items) row.Children.Add(item); return row; }

        void Start()
        {
            if (live != null || processing || stopping) return;
            bool useSystem = online.IsChecked == true, useCloud = transcriber.Configured && cloudLive.IsChecked == true;
            string scope = useSystem ? "默认麦克风和默认播放设备上的全部系统声音" : "默认麦克风";
            if (MessageBox.Show(this, "将录制" + scope + "。请先告知与会者并取得所需授权。\n" + (useCloud ? "录音片段将发送到已配置的转写服务。" : "本次录音只保存到本机。"), "开始会议录制？", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            try
            {
                audio.Stop(); quiet(true);
                live = archive.Create(String.IsNullOrWhiteSpace(name.Text) ? "会议 " + DateTime.Now.ToString("MM-dd HH:mm") : name.Text.Trim(), useSystem);
                microphone = new MeetingAudio(archive.Audio(live, "麦克风"), false);
                if (useSystem) system = new MeetingAudio(archive.Audio(live, "系统声音"), true);
                microphone.Start(); if (system != null) system.Start();
                liveCancellation = new CancellationTokenSource(); usingCloud = useCloud; ticks = 0;
                clock.Restart(); timer.Start(); ShowItem(live); SetButtons();
                state.Text = "正在录制 · " + scope;
            }
            catch (Exception)
            {
                StartFailed();
            }
        }

        async void StartFailed()
        {
            if (live != null) await Stop(true);
            else quiet(false);
            state.Text = "录制未正常启动。请检查默认音频设备和存储空间。";
        }

        async Task Stop(bool failed = false)
        {
            var item = live;
            if (item == null || stopping) return;
            stopping = true; clock.Stop(); timer.Stop();
            if (liveCancellation != null) liveCancellation.Cancel();
            try
            {
                var microphoneDone = microphone == null ? Task.FromResult<Exception>(null) : microphone.Stop();
                var systemDone = system == null ? Task.FromResult<Exception>(null) : system.Stop();
                var errors = await Task.WhenAll(microphoneDone, systemDone);
                item.State = failed || errors.Any(error => error != null) ? "录制有异常 · 请检查音频" : "已录制";
                archive.Save(item); state.Text = item.State + " · " + clock.Elapsed.ToString(@"hh\:mm\:ss");
            }
            catch (Exception) { state.Text = "结束时出现异常。请在本地会议归档检查已保存的录音。"; }
            finally
            {
                microphone = system = null; live = null; quiet(false); usingCloud = false; stopping = false;
                if (liveCancellation != null) liveCancellation.Dispose(); liveCancellation = null;
                RefreshHistory(); if (shown == item) ShowItem(item); SetButtons();
            }
        }

        void TogglePause()
        {
            if (live == null || stopping) return;
            bool suspend = clock.IsRunning;
            microphone.Pause(suspend); if (system != null) system.Pause(suspend);
            if (suspend) clock.Stop(); else clock.Start();
            pause.Content = suspend ? "继续" : "暂停";
        }

        async Task LiveUpdate()
        {
            if (fetching || live == null || liveCancellation == null) return;
            fetching = true;
            var item = live; var token = liveCancellation.Token;
            try
            {
                var tasks = new[] { SendChunk(microphone, "麦克风", token), SendChunk(system, "系统声音", token) };
                var changes = await Task.WhenAll(tasks);
                if (item != live || token.IsCancellationRequested) return;
                item.Lines.AddRange(changes.SelectMany(result => result));
                item.Lines = item.Lines.OrderBy(line => line.Start).ToList();
                archive.Save(item); if (shown == item) UpdateLines();
            }
            catch (Exception) { if (item == live && !token.IsCancellationRequested) state.Text = "实时转写暂不可用，录音继续保存到本机。"; }
            finally { fetching = false; }
        }

        Task<List<MeetingLine>> SendChunk(MeetingAudio source, string track, CancellationToken token)
        {
            var chunk = source == null ? null : source.Pull();
            return chunk == null ? Task.FromResult(new List<MeetingLine>()) : transcriber.Send(chunk.Wav, track, chunk.Start.TotalSeconds, token);
        }

        async Task FinalTranscription()
        {
            if (live != null || shown == null || processing || !transcriber.Configured) return;
            if (MessageBox.Show(this, "把所选会议的本地录音发送给转写服务？完成后会替换这场会现有的转写文本。", "校正转写", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            var item = shown; processing = true; SetButtons();
            try
            {
                state.Text = "正在按时间分段转写…";
                var mic = await transcriber.SendFile(archive.Audio(item, "麦克风"), "麦克风", CancellationToken.None);
                var sys = item.Online ? await transcriber.SendFile(archive.Audio(item, "系统声音"), "系统声音", CancellationToken.None) : new List<MeetingLine>();
                if (mic.Count + sys.Count == 0) { state.Text = "未返回可用片段，已保留原转写。"; return; }
                item.Lines = mic.Concat(sys).OrderBy(line => line.Start).ToList();
                archive.Save(item); if (shown == item) UpdateLines();
                state.Text = "已校正 " + item.Lines.Count + " 段。可逐条修改文字和说话人。";
            }
            catch (Exception) { state.Text = "校正失败，原始录音仍保存在本机。"; }
            finally { processing = false; SetButtons(); }
        }

        async Task Summarize()
        {
            if (live != null || shown == null || processing || !chat.Enabled || shown.Lines.Count == 0) return;
            string source = String.Join("\n", shown.Lines.Select(line => line.ToString()));
            if (source.Length > 65000) { state.Text = "会议转写超过这次处理范围，可先手动整理纪要。"; return; }
            if (MessageBox.Show(this, "将这场会议的转写文字发送到已配置的聊天服务以生成纪要？", "生成纪要", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            var item = shown; processing = true; SetButtons();
            try
            {
                string result = await chat.MeetingNotes(source);
                if (shown == item) { notes.Text = result; state.Text = "纪要已生成，可编辑后保存。"; }
            }
            catch (Exception) { state.Text = "纪要生成失败，现有纪要仍可编辑。"; }
            finally { processing = false; SetButtons(); }
        }

        void EditLine()
        {
            var line = lines.SelectedItem as MeetingLine;
            if (line == null || shown == null || processing) return;
            var editor = new Window { Title = "修改转写片段", Owner = this, Width = 480, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
            var content = new StackPanel { Margin = new Thickness(12) };
            var speaker = new TextBox { Text = line.Speaker ?? "", MaxLength = 50 };
            var text = new TextBox { Text = line.Text, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 60 };
            var all = new CheckBox { Content = "同时重命名本次会议中同名说话人", IsEnabled = !String.IsNullOrWhiteSpace(line.Speaker) };
            var apply = Button("保存片段");
            apply.Click += delegate { editor.DialogResult = true; };
            foreach (UIElement control in new UIElement[] { new TextBlock { Text = "说话人" }, speaker, all, new TextBlock { Text = "转写文字" }, text, apply }) content.Children.Add(control);
            editor.Content = content;
            if (editor.ShowDialog() != true) return;
            if (all.IsChecked == true) foreach (var match in shown.Lines.Where(other => other.Speaker == line.Speaker).ToList()) match.Speaker = speaker.Text.Trim();
            line.Speaker = speaker.Text.Trim(); line.Text = text.Text.Trim();
            try { archive.Save(shown); UpdateLines(); }
            catch (IOException) { state.Text = "保存转写修改失败。"; }
        }

        void Play()
        {
            if (live != null || shown == null) return;
            var selected = lines.SelectedItem as MeetingLine;
            string file = archive.Audio(shown, selected == null ? "麦克风" : selected.Track);
            if (!File.Exists(file)) { state.Text = "本地没有对应的音频。"; return; }
            seek = TimeSpan.FromSeconds(selected == null ? 0 : selected.Start);
            var source = new Uri(file);
            if (audio.Source == source) { audio.Position = seek; audio.Play(); }
            else { audio.Close(); audio.Source = source; audio.Play(); }
        }

        void SaveNotes(MeetingItem item)
        {
            item.Notes = notes.Text;
            try { archive.Save(item); state.Text = "纪要已保存到本机。"; }
            catch (Exception) { state.Text = "保存纪要失败，请检查磁盘空间。"; }
        }

        void Export()
        {
            if (shown == null) return;
            var picker = new SaveFileDialog { Filter = "Word 文档 (*.docx)|*.docx", FileName = "会议纪要.docx", OverwritePrompt = false };
            if (picker.ShowDialog(this) != true) return;
            try { shown.Notes = notes.Text; archive.ExportWord(shown, picker.FileName); state.Text = "已导出：" + picker.FileName; }
            catch (Exception) { state.Text = "无法导出，请选择可写目录和未使用的文件名。"; }
        }

        void Print()
        {
            if (shown == null) return;
            var dialog = new PrintDialog();
            if (dialog.ShowDialog() != true) return;
            var content = new System.Windows.Documents.FlowDocument(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(shown.Title + "\n\n" + notes.Text)));
            var pages = ((System.Windows.Documents.IDocumentPaginatorSource)content).DocumentPaginator;
            pages.PageSize = new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight);
            dialog.PrintDocument(pages, "Heylily 会议纪要");
        }

        void DeleteShown()
        {
            if (shown == null || live != null || processing) return;
            if (MessageBox.Show(this, "删除这场会议的本地录音、转写和纪要？\n" + shown.Title, "删除会议", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            audio.Close(); audio.Source = null;
            try { archive.Delete(shown); ShowItem(null); RefreshHistory(); state.Text = "已删除所选会议。"; }
            catch (Exception) { state.Text = "部分文件未能删除，请停止播放并重试。"; }
        }

        void ShowItem(MeetingItem item) { shown = item; notes.Text = item == null ? "" : item.Notes; UpdateLines(); SetButtons(); }
        void UpdateLines() { lines.ItemsSource = null; lines.ItemsSource = shown == null ? null : shown.Lines; }
        void RefreshHistory() { history.ItemsSource = archive.Find(query.Text.Trim(), live == null ? null : live.Id); }
        void SetButtons()
        {
            record.IsEnabled = live == null && !processing && !stopping;
            pause.IsEnabled = stop.IsEnabled = live != null && !stopping;
            if (live == null) pause.Content = "暂停";
            final.IsEnabled = live == null && shown != null && transcriber.Configured && !processing;
            save.IsEnabled = shown != null && !processing;
        }
    }
}
