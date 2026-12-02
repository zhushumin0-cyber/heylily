using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Xml.Linq;
using NAudio.Wave;

namespace Heylily
{
    public sealed class MeetingItem
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public DateTime Created { get; set; }
        public string State { get; set; }
        public bool Online { get; set; }
        public string Notes { get; set; }
        public List<MeetingLine> Lines { get; set; }
        public override string ToString() { return Created.ToLocalTime().ToString("MM-dd HH:mm") + "  " + Title; }
    }

    public sealed class MeetingLine
    {
        public double Start { get; set; }
        public string Track { get; set; }
        public string Speaker { get; set; }
        public string Text { get; set; }
        public override string ToString() { return TimeSpan.FromSeconds(Start).ToString(@"hh\:mm\:ss") + "  " + (String.IsNullOrWhiteSpace(Speaker) ? Track : Speaker) + "  " + Text; }
    }

    internal sealed class MeetingArchive
    {
        readonly string root;
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16000000 };
        internal MeetingArchive(string path = null) { root = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Heylily", "Meetings"); }

        internal MeetingItem Create(string name, bool online)
        {
            var item = new MeetingItem { Id = Guid.NewGuid().ToString("N"), Title = name, Created = DateTime.UtcNow, Online = online, State = "录制中", Notes = "", Lines = new List<MeetingLine>() };
            Save(item); return item;
        }

        internal void Save(MeetingItem item)
        {
            string folder = Folder(item.Id);
            Directory.CreateDirectory(folder);
            string target = Path.Combine(folder, "meeting.json"), temp = target + ".next";
            File.WriteAllText(temp, json.Serialize(item));
            if (File.Exists(target)) File.Replace(temp, target, null);
            else File.Move(temp, target);
        }

        internal IEnumerable<MeetingItem> Find(string query, string liveId = null)
        {
            if (!Directory.Exists(root)) return new MeetingItem[0];
            var items = new List<MeetingItem>();
            foreach (string folder in Directory.EnumerateDirectories(root))
            {
                string path = Path.Combine(folder, "meeting.json");
                if (!File.Exists(path)) continue;
                try
                {
                    var item = json.Deserialize<MeetingItem>(File.ReadAllText(path));
                    if (item == null || item.Id != Path.GetFileName(folder) || item.Lines == null) continue;
                    if (item.State == "录制中" && item.Id != liveId) item.State = "录制中断 · 请检查音频";
                    if (String.IsNullOrWhiteSpace(query) || Matches(item.Title, query) || Matches(item.Notes, query) || item.Lines.Any(line => Matches(line.Text, query))) items.Add(item);
                }
                catch (IOException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            return items.OrderByDescending(item => item.Created).ToArray();
        }

        static bool Matches(string text, string query) { return text != null && text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0; }
        internal string Audio(MeetingItem item, string track) { return Path.Combine(Folder(item.Id), track == "系统声音" ? "system.wav" : "microphone.wav"); }

        internal void Delete(MeetingItem item)
        {
            string folder = Folder(item.Id);
            foreach (string filename in new[] { "microphone.wav", "system.wav", "meeting.json.next", "meeting.json" }) File.Delete(Path.Combine(folder, filename));
            if (Directory.Exists(folder)) Directory.Delete(folder);
        }

        string Folder(string id)
        {
            Guid checkedId;
            if (!Guid.TryParseExact(id, "N", out checkedId)) throw new ArgumentException("会议编号无效。");
            return Path.Combine(root, checkedId.ToString("N"));
        }

        internal void ExportWord(MeetingItem item, string path)
        {
            XNamespace word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            using (var output = new FileStream(path, FileMode.CreateNew))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                Put(zip, "[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
                Put(zip, "_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
                var lines = new[] { item.Title, item.Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm") }.Concat((item.Notes ?? "").Replace("\r", "").Split('\n'));
                var document = new XElement(word + "document", new XAttribute(XNamespace.Xmlns + "w", word), new XElement(word + "body", lines.Select(line => new XElement(word + "p", new XElement(word + "r", new XElement(word + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), line))))));
                Put(zip, "word/document.xml", document.ToString(SaveOptions.DisableFormatting));
            }
        }

        static void Put(ZipArchive zip, string name, string value)
        {
            using (var text = new StreamWriter(zip.CreateEntry(name).Open())) text.Write(value);
        }

        internal static bool SelfTest()
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "meeting-check-" + Guid.NewGuid().ToString("N"));
            var archive = new MeetingArchive(root);
            MeetingItem item = null;
            string word = Path.Combine(root, "test.docx"), edited = Path.Combine(root, "test-edited.docx");
            try
            {
                item = archive.Create("版本评审", true);
                if (!archive.Find("版本").Single().State.StartsWith("录制中断")) return false;
                item.Lines = MeetingTranscription.Parse("{\"segments\":[{\"start\":1.2,\"text\":\"确认桌面版本\"}]}", "系统声音", 10);
                item.Notes = "先验证本地版本"; item.State = "已录制";
                using (var wave = new WaveFileWriter(archive.Audio(item, "系统声音"), new WaveFormat(8000, 16, 1))) wave.Write(new byte[16000], 0, 16000);
                using (var readable = new WaveFileReader(archive.Audio(item, "系统声音"))) if (Math.Abs(readable.TotalTime.TotalSeconds - 1) > 0.01) return false;
                archive.Save(item);
                var found = archive.Find("桌面").Single();
                if (found.Id != item.Id || Math.Abs(found.Lines[0].Start - 11.2) > 0.01 || found.State != "已录制") return false;
                archive.ExportWord(item, word);
                byte[] original = File.ReadAllBytes(word);
                if (DocumentCopy.Replace(word, edited, "本地版本", "桌面版本") != 1 || !File.ReadAllBytes(word).SequenceEqual(original)) return false;
                using (var zip = ZipFile.OpenRead(edited))
                using (var read = new StreamReader(zip.GetEntry("word/document.xml").Open())) if (!read.ReadToEnd().Contains("先验证桌面版本")) return false;
                return true;
            }
            finally
            {
                if (item != null) archive.Delete(item);
                File.Delete(word); File.Delete(edited);
                if (Directory.Exists(root)) Directory.Delete(root);
            }
        }
    }

    internal sealed class MeetingTranscription
    {
        static readonly HttpClient http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(45) };
        readonly Uri url = ProviderSettings.SpeechUrl;
        readonly string model = ProviderSettings.SpeechModel, key = ProviderSettings.Key, format = ProviderSettings.SpeechFormat;
        internal bool Configured { get { return url != null && !String.IsNullOrWhiteSpace(model) && !String.IsNullOrWhiteSpace(key); } }

        internal async Task<List<MeetingLine>> Send(byte[] audio, string track, double start, CancellationToken cancellation)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, url))
            using (var body = new MultipartFormDataContent())
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                var bytes = new ByteArrayContent(audio);
                bytes.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                body.Add(bytes, "file", "meeting.wav"); body.Add(new StringContent(model), "model");
                body.Add(new StringContent(String.IsNullOrWhiteSpace(format) ? "verbose_json" : format), "response_format");
                request.Content = body;
                using (var response = await http.SendAsync(request, cancellation).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    return Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false), track, start);
                }
            }
        }

        internal async Task<List<MeetingLine>> SendFile(string path, string track, CancellationToken cancellation)
        {
            var result = new List<MeetingLine>();
            if (!File.Exists(path)) return result;
            using (var input = new WaveFileReader(path))
            {
                var data = new byte[input.WaveFormat.AverageBytesPerSecond * 24];
                int count;
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    double start = input.CurrentTime.TotalSeconds;
                    count = input.Read(data, 0, data.Length);
                    if (count <= 0) break;
                    byte[] wav;
                    using (var memory = new MemoryStream())
                    {
                        using (var writer = new WaveFileWriter(memory, input.WaveFormat)) writer.Write(data, 0, count);
                        wav = memory.ToArray();
                    }
                    result.AddRange(await Send(wav, track, start, cancellation).ConfigureAwait(false));
                }
            }
            return result;
        }

        internal static List<MeetingLine> Parse(string response, string track, double start)
        {
            var json = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(response);
            var result = new List<MeetingLine>();
            object raw;
            if (json.TryGetValue("segments", out raw) && raw is System.Collections.IList)
                foreach (var segment in ((System.Collections.IList)raw).Cast<object>().OfType<Dictionary<string, object>>())
                {
                    object text, from;
                    double offset;
                    if (!segment.TryGetValue("text", out text) || String.IsNullOrWhiteSpace(text as string)) continue;
                    if (!segment.TryGetValue("start", out from) || !Double.TryParse(Convert.ToString(from, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out offset) || Double.IsNaN(offset) || Double.IsInfinity(offset) || offset < 0 || offset > 86400) offset = 0;
                    // Provider speaker identities are chunk-local. Users can assign stable meeting labels.
                    result.Add(new MeetingLine { Start = start + offset, Track = track, Text = ((string)text).Trim() });
                }
            if (result.Count == 0 && json.TryGetValue("text", out raw) && !String.IsNullOrWhiteSpace(raw as string)) result.Add(new MeetingLine { Start = start, Track = track, Text = ((string)raw).Trim() });
            return result;
        }
    }
}
