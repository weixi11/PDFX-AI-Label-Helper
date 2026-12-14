using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace AIAnnotation
{
    internal class View : Form
    {
#if HOSTTEST
        protected override bool ShowWithoutActivation
        {
            get {
                return true;
            }
        }
#endif
        internal readonly Color ink = Color.FromArgb(31, 47, 68), accent = Color.FromArgb(16, 99, 174);
        protected View()
        {
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei UI", 9F);
            ForeColor = ink;
            BackColor = Color.White;
            ShowInTaskbar = false;
        }
        protected int D(int value) { return (int)Math.Round(value * Font.Height / 17.0); }
        protected TableLayoutPanel Grid(params float[] sizes)
        {
            var g = new TableLayoutPanel { AutoSize = true,        AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                           Dock = DockStyle.Top,   ColumnCount = sizes.Length,
                                           Margin = Padding.Empty, Padding = Padding.Empty };
            foreach (float n in sizes)
                g.ColumnStyles.Add(n == 0 ? new ColumnStyle(SizeType.AutoSize)
                                          : new ColumnStyle(SizeType.Percent, n));
            return g;
        }
        protected void Row(TableLayoutPanel g, params Control[] items)
        {
            int r = g.RowCount++;
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            for (int i = 0; i < items.Length; i++)
            {
                g.Controls.Add(items[i], i, r);
                if (i == items.Length - 1 && items.Length < g.ColumnCount)
                    g.SetColumnSpan(items[i], g.ColumnCount - i);
            }
        }
        protected LabelText TextOf(string text)
        {
            return new LabelText { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false,
                                   Margin = new Padding(D(4), D(5), D(4), D(5)) };
        }
        protected Button Btn(string text, Action action, bool primary = false)
        {
            var b = new Button { Text = text,
                                 AutoSize = true,
                                 FlatStyle = FlatStyle.Flat,
                                 Cursor = Cursors.Hand,
                                 Dock = DockStyle.Fill,
                                 AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                 Padding = new Padding(D(5), D(3), D(5), D(3)),
                                 BackColor = primary ? accent : Color.FromArgb(242, 247, 252),
                                 ForeColor = primary ? Color.White : ink,
                                 Margin = new Padding(D(3)) };
            b.FlatAppearance.BorderColor = primary ? accent : Color.FromArgb(217, 227, 237);
            b.Click += delegate
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "AI 标注助手");
                }
            };
            return b;
        }
        protected TextBox Input(string text)
        {
            return new TextBox { Text = text, Dock = DockStyle.Fill,
                                 Margin = new Padding(D(4), D(6), D(4), D(4)) };
        }
        protected ComboBox ListBoxOf(bool edit)
        {
            return new ComboBox { DropDownStyle = edit ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList,
                                  Dock = DockStyle.Fill, Margin = new Padding(D(4), D(5), D(4), D(4)) };
        }
        protected sealed class LabelText : System.Windows.Forms.Label
        {
        }
    }

    internal sealed class Assistant : View
    {
        readonly Plugin owner;
        Settings opt;
        readonly TextBox floor, total;
        readonly ComboBox start, end;
        readonly LabelText state, scope;
        readonly TableLayoutPanel results, scopeGrid;
        readonly Button pick, again, options, stop, reopen;
        readonly CapturePreview preview = new CapturePreview();
        bool restorePreview;

        internal bool HasFocusWindow(IntPtr handle)
        {
            return (IsHandleCreated && handle == Handle) ||
                   (preview.Visible && preview.IsHandleCreated && handle == preview.Handle);
        }
        readonly CheckBox table, material, type, unique, upvc, pin;
        readonly Timer elapsed = new Timer { Interval = 500 };
        readonly Timer delay = new Timer { Interval = 350 };
        readonly Stopwatch watch = new Stopwatch();
        readonly List<Action> refresh = new List<Action>();
        readonly List<Button> fillButtons = new List<Button>();
        readonly ToolTip tips = new ToolTip();
        Job active, lookup;
        bool syncing;
        string stage;
        Bitmap image;
        uint docId;
        internal bool Busy
        {
            get {
                if (active != null || !Enabled)
                    return true;
                foreach (var form in OwnedForms)
                    if (form != preview && form.Visible) return true;
                return false;
            }
        }
        internal Assistant(Plugin plugin, Settings settings)
        {
            owner = plugin;
            opt = settings;
            Text = "AI 标注助手   ·   1.0.4";
            MinimumSize = new Size(D(456), D(424));
            Size = new Size(D(510), D(655));
            StartPosition = FormStartPosition.CenterParent;
            if (opt.width >= MinimumSize.Width && opt.heightPx >= MinimumSize.Height)
            {
                var bounds = new Rectangle(opt.x, opt.y, opt.width, opt.heightPx);
                var work = Screen.FromRectangle(bounds).WorkingArea;
                if (work.Contains(new Point(bounds.Left + 30, bounds.Top + 15)))
                {
                    StartPosition = FormStartPosition.Manual;
                    Bounds = new Rectangle(bounds.Location, new Size(Math.Min(work.Width, bounds.Width),
                                                                     Math.Min(work.Height, bounds.Height)));
                }
            }
            Padding = new Padding(D(10));
            var root = Grid(100);
            root.Dock = DockStyle.Fill;
            root.AutoSize = false;
            Controls.Add(root);
            var bar = Grid(40, 35, 25);
            pick = Btn("框选识别", plugin.BeginPick, true);
            again = Btn("重新分析", Analyze);
            options = Btn("设置", Edit);
            Row(bar, pick, again, options);
            Row(root, bar);
            var inputs = Grid(0, 100, 0, 0);
            floor = Input("");
            floor.TextChanged += delegate
            {
                if (!syncing)
                {
                    opt.height = floor.Text;
                    Stale();
                }
            };
            pin = Option("始终置顶", delegate(bool v) { opt.always_on_top = preview.TopMost = TopMost = v; });
            table = Option("楼层表", delegate(bool v) {
                opt.elevation_table_enabled = v;
                total.Clear();
                Floors();
                Stale();
            });
            Row(inputs, TextOf("层高 (m)"), floor, table, pin);
            Row(root, inputs);
            var flags = Grid(25, 25, 30, 20);
            type = Option("显示类型", v => opt.show_type_enabled = v);
            material = Option("显示材质", v => opt.show_material_enabled = v);
            upvc = Option("默认 UPVC", v => opt.upvc_override_enabled = v);
            tips.SetToolTip(upvc, "仅将输出标签的材质替换为 UPVC。取消勾选可还原识别材质，无需重新分析。");
            unique = Option("唯一", v => opt.unique_suffix_enabled = v);
            Row(flags, type, material, upvc, unique);
            Row(root, flags);
            scopeGrid = Grid(32, 0, 32, 0, 36);
            start = ListBoxOf(false);
            end = ListBoxOf(false);
            total = Input("");
            start.SelectedIndexChanged += RangeChanged;
            end.SelectedIndexChanged += RangeChanged;
            total.TextChanged += delegate
            {
                if (!syncing)
                {
                    opt.total = total.Text;
                    Schedule();
                    Stale();
                }
            };
            Row(scopeGrid, start, TextOf("→"), end, TextOf("手动总高"), total);
            scope = TextOf("");
            Row(scopeGrid, scope);
            Row(root, scopeGrid);
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true,
                                     BackColor = Color.FromArgb(241, 245, 249), Padding = new Padding(D(6)) };
            results = Grid(100);
            scroll.Controls.Add(results);
            Row(root, scroll);
            root.RowStyles[root.RowCount - 1] = new RowStyle(SizeType.Percent, 100);
            var status = Grid(100, 0, 0, 0);
            reopen = Btn("查看选区", ShowPreview);
            reopen.Visible = false;
            preview.VisibleChanged += delegate {
                if (!Disposing && !IsDisposed)
                    reopen.Visible = image != null && !preview.Visible;
            };
            VisibleChanged += delegate {
                if (Disposing || IsDisposed) return;
                if (!Visible)
                {
                    restorePreview = preview.Visible;
                    preview.Hide();
                }
                else if (restorePreview)
                {
                    restorePreview = false;
                    ShowPreview();
                }
            };
            state = TextOf("");
            state.ForeColor = accent;
            state.Dock = DockStyle.Fill;
            state.TextAlign = ContentAlignment.MiddleLeft;
            stop = Btn("取消", Cancel);
            stop.Visible = false;
            Row(status, state, reopen, stop, Btn("日志", delegate { OpenDir("logs"); }));
            Row(root, status);
            elapsed.Tick += delegate
            {
                Status(stage + "  ·  " + watch.Elapsed.TotalSeconds.ToString("0.0") + " 秒");
            };
            delay.Tick += delegate
            {
                delay.Stop();
                Summary();
            };
            Load += delegate
            {
                Apply();
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    Cancel();
                    Save();
                    Hide();
                }
            };
            ResizeEnd += delegate
            {
                Save();
            };
        }

        internal void OpenDir(string folder)
        {
            string path = Path.Combine(Plugin.Data, folder);
            Directory.CreateDirectory(path);
            Process.Start("explorer.exe", "\"" + path + "\"");
        }
        void Stale()
        {
            if (image == null)
                return;
            foreach (var button in fillButtons)
                button.Enabled = false;
            Status("计算参数已更改，请重新分析。");
        }
        void Save()
        {
            if (syncing || IsDisposed)
                return;
            if (WindowState == FormWindowState.Normal)
            {
                opt.x = Left;
                opt.y = Top;
                opt.width = Width;
                opt.heightPx = Height;
            }
            try
            {
                opt.Save();
            }
            catch (IOException)
            {
                Status("设置未能保存，请检查目录权限。");
            }
            catch (UnauthorizedAccessException)
            {
                Status("设置目录不可写。");
            }
        }
        void Apply()
        {
            syncing = true;
            floor.Text = opt.height;
            total.Text = opt.total;
            pin.Checked = preview.TopMost = TopMost = opt.always_on_top;
            table.Checked = opt.elevation_table_enabled;
            type.Checked = opt.show_type_enabled;
            material.Checked = opt.show_material_enabled;
            upvc.Checked = opt.upvc_override_enabled;
            unique.Checked = opt.unique_suffix_enabled;
            tips.SetToolTip(pick, "在 PDF 中框选  " + opt.hotkey);
            syncing = false;
            owner.Bind(opt);
            Floors();
            if (image == null)
                Welcome();
            else
            {
                foreach (var reset in refresh)
                    reset();
                Stale();
            }
        }
        void Welcome()
        {
            Clear();
            var title = TextOf("在图纸中框选立管说明");
            title.ForeColor = accent;
            Row(results, title);
            Row(results, TextOf("识别后，选中一条测量标注，再点击结果旁的「填入」。"));
            if (!opt.IsExample && !String.IsNullOrWhiteSpace(opt.rule_file))
                Row(results, TextOf("当前规则    " + Path.GetFileName(opt.rule_file)));
            Row(results, Btn("导入原助手设置和规则", Import));
            Row(results, TextOf("仅发送框选图片、识别规则和所选楼层名称至所选接口。"));
            Status(String.IsNullOrWhiteSpace(opt.model) ? "先导入设置，或在「设置」中选择接口和模型。"
                                                        : "准备就绪  ·  " + opt.hotkey);
        }
        void Import()
        {
            using (var d = Settings.ImportPicker())
            {
                if (d.ShowDialog(this) != DialogResult.OK)
                    return;
                if (MessageBox.Show(this, "导入接口、密钥、规则和楼层选项并替换当前设置？原文件保持不变。",
                                    "导入设置", MessageBoxButtons.OKCancel) != DialogResult.OK)
                    return;
                opt = Settings.Import(d.FileName);
                Apply();
                Save();
                Status("已导入。请核对计算参数和接口后再识别。");
            }
        }
        void Edit()
        {
            using (var dlg = new Preferences(owner, opt))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    opt = dlg.Value;
                    Apply();
                    Save();
                }
            }
        }
        CheckBox Option(string name, Action<bool> set)
        {
            var b = new CheckBox { Text = name, AutoSize = true, Anchor = AnchorStyles.Left,
                                   Margin = new Padding(D(5)) };
            b.CheckedChanged += delegate
            {
                if (syncing)
                    return;
                set(b.Checked);
                foreach (var update in refresh)
                    update();
                Save();
            };
            return b;
        }
        void RangeChanged(object sender, EventArgs e)
        {
            if (syncing)
                return;
            opt.scope_start_floor = start.Text;
            opt.scope_end_floor = end.Text;
            total.Clear();
            Schedule();
            Stale();
            Save();
        }
        void Schedule()
        {
            delay.Stop();
            delay.Start();
        }
        void Floors()
        {
            scopeGrid.Visible = table.Checked;
            delay.Stop();
            if (lookup != null)
                lookup.Dispose();
            if (!table.Checked)
                return;
            scope.Text = "读取楼层表…";
            lookup = new Job(this);
            lookup.Run(new { action = "floors", settings = opt }, delegate(Response res) {
                syncing = true;
                start.Items.Clear();
                end.Items.Clear();
                var values = res.floors ?? new string[0];
                start.Items.AddRange(values);
                end.Items.AddRange(values);
                if (values.Length > 0)
                {
                    start.SelectedItem = start.Items.Contains(opt.scope_start_floor) ? opt.scope_start_floor
                                                                                     : values[values.Length - 1];
                    end.SelectedItem = end.Items.Contains(opt.scope_end_floor) ? opt.scope_end_floor : values[0];
                }
                opt.scope_start_floor = start.Text;
                opt.scope_end_floor = end.Text;
                syncing = false;
                if (values.Length == 0)
                    scope.Text = res.error ?? "请在设置中粘贴楼层表。";
                else
                    Summary();
            });
        }
        void Summary()
        {
            if (!table.Checked)
                return;
            if (lookup != null)
                lookup.Dispose();
            lookup = new Job(this);
            lookup.Run(new { action = "scope", settings = opt, total = total.Text },
                       res => scope.Text = res.error ?? ("总高 " + res.summary + " m" +
                                                         (total.Text.Trim() == "" ? "（自动累计）" : "（手动）")));
        }
        internal void Status(string text)
        {
            state.Text = text;
            tips.SetToolTip(state, text);
        }
        void ShowPreview()
        {
            if (image != null && Visible && !preview.Visible)
                preview.Show(this);
        }
        internal void Captured(Bitmap bitmap, uint id)
        {
            if (active != null)
            {
                bitmap.Dispose();
                return;
            }
            if (image != null)
                image.Dispose();
            image = bitmap;
            preview.SetImage(image, Bounds);
            ShowPreview();
            docId = id;
            Clear();
            Analyze();
        }
        void BusyState(bool busy)
        {
            foreach (var c in new Control[] { pick, again, options, table, floor, scopeGrid, results })
                c.Enabled = !busy;
            stop.Visible = busy;
            if (busy)
            {
                stage = "准备分析";
                watch.Restart();
                elapsed.Start();
                Status(stage);
            }
            else
            {
                elapsed.Stop();
                watch.Stop();
            }
        }
        void Cancel()
        {
            if (active == null)
                return;
            active.Dispose();
            active = null;
            BusyState(false);
            Status("已取消本次分析。");
        }
        void Analyze()
        {
            if (image == null)
            {
                Status("请先在 PDF 中框选。");
                return;
            }
            if (active != null)
                return;
            if (String.IsNullOrWhiteSpace(opt.api_key) || String.IsNullOrWhiteSpace(opt.model))
            {
                Welcome();
                Status("请先设置模型和 API Key，再点「重新分析」。");
                return;
            }
            opt.UseProjectRules();
            if (String.IsNullOrWhiteSpace(opt.rule_file) || !File.Exists(Path.Combine(Plugin.Data, opt.rule_file)))
            {
                Status("未找到规则文件，请在设置中指定原项目规则。");
                return;
            }
            if (opt.IsExample)
            {
                Welcome();
                Status("当前为示例规则，请导入原助手规则或在设置中选用项目文件。");
                return;
            }
            Save();
            var snapshot = (Bitmap)image.Clone();
            var settings = Json.New().Deserialize<Settings>(Json.New().Serialize(opt));
            string h = floor.Text, sum = total.Text;
            BusyState(true);
            Clear();
            active = new Job(this);
            active.Queue(delegate {
                using (snapshot)
                using (var stream = new MemoryStream())
                {
                    snapshot.Save(stream, ImageFormat.Png);
                    string png = Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
                    return Json.New().Serialize(new { action = "analyze", settings, height = h, total = sum, image = png });
                }
            }, OnAnalysis);
        }

        void OnAnalysis(Response res)
        {
            if (res.progress != null)
            {
                stage = res.progress;
                Status(stage);
                return;
            }
            active = null;
            BusyState(false);
            if (res.error != null)
            {
                Status("分析失败  ·  " + watch.Elapsed.TotalSeconds.ToString("0.0") + " 秒");
                Row(results, TextOf(res.error));
                return;
            }
            DrawGroups(res.groups ?? new Group[0]);
        }
        void Clear()
        {
            refresh.Clear();
            fillButtons.Clear();
            while (results.Controls.Count > 0)
                results.Controls[0].Dispose();
            results.RowStyles.Clear();
            results.RowCount = 0;
        }
        internal void DrawGroups(Group[] groups)
        {
            Clear();
            results.SuspendLayout();
            int no = 0;
            foreach (var group in groups)
            {
                var card = Grid(100);
                card.BackColor = Color.White;
                card.Margin = new Padding(0, 0, 0, D(7));
                card.Padding = new Padding(D(6));
                var header = TextOf((++no).ToString("00") + "   " + group.source_text);
                bool needsReview = group.review_required || group.confidence == "low" ||
                                   (group.warnings != null && group.warnings.Length > 0);
                header.ForeColor = needsReview ? Color.Firebrick : accent;
                Row(card, header);
                Row(card, TextOf("置信度  " + (group.confidence == "high"     ? "高"
                                               : group.confidence == "medium" ? "中"
                                                                              : "低")));
                foreach (var warning in group.warnings ?? new string[0])
                {
                    var hint = TextOf(warning);
                    hint.ForeColor = Color.Firebrick;
                    Row(card, hint);
                }
                CheckBox reviewed = null;
                if (needsReview)
                {
                    reviewed = new CheckBox { Text = "已核对本组原文、分段及数值", AutoSize = true,
                                              ForeColor = Color.Firebrick, Margin = new Padding(D(4)) };
                    Row(card, reviewed);
                }
                Lines(card, "地上", group.above_results, group.above_result, reviewed);
                Lines(card, "地下", group.below_results, group.below_result, reviewed);
                if (group.calculations != null && group.calculations.Length > 0)
                {
                    var detail =
                        Input(String.Join("\r\n\r\n", group.calculations).Replace("\r\n", "\n").Replace("\n", "\r\n"));
                    detail.ReadOnly = true;
                    detail.Multiline = true;
                    detail.ScrollBars = ScrollBars.Vertical;
                    detail.Height = D(84);
                    detail.Visible = false;
                    Row(card, Btn("计算依据", delegate { detail.Visible = !detail.Visible; }));
                    Row(card, detail);
                }
                Row(results, card);
            }
            results.ResumeLayout();
            Status("识别 " + no + " 组  ·  " + watch.Elapsed.TotalSeconds.ToString("0.0") + " 秒");
        }
        internal static string Format(string original, Settings s)
        {
            var m = Regex.Match(original.Trim(), @"^([^/]+)/([^/]+)/([^/]+)/([^/]+)/(1/)?$");
            if (!m.Success)
                return original;
            return (s.show_type_enabled ? m.Groups[1].Value + "/" : "") +
                   (s.show_material_enabled ? (s.upvc_override_enabled ? "UPVC" : m.Groups[2].Value) + "/" : "") +
                   m.Groups[3].Value + "/" + m.Groups[4].Value + "/" +
                   (s.unique_suffix_enabled || m.Groups[5].Success ? "1/" : "");
        }
        internal static string BlockReason(string value, bool unconfirmed)
        {
            if (String.IsNullOrWhiteSpace(value) || value.IndexOf("PENDING", StringComparison.OrdinalIgnoreCase) >= 0)
                return "请先核实并修改待确认长度。";
            if (unconfirmed) return "本组需要人工核对，请检查原文及分段后勾选确认。";
            return null;
        }
        void Lines(TableLayoutPanel card, string zone, string[] lines, string fallback, CheckBox reviewed)
        {
            if (lines == null || lines.Length == 0)
                lines = (fallback ?? "").Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string code in lines)
            {
                var line = Grid(0, 100, 0, 0);
                string generated = Format(code, opt);
                var text = Input(generated);
                if (reviewed != null) text.BackColor = Color.MistyRose;
                Func<bool> ready = delegate {
                    string error = BlockReason(text.Text, reviewed != null && !reviewed.Checked);
                    if (error == null) return true;
                    Status(error);
                    text.Focus();
                    return false;
                };
                var copy = Btn("复制", delegate {
                    if (!ready()) return;
                    Clipboard.SetText(text.Text.Trim());
                    Status("已复制当前结果。");
                });
                Button fill = null;
                fill = Btn("填入", delegate {
                    try
                    {
                        if (!ready()) return;
                        Label.Fill(owner.Current, docId, text.Text);
                        fill.Text = "已填入";
                        Status("已填入并读回，可用 Ctrl+Z 撤销。");
                    }
                    catch (Exception ex)
                    {
                        fill.Text = "填入";
                        Status(ex.Message);
                    }
                }, true);
                fillButtons.Add(fill);
                if (reviewed != null)
                    reviewed.CheckedChanged += delegate {
                        text.BackColor = BlockReason(text.Text, !reviewed.Checked) == null ? Color.White : Color.MistyRose;
                    };
                text.TextChanged += delegate
                {
                    if (reviewed != null) reviewed.Checked = false;
                    fill.Text = "填入";
                };
                refresh.Add(delegate {
                    bool manual = text.Text != generated;
                    generated = Format(code, opt);
                    if (!manual)
                        text.Text = generated;
                    tips.SetToolTip(text, manual ? "手工修改的内容已保留。" : text.Text);
                });
                Row(line, TextOf(zone), text, copy, fill);
                Row(card, line);
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (active != null)
                    active.Dispose();
                if (lookup != null)
                    lookup.Dispose();
                elapsed.Dispose();
                delay.Dispose();
                tips.Dispose();
                preview.Dispose();
                if (image != null)
                    image.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
