using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AIAnnotation
{
    // The panel owns the original bitmap. Markup is drawn only on the preview.
    internal sealed class CapturePreview : Form
    {
        readonly List<List<PointF>> strokes = new List<List<PointF>>();
        readonly ToolTip tips = new ToolTip();
        Image source;
        bool ink, dragging, moved, hover;
        Point grab;
        double scale;
        Rectangle view;
        List<PointF> stroke;
        int hit;
        readonly int button, gap;

        internal CapturePreview()
        {
            Text = "选区预览";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            BackColor = Color.White;
            Font = new Font("Microsoft YaHei UI", 9F);
            button = Math.Max(22, Font.Height + 6);
            gap = button / 3;
            Cursor = Cursors.SizeAll;
            tips.SetToolTip(this, "拖动移动 · 滚轮缩放 · 双击关闭");
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get {
                var p = base.CreateParams;
                p.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return p;
            }
        }

        internal void SetImage(Bitmap image, Rectangle panel)
        {
            source = image;
            strokes.Clear();
            ResetGesture();
            hover = false;
            hit = 0;
            ink = false;
            Cursor = Cursors.SizeAll;
            var work = Screen.FromRectangle(moved ? Bounds : panel).WorkingArea;
            int space = Math.Max(panel.Left - work.Left, work.Right - panel.Right) - 4 * gap;
            double maxWidth = Math.Min(work.Width * .45, Math.Max(work.Width * .25, space));
            scale = Math.Min(1.0, Math.Min(maxWidth / image.Width, work.Height * .35 / image.Height));
            var size = Fit();
            var pos = Location;
            if (!moved)
            {
                pos.X = panel.Left - work.Left >= work.Right - panel.Right
                    ? panel.Left - size.Width - gap * 2 : panel.Right + gap * 2;
                pos.Y = panel.Top + (panel.Height - size.Height) / 2;
            }
            Place(work, pos, size);
        }

        Size Fit()
        {
            int w = Math.Max(1, (int)Math.Round(source.Width * scale));
            int h = Math.Max(1, (int)Math.Round(source.Height * scale));
            int width = Math.Max(7 * button, w);
            int height = Math.Max(3 * button, h);
            view = new Rectangle((width - w) / 2, (height - h) / 2, w, h);
            return new Size(width, height);
        }

        void Place(Rectangle work, Point pos, Size size)
        {
            pos.X = Math.Max(work.Left, Math.Min(pos.X, work.Right - size.Width));
            pos.Y = Math.Max(work.Top, Math.Min(pos.Y, work.Bottom - size.Height));
#if HOSTTEST
            pos = new Point(-6000, 80);
#endif
            Bounds = new Rectangle(pos, size);
            Invalidate();
        }

        Rectangle IconBounds(int n)
        {
            return new Rectangle(Width - n * (button + gap), gap, button, button);
        }

        int Hit(Point p)
        {
            return IconBounds(1).Contains(p) ? 1 : IconBounds(2).Contains(p) ? 2 : 0;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (source == null) return;
            var g = e.Graphics;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, view);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Color.FromArgb(232, 54, 52), Math.Max(2, button / 10f)))
            {
                pen.LineJoin = LineJoin.Round;
                pen.StartCap = pen.EndCap = LineCap.Round;
                foreach (var path in strokes)
                {
                    if (path.Count < 2) continue;
                    var points = new PointF[path.Count];
                    for (int i = 0; i < path.Count; i++)
                        points[i] = new PointF(view.X + path[i].X * view.Width, view.Y + path[i].Y * view.Height);
                    g.DrawLines(pen, points);
                }
            }
            if (!hover && !ink) return;
            using (var shade = new SolidBrush(Color.FromArgb(164, 45, 50, 55)))
            using (var pen = new Pen(Color.White, Math.Max(1.5f, button / 17f)))
            {
                var label = new Rectangle(gap, gap, 2 * button + gap, button);
                g.FillRectangle(shade, label);
                TextRenderer.DrawText(g, scale.ToString("0%"), Font, label, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                for (int n = 1; n <= 2; n++)
                {
                    var r = IconBounds(n);
                    g.FillEllipse(n == 2 && ink ? Brushes.Firebrick : hit == n ? Brushes.SteelBlue : (Brush)shade, r);
                    r.Inflate(-button / 3, -button / 3);
                    if (n == 1)
                    {
                        g.DrawLine(pen, r.Left, r.Top, r.Right, r.Bottom);
                        g.DrawLine(pen, r.Left, r.Bottom, r.Right, r.Top);
                    }
                    else
                    {
                        g.DrawPolygon(pen, new[] {
                            new Point(r.Left, r.Bottom), new Point(r.Left + 1, r.Bottom - gap / 2),
                            new Point(r.Right - gap / 3, r.Top), new Point(r.Right, r.Top + gap / 3),
                            new Point(r.Left + gap / 2, r.Bottom - 1) });
                        g.DrawLine(pen, r.Left, r.Bottom + 3, r.Right, r.Bottom + 3);
                    }
                }
            }
        }

