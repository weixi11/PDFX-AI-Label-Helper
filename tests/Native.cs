using System;
using System.IO;
using System.Windows.Forms;
using PDFXEdit;
namespace AIAnnotation
{
    static class NativeTests
    {
        static int count;
        static void Check(bool condition)
        {
            if (!condition)
                throw new Exception("Test failed " + count);
            count++;
        }
        static void Block(Action action)
        {
            try
            {
                action();
            }
            catch (IOException)
            {
                Check(true);
                return;
            }
            throw new Exception("Expected rejection");
        }
        [STAThread]
        static void Main()
        {
            var dir = Path.Combine(Path.GetTempPath(), "aia-" + Guid.NewGuid());
            Environment.SetEnvironmentVariable("AIANNOTATION_DATA_DIR", dir);
            Directory.CreateDirectory(Path.Combine(dir, "rules"));
            try
            {
                Run(dir);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(count + " " + e.GetType().Name + " " + e.Message);
                Environment.ExitCode = 1;
            }
        }
        static void Run(string dir)
        {
            Check(Plugin.Data == dir);
            // 分割视图手势策略（1.0.4）：另一个窗格的事件/UI 通知不能取消本窗格的手势，
            // 捕获丢失后要等鼠标抬起，只有超时才放弃。
            Check(GestureCapturePolicy.ShouldIgnoreEvent(true, false));
            Check(!GestureCapturePolicy.ShouldIgnoreEvent(true, true));
            Check(!GestureCapturePolicy.ShouldIgnoreEvent(false, false));
            Check(GestureCapturePolicy.IsMouseActivityCode(0x0200));
            Check(GestureCapturePolicy.IsMouseActivityCode(0x0201));
            Check(GestureCapturePolicy.IsMouseActivityCode(0x0202));
            Check(GestureCapturePolicy.IsMouseActivityCode(0x0203));
            Check(GestureCapturePolicy.IsMouseActivityCode(0x0215));
            Check(GestureCapturePolicy.IsMouseActivityCode((int)UIX_EventCodes.e_MouseCaptureLost));
            Check(!GestureCapturePolicy.IsMouseActivityCode(0x1952));
            Check(!GestureCapturePolicy.IsMouseActivityCode((int)UIX_EventCodes.e_ScrollChanged));
            DateTime lost = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime later = lost.AddMilliseconds(300);
            Check(GestureCapturePolicy.TimeoutAnchor(lost, later) == later);
            Check(GestureCapturePolicy.TimeoutAnchor(later, lost) == later);
            Check(!GestureCapturePolicy.ShouldAbort(false, lost, lost.AddSeconds(5)));
            Check(!GestureCapturePolicy.ShouldAbort(true, DateTime.MinValue, lost.AddSeconds(5)));
            Check(!GestureCapturePolicy.ShouldAbort(true, lost, lost.AddMilliseconds(700)));
            Check(GestureCapturePolicy.ShouldAbort(true, lost, lost.AddMilliseconds(900)));
            foreach (var v in new[] { "12.00 m", "15 ft", "2,000.5 mm", "3.50 m²", "4 m2", "6 cm^2" })
            {
                Check(Label.Merge(v, "A") == "A\n" + v);
                Check(Label.Merge("old\r" + v, "B") == "B\r" + v);
            }
            foreach (var v in new[] { "", "notes", "1 m\n2 m", "old\n1 m\nnote", "a\nb\n12 m" })
                Block(() => Label.Merge(v, "A"));
            foreach (var label in new[] { "", "a\nb", "1 m" })
                Block(() => Label.Merge("5 m", label));
            Check(Label.RewriteRich("<body><p><span>4 m</span></p></body>", "4 m", "A&B")
                      .Contains("<span>A&amp;B</span>"));
            var s = new Settings { show_type_enabled = false, show_material_enabled = false,
                                   upvc_override_enabled = false };
            const string value = "VP(R)/DI/100/2.000/";
            Check(Assistant.Format(value, s) == "100/2.000/");
            s.show_type_enabled = s.show_material_enabled = true;
            Check(Assistant.Format(value, s) == value);
            s.upvc_override_enabled = s.unique_suffix_enabled = true;
            Check(Assistant.Format(value, s) == "VP(R)/UPVC/100/2.000/1/");
            s.upvc_override_enabled = s.unique_suffix_enabled = false;
            Check(Assistant.Format(value, s) == value);
            Check(Assistant.BlockReason(value, false) == null);
            Check(Assistant.BlockReason(value, true) != null);
            Check(Assistant.BlockReason("VP(R)/ECI/100/PENDING/", false) != null);
            Check(Assistant.BlockReason("  ", false) != null);
            Check(HotkeyBinding.ParseOrDefault(s.hotkey).Key == Keys.Q);
            bool foreground = false;
            using (var hot = new HotkeyService(() => true, () => false, () => foreground, false))
            {
                hot.Binding = HotkeyBinding.ParseOrDefault(s.hotkey);
                var keys = Keys.Control | Keys.Alt;
                Check(!hot.ProcessKey((int)Keys.Q, true, keys, false));
                hot.ProcessKey((int)Keys.Q, false, keys, false);
                foreground = true;
                Check(!hot.ProcessKey((int)Keys.P, true, keys, false));
                Check(hot.ProcessKey((int)Keys.Q, true, keys, false));
                Check(hot.ProcessKey((int)Keys.Q, false, keys, false));
            }
            File.WriteAllText(Path.Combine(dir, "test.md"), "test");
            s.rule_file = "test.md";
            s.Save();
            var imported = Settings.Import(Settings.PathName);
            Check(imported.imported && File.ReadAllText(Path.Combine(dir, imported.rule_file)) == "test");
            Check(Settings.Read(Settings.PathName).rule_file == "test.md");
            Check(Settings.NormalizeReasoningEffort(null, "opencode_go") == "none");
            Check(Settings.NormalizeReasoningEffort(null, "custom") == "");
            Check(Settings.NormalizeReasoningEffort("", "opencode_go") == "");
            Check(Settings.NormalizeReasoningEffort("LOW", "custom") == "low");
            Check(Settings.NormalizeReasoningEffort("bad", "opencode_go") == "");
            var legacyGo = Path.Combine(dir, "legacy-go.json");
            File.WriteAllText(legacyGo, "{\"provider\":\"opencode_go\",\"model\":\"deepseek-v4.1-flash\"}");
            Check(Settings.Read(legacyGo).reasoning_effort == "none");
            var explicitDefaultGo = Path.Combine(dir, "default-go.json");
            File.WriteAllText(explicitDefaultGo, "{\"provider\":\"opencode_go\",\"reasoning_effort\":\"\"}");
            Check(Settings.Read(explicitDefaultGo).reasoning_effort == "");
            var project = new Settings();
            project.UseProjectRules();
            Check(project.IsExample);
            File.WriteAllText(Path.Combine(dir, "rules", "project_rules.md"), "test rule");
            project.UseProjectRules();
            Check(!project.IsExample && project.rule_file == "rules/project_rules.md");
            s.UseProjectRules();
            Check(s.rule_file == "test.md");
            var rows = FloorText.Parse("Floor\t\"Level\n(mPD)\"\t\"Height\n(m)\"\r\nTR/F\t15.50\t\r\n3/F\t12.00\t3.50");
            Check(rows.Count == 2 && rows[0][2] == "" && rows[1][1] == "12.00");
            Check(FloorText.Parse("楼层,层高\nG/F,3.5")[0][2] == "3.5");
            Check(FloorText.Parse("2/F\t3.20\n1/F\t3.50")[0][1] == "");
            Check(FloorText.Parse("Height (m)\tFloor\tLevel (mPD)\n4.00\tB1/F\t-4.00")[0][1] == "-4.00");
            Check(FloorText.Key("B1/F") == "B1F" && FloorText.Key("5 F") == "5F");
            using (var info = new System.Windows.Forms.Label())
            using (var grid = new FloorGrid(info.Font, info))
            {
                string legacy = "Floor\tHeight\n3/F\t3.60\n2/F\t3.00";
                grid.LoadTable(legacy);
                Check(grid.SavedText() == legacy);
                grid.PasteTable("Floor\tLevel\tHeight\nTR/F\t6.5\t\nG/F\t2.50\t4.00\nB1/F\t-1.50\t4.00");
                Check(grid.SavedText().Contains("TR/F\t6.5\t\r\nG/F\t2.50\t4.00"));
                Check(info.Text.Contains("8.000"));
                grid[2,1].Value = "-1";
                Block(() => grid.SavedText());
                grid[2,1].Value = "4";
                grid[0,2].Value = "G/F";
                Block(() => grid.SavedText());
                grid.Restore();
                Check(grid.SavedText() == legacy);
                grid.InsertFloor();
                Check(grid.Rows.Count == 3);
                grid.RemoveFloors();
                Check(grid.Rows.Count == 2);
                Block(() => grid.PasteTable("invalid"));
                Check(grid.SavedText() == legacy);
            }
            Console.WriteLine("Native tests passed: " + count);
        }
    }
}
