using System;
using System.IO;
using System.Windows.Forms;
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
            var project = new Settings();
            project.UseProjectRules();
            Check(project.IsExample);
            File.WriteAllText(Path.Combine(dir, "rules", "project_rules.md"), "test rule");
            project.UseProjectRules();
            Check(!project.IsExample && project.rule_file == "rules/project_rules.md");
            s.UseProjectRules();
            Check(s.rule_file == "test.md");
            Console.WriteLine("Native tests passed: " + count);
        }
    }
}
