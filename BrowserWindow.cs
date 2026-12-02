using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace Heylily
{
    internal sealed class BrowserWindow : Window
    {
        readonly WebView2 browser = new WebView2();
        readonly TextBox address = new TextBox { MinWidth = 230, MaxLength = 2048, Padding = new Thickness(6), Margin = new Thickness(0, 0, 8, 0) };
        readonly TextBox result = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 145, Visibility = Visibility.Collapsed, Padding = new Thickness(7) };
        readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 6) };
        readonly ChatService chat;
        readonly Button go = Button("打开 / 搜索"), summarize = Button("整理当前页"), stop = Button("停止"), save = Button("保存整理结果");
        CancellationTokenSource pending;
        Uri current;
        string resultSource;
        bool ready, changing, closing;
        int navigation;

        internal BrowserWindow(ChatService chat)
        {
            this.chat = chat;
            Title = "Lily · 浏览器"; Width = 990; Height = 680; MinWidth = 660; MinHeight = 470;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI, Microsoft YaHei UI");
            var panel = new DockPanel { Margin = new Thickness(11) };
            var row = new WrapPanel();
            Button back = Button("返回"), forward = Button("前进"), edge = Button("在 Edge 打开"), chrome = Button("在 Chrome 打开");
            foreach (UIElement control in new UIElement[] { address, go, back, forward, stop, edge, chrome }) row.Children.Add(control);
            DockPanel.SetDock(row, Dock.Top); panel.Children.Add(row);
            var actions = new WrapPanel(); actions.Children.Add(summarize); actions.Children.Add(save);
            DockPanel.SetDock(actions, Dock.Top); panel.Children.Add(actions);
            DockPanel.SetDock(status, Dock.Top); panel.Children.Add(status);
            DockPanel.SetDock(result, Dock.Bottom); panel.Children.Add(result);
            panel.Children.Add(browser); Content = panel;
            go.Click += delegate { Navigate(); };
            address.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; Navigate(); } };
            back.Click += delegate { if (ready && browser.CanGoBack) browser.GoBack(); };
            forward.Click += delegate { if (ready && browser.CanGoForward) browser.GoForward(); };
            edge.Click += delegate { OpenInstalled("msedge.exe"); }; chrome.Click += delegate { OpenInstalled("chrome.exe"); };
            stop.Click += delegate { StopRequest(); if (ready) browser.CoreWebView2.Stop(); status.Text = "已停止。"; };
            summarize.Click += async delegate { await Summarize(); };
            save.Click += delegate { Save(); };
            Loaded += delegate { Initialize(); };
            Closed += delegate { closing = true; StopRequest(); browser.Dispose(); };
            address.ToolTip = "输入 http/https 地址，或输入要在 Bing 中搜索的问题";
            SetButtons();
        }

        static Button Button(string text) { return new Button { Content = text, Padding = new Thickness(7, 5, 7, 5), Margin = new Thickness(0, 0, 6, 3) }; }

        async void Initialize()
        {
            if (ready) return;
            status.Text = "正在启动 Lily 的独立浏览器…";
            try
            {
                string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Heylily", "BrowserProfile");
                var engine = await CoreWebView2Environment.CreateAsync(null, data);
                if (closing) return;
                await browser.EnsureCoreWebView2Async(engine);
                if (closing) return;
                var web = browser.CoreWebView2;
                web.Settings.IsWebMessageEnabled = false;
                web.Settings.AreHostObjectsAllowed = false;
                web.Settings.IsStatusBarEnabled = false;
                web.Settings.AreDevToolsEnabled = false;
                web.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs e)
                {
                    Uri target;
                    if (!TryUrl(e.Uri, out target)) { e.Cancel = true; status.Text = "仅允许在内置浏览器打开 HTTP 或 HTTPS 网页。"; return; }
                    navigation++; changing = true; StopRequest(); SetButtons();
                };
                web.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs e)
                {
                    changing = false;
                    if (e.IsSuccess && TryUrl(web.Source, out current)) { address.Text = current.AbsoluteUri; status.Text = "Lily 专用浏览器 · 独立登录状态"; }
                    else { current = null; status.Text = "网页加载未完成。可检查地址或改用外部浏览器。"; }
                    SetButtons();
                };
                web.PermissionRequested += delegate(object sender, CoreWebView2PermissionRequestedEventArgs e) { e.State = CoreWebView2PermissionState.Deny; e.SavesInProfile = false; };
                web.DownloadStarting += delegate(object sender, CoreWebView2DownloadStartingEventArgs e) { e.Cancel = true; status.Text = "如需下载，请在 Chrome 或 Edge 手动处理。"; };
                web.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e)
                {
                    e.Handled = true;
                    Uri target;
                    if (e.IsUserInitiated && TryUrl(e.Uri, out target)) web.Navigate(target.AbsoluteUri);
                };
                ready = true; status.Text = "输入网址或搜索词。Lily 专用浏览器使用独立登录状态。";
            }
            catch (Exception) { if (!closing) status.Text = "无法启动内置浏览器。请检查 Microsoft Edge WebView2 Runtime。"; }
            finally { if (!closing) SetButtons(); }
        }

        void Navigate()
        {
            if (!ready) return;
            Uri target = ToDestination(address.Text);
            if (target != null) browser.CoreWebView2.Navigate(target.AbsoluteUri);
        }

        internal static bool TryUrl(string value, out Uri url)
        {
            return Uri.TryCreate(value, UriKind.Absolute, out url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp) && !String.IsNullOrWhiteSpace(url.Host) && String.IsNullOrEmpty(url.UserInfo);
        }

        internal static Uri ToDestination(string input)
        {
            string text = input.Trim();
            if (text.Length == 0) return null;
            Uri parsed;
            if (TryUrl(text, out parsed)) return parsed;
            return new Uri("https://www.bing.com/search?q=" + Uri.EscapeDataString(text));
        }

        void OpenInstalled(string name)
        {
            Uri target = ToDestination(address.Text);
            if (target == null) { status.Text = "请输入网址或搜索词。"; return; }
            string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + name;
            string exe = null;
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
                using (var item = root.OpenSubKey(key))
                {
                    if (item == null) continue;
                    exe = Convert.ToString(item.GetValue("")); if (File.Exists(exe)) break;
                }
            if (!File.Exists(exe)) { status.Text = "系统未登记这个浏览器。"; return; }
            try
            {
                string safeTarget = target.AbsoluteUri.Replace("\"", "%22");
                Process.Start(new ProcessStartInfo(exe, "\"" + safeTarget + "\"") { UseShellExecute = false });
                status.Text = "已在所选浏览器打开，可使用它现有的登录状态。";
            }
            catch (Exception) { status.Text = "无法打开所选浏览器。"; }
        }

        async System.Threading.Tasks.Task Summarize()
        {
            if (!summarize.IsEnabled || current == null) return;
            var page = current; int stamp = navigation;
            if (MessageBox.Show(this, "把此网页的可见文字发送到已配置的模型服务？\n" + page.GetLeftPart(UriPartial.Authority), "整理网页", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            if (closing || navigation != stamp || changing || current != page) return;
            var request = new CancellationTokenSource(); pending = request; SetButtons();
            status.Text = "正在读取页面正文并生成整理结果…";
            try
            {
                // Fixed read-only script. The model never supplies executable code.
                string json = await browser.CoreWebView2.ExecuteScriptAsync("(() => {const node=document.querySelector('main,article')||document.body;return node?(node.innerText||'').slice(0,27000):'';})()");
                if (navigation != stamp || pending != request || closing) return;
                string text = new JavaScriptSerializer { MaxJsonLength = 1200000 }.Deserialize<string>(json);
                if (String.IsNullOrWhiteSpace(text)) { status.Text = "当前网页没有可读取的正文。"; return; }
                var summary = await chat.WebNotes(page.GetLeftPart(UriPartial.Authority), text, request.Token);
                if (navigation != stamp || pending != request || closing) return;
                result.Text = summary; result.Visibility = Visibility.Visible; resultSource = page.AbsoluteUri;
                try { new TaskDesk().Add("网页整理 · " + page.Host, page.GetLeftPart(UriPartial.Authority), summary); status.Text = "已生成网页整理，可在任务列表查看。"; }
                catch (Exception) { status.Text = "已生成网页整理。任务记录写入失败，可单独保存。"; }
            }
            catch (Exception) { if (pending == request && !closing) status.Text = "网页整理失败。可检查模型配置或稍后重试。"; }
            finally { if (pending == request) pending = null; request.Dispose(); if (!closing) SetButtons(); }
        }

        void StopRequest() { var request = pending; pending = null; if (request != null) request.Cancel(); }

        void SetButtons()
        {
            go.IsEnabled = ready; stop.IsEnabled = ready;
            summarize.IsEnabled = ready && !changing && current != null && chat.Enabled && pending == null;
            save.IsEnabled = !String.IsNullOrWhiteSpace(result.Text);
        }

        void Save()
        {
            var picker = new SaveFileDialog { Filter = "文本 (*.txt)|*.txt", FileName = "Lily 网页整理.txt", OverwritePrompt = false };
            if (picker.ShowDialog(this) != true) return;
            try
            {
                using (var destination = new FileStream(picker.FileName, FileMode.CreateNew))
                using (var writer = new StreamWriter(destination, new UTF8Encoding(true))) writer.WriteLine(resultSource + "\n\n" + result.Text);
                status.Text = "已保存：" + picker.FileName;
            }
            catch (Exception) { status.Text = "无法保存，请选择未使用的文件名和可写目录。"; }
        }

        internal static bool SelfTest()
        {
            Uri result;
            return TryUrl("https://example.com/a", out result) && !TryUrl("https://user:secret@example.com", out result) && !TryUrl("file:///C:/test.txt", out result)
                && ToDestination("办公 表格").Host == "www.bing.com";
        }
    }
}
