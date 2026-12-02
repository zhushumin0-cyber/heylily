using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NAudio.CoreAudioApi;

namespace Heylily
{
    public sealed class AudioPreferences
    {
        public string Microphone { get; set; }
        public string Speaker { get; set; }
    }

    internal static class AudioSettings
    {
        static readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Heylily", "audio.json");
        static readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        static AudioPreferences current = Load();
        internal static AudioPreferences Current { get { return current; } }

        static AudioPreferences Load()
        {
            try
            {
                if (File.Exists(path)) return serializer.Deserialize<AudioPreferences>(File.ReadAllText(path)) ?? new AudioPreferences();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return new AudioPreferences();
        }

        internal static MMDevice Open(DataFlow flow, string id)
        {
            using (var devices = new MMDeviceEnumerator())
            {
                var device = String.IsNullOrEmpty(id) ? devices.GetDefaultAudioEndpoint(flow, Role.Console) : devices.GetDevice(id);
                try
                {
                    if (device.State != DeviceState.Active || device.DataFlow != flow)
                        throw new InvalidOperationException("所选音频设备不可用。请重新连接设备或在设置中切换。");
                    return device;
                }
                catch { device.Dispose(); throw; }
            }
        }

        sealed class Option
        {
            internal string Id, Label;
            public override string ToString() { return Label; }
        }

        static void LoadChoices(ComboBox list, DataFlow flow, string id)
        {
            var options = new List<Option> { new Option { Label = "跟随 Windows 默认设备" } };
            try
            {
                using (var devices = new MMDeviceEnumerator())
                    foreach (var device in devices.EnumerateAudioEndPoints(flow, DeviceState.Active))
                        using (device) options.Add(new Option { Id = device.ID, Label = device.FriendlyName });
            }
            catch (System.Runtime.InteropServices.COMException) { }
            if (!String.IsNullOrEmpty(id) && !options.Any(item => item.Id == id))
                options.Add(new Option { Id = id, Label = "已选设备当前不可用" });
            list.ItemsSource = options;
            list.SelectedItem = options.First(item => item.Id == id || String.IsNullOrEmpty(id) && item.Id == null);
        }

        static string Selection(ComboBox list) { return ((Option)list.SelectedItem).Id; }

        internal static void Show(Window owner)
        {
            var dialog = new Window { Owner = owner, Title = "Lily · 音频设备", Width = 460, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontFamily = owner.FontFamily };
            var form = new StackPanel { Margin = new Thickness(16) };
            var mic = new ComboBox { Margin = new Thickness(0, 5, 0, 8) };
            var speaker = new ComboBox { Margin = new Thickness(0, 5, 0, 8) };
            var meter = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, Margin = new Thickness(0, 4, 0, 8) };
            System.Windows.Automation.AutomationProperties.SetName(mic, "麦克风");
            System.Windows.Automation.AutomationProperties.SetName(speaker, "扬声器或耳机");
            System.Windows.Automation.AutomationProperties.SetName(meter, "麦克风输入音量");
            var status = new TextBlock { Text = "用于 Lily 的语音对话和中文播报。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            var testMic = Button("测试麦克风");
            var testSpeaker = Button("播放测试音");
            var reload = Button("刷新设备");
            var save = Button("保存设置");
            form.Children.Add(new TextBlock { Text = "麦克风" }); form.Children.Add(mic); form.Children.Add(meter); form.Children.Add(testMic);
            form.Children.Add(new TextBlock { Text = "扬声器 / 耳机", Margin = new Thickness(0, 10, 0, 0) });
            form.Children.Add(speaker); form.Children.Add(testSpeaker);
            var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            actions.Children.Add(save); actions.Children.Add(reload); form.Children.Add(actions); form.Children.Add(status);
            LoadChoices(mic, DataFlow.Capture, Current.Microphone);
            LoadChoices(speaker, DataFlow.Render, Current.Speaker);

            OfflineMicrophone input = null;
            SpeechPlayback output = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            DateTime ends = DateTime.MinValue;
            int peak = 0;
            Action stopMic = delegate
            {
                timer.Stop();
                if (input != null) { input.Dispose(); input = null; }
                testMic.Content = "测试麦克风";
            };
            timer.Tick += delegate
            {
                if (input == null) return;
                meter.Value = Math.Min(100, input.Level * 100.0 / 10000);
                peak = Math.Max(peak, input.Level);
                if (input.Failure == null && DateTime.UtcNow < ends) return;
                status.Text = input.Failure ?? (peak >= 520 ? "检测到了声音。" : "输入音量较低，或未检测到声音。");
                stopMic();
            };
            testMic.Click += delegate
            {
                if (input != null) { stopMic(); status.Text = "已停止麦克风测试。"; return; }
                try
                {
                    input = new OfflineMicrophone(false, Selection(mic));
                    input.Start(); peak = 0; meter.Value = 0;
                    ends = DateTime.UtcNow.AddSeconds(5);
                    status.Text = "请说一句话。测试只显示音量。";
                    testMic.Content = "停止测试"; timer.Start();
                }
                catch (Exception) { stopMic(); status.Text = "无法打开所选麦克风，请检查连接和权限。"; }
            };
            testSpeaker.Click += delegate
            {
                if (input != null) stopMic();
                if (output != null) { output.Dispose(); output = null; }
                try
                {
                    SpeechPlayback sample = null;
                    sample = new SpeechPlayback(TestTone(), delegate(object sender, NAudio.Wave.StoppedEventArgs e)
                    {
                        dialog.Dispatcher.BeginInvoke(new Action(delegate
                        {
                            if (output != sample) return;
                            output = null; sample.Dispose();
                            status.Text = e.Exception == null ? "测试音已播放。" : "所选扬声器无法播放。";
                        }));
                    }, Selection(speaker));
                    output = sample; sample.Play(); status.Text = "正在播放短提示音…";
                }
                catch (Exception) { if (output != null) { output.Dispose(); output = null; } status.Text = "无法打开所选扬声器。"; }
            };
            mic.SelectionChanged += delegate { stopMic(); meter.Value = 0; };
            speaker.SelectionChanged += delegate { if (output != null) { output.Dispose(); output = null; } };
            reload.Click += delegate
            {
                string inputId = Selection(mic), outputId = Selection(speaker);
                LoadChoices(mic, DataFlow.Capture, inputId);
                LoadChoices(speaker, DataFlow.Render, outputId);
                status.Text = "已刷新音频设备。";
            };
            save.Click += delegate
            {
                var preferences = new AudioPreferences { Microphone = Selection(mic), Speaker = Selection(speaker) };
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string staged = path + ".next";
                    File.WriteAllText(staged, serializer.Serialize(preferences));
                    if (File.Exists(path)) File.Replace(staged, path, null); else File.Move(staged, path);
                    current = preferences; dialog.DialogResult = true;
                }
                catch (IOException) { status.Text = "无法保存音频设置。"; }
                catch (UnauthorizedAccessException) { status.Text = "无法保存音频设置。"; }
            };
            dialog.Content = form;
            try { dialog.ShowDialog(); }
            finally { stopMic(); if (output != null) { var playing = output; output = null; playing.Dispose(); } }
        }

