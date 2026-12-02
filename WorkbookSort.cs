using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Heylily
{
    internal static class WorkbookSort
    {
        static readonly XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        static readonly Regex cellRef = new Regex(@"\A([A-Z]{1,3})([1-9][0-9]{0,6})\z", RegexOptions.CultureInvariant);
        const string sheetPath = "xl/worksheets/sheet1.xml";

        internal static void Show(Window owner)
        {
            var form = new Window { Owner = owner, Title = "排序文件副本", Width = 500, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
            var body = new StackPanel { Margin = new Thickness(16) };
            var path = new TextBlock { Text = "请选择一个 .xlsx 文件", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10) };
            var choose = new Button { Content = "选择要读取的文件", Padding = new Thickness(9, 5, 9, 5), HorizontalAlignment = HorizontalAlignment.Left };
            var label = new TextBlock { Text = "排序列（例如 B），首行保留为表头" };
            var column = new TextBox { Text = "A", MaxLength = 3, Width = 65, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 8) };
            var descending = new CheckBox { Content = "降序", Margin = new Thickness(0, 0, 0, 10) };
            var run = new Button { Content = "检查计划并生成副本", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(9, 5, 9, 5) };
            var result = new TextBlock { Text = "支持单工作表的普通数据区。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            string input = null;
            bool working = false;
            choose.Click += delegate
            {
                var picker = new OpenFileDialog { Filter = "Excel 工作簿 (*.xlsx)|*.xlsx", CheckFileExists = true };
                if (picker.ShowDialog(form) != true) return;
                input = picker.FileName; path.Text = input; run.IsEnabled = true;
            };
            form.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) { if (working) e.Cancel = true; };
            run.Click += async delegate
            {
                string key = column.Text.Trim().ToUpperInvariant();
                string source = input;
                bool reverse = descending.IsChecked == true;
                if (!Regex.IsMatch(key, @"\A[A-Z]{1,3}\z")) { result.Text = "请输入列字母，例如 B。"; return; }
                var picker = new SaveFileDialog { Filter = "Excel 工作簿 (*.xlsx)|*.xlsx", DefaultExt = ".xlsx", AddExtension = true, OverwritePrompt = false,
                    InitialDirectory = Path.GetDirectoryName(source), FileName = Path.GetFileNameWithoutExtension(source) + "_Lily.xlsx" };
                if (picker.ShowDialog(form) != true) return;
                string output = picker.FileName;
                if (File.Exists(output)) { result.Text = "目标路径已有文件，请换一个文件名。"; return; }
                string summary = "按 " + key + " 列" + (reverse ? "降序" : "升序") + "排列数据行，保留首行。\n\n读取：" + source + "\n保存副本：" + output;
                if (MessageBox.Show(form, summary, "批准此文件操作？", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                working = true; run.IsEnabled = choose.IsEnabled = false; result.Text = "正在整理并检查副本…";
                try
                {
                    int count = await Task.Run(delegate { return SortCopy(source, output, key, reverse); });
                    result.Text = "已检查 " + count + " 条数据的排序。副本：\n" + output;
                }
                catch (InvalidDataException problem) { result.Text = problem.Message; }
                catch (Exception) { result.Text = "无法读取原文件或写入副本。请检查文件是否被占用及目录权限。"; }
                finally { working = false; run.IsEnabled = choose.IsEnabled = true; }
            };
            foreach (UIElement item in new UIElement[] { choose, path, label, column, descending, run, result }) body.Children.Add(item);
            form.Content = body; form.ShowDialog();
        }

        static int SortCopy(string input, string output, string column, bool descending)
        {
            if (!Path.GetExtension(input).Equals(".xlsx", StringComparison.OrdinalIgnoreCase) || !Path.GetExtension(output).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择 .xlsx 文件。");
            if (File.Exists(output)) throw new InvalidDataException("目标文件已存在，请选择新文件名。");
            if (new FileInfo(input).Length > 64L * 1024 * 1024) throw new InvalidDataException("此版本支持不超过 64 MB 的工作簿。");
            string staged = Path.Combine(Path.GetDirectoryName(output), ".heylily-sort-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.Copy(input, staged, false);
                int count;
                List<XElement> expectedRows;
                using (var package = ZipFile.Open(staged, ZipArchiveMode.Update))
                {
                    XDocument sheet = Xml(package.GetEntry(sheetPath));
                    string[] strings = SharedStrings(package);
                    var workbook = Xml(package.GetEntry("xl/workbook.xml"));
                    ValidateSheet(package, workbook, sheet);
                    var rows = sheet.Root.Element(x + "sheetData").Elements(x + "row").ToList();
                    expectedRows = Order(rows, column, descending, strings);
                    count = rows.Count - 1;
                    package.GetEntry(sheetPath).Delete();
                    using (var stream = package.CreateEntry(sheetPath, CompressionLevel.Optimal).Open()) sheet.Save(stream, SaveOptions.DisableFormatting);
                }
                using (var package = ZipFile.OpenRead(staged))
                {
                    var savedRows = Xml(package.GetEntry(sheetPath)).Root.Element(x + "sheetData").Elements(x + "row").ToList();
                    if (savedRows.Count != expectedRows.Count || !savedRows.Zip(expectedRows, (saved, expected) => XNode.DeepEquals(saved, expected)).All(equal => equal))
                        throw new InvalidDataException("生成的文件未通过排序检查。行数：" + savedRows.Count + "/" + expectedRows.Count + "。");
                }
                File.Move(staged, output);
                return count;
            }
            finally { if (File.Exists(staged)) File.Delete(staged); }
        }

        static void ValidateSheet(ZipArchive package, XDocument workbook, XDocument sheet)
        {
            var listed = workbook.Root == null ? null : workbook.Root.Element(x + "sheets");
            if (listed == null || listed.Elements(x + "sheet").Count() != 1 || package.Entries.Count(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal) && e.FullName.EndsWith(".xml", StringComparison.Ordinal)) != 1)
                throw new InvalidDataException("本次排序支持只有一个工作表的文件。");
            if (workbook.Root.Elements().Any(e => e.Name == x + "definedNames" || e.Name == x + "externalReferences") || sheet.Root == null || sheet.Root.Name != x + "worksheet" || sheet.Root.Element(x + "sheetData") == null
                || sheet.Root.Elements().Any(e => !new[] { "sheetPr", "dimension", "sheetViews", "sheetFormatPr", "cols", "sheetData", "pageMargins", "pageSetup", "printOptions" }.Contains(e.Name.LocalName))
                || sheet.Descendants(x + "f").Any())
                throw new InvalidDataException("请使用无公式、合并单元格或其他复合结构的普通工作表。未生成文件。");
        }

        static List<XElement> Order(List<XElement> rows, string column, bool descending, string[] strings)
        {
            if (rows.Count < 2 || rows.Count > 50001) throw new InvalidDataException("请提供一行表头和 1 至 50,000 行数据。");
            for (int i = 0; i < rows.Count; i++)
            {
                int number = i + 1;
                if ((int?)rows[i].Attribute("r") != number || rows[i].Elements(x + "c").Any(c => !ValidCell(c, number)))
                    throw new InvalidDataException("请从第 1 行开始使用连续的数据行。");
            }
            var data = rows.Skip(1).Select(row => Key(row, column, strings)).ToList();
            if (data.All(item => item.Text == null && !item.Number.HasValue)) throw new InvalidDataException("所选列没有可排序的数据。");
            if (data.Any(item => item.Number.HasValue) && data.Any(item => !item.Number.HasValue && item.Text != null))
                throw new InvalidDataException("排序列中的非空值需要全是数字或全是文本。");
            var sequence = data.OrderBy(item => item.Text == null && !item.Number.HasValue).ThenBy(item => item, Comparer<KeyedRow>.Create(delegate(KeyedRow a, KeyedRow b)
            {
                int comparison = a.Number.HasValue || b.Number.HasValue ? Nullable.Compare(a.Number, b.Number) : StringComparer.CurrentCultureIgnoreCase.Compare(a.Text, b.Text);
                return descending ? -Math.Sign(comparison) : Math.Sign(comparison);
            }));
            var sorted = new List<XElement> { rows[0] };
            foreach (var item in sequence)
            {
                int number = sorted.Count + 1;
                var row = new XElement(item.Row);
                row.SetAttributeValue("r", number);
                foreach (var cell in row.Elements(x + "c")) cell.SetAttributeValue("r", cellRef.Match((string)cell.Attribute("r")).Groups[1].Value + number.ToString(CultureInfo.InvariantCulture));
                sorted.Add(row);
            }
            rows[0].Parent.ReplaceNodes(sorted);
            return sorted;
        }

        static bool ValidCell(XElement cell, int number)
        {
            var address = cellRef.Match((string)cell.Attribute("r") ?? "");
            return address.Success && address.Groups[2].Value == number.ToString(CultureInfo.InvariantCulture);
        }

        static KeyedRow Key(XElement row, string column, string[] strings)
        {
            var item = new KeyedRow { Row = row };
            var cell = row.Elements(x + "c").SingleOrDefault(c => cellRef.Match((string)c.Attribute("r")).Groups[1].Value == column);
            if (cell == null) return item;
            string type = (string)cell.Attribute("t");
            string value = (string)cell.Element(x + "v");
            if (type == "inlineStr") item.Text = String.Concat(cell.Descendants(x + "t").Select(t => t.Value));
            else if (String.IsNullOrEmpty(value)) return item;
            else if (type == "s")
            {
                int index;
                if (!Int32.TryParse(value, out index) || index < 0 || index >= strings.Length) throw new InvalidDataException("工作簿文本索引无效。");
                item.Text = strings[index];
            }
            else if (type == "str") item.Text = value;
            else if (type == null || type == "n")
            {
                double number;
                if (!Double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) || Double.IsNaN(number) || Double.IsInfinity(number)) throw new InvalidDataException("排序列中出现无法识别的数字。");
                item.Number = number;
            }
            else throw new InvalidDataException("排序列支持数字、文字和空白。");
            return item;
        }

        static string[] SharedStrings(ZipArchive archive)
        {
            var entry = archive.GetEntry("xl/sharedStrings.xml");
            if (entry == null) return new string[0];
            return Xml(entry).Root.Elements(x + "si").Select(item => String.Concat(item.Descendants(x + "t").Select(t => t.Value))).ToArray();
        }

        static XDocument Xml(ZipArchiveEntry entry)
        {
            if (entry == null || entry.Length > 32 * 1024 * 1024) throw new InvalidDataException("无法读取工作簿中的必要内容，或工作表过大。");
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32000000 }))
                return XDocument.Load(reader);
        }

        internal static bool SelfTest()
        {
            string prefix = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sort-test-" + Guid.NewGuid().ToString("N"));
            string source = prefix + "-source.xlsx", sorted = prefix + "-sorted.xlsx";
            try
            {
                using (var file = ZipFile.Open(source, ZipArchiveMode.Create))
                {
                    WriteEntry(file, "xl/workbook.xml", "<workbook xmlns='" + x + "'><sheets><sheet name='Demo' sheetId='1'/></sheets></workbook>");
                    WriteEntry(file, sheetPath, "<worksheet xmlns='" + x + "'><sheetData><row r='1'><c r='A1' t='inlineStr'><is><t>Amount</t></is></c></row><row r='2'><c r='A2'><v>20</v></c><c r='B2'><v>81</v></c></row><row r='3'><c r='A3'><v>3</v></c><c r='B3'><v>61</v></c></row></sheetData></worksheet>");
                }
                byte[] before = File.ReadAllBytes(source);
                if (SortCopy(source, sorted, "A", false) != 2 || !File.ReadAllBytes(source).SequenceEqual(before)) return false;
                using (var result = ZipFile.OpenRead(sorted))
                {
                    var cells = Xml(result.GetEntry(sheetPath)).Descendants(x + "c").ToList();
                    if ((string)cells[1].Element(x + "v") != "3" || (string)cells[2].Attribute("r") != "B2" || (string)cells[2].Element(x + "v") != "61") return false;
                }
                try { SortCopy(source, sorted, "A", true); }
                catch (InvalidDataException) { return true; }
                return false;
            }
            finally { File.Delete(source); File.Delete(sorted); }
        }

        static void WriteEntry(ZipArchive archive, string path, string content)
        {
            using (var writer = new StreamWriter(archive.CreateEntry(path).Open())) writer.Write(content);
        }

        sealed class KeyedRow { internal XElement Row; internal string Text; internal double? Number; }
    }
}
