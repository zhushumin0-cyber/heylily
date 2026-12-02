using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bitmap = System.Drawing.Bitmap;
using Graphics = System.Drawing.Graphics;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Heylily
{
    internal sealed class ScreenAssist : Window
    {
        readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 8) };
        readonly Button capture = Button("截取整个屏幕");
        readonly Button stop = Button("停止查看");
        readonly Button plan = Button("帮我打开排序对话框");
        readonly Button showMark = Button("在屏幕原位标出");
        readonly Image preview = new Image { Stretch = Stretch.Uniform, SnapsToDevicePixels = true };
        readonly Canvas marks = new Canvas { IsHitTestVisible = false };
        readonly Grid surface = new Grid { ClipToBounds = true };
        readonly TextBox goal = new TextBox { MinWidth = 245, MaxLength = 600, Margin = new Thickness(0, 5, 6, 0), Padding = new Thickness(5) };
        readonly Button guidance = Button("获取操作指引");
        readonly Button saveTask = Button("把指引存为待办");
        readonly ChatService chat;
        readonly Action<string, string, bool> report;
        CancellationTokenSource guidanceRequest;
        Rect suggested = Rect.Empty;
        string lastInstruction;
        Frame frame;
        ScreenMarker marker;
        int version;
        bool busy, closed, speakAnswer;

        internal ScreenAssist(ChatService chat, Action<string, string, bool> report)
        {
            this.chat = chat;
            this.report = report;
            Title = "Lily · 屏幕协助";
            Width = 725; Height = 525; MinWidth = 570; MinHeight = 385;
            Background = new SolidColorBrush(Color.FromRgb(246, 250, 246));
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI, Microsoft YaHei UI");
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Topmost = true; ShowInTaskbar = false;
            var layout = new DockPanel { Margin = new Thickness(16) };
            var title = new TextBlock { Text = "整屏协助", FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(title, Dock.Top); layout.Children.Add(title);
            var row = new WrapPanel();
            row.Children.Add(capture); row.Children.Add(stop);
            DockPanel.SetDock(row, Dock.Top); layout.Children.Add(row);
            var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 3) };
            actions.Children.Add(showMark); actions.Children.Add(plan); actions.Children.Add(saveTask);
            var sortFile = Button("排序文件副本 (.xlsx)");
            sortFile.Click += delegate { WorkbookSort.Show(this); };
            actions.Children.Add(sortFile);
            var editFile = Button("替换文档文字 (.docx)");
            editFile.Click += delegate { DocumentCopy.Show(this); };
            actions.Children.Add(editFile);
            DockPanel.SetDock(actions, Dock.Bottom); layout.Children.Add(actions);
            var question = new DockPanel { Margin = new Thickness(0, 2, 0, 5) };
            var label = new TextBlock { Text = "操作问题", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 5, 7, 0) };
            DockPanel.SetDock(label, Dock.Left); question.Children.Add(label);
            guidance.Margin = new Thickness(0, 5, 0, 0);
            DockPanel.SetDock(guidance, Dock.Right); question.Children.Add(guidance);
            question.Children.Add(goal);
            System.Windows.Automation.AutomationProperties.SetName(goal, "操作问题");
            DockPanel.SetDock(question, Dock.Bottom); layout.Children.Add(question);
            DockPanel.SetDock(status, Dock.Bottom); layout.Children.Add(status);
            surface.Background = new SolidColorBrush(Color.FromRgb(228, 238, 232));
            surface.Children.Add(preview); surface.Children.Add(marks); layout.Children.Add(surface);
            Content = layout;

            capture.Click += delegate { CaptureWholeDesktop(); };
            stop.Click += delegate { EndAccess("已停止查看，预览已清除。"); };
            plan.Click += delegate { ConfirmOperation(); };
            showMark.Click += delegate { ShowMark(false); };
            goal.TextChanged += delegate
            {
                speakAnswer = false;
                ClearGuide();
                if (frame != null) status.Text = "可以获取新问题的指引。画面变化后请刷新整屏。";
                DrawMark(); UpdateButtons();
            };
            saveTask.Click += delegate
            {
                if (lastInstruction != null) new TaskDesk().Offer(this, lastInstruction, "屏幕协助");
            };
            guidance.Click += async delegate { await Guide(false, this, CancellationToken.None); };
            surface.SizeChanged += delegate { DrawMark(); };
            PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Escape) return;
                e.Handled = true; EndAccess("已停止屏幕协助。");
            };
            Closed += delegate { closed = true; EndAccess(""); };
            Activated += delegate { CloseMarker(); Topmost = true; UpdateButtons(); };
            status.Text = "整屏预览包含所有显示器。截图仅在内存中显示。";
            UpdateButtons();
        }

        static Button Button(string caption)
        {
            return new Button { Content = caption, Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(0, 0, 6, 0) };
        }

        void EndAccess(string message)
        {
            Interlocked.Increment(ref version);
            ClearGuide();
            frame = null; preview.Source = null; marks.Children.Clear();
            status.Text = message; UpdateButtons();
        }

        void UpdateButtons()
        {
            capture.IsEnabled = !busy;
            capture.Content = frame == null ? "截取整个屏幕" : "刷新整屏";
            stop.IsEnabled = frame != null || busy;
            plan.IsEnabled = !busy && frame != null && frame.Focus != null && !frame.SortControl.IsEmpty && !frame.SortOpen;
            showMark.IsEnabled = !busy && guidanceRequest == null && frame != null && !CurrentMark.IsEmpty;
            guidance.IsEnabled = !busy && guidanceRequest == null && frame != null && !String.IsNullOrWhiteSpace(goal.Text);
            bool local = frame != null && LocalGuide(goal.Text.Trim(), frame) != null;
            guidance.Content = local || OfflineVision.Available || !chat.VisionEnabled ? "获取本机指引" : "获取视觉指引…";
            saveTask.IsEnabled = !busy && guidanceRequest == null && lastInstruction != null;
        }

        internal void SetQuestion(string question, bool spoken)
        {
            ClearGuide();
            goal.Text = question.Length > goal.MaxLength ? question.Substring(0, goal.MaxLength) : question;
            speakAnswer = spoken;
            if (frame != null) status.Text = "如画面已变化，请先刷新整屏。";
            DrawMark(); UpdateButtons();
        }

        internal async void CaptureWholeDesktop() { await Observe(false, true, CancellationToken.None); }

        internal string Feedback { get { return status.Text; } }

        internal async Task<string> AskOnce(Window owner, string question, bool spoken, CancellationToken token, Func<string, string, CancellationToken, Task<bool>> confirm = null, bool wholeDesktop = false)
        {
            if (busy) { status.Text = "刚才的截图仍在处理，请稍等后再问。"; return null; }
            SetQuestion(question, spoken);
            if (IsVisible) Hide();
            await Observe(false, false, token, wholeDesktop);
            token.ThrowIfCancellationRequested();
            if (closed || frame == null) return null;
            var answer = await Guide(true, owner, token, confirm);
            if (answer != null && !token.IsCancellationRequested && !suggested.IsEmpty) ShowMark(true);
            return answer;
        }

        async Task Observe(bool execute, bool activate, CancellationToken token, bool wholeDesktop = true)
        {
            if (busy || closed) return;
            Frame previous = frame;
            int request = Interlocked.Increment(ref version);
            Func<bool> active = delegate { return Volatile.Read(ref version) == request && !token.IsCancellationRequested; };
            ClearGuide(); frame = null; preview.Source = null; busy = true; DrawMark(); UpdateButtons();
            status.Text = execute ? "正在重新核对已批准的排序操作…" : wholeDesktop ? "正在截取整个桌面…" : "正在查看当前窗口…";
            Window[] hidden = new Window[0];
            try
            {
                uint? input = execute ? NativeWindow.LastInput() : null;
                if (wholeDesktop || !NativeWindow.HasForegroundTarget())
                {
                    hidden = Application.Current.Windows.OfType<Window>().Where(window => window.IsVisible).ToArray();
                    foreach (var item in hidden.Reverse()) item.Hide();
                    await Task.Delay(150);
                }
                if (!active()) return;
                if (execute) await Task.Run(delegate { NativeWindow.OpenSort(previous, active, input); });
                if (!active()) return;
                var capture = Task.Run(delegate { return wholeDesktop ? NativeWindow.CaptureDesktop() : NativeWindow.CaptureForegroundWindow(); });
                if (await Task.WhenAny(capture, Task.Delay(TimeSpan.FromSeconds(3), token)) != capture)
                {
                    if (active()) status.Text = "目标窗口截图超时，可以切换窗口后重试。";
                    return;
                }
                Frame observed = await capture;
                Target spreadsheet = execute ? previous.Focus : observed.Focus;
                if (spreadsheet != null)
                {
                    var inspection = Task.Run(delegate { return NativeWindow.InspectSort(observed, spreadsheet); });
                    if (await Task.WhenAny(inspection, Task.Delay(600)) == inspection)
                    {
                        var sort = await inspection;
                        observed.SortOpen = sort.Item1;
                        observed.SortControl = sort.Item2;
                    }
                }
                if (closed || !active()) return;
                frame = observed; preview.Source = frame.Image; DrawMark();
                status.Text = frame.SortOpen ? "已找到排序对话框。请选择排序列和顺序，检查后再由你确认。"
                    : execute ? "已请求打开排序对话框，请检查桌面预览。"
                    : frame.SortControl.IsEmpty ? "预览已更新。输入操作问题可获取指引。"
                    : "已找到「排序」。可在桌面原位标出，或另行批准打开排序对话框。";
            }
            catch (Exception error)
            {
                if (closed || !active()) return;
                frame = null; preview.Source = null; marks.Children.Clear();
                status.Text = error is InvalidOperationException ? error.Message : "无法截取桌面，请重试。";
            }
            finally
            {
                if (!Dispatcher.HasShutdownStarted)
                {
                    foreach (var item in hidden) if (!closed || item != this) Restore(item);
                    if (activate && !closed) Activate();
                }
                busy = false;
                if (!closed) UpdateButtons();
            }
        }

        static void Restore(Window window)
        {
            bool activate = window.ShowActivated;
            try { window.ShowActivated = false; window.Show(); }
            catch (InvalidOperationException) { }
            finally { window.ShowActivated = activate; }
        }

        void ClearGuide()
        {
            CloseMarker();
            var request = guidanceRequest;
            guidanceRequest = null;
            if (request != null) request.Cancel();
            suggested = Rect.Empty;
            lastInstruction = null;
        }

        async Task<string> Guide(bool quick, Window owner, CancellationToken cancellation, Func<string, string, CancellationToken, Task<bool>> confirm = null)
        {
            if (!guidance.IsEnabled || cancellation.IsCancellationRequested) return null;
            var shown = frame;
            string question = goal.Text.Trim();
            bool spoken = speakAnswer;
            string local = LocalGuide(question, shown);
            if (local != null)
            {
                PresentGuide(question, local, shown.SortControl, spoken, quick);
                return local;
            }
            bool localVision = OfflineVision.Available;
            if (!localVision && !chat.VisionEnabled)
            {
                string windowInfo = ScreenWording.DescribeForeground(question, shown.Focus == null ? null : shown.Focus.Title);
                if (windowInfo != null)
                {
                    PresentGuide(question, windowInfo, Rect.Empty, spoken, quick);
                    return windowInfo;
                }
                status.Text = "我已截取整屏。要识别游戏画面、按钮或其他视觉内容，请先在「设置 → AI 接入」配置支持图片的视觉模型。";
                return null;
            }
            string scope = localVision ? null : ProviderSettings.VisionScope;
            if (!localVision && quick)
            {
                if (confirm != null)
                {
                    string area = shown.WholeDesktop ? "所有显示器" : "当前窗口";
                    if (!await confirm("将" + area + "的截图和你的问题发送到配置的视觉服务？", "发送一次", cancellation))
                    { status.Text = "已取消发送，截图没有上传。"; return null; }
                }
                else if (!ProviderSettings.QuickVisionAllowed(scope))
                {
                    if (!ProviderSettings.ConfirmQuickVision(owner, scope))
                    {
                        status.Text = "已取消发送，截图没有上传。";
                        return null;
                    }
                    if (shown.Focus != null && NativeWindow.ForegroundHandle() == new WindowInteropHelper(owner).Handle)
                        NativeWindow.ActivateTarget(shown.Focus);
                }
            }
            else if (!localVision && MessageBox.Show(owner, "将这张包含所有显示器的截图和你的问题发送到已配置的视觉服务？请先检查预览。", "发送整屏预览？", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return null;
            if (!ReferenceEquals(frame, shown) || !guidance.IsEnabled || goal.Text.Trim() != question || cancellation.IsCancellationRequested) return null;
            if (!localVision && (scope == null || scope != ProviderSettings.VisionScope))
            {
                status.Text = "视觉配置已变化，请重新提问。";
                return null;
            }
            var request = CancellationTokenSource.CreateLinkedTokenSource(cancellation); guidanceRequest = request; UpdateButtons();
            status.Text = localVision ? "Qwen 正在本机识别整屏截图…" : "正在分析这轮整屏截图…";
            try
            {
                var image = shown.Image;
                double scale = Math.Min(1, 1920.0 / Math.Max(image.PixelWidth, image.PixelHeight));
                BitmapSource scaled = scale < 1 ? new TransformedBitmap(image, new ScaleTransform(scale, scale)) : image;
                var encoder = new JpegBitmapEncoder { QualityLevel = 80 };
                encoder.Frames.Add(BitmapFrame.Create(scaled));
                string answer;
                using (var stream = new MemoryStream())
                {
                    encoder.Save(stream);
                    answer = await chat.AskScreen(question, stream.ToArray(), localVision, request.Token);
                }
                if (closed || guidanceRequest != request || cancellation.IsCancellationRequested) return null;
                string instruction;
                Rect box = ReadGuide(answer, shown.Bounds, out instruction);
                PresentGuide(question, instruction, box, spoken, quick);
                return instruction;
            }
            catch (Exception)
            {
                if (guidanceRequest == request) status.Text = localVision ? "本机视觉模型未返回可用结果，请重试，或试着指明控件名称。"
                    : "没有获得可用的视觉建议，请检查模型配置或改用本地预览。";
                return null;
            }
            finally { if (guidanceRequest == request) guidanceRequest = null; request.Dispose(); if (!closed) UpdateButtons(); }
        }

        void PresentGuide(string question, string instruction, Rect box, bool spoken, bool quick)
        {
            lastInstruction = instruction.Length > 800 ? instruction.Substring(0, 800) : instruction;
            suggested = box;
            DrawMark(); UpdateButtons();
            status.Text = instruction + "\n操作后可刷新预览，再检查结果。";
            if (!quick) report(question, instruction, spoken);
        }

        Rect CurrentMark { get { return lastInstruction == null ? frame.SortControl : suggested; } }

        async void ShowMark(bool quick)
        {
            if (!showMark.IsEnabled) return;
            var shown = frame;
            Rect box = Rect.Intersect(shown.Bounds, CurrentMark);
            if (box.IsEmpty || box.Width < 6 || box.Height < 6)
            {
                status.Text = "当前预览没有足够清晰的标注，请刷新后重试。";
                return;
            }
            CloseMarker();
            if (NativeWindow.DesktopBounds() != shown.Bounds || shown.Focus != null && !NativeWindow.IsSameView(shown.Focus, shown.FocusBounds, shown.Focus.Title))
            {
                status.Text = "桌面或前台窗口布局已变化，请刷新整屏。";
                return;
            }
            if (quick && (shown.Focus == null || NativeWindow.ForegroundHandle() != shown.Focus.Handle)) return;
            if (!quick && shown.Focus != null && !NativeWindow.ActivateTarget(shown.Focus))
            {
                status.Text = "无法返回截图时的前台窗口，请刷新整屏。";
                return;
            }
            if (!quick)
            {
                Topmost = false;
                await Task.Delay(80);
            }
            if (closed || frame != shown || !showMark.IsEnabled || Rect.Intersect(shown.Bounds, CurrentMark) != box) return;
            status.Text = "桌面会短暂显示标注。画面变化后，请回到这里刷新整屏。";
            IntPtr desktopFocus = NativeWindow.ForegroundHandle();
            if (shown.Focus != null && desktopFocus != shown.Focus.Handle) { Topmost = true; status.Text = "前台窗口已变化，请刷新整屏。"; return; }
            var overlay = new ScreenMarker();
            marker = overlay;
            overlay.Closed += delegate { if (marker == overlay) marker = null; };
            try
            {
                if (overlay.Place(box, delegate
                {
                    return !closed && frame == shown && NativeWindow.ForegroundHandle() == desktopFocus
                        && NativeWindow.DesktopBounds() == shown.Bounds
                        && (shown.Focus == null || NativeWindow.IsSameView(shown.Focus, shown.FocusBounds, shown.Focus.Title));
                })) return;
            }
            catch (InvalidOperationException) { }
            CloseMarker(); Topmost = true;
            status.Text = "未能显示桌面标注，请刷新整屏。";
        }

        void CloseMarker()
        {
            var shown = marker;
            marker = null;
            if (shown != null) shown.Close();
        }

        static string LocalGuide(string question, Frame shown)
        {
            if (!question.Contains("排序") && !question.Equals("sort", StringComparison.OrdinalIgnoreCase)) return null;
            if (shown.SortOpen) return "排序对话框已打开。请选择排序列和顺序，检查后由你确认。";
            if (!shown.SortControl.IsEmpty) return "在原窗口点击圈出的「排序」。也可以在这里批准 Lily 打开排序对话框。";
            return null;
        }

        internal static Rect ReadGuide(string answer, Rect bounds, out string instruction)
        {
            int start = answer.IndexOf('{'), end = answer.LastIndexOf('}');
            if (start < 0 || end <= start) throw new InvalidDataException();
            var value = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(answer.Substring(start, end - start + 1));
            object detail, target;
            if (!value.TryGetValue("instruction", out detail) || String.IsNullOrWhiteSpace(detail as string)) throw new InvalidDataException();
            instruction = (string)detail;
            if (!value.TryGetValue("box", out target) || target == null) return Rect.Empty;
            var points = target as System.Collections.IList;
            if (points == null || points.Count != 4 || points.Cast<object>().Any(item => !(item is int))) return Rect.Empty;
            int x1 = (int)points[0], y1 = (int)points[1], x2 = (int)points[2], y2 = (int)points[3];
            if (x1 < 0 || y1 < 0 || x2 > 1000 || y2 > 1000 || x2 <= x1 || y2 <= y1) return Rect.Empty;
            return new Rect(bounds.X + bounds.Width * x1 / 1000, bounds.Y + bounds.Height * y1 / 1000,
                bounds.Width * (x2 - x1) / 1000, bounds.Height * (y2 - y1) / 1000);
        }

        async void ConfirmOperation()
        {
            if (!plan.IsEnabled) return;
            var shown = frame;
            var target = shown.Focus;
            string description = "目标窗口：" + target.Title + "\n\n1. 重新确认当前窗口和可见的「排序」按钮。\n2. 打开排序对话框，并检查它是否出现。\n\n按钮能否执行取决于当前窗口状态。排序条件和应用由你完成。";
            if (MessageBox.Show(this, description, "批准这个操作？", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK && ReferenceEquals(frame, shown))
                await Observe(true, true, CancellationToken.None);
        }

        void DrawMark()
        {
            marks.Children.Clear();
            if (frame == null) return;
            Rect mark = CurrentMark;
            if (mark.IsEmpty) return;
            Rect rectangle = PreviewBox(frame.Bounds, mark, new Size(surface.ActualWidth, surface.ActualHeight));
            if (rectangle.IsEmpty) return;
            var shape = new Rectangle { Width = rectangle.Width, Height = rectangle.Height, Stroke = Brushes.Orange, StrokeThickness = 3, RadiusX = 4, RadiusY = 4 };
            Canvas.SetLeft(shape, rectangle.X); Canvas.SetTop(shape, rectangle.Y); marks.Children.Add(shape);
        }

        static Rect PreviewBox(Rect original, Rect highlight, Size area)
        {
            Rect visible = Rect.Intersect(original, highlight);
            if (visible.IsEmpty || original.Width <= 0 || original.Height <= 0 || area.Width <= 0 || area.Height <= 0) return Rect.Empty;
            double scale = Math.Min(area.Width / original.Width, area.Height / original.Height);
            var origin = new Point((area.Width - original.Width * scale) / 2, (area.Height - original.Height * scale) / 2);
            return new Rect(origin.X + (visible.X - original.X) * scale, origin.Y + (visible.Y - original.Y) * scale, visible.Width * scale, visible.Height * scale);
        }

        internal static bool CheckGeometry()
        {
            var bounds = new Rect(100, 120, 1000, 500);
            var desktop = NativeWindow.DesktopRect(-1920, -200, 3840, 1280);
            string instruction;
            return PreviewBox(bounds, new Rect(200, 220, 80, 40), new Size(500, 500)) == new Rect(50, 175, 40, 20)
                && PreviewBox(bounds, new Rect(0, 0, 50, 50), new Size(500, 500)).IsEmpty
                && LocalGuide("怎样排序？", new Frame { SortOpen = true }).Contains("已打开")
                && LocalGuide("怎样排序？", new Frame { SortControl = bounds }).Contains("圈出的")
                && LocalGuide("怎样排序？", new Frame()) == null
                && LocalGuide("怎样打开文件？", new Frame { SortControl = bounds }) == null
                && ScreenWording.DescribeForeground("看一下我在玩什麼遊戲", "样例游戏") != null
                && ScreenWording.DescribeForeground("这个按钮在哪儿？", "样例游戏") == null
                && NativeWindow.DesktopRect(0, 0, 0, 1080).IsEmpty
                && ReadGuide("{\"instruction\":\"点击\",\"box\":[100,100,300,500]}", desktop, out instruction) == new Rect(-1536, -72, 768, 512)
                && PreviewBox(desktop, new Rect(-1920, -200, 384, 128), new Size(960, 320)) == new Rect(0, 0, 96, 32)
                && ReadGuide("{\"instruction\":\"点击排序\",\"box\":[100,200,180,280]}", bounds, out instruction) == new Rect(200, 220, 80, 40)
                && ReadGuide("{\"instruction\":\"点击排序\",\"box\":[100,200,1100,280]}", bounds, out instruction).IsEmpty;
        }

        internal static bool CheckFlow(ChatService chat)
        {
            string question = null, answer = null;
            bool spoken = false;
            var view = new ScreenAssist(chat, delegate(string q, string a, bool s) { question = q; answer = a; spoken = s; });
            try
            {
                view.frame = new Frame { Bounds = new Rect(0, 0, 800, 600), SortControl = new Rect(20, 30, 40, 20) };
                view.SetQuestion("怎么排序？", true);
                if (view.Guide(false, view, CancellationToken.None).GetAwaiter().GetResult() == null) return false;
                if (question != "怎么排序？" || !spoken || answer == null || !answer.Contains("圈出的")
                    || !view.saveTask.IsEnabled || !view.showMark.IsEnabled || view.suggested != view.frame.SortControl) return false;
                question = answer = null;
                view.SetQuestion("看一下怎么排序？", false);
                string direct = view.Guide(true, view, CancellationToken.None).GetAwaiter().GetResult();
                if (direct == null || !direct.Contains("圈出的") || question != null || answer != null
                    || view.suggested != view.frame.SortControl) return false;
                view.SetQuestion("下一步怎么做？", false);
                if (view.saveTask.IsEnabled || !view.suggested.IsEmpty) return false;
                view.EndAccess("停止");
                return view.frame == null && !view.guidance.IsEnabled && !view.showMark.IsEnabled;
            }
            finally { view.Close(); }
        }
    }

    internal sealed class Frame
    {
        internal BitmapSource Image;
        internal Rect Bounds, SortControl = Rect.Empty;
        internal Target Focus;
        internal Rect FocusBounds;
        internal bool SortOpen;
        internal bool WholeDesktop;
    }

    internal sealed class Target
    {
        internal IntPtr Handle;
        internal uint ProcessId;
        internal string Title, ClassName;
        public override string ToString() { return Title; }
    }

    internal static class NativeWindow
    {
        static readonly uint ownId = (uint)Process.GetCurrentProcess().Id;

        internal static bool IsSameView(Target target, Rect expected, string title)
        {
            try { Check(target, delegate { return true; }); }
            catch (InvalidOperationException) { return false; }
            return ReadTitle(target.Handle) == title && ReadBounds(target.Handle) == expected;
        }

        internal static bool ActivateTarget(Target target)
        {
            return GetForegroundWindow() == target.Handle || SetForegroundWindow(target.Handle);
        }

        internal static IntPtr ForegroundHandle() { return GetForegroundWindow(); }
        internal static bool HasForegroundTarget() { return ForegroundTarget() != null; }

        static Target ForegroundTarget()
        {
            IntPtr handle = GetForegroundWindow();
            uint pid; GetWindowThreadProcessId(handle, out pid);
            if (pid == 0 || pid == ownId || !IsWindowVisible(handle) || ReadCloaked(handle)) return null;
            return new Target { Handle = handle, ProcessId = pid, Title = ReadTitle(handle), ClassName = ReadClass(handle) };
        }

        internal static Rect DesktopBounds()
        {
            using (var dpi = new ScreenDpiScope(true))
                return DesktopRect(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));
        }

        internal static Rect DesktopRect(int left, int top, int width, int height)
        {
            return width > 0 && height > 0 ? new Rect(left, top, width, height) : Rect.Empty;
        }

        static Rect ReadBounds(IntPtr handle)
        {
            NativeRect rect;
            using (var dpi = new ScreenDpiScope(true))
                return GetWindowRect(handle, out rect) ? DesktopRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top) : Rect.Empty;
        }

        internal static Frame CaptureDesktop()
        {
            var frame = new Frame { Bounds = DesktopBounds(), Focus = ForegroundTarget(), WholeDesktop = true };
            if (frame.Bounds.IsEmpty || frame.Bounds.Width * frame.Bounds.Height > 72000000)
                throw new InvalidOperationException("无法预览当前显示器布局，或整屏尺寸超出支持范围。");
            if (frame.Focus != null) frame.FocusBounds = ReadBounds(frame.Focus.Handle);
            using (var dpi = new ScreenDpiScope(true))
            using (var bitmap = new Bitmap((int)frame.Bounds.Width, (int)frame.Bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    IntPtr desktop = GetDC(IntPtr.Zero);
                    if (desktop == IntPtr.Zero) throw new InvalidOperationException("当前桌面无法截图。");
                    try
                    {
                        IntPtr output = graphics.GetHdc();
                        try
                        {
                            if (!BitBlt(output, 0, 0, bitmap.Width, bitmap.Height, desktop, (int)frame.Bounds.Left, (int)frame.Bounds.Top, 0x40CC0020))
                                throw new InvalidOperationException("当前桌面无法截图。");
                        }
                        finally { graphics.ReleaseHdc(output); }
                    }
                    finally { ReleaseDC(IntPtr.Zero, desktop); }
                }
                IntPtr handle = bitmap.GetHbitmap();
                try
                {
                    frame.Image = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    frame.Image.Freeze();
                }
                finally { DeleteObject(handle); }
            }
            if (DesktopBounds() != frame.Bounds) throw new InvalidOperationException("截取时显示器布局发生变化，请重试。");
            return frame;
        }

        internal static Frame CaptureForegroundWindow()
        {
            var target = ForegroundTarget();
            if (target == null) throw new InvalidOperationException("没有找到可查看的前台窗口。请切到目标窗口再问。");
            var bounds = ReadBounds(target.Handle);
            if (bounds.IsEmpty || bounds.Width * bounds.Height > 26000000) throw new InvalidOperationException("当前窗口尺寸超出预览范围。");
            using (var dpi = new ScreenDpiScope(true))
            using (var bitmap = new Bitmap((int)bounds.Width, (int)bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    IntPtr dc = graphics.GetHdc();
                    try { if (!PrintWindow(target.Handle, dc, 2)) throw new InvalidOperationException("当前窗口不支持截图。可以明确请求查看整个桌面。"); }
                    finally { graphics.ReleaseHdc(dc); }
                }
                if (ForegroundHandle() != target.Handle || !IsSameView(target, bounds, target.Title)) throw new InvalidOperationException("当前窗口已变化，请重新提问。");
                IntPtr handle = bitmap.GetHbitmap();
                try
                {
                    var image = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    image.Freeze();
                    return new Frame { Bounds = bounds, FocusBounds = bounds, Focus = target, Image = image };
                }
                finally { DeleteObject(handle); }
            }
        }

        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

        internal static Tuple<bool, Rect> InspectSort(Frame frame, Target spreadsheet)
        {
            try
            {
                if (!IsSpreadsheet(spreadsheet)) return Tuple.Create(false, Rect.Empty);
                AutomationElement root = AutomationElement.FromHandle(spreadsheet.Handle);
                if (SortDialog(root, spreadsheet)) return Tuple.Create(true, Rect.Empty);
                if (spreadsheet == frame.Focus)
                {
                    var sort = FindSort(root, Rect.Intersect(frame.Bounds, frame.FocusBounds));
                    if (sort != null && VisibleAt(spreadsheet, sort.Current.BoundingRectangle)) return Tuple.Create(false, sort.Current.BoundingRectangle);
                }
            }
            catch (ElementNotAvailableException) { }
            catch (COMException) { }
            catch (InvalidOperationException) { }
            return Tuple.Create(false, Rect.Empty);
        }

        internal static void OpenSort(Frame picture, Func<bool> stillAllowed, uint? approvedInput)
        {
            var target = picture == null ? null : picture.Focus;
            if (!stillAllowed() || !approvedInput.HasValue || LastInput() != approvedInput)
                throw new InvalidOperationException("操作已取消或检测到新的键鼠输入，请重新批准。");
            if (target == null || !IsSpreadsheet(target) || !IsSameView(target, picture.FocusBounds, target.Title) || !ActivateTarget(target))
                throw new InvalidOperationException("截图时的表格窗口已变化，请刷新整屏后重试。");
            for (int attempt = 0; attempt < 8 && GetForegroundWindow() != target.Handle && stillAllowed(); attempt++) Thread.Sleep(25);
            Check(target, stillAllowed);
            var root = AutomationElement.FromHandle(target.Handle);
            var sort = SortDialog(root, target) ? null : FindSort(root, Rect.Intersect(picture.Bounds, picture.FocusBounds));
            if (sort == null) throw new InvalidOperationException("排序按钮已不可用，未执行操作。请刷新并重新确认。");
            object pattern;
            if (!sort.TryGetCurrentPattern(InvokePattern.Pattern, out pattern)) throw new InvalidOperationException("当前软件未公开该按钮的操作能力，请在原窗口手动点击。");
            Check(target, stillAllowed);
            if (!approvedInput.HasValue || LastInput() != approvedInput || GetForegroundWindow() != target.Handle)
                throw new InvalidOperationException("检测到新的键鼠操作或前台窗口已变化。刷新后可重新批准。");
            Rect targetBox = sort.Current.BoundingRectangle;
            if (targetBox != picture.SortControl || !VisibleAt(target, targetBox))
                throw new InvalidOperationException("排序控件的位置已变化，请刷新整屏后重新批准。");
            Check(target, stillAllowed);
            ((InvokePattern)pattern).Invoke();
            for (int attempt = 0; attempt < 5; attempt++)
            {
                System.Threading.Thread.Sleep(120);
                Check(target, stillAllowed);
                if (SortDialog(root, target)) break;
            }
        }

        static bool VisibleAt(Target target, Rect box)
        {
            using (var dpi = new ScreenDpiScope(true))
            {
                IntPtr handle = WindowFromPoint(new NativePoint { X = (int)(box.X + box.Width / 2), Y = (int)(box.Y + box.Height / 2) });
                return handle == target.Handle || handle != IntPtr.Zero && GetAncestor(handle, 2) == target.Handle;
            }
        }

        static bool IsSpreadsheet(Target target)
        {
            try
            {
                using (var process = Process.GetProcessById((int)target.ProcessId))
                {
                    return target.ClassName == "XLMAIN" && process.ProcessName.Equals("EXCEL", StringComparison.OrdinalIgnoreCase)
                        || process.ProcessName.Equals("et", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (ArgumentException) { return false; }
        }

        static AutomationElement FindSort(AutomationElement root, Rect window)
        {
            if (window.IsEmpty) return null;
            var condition = new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "排序"), new PropertyCondition(AutomationElement.NameProperty, "Sort")));
            var matches = root.FindAll(TreeScope.Descendants, condition).Cast<AutomationElement>()
                .Where(item => !item.Current.IsOffscreen && item.Current.IsEnabled && window.Contains(item.Current.BoundingRectangle)).Take(2).ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        static bool SortDialog(AutomationElement root, Target target)
        {
            var name = new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "排序"), new PropertyCondition(AutomationElement.NameProperty, "Sort"));
            var condition = new AndCondition(name, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window),
                new PropertyCondition(AutomationElement.ProcessIdProperty, (int)target.ProcessId));
            if (root.FindFirst(TreeScope.Children, condition) != null) return true;
            foreach (AutomationElement dialog in AutomationElement.RootElement.FindAll(TreeScope.Children, condition))
            {
                IntPtr handle = new IntPtr(dialog.Current.NativeWindowHandle);
                if (handle != IntPtr.Zero && GetAncestor(handle, 3) == target.Handle) return true;
            }
            return false;
        }

        static void Check(Target target, Func<bool> allowed)
        {
            uint pid; GetWindowThreadProcessId(target.Handle, out pid);
            if (!allowed() || pid != target.ProcessId || !IsWindowVisible(target.Handle) || IsIconic(target.Handle) || ReadCloaked(target.Handle) || ReadClass(target.Handle) != target.ClassName)
                throw new InvalidOperationException("授权已结束，或目标窗口已关闭、最小化或切换。请重新确认窗口。");
        }

        static string ReadTitle(IntPtr window) { var text = new StringBuilder(512); GetWindowText(window, text, text.Capacity); return text.ToString(); }
        static string ReadClass(IntPtr window) { var text = new StringBuilder(256); GetClassName(window, text, text.Capacity); return text.ToString(); }
        static bool ReadCloaked(IntPtr window) { int value; return DwmGetWindowAttribute(window, 14, out value, 4) == 0 && value != 0; }

        internal static uint? LastInput()
        {
            var information = new LastInputInformation { Size = (uint)Marshal.SizeOf(typeof(LastInputInformation)) };
            return GetLastInputInfo(ref information) ? (uint?)information.Tick : null;
        }

        [StructLayout(LayoutKind.Sequential)] struct NativeRect { internal int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct NativePoint { internal int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct LastInputInformation { internal uint Size, Tick; }
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr handle);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr handle, IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(NativePoint point);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder text, int size);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInputInformation information);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr value);
    }

    internal struct ScreenDpiScope : IDisposable
    {
        readonly IntPtr previous;
        internal ScreenDpiScope(bool perMonitor)
        {
            previous = IntPtr.Zero;
            try { previous = SetThreadDpiAwarenessContext(new IntPtr(perMonitor ? -4 : -2)); }
            catch (EntryPointNotFoundException) { }
        }

        public void Dispose() { if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
    }
}
