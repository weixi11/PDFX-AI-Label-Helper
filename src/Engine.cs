using System;
using System.IO;
using System.Drawing;
using System.Text;
using System.Web.Script.Serialization;
using System.Threading;
using System.Diagnostics;
using System.Windows.Forms;

namespace AIAnnotation
{
    public sealed class Settings
    {
        public string provider = "custom", base_url = "", model = "", api_key = "", rule_file = "rules/example.md",
                      hotkey = "Ctrl+Alt+Q", reasoning_effort;
        public string elevation_table_text = "", scope_start_floor = "", scope_end_floor = "", height = "3",
                      total = "";
        public bool elevation_table_enabled, upvc_override_enabled = true, show_type_enabled = true,
                                             show_material_enabled = true, unique_suffix_enabled,
                                             always_on_top = true;
        public int x, y, width, heightPx;
        public bool imported;
        internal static string PathName
        {
            get {
                return Path.Combine(Plugin.Data, "settings.json");
            }
        }
        internal static string NormalizeReasoningEffort(string value, string provider)
        {
            if (value == null)
                return provider == "opencode_go" ? "none" : "";
            string v = value.Trim().ToLowerInvariant();
            if (v == "none" || v == "minimal" || v == "low" || v == "medium" || v == "high")
                return v;
            return "";
        }
        internal void Normalize()
        {
            reasoning_effort = NormalizeReasoningEffort(reasoning_effort, provider);
        }
        internal static Settings Read(string path)
        {
            var s = Json.New().Deserialize<Settings>(File.ReadAllText(path, Encoding.UTF8));
            if (s == null)
                throw new InvalidDataException("设置为空");
            s.Normalize();
            return s;
        }
        internal bool IsExample
        {
            get {
                if (String.IsNullOrWhiteSpace(rule_file)) return false;
                var path = Path.GetFullPath(Path.Combine(Plugin.Data, rule_file));
                return String.Equals(path, Path.Combine(Plugin.Data, "rules", "example.md"),
                                     StringComparison.OrdinalIgnoreCase);
            }
        }
        internal void UseProjectRules()
        {
            const string project = "rules/project_rules.md";
            if ((String.IsNullOrWhiteSpace(rule_file) || IsExample) && File.Exists(Path.Combine(Plugin.Data, project)))
                rule_file = project;
        }
        internal static Settings Load()
        {
            var rules = Path.Combine(Plugin.Data, "rules");
            Directory.CreateDirectory(rules);
            foreach (string name in new[] { "example.md", "example.json" })
            {
                string dest = Path.Combine(rules, name == "example.md" ? name : "calculation.json");
                if (!File.Exists(dest))
                    File.Copy(Path.Combine(Plugin.Bin, "AIAnnotation", "rules", name), dest);
            }
            var settings = File.Exists(PathName) ? Read(PathName) : new Settings();
            settings.Normalize();
            settings.UseProjectRules();
            return settings;
        }
        internal void Save()
        {
            var tmp = PathName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, Json.New().Serialize(this), new UTF8Encoding(false));
                if (File.Exists(PathName))
                    File.Replace(tmp, PathName, null);
                else
                    File.Move(tmp, PathName);
            }
            finally
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
        }
        internal static OpenFileDialog ImportPicker()
        {
            var dialog = new OpenFileDialog { Title = "选择原助手的 settings.json",
                                              Filter = "助手设置|settings.json|JSON|*.json" };
            var root = Directory.GetParent(Plugin.Data);
            if (root != null && root.Name == "Data" && root.Parent != null)
            {
                foreach (var dir in root.Parent.GetDirectories("pdfx_label_helper*"))
                {
                    if (!File.Exists(Path.Combine(dir.FullName, "settings.json")))
                        continue;
                    dialog.InitialDirectory = dir.FullName;
                    dialog.FileName = "settings.json";
                    break;
                }
            }
            return dialog;
        }
        internal static Settings Import(string path)
        {
            var s = Read(path);
            string source = Path.Combine(Path.GetDirectoryName(path), s.rule_file ?? "");
            if (!File.Exists(source))
                throw new IOException("原助手规则文件不存在，请先检查路径。");
            string ext = Path.GetExtension(source).ToLowerInvariant();
            if (ext != ".md" && ext != ".txt" && ext != ".markdown")
                throw new IOException("请选用 Markdown 或 TXT 规则。");
            HotkeyBinding binding;
            if (!HotkeyBinding.TryParse(s.hotkey, out binding) ||
                (!binding.IsEmpty && binding.Modifiers == Keys.None) ||
                (binding.Key == Keys.P && binding.Modifiers == (Keys.Control | Keys.Alt)))
                s.hotkey = "Ctrl+Alt+Q";
            s.rule_file = "rules/import-" + Guid.NewGuid().ToString("N").Substring(0, 10) + ".md";
            File.Copy(source, Path.Combine(Plugin.Data, s.rule_file));
            s.imported = true;
            return s;
        }
    }
    public sealed class Group
    {
        public bool review_required;
        public string source_text, confidence, above_result, below_result;
        public string[] above_results, below_results, warnings, calculations;
    }
    public sealed class Response
    {
        public string progress, error, summary, key, tag, notes, stage;
        public bool newer;
        public long size;
        public string[] floors, models;
        public Group[] groups;
    }
    internal static class Json
    {
        internal static JavaScriptSerializer New()
        {
            return new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
        }
    }

    // Each job owns one child. The editor thread never waits for inference.
    internal sealed class Job : IDisposable
    {
        readonly Control ui;
        readonly object gate = new object();
        Process child;
        volatile bool cancelled;
        internal Job(Control target) { ui = target; }
        internal void Run(object input, Action<Response> receive)
        {
            string request = Json.New().Serialize(input);
            Queue(delegate { return request; }, receive);
        }
        internal void Queue(Func<string> encode, Action<Response> receive)
        {
            ThreadPool.QueueUserWorkItem(delegate {
                try
                {
                    var json = Json.New();
                    string request = encode();
                    if (cancelled)
                        return;
                    var root = Path.Combine(Plugin.Bin, "AIAnnotation", "Engine");
                    var info = new ProcessStartInfo(
                        Path.Combine(root, "worker.exe")) { WorkingDirectory = root,
                                                            UseShellExecute = false,
                                                            CreateNoWindow = true,
                                                            RedirectStandardInput = true,
                                                            RedirectStandardOutput = true,
                                                            RedirectStandardError = true,
                                                            StandardOutputEncoding = Encoding.UTF8,
                                                            StandardErrorEncoding = Encoding.UTF8 };
                    info.EnvironmentVariables["AIANNOTATION_DATA_DIR"] = Plugin.Data;
                    info.EnvironmentVariables.Remove("PYTHONPATH");
                    info.EnvironmentVariables.Remove("PYTHONHOME");
                    using (var proc = new Process { StartInfo = info })
                    {
                        lock (gate)
                        {
                            if (cancelled)
                                return;
                            proc.Start();
                            child = proc;
                        }
                        proc.BeginErrorReadLine();
                        byte[] bytes = Encoding.UTF8.GetBytes(request + "\n");
                        proc.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                        proc.StandardInput.Close();
                        string line;
                        Response result = null;
                        while ((line = proc.StandardOutput.ReadLine()) != null)
                        {
                            Response part = json.Deserialize<Response>(line);
                            if (part.progress != null)
                                Post(receive, part);
                            else
                                result = part;
                        }
                        proc.WaitForExit();
                        if (result == null || proc.ExitCode != 0)
                            throw new IOException("引擎异常退出");
                        Post(receive, result);
                    }
                }
                catch (Exception ex)
                {
                    if (!cancelled)
                    {
                        Plugin.Log("Engine " + ex.GetType().Name);
                        Post(receive, new Response { error = "无法运行识别引擎，请检查安装文件和日志。" });
                    }
                }
                finally
                {
                    lock (gate) child = null;
                }
            });
        }
        void Post(Action<Response> receive, Response response)
        {
            if (cancelled || ui.IsDisposed)
                return;
            try
            {
                ui.BeginInvoke((Action)delegate {
                    if (cancelled || ui.IsDisposed)
                        return;
                    try
                    {
                        receive(response);
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log("UI " + ex.GetType().Name);
                        MessageBox.Show(ui, ex.Message, "AI 标注助手");
                    }
                });
            }
            catch (InvalidOperationException)
            {
            }
        }
        public void Dispose()
        {
            lock (gate)
            {
                cancelled = true;
                if (child != null)
                    try
                    {
                        if (!child.HasExited)
                            child.Kill();
                    }
                    catch
                    {
                    }
            }
        }
    }
}
