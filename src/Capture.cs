using System;
using System.Drawing;
using System.Windows.Forms;
using System.IO;
using System.Runtime.InteropServices;
using PDFXEdit;

namespace AIAnnotation
{
    public sealed partial class Plugin
    {
        internal RegionTool tool;
        HotkeyService hotkey;
        internal Assistant panel;
        IPXV_Document picking;
        int previous;
        bool unloading;
        IntPtr activeHost;
        internal bool IsPicking
        {
            get {
                return picking != null;
            }
        }
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern bool IsWindowEnabled(IntPtr h);
        internal IntPtr MainHandle
        {
            get {
                return (IntPtr)(long)Instance.ActiveMainFrmWndHandle;
            }
        }
        sealed class Owner : IWin32Window
        {
            public IntPtr Handle { get; set; }
        }
        partial void RegisterCapture()
        {
            tool = new RegionTool(this);
            Instance.RegisterTool(tool);
        }
        bool MayPick()
        {
            if (unloading || IsPicking || panel != null && panel.Busy)
                return false;
            var fg = GetForegroundWindow();
            return fg != IntPtr.Zero && IsWindowEnabled(fg) &&
                   (fg == activeHost || (panel != null && panel.IsHandleCreated && fg == panel.Handle));
        }
        partial void OnTick()
        {
            activeHost = MainHandle;
            if (hotkey == null)
            {
                hotkey = new HotkeyService(MayPick, delegate { return false; });
                hotkey.Triggered += delegate
                {
                    try
                    {
                        BeginPick();
                    }
                    catch (Exception ex)
                    {
                        Log(ex.Message);
                    }
                };
                Bind(File.Exists(Settings.PathName) ? Settings.Read(Settings.PathName) : new Settings());
            }
            if (IsPicking && (Current == null || Current.ID != picking.ID))
                Pause();
            tool.CheckGestureView();
        }
        internal void Bind(Settings options)
        {
            if (hotkey != null)
                hotkey.Binding = HotkeyBinding.ParseOrDefault(options.hotkey);
        }
        partial void ShowPanel()
        {
            if (unloading)
                return;
            if (panel == null || panel.IsDisposed)
                panel = new Assistant(this, Settings.Load());
            if (!panel.Visible)
                panel.Show(new Owner { Handle = MainHandle });
            else
                panel.Activate();
        }
        internal void BeginPick()
        {
            if (IsPicking || unloading)
                return;
            if (panel == null || panel.IsDisposed || !panel.Visible)
                ShowPanel();
            if (panel.Busy)
                return;
            var d = Current;
            if (d == null)
            {
                panel.Status("请先打开 PDF 图纸。");
                return;
            }
            previous = d.ActiveTool == null ? Instance.Str2ID("tool.hand", false) : d.ActiveTool.ID;
            picking = d;
            try
            {
                panel.Hide();
                d.ActivateTool(tool.ID);
                var view = d.ActiveView.PagesView;
                view.Obj.SetInputFocus(false);
                tool.ApplyModeCursor(view);
            }
            catch
            {
                Pause();
                throw;
            }
        }
        internal void Deactivated(IPXV_Document d)
        {
            if (picking != null && d.ID == picking.ID)
            {
                picking = null;
                if (!unloading && panel != null)
                    panel.BeginInvoke((Action)delegate {
                        if (!unloading && !IsPicking)
                            ShowPanel();
                    });
            }
        }
        internal void Pause()
        {
            var d = picking;
            picking = null;
            tool.CancelGesture();
            try
            {
                if (d != null && d.ActiveTool != null && d.ActiveTool.ID == tool.ID)
                    d.ActivateTool(previous);
            }
            catch (Exception e)
            {
                Log("Restore tool " + e.Message);
            }
            if (!unloading && d != null)
                ShowPanel();
        }
        internal void Region(IPXV_Document doc, uint index, PXC_Rect region, int rotation)
        {
            if (!IsPicking || picking.ID != doc.ID)
                return;
            uint id = doc.ID;
            try
            {
                var bitmap = Renderer.Render(Instance, doc.CoreDoc.Pages[index], region, rotation);
                Pause();
                if (Current == null || Current.ID != id)
                {
                    bitmap.Dispose();
                    return;
                }
                panel.Captured(bitmap, id);
            }
            catch (Exception ex)
            {
                Pause();
                panel.Status("选区读取失败：" + ex.Message);
            }
        }
        partial void Shutdown()
        {
            unloading = true;
            if (hotkey != null)
                hotkey.Dispose();
            if (tool != null)
                Pause();
            if (panel != null)
                panel.Dispose();
        }
    }

    internal sealed class ScreenBox : Form
    {
        readonly Bitmap screen;
        Point? origin;
        Rectangle area;
        internal Bitmap Result;
        internal ScreenBox()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = SystemInformation.VirtualScreen;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            Cursor = Cursors.Cross;
            screen = new Bitmap(Width, Height);
            using (var g = Graphics.FromImage(screen)) g.CopyFromScreen(Left, Top, 0, 0, Size);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left)
            {
                Close();
                return;
            }
            origin = e.Location;
            Capture = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!origin.HasValue)
                return;
            var p = origin.Value;
            area =
                Rectangle.Intersect(ClientRectangle, Rectangle.FromLTRB(Math.Min(p.X, e.X), Math.Min(p.Y, e.Y),
                                                                        Math.Max(p.X, e.X), Math.Max(p.Y, e.Y)));
            Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!origin.HasValue)
                return;
            OnMouseMove(e);
            if (area.Width >= 8 && area.Height >= 8)
                Result = screen.Clone(area, screen.PixelFormat);
            Close();
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
                Close();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.DrawImageUnscaled(screen, 0, 0);
            using (var shade = new SolidBrush(Color.FromArgb(85, 0, 0, 0)))
                g.FillRectangle(shade, ClientRectangle);
            if (!area.IsEmpty)
            {
                g.DrawImage(screen, area, area, GraphicsUnit.Pixel);
                g.DrawRectangle(Pens.DeepSkyBlue, area);
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && screen != null)
                screen.Dispose();
            base.Dispose(disposing);
        }
    }
}
