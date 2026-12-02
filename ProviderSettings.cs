using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

namespace Heylily
{
    public sealed class ModelPreferences
    {
        public string ChatUrl { get; set; }
        public string ChatModel { get; set; }
        public string VisionModel { get; set; }
        public string SpeechUrl { get; set; }
        public string SpeechModel { get; set; }
        public string SpeechFormat { get; set; }
        public string EncryptedKey { get; set; }
        public string QuickVisionConsent { get; set; }
    }

    internal static class ProviderSettings
    {
        static readonly byte[] salt = Encoding.UTF8.GetBytes("Heylily provider credentials v1");
        static readonly string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Heylily");
        static readonly string path = Path.Combine(folder, "provider.json");
        static readonly JavaScriptSerializer json = new JavaScriptSerializer();
        static ModelPreferences configured = Read();

        internal static Uri ChatUrl { get { return Url(Choose(configured.ChatUrl, "LILY_CHAT_URL")); } }
        internal static Uri SpeechUrl { get { return Url(Choose(configured.SpeechUrl, "LILY_TRANSCRIBE_URL")); } }
        internal static string ChatModel { get { return Choose(configured.ChatModel, "LILY_MODEL"); } }
        internal static string VisionModel { get { return Choose(configured.VisionModel, "LILY_VISION_MODEL"); } }
        internal static string SpeechModel { get { return Choose(configured.SpeechModel, "LILY_TRANSCRIBE_MODEL"); } }
        internal static string SpeechFormat { get { return Choose(configured.SpeechFormat, "LILY_TRANSCRIBE_FORMAT"); } }
        internal static string Key { get { return Decrypt(configured.EncryptedKey) ?? Environment.GetEnvironmentVariable("LILY_API_KEY"); } }
        internal static bool StoredKey { get { return !String.IsNullOrWhiteSpace(configured.EncryptedKey); } }
        internal static string VisionScope { get { return VisionScopeFor(ChatUrl, VisionModel); } }
        internal static bool QuickVisionAllowed(string scope)
        {
            return scope != null && scope == VisionScope && scope == configured.QuickVisionConsent;
        }

