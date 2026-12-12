using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.VisualBasic.FileIO;

namespace AIAnnotation
{
    // Accept WPS/Excel TSV, including quoted multi-line headings, and legacy two-column lists.
    internal static class FloorText
    {
        static int Column(string label)
        {
            string name = Regex.Replace(label.ToLowerInvariant(), @"[\s.""_/-]", "");
            name = Regex.Replace(name, @"[(（](mpd|m|米)[)）]$", "");
            if (Regex.IsMatch(name, "^(floor|fl|story|storey|levelname|楼层)$")) return 0;
            if (Regex.IsMatch(name, "^(level|elevation|rl|标高)$")) return 1;
            if (Regex.IsMatch(name, "^(height|ht|h|层高)$")) return 2;
            return -1;
        }

        internal static List<string[]> Parse(string text)
        {
            var rows = new List<string[]>();
            if (String.IsNullOrWhiteSpace(text)) return rows;
            text = text.TrimStart('\ufeff');
            if (text.Length > 1024 * 1024) throw new IOException("楼层表太大，请只复制楼层、标高和层高。");
            bool whitespace = !text.Contains("\t") && !text.Contains(",");
            int width = 0;
            using (var reader = new TextFieldParser(new StringReader(text)))
            {
                reader.SetDelimiters(text.Contains("\t") ? "\t" : ",");
                reader.HasFieldsEnclosedInQuotes = true;
                while (!reader.EndOfData)
                {
                    var cells = reader.ReadFields();
                    if (cells == null || cells.Length == 0) continue;
                    if (whitespace)
                        cells = Regex.Split(cells[0].Trim(), Regex.IsMatch(cells[0], @"\s{2,}") ? @"\s{2,}" : @"\s+");
                    width = Math.Max(width, cells.Length);
                    rows.Add(cells);
                    if (rows.Count > 5001) throw new IOException("请只复制楼层数据，不要选取整列。");
                }
            }
            if (rows.Count == 0) return rows;
            int[] map = { -1, -1, -1 };
            for (int i = 0; i < rows[0].Length; i++)
            {
                int field = Column(rows[0][i]);
                if (field >= 0) map[field] = i;
            }
            if (map[0] >= 0 && map[2] >= 0) rows.RemoveAt(0);
            else
            {
                if (width < 2 || width > 3)
                    throw new IOException("请复制楼层、标高和层高三列，或楼层和层高两列。");
                map = width == 2 ? new[] { 0, -1, 1 } : new[] { 0, 1, 2 };
            }
            for (int i = 0; i < rows.Count; i++)
            {
                string[] raw = rows[i], values = new string[3];
                for (int j = 0; j < 3; j++)
                    values[j] = map[j] >= 0 && map[j] < raw.Length ? raw[map[j]].Trim() : "";
                rows[i] = values;
            }
            return rows;
        }

        internal static string Key(string value)
        {
            string v = Regex.Replace(value.ToUpperInvariant(), @"[\s.]", "");
            if (Regex.IsMatch(v, @"^B\d+(?:/?F)?$")) return v.TrimEnd('F', '/') + "F";
            if (Regex.IsMatch(v, @"^\d+/?F$")) return v.Replace("/", "");
            var m = Regex.Match(v, @"^([A-Z]{1,5})/?F?$");
            return m.Success ? m.Groups[1].Value : "";
        }

