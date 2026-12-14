using System;
using System.IO;
using System.Diagnostics;
using System.Windows.Forms;
using System.Drawing;

namespace AIAnnotation
{
    internal sealed class Preferences : View
    {
        const string Go = "https://opencode.ai/inference/go/openai/v1";
        internal const string VersionTag = "v1.0.5";
        static readonly string[] EffortLabels = {
            "关闭思考（极速）", "低（较快）", "中", "高（深度思考）", "模型默认（不传）"
        };
        static readonly string[] EffortValues = { "none", "low", "medium", "high", "" };
        readonly Plugin plugin;
        readonly ComboBox provider, model, effort;
        readonly TextBox endpoint, key, rule, shortcut, notes;
        readonly FloorGrid table;
        readonly TabControl tabs;
        readonly Button download, models, importKey, check;
        readonly LabelText status;
        string latest, custom;
        Job job;
        internal Settings Value;
        internal Preferences(Plugin p, Settings initial)
        {
            plugin = p;
            Text = "设置   ·   AI 标注助手";
            Value = Json.New().Deserialize<Settings>(Json.New().Serialize(initial));
            MinimumSize = new Size(D(470), D(396));
            Size = new Size(D(565), D(580));
            StartPosition = FormStartPosition.CenterParent;
            Padding = new Padding(D(8));
            var root = Grid(100);
            root.AutoSize = false;
            root.Dock = DockStyle.Fill;
            Controls.Add(root);
            tabs = new TabControl { Dock = DockStyle.Fill };
            Row(root, tabs);
            root.RowStyles[0] = new RowStyle(SizeType.Percent, 100);
            var api = Tab(tabs, "识别与接口");
            provider = ListBoxOf(false);
            provider.Items.AddRange(new[] { "自定义接口", "OpenCode Go" });
            provider.SelectedIndex = Value.provider == "opencode_go" ? 1 : 0;
            Row(api, TextOf("服务商"), provider);
            endpoint = Input(Value.base_url);
            custom = provider.SelectedIndex == 0 ? endpoint.Text : "";
            Row(api, TextOf("Base URL"), endpoint);
            key = Input(Value.api_key);
            key.UseSystemPasswordChar = true;
            importKey = Btn("从 OpenCode 读取", delegate {
                Run(new { action = "key" }, delegate(Response res) {
                    if (provider.SelectedIndex == 1 && endpoint.Text.Trim().TrimEnd('/') == Go)
                    {
                        key.Text = res.key;
                        status.Text = "密钥已读取，保存后生效。";
                    }
                    else
                        status.Text = "请切换到官方 OpenCode Go 接口。";
                });
            });
            Row(api, TextOf("API Key"), key, importKey);
            model = ListBoxOf(true);
            model.Text = Value.model;
            models = Btn("获取模型列表", GetModels);
            Row(api, TextOf("模型"), model, models);
            effort = ListBoxOf(false);
            effort.Items.AddRange(EffortLabels);
            effort.SelectedIndex = EffortIndex(Value.reasoning_effort);
            Row(api, TextOf("思考强度"), effort);
            provider.SelectedIndexChanged += delegate
            {
                if (provider.SelectedIndex == 1)
                {
                    custom = endpoint.Text;
                    endpoint.Text = Go;
                }
                else
                    endpoint.Text = custom;
                key.Clear();
                model.Items.Clear();
                model.Text = provider.SelectedIndex == 1 ? "deepseek-v4.1-flash" : "";
                effort.SelectedIndex = EffortIndex(provider.SelectedIndex == 1 ? "none" : "");
                importKey.Enabled = provider.SelectedIndex == 1;
            };
            importKey.Enabled = provider.SelectedIndex == 1;
            rule = Input(Value.rule_file);
            Row(api, TextOf("规则文件"), rule, Btn("浏览…", delegate {
                    using (var open = new OpenFileDialog {
                        Filter = "识别规则|*.md;*.markdown;*.txt"
                    }) if (open.ShowDialog(this) == DialogResult.OK) rule.Text = open.FileName;
                }));
            shortcut = Input(Value.hotkey);
            Row(api, TextOf("框选快捷键"), shortcut);
            Row(api, TextOf("本机规则"), Btn("导入旧助手设置和规则", Import),
                Btn("打开规则目录", delegate { plugin.panel.OpenDir("rules"); }));
            Row(api, TextOf("仅向所选接口发送选区、规则和所选楼层名称。密钥保存在本机。"));
            Row(api, TextOf("计算参数见 calculation.json，重新分析时自动读取最新规则。"));
            var floors = Tab(tabs, "楼层表");
            floors.AutoSize = false;
            floors.Dock = DockStyle.Fill;
            var info = TextOf("");
            table = new FloorGrid(Font, info);
            var actions = Grid(100, 0, 0, 0, 0);
            Row(actions, TextOf("从高到低排列"), Btn("粘贴整表", table.PasteClipboard, true),
                Btn("插入行", table.InsertFloor), Btn("删除行", table.RemoveFloors), Btn("还原", table.Restore));
            Row(floors, actions);
            Row(floors, table);
            floors.RowStyles[1] = new RowStyle(SizeType.Percent, 100);
            Row(floors, info);
            table.LoadTable(Value.elevation_table_text);
            var update = Tab(tabs, "关于与更新");
            Row(update, TextOf("AI 标注助手     " + VersionTag + "    ·    Windows x64"));
            var buttons = Grid(33, 34, 33);
            check = Btn("检查更新", Check);
            download = Btn("立即更新", Install, true);
            download.Enabled = false;
            Row(buttons, check, Btn("查看更新内容", delegate {
                    Process.Start("https://github.com/weixi11/PDFX-AI-Label-Helper/releases/latest");
                }), download);
            Row(update, buttons);
            notes = Input("检查更新后在这里显示版本、大小和更新内容。");
            notes.Multiline = true;
            notes.ScrollBars = ScrollBars.Vertical;
            notes.Height = D(230);
            notes.ReadOnly = true;
            Row(update, notes);
            var footer = Grid(100, 0, 0);
            status = TextOf("");
            status.ForeColor = accent;
            Row(footer, status, Btn("取消", Close), Btn("保存", Save, true));
            Row(root, footer);
            FormClosed += delegate
            {
                if (job != null)
                    job.Dispose();
            };
        }
        TableLayoutPanel Tab(TabControl tabs, string name)
        {
            var tab =
                new TabPage(name) { AutoScroll = true, Padding = new Padding(D(6)), BackColor = Color.White };
            tabs.TabPages.Add(tab);
            var grid = tabs.TabPages.Count == 1 ? Grid(0, 100, 0) : Grid(100);
            tab.Controls.Add(grid);
            return grid;
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.V) && tabs != null && tabs.SelectedIndex == 1 &&
                table != null && !table.ContainsFocus)
            {
                table.PasteClipboard();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        static int EffortIndex(string value)
        {
            string normalized = Settings.NormalizeReasoningEffort(value ?? "", "");
            for (int i = 0; i < EffortValues.Length; i++)
                if (EffortValues[i] == normalized)
                    return i;
            return EffortValues.Length - 1;
        }
        static string EffortValue(int index)
        {
            return index >= 0 && index < EffortValues.Length ? EffortValues[index] : "";
        }
        void Import()
        {
            using (var d = Settings.ImportPicker())
            {
                if (d.ShowDialog(this) != DialogResult.OK)
                    return;
                Value = Settings.Import(d.FileName);
                provider.SelectedIndex = Value.provider == "opencode_go" ? 1 : 0;
                endpoint.Text = Value.base_url;
                model.Text = Value.model;
                effort.SelectedIndex = EffortIndex(Value.reasoning_effort);
                key.Text = Value.api_key;
                rule.Text = Value.rule_file;
                table.LoadTable(Value.elevation_table_text);
                shortcut.Text = Value.hotkey;
                status.Text = "已导入，保存后生效。";
            }
        }
        Settings Read()
        {
            Value.provider = provider.SelectedIndex == 1 ? "opencode_go" : "custom";
            Value.base_url = endpoint.Text.Trim();
            if (Value.base_url == "" && Value.provider == "opencode_go")
                Value.base_url = endpoint.Text = Go;
            Uri uri;
            if (Value.base_url != "" && (!Uri.TryCreate(Value.base_url, UriKind.Absolute, out uri) ||
                                         (uri.Scheme != "http" && uri.Scheme != "https") || uri.UserInfo != ""))
                throw new IOException("请检查接口地址。");
            Value.model = model.Text.Trim();
            Value.reasoning_effort = EffortValue(effort.SelectedIndex);
            Value.api_key = key.Text.Trim();
            Value.rule_file = rule.Text.Trim();
            Value.hotkey = shortcut.Text.Trim();
            return Value;
        }
        void Save()
        {
            Read();
            string text;
            try { text = table.SavedText(); }
            catch (IOException) { tabs.SelectedIndex = 1; table.Focus(); throw; }
            if (Value.elevation_table_text != text)
            {
                Value.scope_start_floor = Value.scope_end_floor = Value.total = "";
            }
            Value.elevation_table_text = text;
            HotkeyBinding hot;
            if (!HotkeyBinding.TryParse(Value.hotkey, out hot))
                throw new IOException("快捷键格式无效，例如 Ctrl+Alt+Q。");
            if (!hot.IsEmpty && hot.Modifiers == Keys.None)
                throw new IOException("请设置带修饰键的组合键。");
            if (hot.Key == Keys.P && hot.Modifiers == (Keys.Control | Keys.Alt))
                throw new IOException("请避开取字圈注的默认快捷键。");
            Value.Save();
            DialogResult = DialogResult.OK;
        }
        void Run(object input, Action<Response> done)
        {
            if (job != null)
                return;
            status.Text = "正在处理…";
            check.Enabled = models.Enabled = download.Enabled = importKey.Enabled = false;
            job = new Job(this);
            job.Run(input, delegate(Response reply) {
                if (reply.progress != null)
                {
                    status.Text = reply.progress;
                    return;
                }
                job = null;
                check.Enabled = models.Enabled = true;
                download.Enabled = latest != null;
                importKey.Enabled = provider.SelectedIndex == 1;
                if (reply.error != null)
                {
                    status.Text = reply.error;
                    return;
                }
                status.Text = "";
                done(reply);
            });
        }
        void GetModels()
        {
            var s = Read();
            string url = s.base_url, secret = s.api_key, vendor = s.provider;
            Run(new { action = "models", settings = s }, delegate(Response r) {
                if (url != endpoint.Text.Trim() || secret != key.Text.Trim() ||
                    vendor != (provider.SelectedIndex == 1 ? "opencode_go" : "custom"))
                {
                    status.Text = "接口有变化，请重新获取。";
                    return;
                }
                string old = model.Text;
                model.Items.Clear();
                model.Items.AddRange(r.models);
                model.Text = old;
                if (model.Items.Count > 0 && old == "")
                    model.SelectedIndex = 0;
                status.Text = "可选模型 " + model.Items.Count + " 个";
            });
        }
        void Check()
        {
            latest = null;
            Run(new { action = "update", version = VersionTag }, delegate(Response r) {
                notes.Text =
                    "最新版本 " + r.tag + "   " + (r.size / 1048576.0).ToString("0.0") + " MB\r\n\r\n" + r.notes;
                latest = r.newer ? r.tag : null;
                download.Enabled = r.newer;
                status.Text = r.newer ? "有新版本可用。" : "已是最新版本。";
            });
        }
        bool Dirty()
        {
            for (uint i = 0; i < plugin.Instance.DocCount; i++)
                if (plugin.Instance.get_Doc(i).Modified)
                    return true;
            return false;
        }
        void Install()
        {
            if (latest == null || job != null)
                return;
            if (Dirty())
            {
                status.Text = "请先保存所有 PDF。";
                return;
            }
            if (MessageBox.Show(this, "下载 " + latest + "，校验后关闭并重启编辑器？", "更新",
                                MessageBoxButtons.OKCancel) != DialogResult.OK)
                return;
            Run(new { action = "update", version = VersionTag, tag = latest }, delegate(Response reply) {
                if (Dirty())
                {
                    status.Text = "下载期间有文档被修改，更新已取消。";
                    return;
                }
                Close();
                plugin.panel.BeginInvoke((Action)delegate {
                    try
                    {
                        if (Dirty())
                        {
                            plugin.panel.Status("文档已修改，更新已取消。");
                            return;
                        }
                        var script = Path.Combine(reply.stage, "Install.ps1");
                        File.Copy(Path.Combine(Plugin.Bin, "AIAnnotation", "Install.ps1"), script);
                        var proc = Process.GetCurrentProcess();
                        var args = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -Target \"" +
                                   Plugin.Bin + "\" -WaitFor " + proc.Id + " -Restart \"" +
                                   proc.MainModule.FileName + "\"";
                        Process.Start(new ProcessStartInfo(
                            Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                            args) { UseShellExecute = false, CreateNoWindow = true,
                                    WorkingDirectory = reply.stage });
                        proc.CloseMainWindow();
                    }
                    catch (Exception e)
                    {
                        plugin.panel.Status("无法启动更新：" + e.Message);
                    }
                });
            });
        }
    }
}