        static string VisionScopeFor(Uri endpoint, string model)
        {
            if (endpoint == null || String.IsNullOrWhiteSpace(model)) return null;
            using (var hash = SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri + "\n" + model)));
        }

        internal static bool ConfirmQuickVision(Window owner, string scope)
        {
            var endpoint = ChatUrl;
            if (scope == null || endpoint == null || scope != VisionScope) return false;
            const string detail = "允许 Lily 将包含所有显示器的截图和问题发给该视觉服务？以后明确问屏幕时会自动发送这一轮，可在设置 → AI 接入撤销。";
            if (MessageBox.Show(owner, detail + "\n\n服务：" + endpoint.Authority + "\n模型：" + VisionModel,
                "允许一轮屏幕协助？", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes || scope != VisionScope) return false;
            var next = Read();
            next.QuickVisionConsent = scope;
            try { Save(next); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return true;
        }

        static string Choose(string value, string variable) { return String.IsNullOrWhiteSpace(value) ? Environment.GetEnvironmentVariable(variable) : value; }
        static Uri Url(string value)
        {
            Uri url;
            return Uri.TryCreate(value, UriKind.Absolute, out url) && url.Scheme == Uri.UriSchemeHttps && String.IsNullOrEmpty(url.UserInfo) && String.IsNullOrEmpty(url.Fragment) ? url : null;
        }

        static ModelPreferences Read()
        {
            try { if (File.Exists(path)) return json.Deserialize<ModelPreferences>(File.ReadAllText(path)) ?? new ModelPreferences(); }
            catch (Exception error) { if (!(error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is InvalidOperationException)) throw; }
            return new ModelPreferences();
        }

        static string Encrypt(string clear) { return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(clear), salt, DataProtectionScope.CurrentUser)); }
        static string Decrypt(string encrypted)
        {
            if (String.IsNullOrWhiteSpace(encrypted)) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(encrypted), salt, DataProtectionScope.CurrentUser)); }
            catch (CryptographicException) { return null; }
            catch (FormatException) { return null; }
        }

        static void Save(ModelPreferences model)
        {
            Directory.CreateDirectory(folder);
            string staging = path + ".next";
            File.WriteAllText(staging, json.Serialize(model));
            if (File.Exists(path)) File.Replace(staging, path, null); else File.Move(staging, path);
            configured = model;
        }

        internal static void Show(Window parent, ChatService chat)
        {
            var window = new Window { Owner = parent, Title = "Lily · AI 接入", Width = 550, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, FontFamily = parent.FontFamily };
            var form = new StackPanel { Margin = new Thickness(15) };
            if (OfflineVision.Available)
                form.Children.Add(new TextBlock { Text = "问屏 · 已启用本机 Qwen3-VL 2B，无需 API Key。", Margin = new Thickness(0, 0, 0, 8) });
            var chatUrl = Field(form, "对话与视觉 HTTPS 地址", ChatUrl == null ? "" : ChatUrl.AbsoluteUri);
            var chatModel = Field(form, "对话模型", ChatModel);
            var visionModel = Field(form, "视觉模型（可留空）", VisionModel);
            var speechUrl = Field(form, "会议转写 HTTPS 地址（可留空）", SpeechUrl == null ? "" : SpeechUrl.AbsoluteUri);
            var speechModel = Field(form, "转写模型", SpeechModel);
            var speechFormat = Field(form, "转写结果格式（默认 verbose_json）", SpeechFormat);
            form.Children.Add(new TextBlock { Text = StoredKey ? "API Key · 已加密保存，留空保留" : "API Key · 仅本机加密保存" });
            var key = new PasswordBox { MaxLength = 500, Margin = new Thickness(0, 4, 0, 8), Padding = new Thickness(5) };
            form.Children.Add(key);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 5) };
            var buttons = new WrapPanel(); form.Children.Add(buttons); form.Children.Add(status);
            var save = new Button { Content = "保存", Margin = new Thickness(0, 0, 7, 0), Padding = new Thickness(8, 4, 8, 4) };
            var test = new Button { Content = "测试已保存的对话配置", Margin = new Thickness(0, 0, 7, 0), Padding = new Thickness(8, 4, 8, 4) };
            var remove = new Button { Content = "移除本机 Key", Padding = new Thickness(8, 4, 8, 4) };
            var revoke = new Button { Content = "撤销整屏自动发送", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 4, 8, 4) };
            foreach (var item in new[] { save, test, remove }) buttons.Children.Add(item);
            buttons.Children.Add(revoke);
            save.Click += delegate
            {
                var next = new ModelPreferences { ChatUrl = chatUrl.Text.Trim(), ChatModel = chatModel.Text.Trim(), VisionModel = visionModel.Text.Trim(), SpeechUrl = speechUrl.Text.Trim(), SpeechModel = speechModel.Text.Trim(), SpeechFormat = speechFormat.Text.Trim() };
                if ((next.ChatUrl.Length > 0 && Url(next.ChatUrl) == null) || (next.SpeechUrl.Length > 0 && Url(next.SpeechUrl) == null)) { status.Text = "请填写有效的 HTTPS 地址，地址里不要包含账号或密码。"; return; }
                bool changedHosts = ChangedAuthority(ChatUrl, Url(next.ChatUrl)) || ChangedAuthority(SpeechUrl, Url(next.SpeechUrl));
                if ((changedHosts && !String.IsNullOrWhiteSpace(Key)) || key.Password.Length > 0)
                    if (MessageBox.Show(window, "Key 将用于你填写的对话与转写服务。请先确认这些地址属于你信任的服务商。", "保存 AI 配置？", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                try
                {
                    next.EncryptedKey = key.Password.Length > 0 ? Encrypt(key.Password.Trim()) : configured.EncryptedKey;
                    if (VisionScopeFor(Url(Choose(next.ChatUrl, "LILY_CHAT_URL")), Choose(next.VisionModel, "LILY_VISION_MODEL")) == VisionScope)
                        next.QuickVisionConsent = configured.QuickVisionConsent;
                    Save(next); key.Clear(); status.Text = "已保存。配置会用于后续请求。";
                }
                catch (Exception) { status.Text = "无法保存 AI 配置。"; }
            };
            remove.Click += delegate
            {
                if (MessageBox.Show(window, "移除本机加密记录的 Key？启动环境中的 Key 需要在启动环境里删除。", "移除 Key", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                var next = Read(); next.EncryptedKey = null; next.QuickVisionConsent = null;
                try { Save(next); key.Clear(); status.Text = "本机保存的 Key 已移除。"; }
                catch (Exception) { status.Text = "无法移除本机 Key。"; }
            };
            revoke.Click += delegate
            {
                try
                {
                    var next = Read(); next.QuickVisionConsent = null;
                    Save(next); status.Text = "已撤销。下次一轮屏幕协助会重新询问。";
                }
                catch (Exception) { status.Text = "未能撤销，请重试。"; }
            };
            test.Click += async delegate
            {
                if (!chat.Enabled) { status.Text = "请先保存完整的对话地址、模型和 Key。"; return; }
                test.IsEnabled = save.IsEnabled = remove.IsEnabled = false;
                status.Text = "正在发送一条简短的连接测试…";
                try { await chat.CheckConnection(); status.Text = "对话模型已返回有效内容。"; }
                catch (Exception) { status.Text = "连接测试失败，请检查地址、模型和 Key。"; }
                finally { test.IsEnabled = save.IsEnabled = remove.IsEnabled = true; }
            };
            window.Content = form; window.ShowDialog();
        }

        static bool ChangedAuthority(Uri prior, Uri next) { return next != null && (prior == null || prior.Authority != next.Authority); }

        static TextBox Field(StackPanel form, string label, string value)
        {
            form.Children.Add(new TextBlock { Text = label });
            var field = new TextBox { Text = value ?? "", MaxLength = 1024, Margin = new Thickness(0, 4, 0, 8), Padding = new Thickness(5) };
            form.Children.Add(field); return field;
        }

        internal static bool SelfTest()
        {
            return Decrypt(Encrypt("temporary-check-key")) == "temporary-check-key" && Decrypt("bad input") == null && Url("file:///C:/a.txt") == null
                && VisionScopeFor(Url("https://example.com/model"), "vision") != VisionScopeFor(Url("https://example.com/other"), "vision")
                && VisionScopeFor(Url("https://example.com/model"), "vision") != VisionScopeFor(Url("https://example.com/model"), "other")
                && VisionScopeFor(null, "vision") == null;
        }
    }
}
