using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace Heylily
{
    internal sealed class LocalHistory
    {
        readonly string folder;
        readonly string archive;
        readonly string settings;
        readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        internal bool Enabled { get; private set; }
        internal int VoiceMinutes { get; private set; }

        internal LocalHistory(string storageFolder = null)
        {
            folder = storageFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Heylily");
            archive = Path.Combine(folder, "chat.jsonl"); settings = Path.Combine(folder, "settings.txt");
            Enabled = true; VoiceMinutes = 3;
            try
            {
                if (!File.Exists(settings)) return;
                string[] values = File.ReadAllLines(settings);
                int minutes;
                if (values.Length != 2 || !Int32.TryParse(values[1], out minutes) || !ValidTimeout(minutes)) return;
                Enabled = values[0] == "1";
                VoiceMinutes = minutes;
            }
            catch (IOException) { Enabled = false; }
            catch (UnauthorizedAccessException) { Enabled = false; }
        }

        internal bool Configure(bool enabled, int voiceMinutes)
        {
            if (!ValidTimeout(voiceMinutes)) return false;
            if (!Write(delegate
            {
                string next = settings + ".new";
                File.WriteAllLines(next, new[] { enabled ? "1" : "0", voiceMinutes.ToString() });
                if (File.Exists(settings)) File.Replace(next, settings, null);
                else File.Move(next, settings);
            })) return false;
            Enabled = enabled; VoiceMinutes = voiceMinutes;
            return true;
        }

        internal bool Append(bool user, string text, int scenePart, ScenePlan plan = null)
        {
            if (!Enabled) return true;
            return Write(delegate
            {
                string record = serializer.Serialize(new HistoryItem { User = user, Text = text, ScenePart = scenePart, SceneTitle = plan == null ? null : plan.Title, SceneSource = plan == null ? null : plan.Source });
                File.AppendAllText(archive, record + Environment.NewLine);
            });
        }

        internal IEnumerable<HistoryItem> ReadRecent(string query = null, int limit = 60)
        {
            var recent = new Queue<HistoryItem>();
            try
            {
                if (!File.Exists(archive)) return recent;
                foreach (string line in File.ReadLines(archive))
                {
                    HistoryItem item;
                    try { item = serializer.Deserialize<HistoryItem>(line); }
                    catch (ArgumentException) { continue; }
                    catch (InvalidOperationException) { continue; }
                    if (item == null || item.Text == null || item.ScenePart < -1 || item.ScenePart >= GearScene.Names.Length) continue;
                    if (!String.IsNullOrWhiteSpace(query) && item.Text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                    recent.Enqueue(item);
                    if (recent.Count > limit) recent.Dequeue();
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return recent;
        }

        internal bool Clear() { return Write(delegate { File.Delete(archive); }); }

        bool Write(Action action)
        {
            try { Directory.CreateDirectory(folder); action(); return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static bool ValidTimeout(int minutes) { return minutes == 1 || minutes == 3 || minutes == 5 || minutes == 10; }

        internal static bool SelfTest()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "history-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var first = new LocalHistory(path);
                if (!first.Append(false, "太阳轮", 1) || !first.Configure(false, 5) || !first.Append(true, "不保存", -1)) return false;
                var second = new LocalHistory(path);
                var stored = new List<HistoryItem>(second.ReadRecent());
                return !second.Enabled && second.VoiceMinutes == 5 && stored.Count == 1 && stored[0].ScenePart == 1
                    && new List<HistoryItem>(second.ReadRecent("太阳")).Count == 1 && new List<HistoryItem>(second.ReadRecent("不保存")).Count == 0
                    && second.Clear() && new List<HistoryItem>(second.ReadRecent()).Count == 0;
            }
            finally
            {
                if (Directory.Exists(path))
                {
                    foreach (string file in Directory.GetFiles(path)) File.Delete(file);
                    Directory.Delete(path);
                }
            }
        }
    }

    public sealed class HistoryItem
    {
        public bool User { get; set; }
        public string Text { get; set; }
        public int ScenePart { get; set; }
        public string SceneTitle { get; set; }
        public string SceneSource { get; set; }
    }
}
