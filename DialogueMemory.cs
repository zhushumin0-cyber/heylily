using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Heylily
{
    public sealed class SavedPreferences
    {
        public string Name { get; set; }
        public string Tone { get; set; }
    }

    internal sealed class DialogueMemory
    {
        readonly string path;
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        internal DialogueMemory(string file = null) { path = file ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Heylily", "preferences-memory.json"); }

        SavedPreferences Read()
        {
            return File.Exists(path) ? json.Deserialize<SavedPreferences>(File.ReadAllText(path)) ?? new SavedPreferences() : new SavedPreferences();
        }

        void Save(SavedPreferences record)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string staged = path + ".next";
            File.WriteAllText(staged, json.Serialize(record));
            if (File.Exists(path)) File.Replace(staged, path, null); else File.Move(staged, path);
        }

        internal string Handle(string cue)
        {
            string text = cue.Trim().TrimEnd('。', '！', '？', '!', '?');
            if (text == "你记住了什么" || text == "你记得我的哪些偏好" || text == "查看我的记忆") return Describe();
            if (text == "忘记我的称呼" || text == "忘记我的回复偏好")
            {
                var item = Read();
                if (text.Contains("称呼")) item.Name = null; else item.Tone = null;
                Save(item); return "已清除这条偏好记忆。";
            }
            var name = Regex.Match(text, @"^(?:请)?记住[：:，, ]*(?:以后)?(?:请)?叫我[：:，, ]*([\p{L}][\p{L}\p{N} ·_-]{0,19})$");
            if (name.Success)
            {
                var item = Read(); item.Name = name.Groups[1].Value.Trim();
                if (Regex.IsMatch(item.Name, "密码|验证码|身份证|银行卡") || Regex.IsMatch(item.Name, @"\d{5,}")) return "请用称呼或昵称。";
                Save(item); return "记住了，我以后会叫你「" + item.Name + "」。";
            }
            var tone = Regex.Match(text, @"^(?:请)?记住[：:，, ]*(?:我喜欢|以后请|以后|请)(?:你)?(?:用)?(简短|简洁|详细|耐心|直接)(?:一点|一些|的)?(?:地)?(?:回复|回答|解释)$");
            if (tone.Success)
            {
                var item = Read(); item.Tone = tone.Groups[1].Value; Save(item);
                return "记住了，以后我会用更" + item.Tone + "的方式回复。";
            }
            return null;
        }

        internal string Describe()
        {
            var item = Read();
            if (item.Name == null && item.Tone == null) return "还没有记住称呼或回复偏好。待办可以问「我还有哪些待办」。";
            return "本机记忆：" + (item.Name == null ? "" : "称呼「" + item.Name + "」。") + (item.Tone == null ? "" : "回复偏好为「" + item.Tone + "」。");
        }

        internal string Context()
        {
            try
            {
                var item = Read();
                return (item.Name == null ? "" : "用户明确希望被称为「" + item.Name + "」。") + (item.Tone == null ? "" : "用户明确偏好「" + item.Tone + "」的回复方式。");
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
            catch (ArgumentException) { return ""; }
            catch (InvalidOperationException) { return ""; }
        }

        internal void Clear()
        {
            File.Delete(path);
        }

        internal static bool SelfTest()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dialogue-memory-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var first = new DialogueMemory(path);
                if (first.Handle("记住以后叫我Ming") == null || first.Handle("记住我喜欢简短的回复") == null) return false;
                var next = new DialogueMemory(path);
                if (!next.Context().Contains("Ming") || !next.Context().Contains("简短") || next.Handle("我喜欢咖啡") != null) return false;
                next.Handle("忘记我的称呼"); if (next.Context().Contains("Ming")) return false;
                next.Clear(); return next.Context().Length == 0;
            }
            finally { File.Delete(path); File.Delete(path + ".next"); }
        }
    }
}