        internal static bool Number(string text, out decimal number)
        {
            return decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                                    CultureInfo.InvariantCulture, out number)
                && Regex.IsMatch(text, @"^-?\d+(?:\.\d+)?$");
        }
    }

    internal sealed class FloorGrid : DataGridView
    {
        readonly System.Windows.Forms.Label summary;
        readonly Font heading;
        string initial, baseline, error;
        bool loading;
        readonly Color blue = Color.FromArgb(47, 91, 155);
        internal FloorGrid(Font font, System.Windows.Forms.Label info)
        {
            summary = info;
            Font = font;
            heading = new Font(font, FontStyle.Bold);
            Dock = DockStyle.Fill;
            DoubleBuffered = true;
            BackgroundColor = Color.White;
            BorderStyle = BorderStyle.None;
            GridColor = Color.FromArgb(215, 224, 235);
            EnableHeadersVisualStyles = false;
            RowHeadersVisible = false;
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            ColumnHeadersHeight = Font.Height * 2;
            ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle {
                BackColor = blue, ForeColor = Color.White, Font = heading,
                SelectionBackColor = blue, Alignment = DataGridViewContentAlignment.MiddleCenter
            };
            RowTemplate.Height = Font.Height + Math.Max(9, Font.Height / 2);
            AllowUserToResizeRows = false;
            AllowUserToDeleteRows = false;
            AllowUserToAddRows = false;
            SelectionMode = DataGridViewSelectionMode.CellSelect;
            ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            DefaultCellStyle = new DataGridViewCellStyle {
                ForeColor = Color.FromArgb(30, 50, 77), SelectionBackColor = Color.FromArgb(208, 231, 255),
                SelectionForeColor = Color.FromArgb(19, 70, 131), Alignment = DataGridViewContentAlignment.MiddleCenter
            };
            AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(244, 248, 253);
            foreach (string name in new[] { "楼层", "标高 (mPD)", "层高 (m)" })
                Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name, Name = name,
                    SortMode = DataGridViewColumnSortMode.NotSortable, ValueType = typeof(string) });
            Columns[0].DefaultCellStyle.Font = heading;
            Columns[0].DefaultCellStyle.ForeColor = blue;
            CellValueChanged += delegate { if (!loading) Review(); };
        }

        internal void LoadTable(string text)
        {
            initial = text ?? "";
            try { Replace(FloorText.Parse(initial)); }
            catch (Exception)
            {
                Replace(new List<string[]>());
                summary.Text = "旧表格式无法显示，原文已保留。请重新粘贴整表。";
                summary.ForeColor = Color.Firebrick;
            }
            baseline = Serialize();
        }

        internal void Restore() { LoadTable(initial); }

        void Replace(List<string[]> rows)
        {
            CancelEdit();
            loading = true;
            SuspendLayout();
            try
            {
                Rows.Clear();
                foreach (var row in rows) Rows.Add(row);
                if (Rows.Count == 0) Rows.Add();
                CurrentCell = Rows[0].Cells[0];
            }
            finally
            {
                loading = false;
                ResumeLayout();
            }
            Review();
        }

        internal void PasteTable(string text)
        {
            var rows = FloorText.Parse(text);
            if (rows.Count == 0) throw new IOException("剪贴板里没有楼层数据。");
            Replace(rows);
        }

        internal void PasteClipboard()
        {
            try { PasteTable(Clipboard.GetText()); }
            catch (Exception e) { summary.Text = "未替换楼层表。"+e.Message; summary.ForeColor = Color.Firebrick; }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.V))
            {
                try
                {
                    var text = Clipboard.GetText();
                    if (String.IsNullOrWhiteSpace(text)) return true;
                    if (text.Contains("\t") || text.TrimEnd().Contains("\n") || text.Contains(","))
                        PasteTable(text);
                    else if (IsCurrentCellInEditMode) return base.ProcessCmdKey(ref msg, keyData);
                    else if (CurrentCell != null) CurrentCell.Value = text.Trim();
                }
                catch (Exception e) { summary.Text = "未粘贴。"+e.Message; summary.ForeColor = Color.Firebrick; }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        internal void InsertFloor()
        {
            EndEdit();
            int n = CurrentCell == null ? Rows.Count : CurrentCell.RowIndex + 1;
            Rows.Insert(n, 1);
            CurrentCell = Rows[n].Cells[0];
            Focus();
            Review();
        }

        internal void RemoveFloors()
        {
            CancelEdit();
            var selection = new SortedSet<int>();
            foreach (DataGridViewCell cell in SelectedCells) selection.Add(cell.RowIndex);
            loading = true;
            try
            {
                foreach (int n in selection.Reverse()) Rows.RemoveAt(n);
                if (Rows.Count == 0) Rows.Add();
            }
            finally { loading = false; }
            Review();
        }

        static string[] Values(DataGridViewRow row)
        {
            return Array.ConvertAll(new[] { 0, 1, 2 }, n => Convert.ToString(row.Cells[n].Value).Trim());
        }

        string Serialize()
        {
            var text = new StringBuilder();
            foreach (DataGridViewRow row in Rows)
            {
                string[] cells = Values(row);
                if (String.Concat(cells) == "") continue;
                if (text.Length == 0) text.Append("Floor\tLevel\tHeight");
                text.Append("\r\n").Append(String.Join("\t", cells));
            }
            return text.ToString();
        }

        internal string SavedText()
        {
            EndEdit();
            string text = Serialize();
            if (text == baseline) return initial;
            Review();
            if (error != null) throw new IOException(error);
            return text;
        }

        void Flag(DataGridViewCell cell, string message, bool warning = false)
        {
            cell.Style.BackColor = warning ? Color.FromArgb(255, 244, 211) : Color.MistyRose;
            cell.ToolTipText = message;
            if (!warning && error == null) error = "第 " + (cell.RowIndex + 1) + " 行，" + message;
        }

        void Review()
        {
            error = null;
            int count = 0;
            bool roof = false;
            var seen = new HashSet<string>();
            decimal sum = 0;
            foreach (DataGridViewRow row in Rows)
            {
                var cells = row.Cells;
                foreach (DataGridViewCell cell in cells)
                {
                    cell.Style.BackColor = Color.Empty;
                    cell.ToolTipText = "";
                }
                string[] v = Values(row);
                if (String.Concat(v) == "") continue;
                string key = FloorText.Key(v[0]);
                if (key == "" || v[0].IndexOfAny(new[] {'\r','\n','\t'}) >= 0)
                    Flag(cells[0], "请检查楼层名称。");
                else if (!seen.Add(key)) Flag(cells[0], "楼层重复。");
                decimal number;
                if (v[1] != "" && !FloorText.Number(v[1], out number))
                    Flag(cells[1], "标高请填数字或留空。");
                if (v[2] == "" && count == 0)
                {
                    roof = true;
                    Flag(cells[2], "顶行无层高，仅显示标高，不参与计算。", true);
                }
                else if (!FloorText.Number(v[2], out number) || number <= 0 || number > Decimal.MaxValue - sum)
                    Flag(cells[2], "层高请填正数。");
                else sum += number;
                count++;
            }
            summary.ForeColor = error != null ? Color.Firebrick : blue;
            summary.Text = error ?? (count == 0 ? "从 WPS 或 Excel 复制两列或三列，按 Ctrl+V 粘贴整表。" :
                String.Format(CultureInfo.InvariantCulture, "共 {0} 行   ·   层高合计 {1:0.000} m{2}", count, sum,
                              roof ? "   ·   顶行层高为空，未计入" : ""));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && heading != null) heading.Dispose();
        }
    }
}
