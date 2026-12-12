using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using PDFXEdit;
namespace AIAnnotation
{
    public sealed partial class Plugin
    {
        bool done;
        void Assert(bool ok, string message)
        {
            if (!ok)
                throw new Exception(message);
            Log("PASS " + message);
        }
        void HostTest()
        {
            if (done || Current == null || Environment.GetEnvironmentVariable("AIA_TEST") != "yes")
                return;
            done = true;
            string expected = Environment.GetEnvironmentVariable("AIA_FIXTURE");
            if (String.IsNullOrEmpty(expected) || !String.Equals(Current.CoreDoc.SrcInfo.ActualFileName, expected,
                                                                 StringComparison.OrdinalIgnoreCase))
            {
                Log("Fixture path mismatch " + Current.CoreDoc.SrcInfo.ActualFileName);
                return;
            }
            if (Current.CoreDoc.Pages[0].GetAnnot(0).Name != "fixture-0")
                return;
            var testDoc = Current;
            try
            {
                Run();
            }
            finally
            {
                testDoc.Modified = false;
            }
        }
        void Run()
        {
            var doc = Current;
            var page = doc.CoreDoc.Pages[0];
            Assert(page.GetAnnotsCount() == 3 && page.GetAnnot(0).Name == "fixture-0", "fixture");
            int selId = Instance.Str2ID("selection.annots", false);
            var sel = (doc.GetSel(selId) ?? doc.CreateStdSel((uint)selId)) as IPXV_AnnotSelection;
            var history = doc.OperationHistory;
            Assert(Instance.get_MainFrm(0).View.CmdPaneTop.QABar.FindFirstItemByCmdID(command.ID) != null,
                   "toolbar");
            sel.Items.Clear();
            sel.Items.Insert(page.GetAnnot(0), 0);
            sel.Items.Insert(page.GetAnnot(1), 1);
            doc.ActiveSel = sel;
            Reject(doc, doc.ID, "multi");
            Reject(doc, doc.ID + 1, "changed document");
            sel.Items.Clear();
            sel.Items.Insert(page.GetAnnot(0), 0);
            doc.ActiveSel = sel;
            var first = page.GetAnnot(0);
            first.Flags = 516 | 128;
            Reject(doc, doc.ID, "locked");
            first.Flags = 516 | 64;
            Reject(doc, doc.ID, "read only");
            first.Flags = 516;
            string[] outputs = new string[3];
            for (uint i = 0; i < 3; i++)
            {
                var a = page.GetAnnot(i);
                sel.Items.Clear();
                sel.Items.Insert(a, 0);
                doc.ActiveSel = sel;
                sel.Redraw();
                string orig = a.Data.Contents;
                string text = "VP/UPVC/100/3.000/" + i;
                var flags = a.Flags;
                outputs[i] = Label.Merge(orig, text);
                Label.Fill(doc, doc.ID, text);
                Log("rich " + ((IPXC_AnnotData_Markup)a.Data).RichContent);
                Assert(a.Data.Contents == outputs[i] && a.Flags == flags && history.CanUndo, "fill " + i);
                history.Undo(1, 0);
                Assert(a.Data.Contents == orig && history.CanRedo, "undo " + i);
                history.Redo(1, 0);
                Assert(a.Data.Contents == outputs[i] && a.Flags == flags, "redo " + i);
            }
            Assert(doc.Modified, "modified");
            string file = Path.Combine(Data, "saved-" + DateTime.UtcNow.Ticks + ".pdf");
            doc.CoreDoc.WriteToFile(file, null, 0);
            var core = (IPXC_Inst)Instance.GetExtension("PXC");
            var reopen = core.OpenDocumentFromFile(file, null, null, 0, 0);
            try
            {
                for (uint i = 0; i < 3; i++)
                {
                    var a = reopen.Pages[0].GetAnnot(i);
                    Assert(a.Data.Contents == outputs[i] && a.Flags == 516, "reopen " + i);
                }
            }
            finally
            {
                reopen.Close();
            }
            for (uint i = 0; i < 4; i++)
            {
                var sample = doc.CoreDoc.Pages[i];
                var region = new PXC_Rect { left = 50, right = 350, bottom = 540, top = 650 };
                using (var img = Renderer.Render(Instance, sample, region, sample.Rotation))
                {
                    Assert(img.Width > 0 && img.Height > 0, "render " + i);
                    img.Save(Path.Combine(Data, "region" + i + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            var settings = Settings.Load();
            settings.always_on_top = false;
            settings.upvc_override_enabled = false;
            settings.show_type_enabled = true;
            settings.show_material_enabled = true;
            settings.height = "3";
            panel = new Assistant(this, settings);
            panel.StartPosition = FormStartPosition.Manual;
            panel.Location = new Point(-9500, 150);
            panel.Show();
            panel.DrawGroups(new[] { new Group { source_text = "Ø100 VP F/B TO L/L", confidence = "high",
                                                 above_results = new[] { "VP(R)/UPVC/100/0.250/" },
                                                 calculations = new[] { "example" } },
                                     new Group { source_text = "Ø80 RWP AT L/L T/B", confidence = "low",
                                                 warnings = new[] { "需核对端点" },
                                                 above_results = new[] { "RWP(R)/CI/80/2.450/" },
                                                 below_results = new[] { "RWP(R)-UG/CI/80/0.500/" } } });
            panel.BeginInvoke((Action)delegate {
                try
                {
                    Snapshot(panel, "panel");
                    panel.Width = panel.MinimumSize.Width;
                    Snapshot(panel, "narrow");
                    using (var pref = new Preferences(this, settings))
                    {
                        pref.StartPosition = FormStartPosition.Manual;
                        pref.Location = new Point(-9500, 50);
                        pref.Show();
                        Snapshot(pref, "settings");
                        var tabs = (TabControl)pref.Controls[0].Controls[0];
                        tabs.SelectedIndex = 1;
                        var sheet = (FloorGrid)tabs.SelectedTab.Controls[0].Controls[1];
                        string sample = "Floor\t\"Level\n(mPD)\"\t\"Height\n(m)\"\r\nTR/F\t65.00\t\r\n";
                        for (int floor=20;floor>0;floor--)
                            if(floor!=14 && floor!=4)
                                sample += floor+"/F\t"+(floor*3+2)+".00\t3.00\r\n";
                        sample += "G/F\t1.00\t4.00\r\nB1/F\t-2.50\t3.50";
                        sheet.PasteTable(sample);
                        Assert(sheet.Rows.Count==21 && (string)sheet[1,0].Value=="65.00" &&
                               (string)sheet[2,0].Value=="", "WPS render");
                        Assert(sheet.SavedText().Contains("B1/F\t-2.50\t3.50"),"basement saved");
                        Snapshot(pref, "floors");
                        sheet.FirstDisplayedScrollingRowIndex = sheet.Rows.Count-1;
                        Snapshot(pref, "floors-end");
                        pref.Hide();
                    }
                    new Job(panel).Run(
                        new { action = "floors",
                              settings =
                                  new Settings { elevation_table_enabled = true,
                                                 elevation_table_text = "Floor\tHeight\n3/F\t3.1\n2/F\t3.2" } },
                        delegate(Response r) {
                            Assert(r.floors != null && r.floors.Length == 2, "engine");
                            if (Environment.GetEnvironmentVariable("AIA_PROPS") == "1")
                            {
                                panel.Hide();
                                Current.FireSelChangedEvent(selId);
                                var panes = Instance.ActiveMainView.Panes;
                                var props = panes.Find(Instance.Str2ID("propertiesView", false), false);
                                panes.Show(props, true);
                                var o = props.Obj;
                                if (o != null)
                                    Log("propertiesView " + panes.get_IsVisible(props) + " visible " + o.Visible +
                                        " window " + o.GetFirstWndHandle() + " area " + o.ClientRect.right +
                                        " x " + o.ClientRect.bottom);
                                else
                                    Log("no pane obj");
                            }
                            int port;
                            if (int.TryParse(Environment.GetEnvironmentVariable("AIA_MOCK_PORT"), out port))
                            {
                                try
                                {
                                    TestFlow(doc, settings, port);
                                }
                                catch (Exception ex)
                                {
                                    Log("FLOW FAILED " + ex);
                                }
                            }
                            else
                                Log("END OK");
                        });
                }
                catch (Exception e)
                {
                    Log("UI fail " + e);
                }
            });
        }
        Button FindFill(Control root)
        {
            if (root is Button && root.Text == "填入")
                return (Button)root;
            foreach (Control child in root.Controls)
            {
                var b = FindFill(child);
                if (b != null)
                    return b;
            }
            return null;
        }
        void TestFlow(IPXV_Document doc, Settings settings, int port)
        {
            var view = doc.ActiveView.PagesView;
            var layout = view.Layout;
            var point = new PXC_Point { x = 80, y = 602 };
            foreach (double level in new[] { 75.0, 150.0, 225.0 })
            {
                view.SetZoom(PXV_ZoomMode.PXV_ZoomMode_Percent, level, false);
                var px = layout.PagePointToDevicePoint(0, ref point, true);
                var roundtrip = layout.DevicePointToPagePoint(0, ref px, true);
                Assert(Math.Abs(point.x - roundtrip.x) < 1 && Math.Abs(point.y - roundtrip.y) < 1,
                       "zoom " + layout.ZoomLevel);
            }
            view.SetZoom(PXV_ZoomMode.PXV_ZoomMode_Percent, 100, false);
            settings.base_url = "http://127.0.0.1:" + port + "/v1";
            settings.api_key = "fixture";
            settings.model = "vision";
            settings.rule_file = "rules/example.md";
            settings.upvc_override_enabled = false;
            settings.unique_suffix_enabled = false;
            File.WriteAllText(Path.Combine(Data, "rules/project_rules.md"), "synthetic");
            BeginPick();
            Assert(IsPicking && doc.ActiveTool.ID == tool.ID, "active PDF tool");
            var a = new PXC_Point { x = 60, y = 650 };
            var b = new PXC_Point { x = 345, y = 555 };
            tool.TestRegion(view, layout.PagePointToDevicePoint(0, ref a, true),
                            layout.PagePointToDevicePoint(0, ref b, true));
            Assert(!IsPicking && panel.Busy, "gesture submitted");
            Assert(settings.rule_file == "rules/project_rules.md", "original project rules selected");
            var preview = Array.Find(panel.OwnedForms, f => f is CapturePreview) as CapturePreview;
            Assert(preview != null && preview.Visible && !preview.Modal, "automatic floating preview");
            preview.TestHover();
            Snapshot(preview, "floating");
            int prior = preview.Width;
            preview.TestZoom();
            Assert(preview.Width > prior, "preview wheel zoom");
            var wait = new Timer { Interval = 200 };
            int ticks = 0;
            wait.Tick += delegate
            {
                if (panel.Busy && ticks++ < 70)
                    return;
                wait.Stop();
                wait.Dispose();
                try
                {
                    Snapshot(panel, "flow");
                    var fill = FindFill(panel);
                    Assert(fill != null, "worker response card");
                    var item = doc.CoreDoc.Pages[0].GetAnnot(0);
                    int id = Instance.Str2ID("selection.annots", false);
                    var selection = (IPXV_AnnotSelection)(doc.GetSel(id) ?? doc.CreateStdSel((uint)id));
                    selection.Items.Clear();
                    selection.Items.Insert(item, 0);
                    doc.ActiveSel = selection;
                    string old = item.Data.Contents;
                    fill.PerformClick();
                    Assert(item.Data.Contents == Label.Merge(old, "VP(R)/DI/100/3.000/") && fill.Text == "已填入",
                           "card fill");
                    doc.OperationHistory.Undo(1, 0);
                    Assert(item.Data.Contents == old, "card undo");
                    panel.DrawGroups(new[] { new Group {
                        source_text = "Ø100 WP F/A ENLARGE Ø150 T/B", review_required = true, confidence = "low",
                        above_results = new[] { "WP(R)/DI/100/PENDING/" },
                        warnings = new[] { "待确认：变径管的管径数量或顺序不符，请核对是否漏段。" }
                    } });
                    Snapshot(panel,"review");
                    fill = FindFill(panel);
                    fill.PerformClick();
                    Assert(item.Data.Contents == old, "pending fill blocked");
                    var line = fill.Parent;
                    var review = (CheckBox)line.Parent.Controls[3];
                    var code = (TextBox)line.Controls[1];
                    review.Checked = true;
                    fill.PerformClick();
                    Assert(item.Data.Contents == old, "pending still blocked after confirmation");
                    code.Text = "WP(R)/DI/100/1.000/";
                    fill.PerformClick();
                    Assert(!review.Checked && item.Data.Contents == old, "edited result requires review");
                    review.Checked = true;
                    fill.PerformClick();
                    Assert(item.Data.Contents == Label.Merge(old,code.Text), "reviewed edit filled");
                    doc.OperationHistory.Undo(1, 0);
                    BeginPick();
                    Assert(IsPicking && !preview.Visible, "preview hidden during picking");
                    Pause();
                    Assert(preview.Visible && !panel.Busy, "preview restored after cancel");
                    preview.TestDismiss();
                    Assert(!preview.Visible && !panel.Busy, "double click hides only preview");
                    Log("END OK");
                }
                catch (Exception e)
                {
                    Log("FLOW FAILED " + e);
                }
                finally
                {
                    doc.Modified = false;
                }
            };
            wait.Start();
        }
        void Reject(IPXV_Document doc, uint id, string reason)
        {
            try
            {
                Label.Fill(doc, id, "reject");
            }
            catch (IOException)
            {
                Log("PASS reject " + reason);
                return;
            }
            throw new Exception("Expected rejection " + reason);
        }
        void Snapshot(Form f, string name)
        {
            using (var b = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size));
                b.Save(Path.Combine(Data, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }
}