        static Button Button(string title)
        {
            return new Button { Content = title, Margin = new Thickness(0, 0, 7, 0), Padding = new Thickness(9, 5, 9, 5), HorizontalAlignment = HorizontalAlignment.Left };
        }

        static byte[] TestTone()
        {
            var pcm = new byte[16000];
            for (int i = 0; i < pcm.Length / 2; i++)
            {
                double fade = Math.Min(1, Math.Min(i, pcm.Length / 2 - i) / 400.0);
                short sample = (short)(4200 * fade * Math.Sin(2 * Math.PI * 523.25 * i / 16000));
                pcm[i * 2] = (byte)sample; pcm[i * 2 + 1] = (byte)(sample >> 8);
            }
            return OfflineMicrophone.Wav(pcm);
        }

        internal static bool SelfTest()
        {
            var preferences = new AudioPreferences { Microphone = "mic", Speaker = "speaker" };
            var restored = serializer.Deserialize<AudioPreferences>(serializer.Serialize(preferences));
            var legacy = serializer.Deserialize<AudioPreferences>("{}");
            var tone = TestTone();
            using (var reader = new NAudio.Wave.WaveFileReader(new MemoryStream(tone)))
                return restored.Microphone == "mic" && restored.Speaker == "speaker"
                    && legacy.Microphone == null && legacy.Speaker == null
                    && reader.WaveFormat.SampleRate == 16000 && reader.WaveFormat.Channels == 1
                    && reader.TotalTime == TimeSpan.FromMilliseconds(500);
        }
    }
}