#if HOSTTEST
        internal void TestHover() { OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, 100, 60, 0)); }
        internal void TestZoom() { OnMouseWheel(new MouseEventArgs(MouseButtons.None, 0, 100, 60, 120)); }
        internal void TestDismiss() { OnMouseDown(new MouseEventArgs(MouseButtons.Left, 2, 100, 60, 0)); }
#endif
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (source == null || dragging || stroke != null || e.Delta == 0) return;
            var work = Screen.FromControl(this).WorkingArea;
            var anchor = PointToScreen(e.Location);
            double x = (e.X - view.X) / (double)view.Width, y = (e.Y - view.Y) / (double)view.Height;
            double max = Math.Min(5, Math.Min(.96 * work.Width / source.Width, .96 * work.Height / source.Height));
            double min = Math.Min(.2, 110.0 / Math.Max(source.Width, source.Height));
            scale = Math.Min(max, Math.Max(min, scale * Math.Pow(1.15, e.Delta / 120.0)));
            var size = Fit();
            Place(work, new Point(anchor.X - view.X - (int)(x * view.Width),
                                  anchor.Y - view.Y - (int)(y * view.Height)), size);
        }

        void ResetGesture()
        {
            dragging = false;
            stroke = null;
            Capture = false;
        }

        void AddPoint(Point pt)
        {
            stroke.Add(new PointF((pt.X - view.Left) / (float)view.Width, (pt.Y - view.Top) / (float)view.Height));
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right && strokes.Count > 0)
            {
                ResetGesture();
                strokes.RemoveAt(strokes.Count - 1);
                Invalidate();
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            switch (Hit(e.Location))
            {
                case 1: Hide(); return;
                case 2: ink = !ink; Invalidate(); return;
            }
            if (e.Clicks >= 2 && !ink) { Hide(); return; }
            if (ink && view.Contains(e.Location))
            {
                stroke = new List<PointF>();
                strokes.Add(stroke);
                AddPoint(e.Location);
            }
            else
            {
                dragging = true;
                grab = e.Location;
            }
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
            {
                var pt = PointToScreen(e.Location);
                pt.Offset(-grab.X, -grab.Y);
                Location = pt;
                moved = true;
                return;
            }
            if (stroke != null)
            {
                if (view.Contains(e.Location)) AddPoint(e.Location);
                return;
            }
            int target = Hit(e.Location);
            if (hit == target && hover) return;
            hover = true;
            hit = target;
            Cursor = hit != 0 ? Cursors.Hand : ink ? Cursors.Cross : Cursors.SizeAll;
            tips.SetToolTip(this, hit == 1 ? "关闭预览" : hit == 2 ? "画笔 · 仅标记预览" :
                ink ? "右键撤销一笔 · 再点画笔退出" : "拖动移动 · 滚轮缩放 · 双击关闭");
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { ResetGesture(); }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) { dragging = false; stroke = null; }
            base.OnMouseCaptureChanged(e);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { e.Handled = true; Hide(); }
            else base.OnKeyDown(e);
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            base.OnFormClosing(e);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }
}
