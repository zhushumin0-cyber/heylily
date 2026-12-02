using System;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

namespace Heylily
{
    public sealed class LilyProfile
    {
        public string Name { get; set; }
        public string UserAlias { get; set; }
        public string Tone { get; set; }
        public string Style { get; set; }
        public string Voice { get; set; }
        public int Rate { get; set; }
        public bool UseAlias { get; set; }
    }

    internal static class LilyProfiles
    {
        static readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Heylily", "profile.json");
        static readonly JavaScriptSerializer json = new JavaScriptSerializer();
        static LilyProfile current = Load();
        internal static LilyProfile Current { get { return current; } }

        static LilyProfile Load()
        {
            try { if (File.Exists(path)) return json.Deserialize<LilyProfile>(File.ReadAllText(path)) ?? Default(); }
            catch (Exception error) { if (!(error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is InvalidOperationException)) throw; }
            return Default();
        }

        static LilyProfile Default() { return new LilyProfile { Name = "Lily", Tone = "温暖自然" }; }

        internal static string Prompt()
        {
            var profile = Current;
            return "助手称呼：" + (String.IsNullOrWhiteSpace(profile.Name) ? "Lily" : profile.Name) + "。表达方案：" + (profile.Tone ?? "温暖自然")
                + (String.IsNullOrWhiteSpace(profile.Style) ? "" : "。用户希望你使用这种表达方式：" + profile.Style)
                + (!profile.UseAlias || String.IsNullOrWhiteSpace(profile.UserAlias) ? "。" : "。用户希望被称为：" + profile.UserAlias + "。");
        }

        internal static void Show(Window owner)
        {
            var panel = new Window { Owner = owner, Title = "Lily · 角色与声音", Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontFamily = owner.FontFamily };
            var form = new StackPanel { Margin = new Thickness(14) };
            var previous = Current;
            var name = Field(form, "助手昵称", previous.Name, 30);
            var alias = Field(form, "你希望被怎么称呼（可跳过）", previous.UserAlias, 30);
            var useAlias = new CheckBox { Content = "在在线对话中使用我的称呼", IsChecked = previous.UseAlias, Margin = new Thickness(0, 0, 0, 9) }; form.Children.Add(useAlias);
            var tone = new ComboBox { ItemsSource = new[] { "温暖自然", "简短直接", "耐心讲解" }, SelectedItem = previous.Tone, Margin = new Thickness(0, 4, 0, 8) };
            form.Children.Add(new TextBlock { Text = "表达方案" }); form.Children.Add(tone);
            if (tone.SelectedIndex < 0) tone.SelectedIndex = 0;
            var style = Field(form, "用一句话描述表达偏好（可跳过）", previous.Style, 350);
            var speakers = new ComboBox { Margin = new Thickness(0, 4, 0, 8) };
            speakers.Items.Add("自动选择中文声音"); speakers.SelectedIndex = 0;
            foreach (var voice in ChineseSpeech.Voices()) speakers.Items.Add(voice.DisplayName);
            if (!String.IsNullOrWhiteSpace(previous.Voice) && speakers.Items.Contains(previous.Voice)) speakers.SelectedItem = previous.Voice;
            SpeechPlayback demo = null;
            var preview = new CancellationTokenSource();
            form.Children.Add(new TextBlock { Text = "本机中文音色" }); form.Children.Add(speakers);
            var rate = new ComboBox { ItemsSource = new[] { -2, -1, 0, 1, 2 }, SelectedItem = Math.Max(-2, Math.Min(2, previous.Rate)), Margin = new Thickness(0, 4, 0, 8) };
            form.Children.Add(new TextBlock { Text = "语速（0 为默认）" }); form.Children.Add(rate);
            var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            var buttons = new WrapPanel();
            var play = new Button { Content = "试听", Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 5, 8, 5) };
            var save = new Button { Content = "保存角色", Padding = new Thickness(8, 5, 8, 5) };
            buttons.Children.Add(play); buttons.Children.Add(save); form.Children.Add(buttons); form.Children.Add(message);
            play.Click += async delegate
            {
                try
                {
                    if (speakers.Items.Count < 2) { message.Text = "未找到 Windows 中文语音。"; return; }
                    play.IsEnabled = false;
                    if (demo != null) { demo.Dispose(); demo = null; }
                    var wav = await ChineseSpeech.Synthesize("你好，我是" + (String.IsNullOrWhiteSpace(name.Text) ? "Lily" : name.Text.Trim()) + "。今天想做点什么？", speakers.SelectedIndex <= 0 ? null : Convert.ToString(speakers.SelectedItem), (int)rate.SelectedItem, preview.Token);
                    if (preview.IsCancellationRequested) return;
                    demo = new SpeechPlayback(wav, delegate { }, AudioSettings.Current.Speaker); demo.Play();
                }
                catch (OperationCanceledException) { }
                catch (Exception) { message.Text = "试听失败，请检查播放设备。"; }
                finally { play.IsEnabled = true; }
            };
            save.Click += delegate
            {
                var updated = new LilyProfile { Name = String.IsNullOrWhiteSpace(name.Text) ? "Lily" : name.Text.Trim(), UserAlias = alias.Text.Trim(), UseAlias = useAlias.IsChecked == true,
                    Tone = Convert.ToString(tone.SelectedItem), Style = style.Text.Trim(), Voice = speakers.SelectedIndex <= 0 ? null : Convert.ToString(speakers.SelectedItem), Rate = (int)rate.SelectedItem };
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string staged = path + ".next"; File.WriteAllText(staged, json.Serialize(updated));
                    if (File.Exists(path)) File.Replace(staged, path, null); else File.Move(staged, path);
                    current = updated; panel.DialogResult = true;
                }
                catch (Exception) { message.Text = "无法保存角色设置。"; }
            };
            panel.Content = form;
            try { panel.ShowDialog(); } finally { preview.Cancel(); if (demo != null) demo.Dispose(); }
        }

        static TextBox Field(StackPanel form, string label, string value, int limit)
        {
            form.Children.Add(new TextBlock { Text = label });
            var field = new TextBox { Text = value ?? "", MaxLength = limit, Margin = new Thickness(0, 4, 0, 8), Padding = new Thickness(5) };
            form.Children.Add(field); return field;
        }
    }
}
