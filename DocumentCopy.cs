using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Heylily
{
    internal static class DocumentCopy
    {
        const string entryName = "word/document.xml";
        static readonly XNamespace word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        internal static void Show(Window owner)
        {
            var dialog = new Window { Owner = owner, Width = 510, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Title = "替换文档副本中的文字", WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontFamily = owner.FontFamily };
            var layout = new StackPanel { Margin = new Thickness(15) };
            var choose = new Button { Content = "选择 .docx 文件", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 4, 8, 4) };
            var info = new TextBlock { Text = "替换正文中格式一致的文字，生成新文件。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 7) };
            var find = new TextBox { MaxLength = 500, Padding = new Thickness(5), Margin = new Thickness(0, 4, 0, 7) };
            var replacement = new TextBox { MaxLength = 1000, Padding = new Thickness(5), Margin = new Thickness(0, 4, 0, 7) };
            var run = new Button { Content = "确认并生成副本", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 4, 8, 4) };
            string input = null;
            bool active = false;
            choose.Click += delegate
            {
                var picker = new OpenFileDialog { Filter = "Word 文档 (*.docx)|*.docx", CheckFileExists = true };
                if (picker.ShowDialog(dialog) != true) return;
                input = picker.FileName; info.Text = input; run.IsEnabled = true;
            };
            dialog.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) { if (active) e.Cancel = true; };
            run.Click += async delegate
            {
                string from = find.Text, to = replacement.Text, source = input;
                if (String.IsNullOrEmpty(from) || from == to) { info.Text = "请输入要替换的文字，并填写不同的替换内容。"; return; }
                var picker = new SaveFileDialog { Filter = "Word 文档 (*.docx)|*.docx", FileName = Path.GetFileNameWithoutExtension(source) + "_Lily.docx", InitialDirectory = Path.GetDirectoryName(source), OverwritePrompt = false };
                if (picker.ShowDialog(dialog) != true) return;
                string target = picker.FileName;
                string details = "在正文中查找「" + from + "」，替换为「" + to + "」。\n读取：" + source + "\n写入新副本：" + target;
                if (MessageBox.Show(dialog, details, "批准文档修改？", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                active = true; choose.IsEnabled = run.IsEnabled = false;
                try
                {
                    int replacements = await Task.Run(delegate { return Replace(source, target, from, to); });
                    info.Text = "已检查 " + replacements + " 处替换。副本：\n" + target;
                }
                catch (InvalidDataException error) { info.Text = error.Message; }
                catch (Exception) { info.Text = "无法读取文档或写入副本，请检查文件是否已占用。"; }
                finally { active = false; choose.IsEnabled = run.IsEnabled = true; }
            };
            foreach (UIElement control in new UIElement[] { choose, info, new TextBlock { Text = "查找" }, find, new TextBlock { Text = "替换为" }, replacement, run }) layout.Children.Add(control);
            dialog.Content = layout; dialog.ShowDialog();
        }

        internal static int Replace(string input, string output, string before, string after)
        {
            if (String.IsNullOrEmpty(before) || before == after) throw new InvalidDataException("请填写有效的查找和替换文字。");
            if (!String.Equals(Path.GetExtension(input), ".docx", StringComparison.OrdinalIgnoreCase) || !String.Equals(Path.GetExtension(output), ".docx", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请选择 .docx 文档。");
            if (File.Exists(output)) throw new InvalidDataException("目标文件已存在，请选择新文件名。");
            if (new FileInfo(input).Length > 64L * 1024 * 1024) throw new InvalidDataException("支持不超过 64 MB 的文档。");
            string temp = Path.Combine(Path.GetDirectoryName(output), ".heylily-doc-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.Copy(input, temp, false);
                XDocument document;
                int changes = 0;
                using (var zip = ZipFile.Open(temp, ZipArchiveMode.Update))
                {
                    if (zip.Entries.Any(e => e.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase) || e.FullName.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("请使用普通的无宏、无数字签名文档。");
                    var entry = zip.GetEntry(entryName);
                    document = Load(entry);
                    var body = document.Root == null ? null : document.Root.Element(word + "body");
                    if (body == null) throw new InvalidDataException("未找到可编辑的正文。");
                    foreach (var candidate in body.Descendants(word + "t").Where(text => !text.Ancestors().Any(parent => parent.Name == word + "fldSimple" || parent.Name == word + "sdt" || parent.Name == word + "del")))
                    {
                        string original = candidate.Value;
                        for (int offset = 0; (offset = original.IndexOf(before, offset, StringComparison.Ordinal)) >= 0; offset += before.Length) changes++;
                        if (!original.Contains(before)) continue;
                        candidate.Value = original.Replace(before, after);
                        candidate.SetAttributeValue(XNamespace.Xml + "space", "preserve");
                    }
                    if (changes == 0) throw new InvalidDataException("未找到格式连续的对应文字。跨格式或跨段落的文字暂不替换。");
                    entry.Delete();
                    using (var stream = zip.CreateEntry(entryName, CompressionLevel.Optimal).Open()) document.Save(stream, SaveOptions.DisableFormatting);
                }
                using (var zip = ZipFile.OpenRead(temp)) if (!XNode.DeepEquals(document, Load(zip.GetEntry(entryName)))) throw new InvalidDataException("副本未通过保存校验。");
                File.Move(temp, output);
                return changes;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        static XDocument Load(ZipArchiveEntry entry)
        {
            if (entry == null || entry.Length > 24L * 1024 * 1024) throw new InvalidDataException("正文缺失或过大。");
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 25000000 })) return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
    }
}
