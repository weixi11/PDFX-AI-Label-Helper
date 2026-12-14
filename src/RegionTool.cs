using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using PDFXEdit;

namespace AIAnnotation
{
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class RegionTool : IPXV_Tool, IPXV_PagesViewDrawCallback
    {
        private readonly Plugin owner;
        private bool pressed;
        private bool dragged;
        private bool pickingGesture;
        private bool captureOwned;
        private bool drawRegistered;
        private bool drawingFailed;
        private bool otherViewEventLogged;
        private DateTime captureLostAtUtc = DateTime.MinValue;
        private DateTime lastGestureEventUtc = DateTime.MinValue;
        private tagPOINT pressPoint;
        private IPXV_PagesView gestureView;
        private uint gestureDocument;
        private uint gesturePage;
        private uint gestureCurrentPage;
        private int gestureRotation;
        private int gesturePageRotation;
        private PXC_Matrix gestureMatrix;
        private tagPOINT gestureScroll;
        private tagRECT gesturePageRect;
        private tagRECT gestureClientRect;
        private tagRECT selectionRect;
        private tagRECT selectionDirtyRect;

        private IUIX_Brush selectionBrush;
        private IUIX_Pen selectionPen;

        public RegionTool(Plugin owner)
        {
            this.owner = owner;
            ID = owner.Instance.Str2ID("AIAnnotation.PageTool", true);
        }

        public int ID { get; private set; }
        public string Name
        {
            get {
                return "AI 框选识别";
            }
        }
        public string Description
        {
            get {
                return Name;
            }
        }
        public uint Features
        {
            get {
                return 0;
            }
        }

        public bool get_IsEnabled(IPXV_PagesView view) { return view != null && view.Doc != null; }

        public bool get_IsExclusive(IPXV_Document document) { return true; }
        public bool CanActivateForDocument(IPXV_Document document) { return document != null; }
        public bool get_IsGuidelinesAllowed(IPXV_PagesView view, ref tagPOINT position) { return false; }

        public void OnActivated(IPXV_Document document, uint flags) { CancelGesture(); }

        public void OnDeactivated(IPXV_Document document, uint flags)
        {
            CancelGesture();
            owner.Deactivated(document);
        }

        public void OnFinalize() { CancelGesture(); }

        /// <summary>模式切换后立刻同步光标，不必等用户先移动鼠标。</summary>
        public void ApplyModeCursor(IPXV_PagesView view)
        {
            if (view == null)
                return;
            view.Cursor = (int)UIX_StdCursor.UIX_StdCursor_Cross;
        }

        public void OnProcessViewEvent(IPXV_PagesView view, IUIX_Event e)
        {
            try
            {
                if ((e.Code == 0x0100 || e.Code == 0x0104) && (e.Param1 & 0xffff) == 27)
                {
                    CancelGesture();
                    e.Handled = true;
                    owner.Pause();
                    return;
                }
                if (e.Code == 0x204)
                {
                    e.Handled = true;
                    CancelGesture();
                    owner.Pause();
                    return;
                }
                // 页面工具是文档级的：分割视图下另一个窗格的焦点/滚动/布局事件也会送进来。
                // 手势进行中只处理手势所在窗格的事件，其它窗格的事件一律忽略，否则一次
                // 失焦/滚动就把正在进行的框选手势取消掉（分割视图框选失效的根因）。
                if (GestureCapturePolicy.ShouldIgnoreEvent(pressed, SameComObject(view, gestureView)))
                {
                    if (!otherViewEventLogged)
                    {
                        otherViewEventLogged = true;
                        Plugin.Log("Gesture ignored other-view event code=0x" + e.Code.ToString("X4"));
                    }
                    return;
                }
                // 超时兜底只按鼠标事件计时：其它 UI 通知（如 0x1952）在按下期间会持续到达，
                // 不能拿它们刷新计时，否则真正的“UP 丢失”永远不会超时。
                if (pressed && GestureCapturePolicy.IsMouseActivityCode(e.Code))
                    lastGestureEventUtc = DateTime.UtcNow;
                if (e.Code == (int)UIX_EventCodes.e_MouseCaptureLost || e.Code == 0x0215)
                {
                    // 分割视图（同一文档两个页面窗格）下，左键按下取得捕获后编辑器会立刻
                    // 发一次捕获丢失（WM_CAPTURECHANGED / e_MouseCaptureLost），但鼠标抬起
                    // 仍会送到同一页面视图。这里先不取消手势，等 UP 正常完成；只有 UP 超时
                    // 不来（由 CheckGestureView 兜底）才放弃，否则分割视图框选全失效。
                    if (pressed)
                    {
                        if (captureLostAtUtc == DateTime.MinValue)
                        {
                            captureLostAtUtc = DateTime.UtcNow;
                            Plugin.Log("Gesture capture lost after mouse-down, waiting mouse-up");
                        }
                        return;
                    }
                    CancelGesture();
                    return;
                }
                if (e.Code == (int)UIX_EventCodes.e_ScrollChanged)
                {
                    if (!pressed)
                    {
                        CancelGesture();
                        return;
                    }
                    // 分割视图下滚动通知也可能来自别的窗格；只有手势窗格真的滚动了才取消。
                    tagPOINT scrollNow;
                    tagSIZE scrollSize;
                    view.Obj.GetScrollInfo(out scrollNow, out scrollSize);
                    if (scrollNow.x != gestureScroll.x || scrollNow.y != gestureScroll.y)
                    {
                        Plugin.Log("Gesture scroll changed while pressed, cancel");
                        CancelGesture();
                    }
                    return;
                }

                if (pressed && !MatchesGestureView(view))
                {
                    Plugin.Log("Gesture view state changed, cancel");
                    CancelGesture();
                }

                if (e.Code == 0x0201)
                {
                    e.Handled = true;
                    BeginGesture(view, e.get_Pos());
                }
                else if (e.Code == 0x0200)
                {
                    view.Cursor = (int)UIX_StdCursor.UIX_StdCursor_Cross;
                    e.Handled = true;
                    if (pressed)
                        UpdateGesture(e.get_Pos());
                }
                else if (e.Code == 0x0203)
                {
                    CancelGesture();
                    e.Handled = true;
                }
                else if (e.Code == 0x0202)
                {
                    e.Handled = true;
                    CompleteGesture(view, e.get_Pos());
                }
            }
            catch (Exception exception)
            {
                Plugin.Log("Gesture FAILED " + exception);
                CancelGesture();
            }
        }

        private void BeginGesture(IPXV_PagesView view, tagPOINT point)
        {
            CancelGesture();
            IPXV_PagesLayoutManager layout = view.Layout;
            int pageIndex = layout.GetNearestPage(ref point, false);
            if (pageIndex < 0)
                return;
            tagRECT pageRect = layout.GetPageRect((uint)pageIndex);
            if (!Contains(pageRect, point))
                return;

            gestureView = view;
            gestureDocument = view.Doc.ID;
            gesturePage = (uint)pageIndex;
            gestureCurrentPage = layout.CurrentPage;
            gestureRotation = layout.ViewRotation;
            gesturePageRotation = view.Doc.CoreDoc.Pages[gesturePage].Rotation;
            gestureMatrix = layout.GetPageToDeviceMatrix(gesturePage, true);
            gesturePageRect = pageRect;
            gestureClientRect = view.Obj.ClientRect;
            tagSIZE scrollSize;
            view.Obj.GetScrollInfo(out gestureScroll, out scrollSize);
            pressPoint = point;
            pickingGesture = owner.IsPicking;
            pressed = true;
            dragged = false;
            lastGestureEventUtc = DateTime.UtcNow;

#if !HOSTTEST
            view.Obj.CaptureMouse();
            captureOwned = true;
#endif
            if (pickingGesture)
            {
                EnsureDrawingResources(view);
                view.RegisterDrawCallback(PXV_PagesViewDrawStage.PXV_PagesViewDraw_Foreground, this, 0);
                drawRegistered = true;
            }
        }

#if HOSTTEST
        internal void TestRegion(IPXV_PagesView view, tagPOINT from, tagPOINT to)
        {
            BeginGesture(view, from);
            CompleteGesture(view, to);
        }
#endif
        private void EnsureDrawingResources(IPXV_PagesView view)
        {
            if (selectionBrush == null || selectionPen == null)
            {
                var ui = (IUIX_Inst)owner.Instance.GetExtension("UIX");
                selectionBrush = ui.CreateNewBrush();
                selectionBrush.Color0 = 0xFFFF9933;
                selectionBrush.Opacity = 0.16;
                selectionPen = ui.CreateNewPen();
                selectionPen.Brush.Color0 = 0xFFFF9933;
                selectionPen.Brush.Opacity = 0.9;
                selectionPen.Inside = true;
                selectionPen.SetDashPattern2(2, 2);
            }
            selectionPen.Width = Math.Max(1, view.Obj.Px96toPx(1));
        }

        private void UpdateGesture(tagPOINT point)
        {
            int threshold = Math.Max(4, gestureView.Obj.Px96toPx(4));
            if (Math.Abs((long)point.x - pressPoint.x) > threshold ||
                Math.Abs((long)point.y - pressPoint.y) > threshold)
                dragged = true;
            if (!pickingGesture || !dragged)
                return;

            tagRECT oldRect = selectionDirtyRect;
            selectionRect =
                new tagRECT { left = Math.Max(gesturePageRect.left, Math.Min(pressPoint.x, point.x)),
                              right = Math.Min(gesturePageRect.right, Math.Max(pressPoint.x, point.x)),
                              top = Math.Max(gesturePageRect.top, Math.Min(pressPoint.y, point.y)),
                              bottom = Math.Min(gesturePageRect.bottom, Math.Max(pressPoint.y, point.y)) };

            selectionDirtyRect = selectionRect;

            RedrawSelection(gestureView, oldRect);
            RedrawSelection(gestureView, selectionDirtyRect);
        }

        private void CompleteGesture(IPXV_PagesView view, tagPOINT point)
        {
            if (!pressed || !MatchesGestureView(view))
            {
                CancelGesture();
                return;
            }
            UpdateGesture(point);
            bool wasPicking = pickingGesture;
            bool wasDragged = dragged;
            uint pageIndex = gesturePage;

            int displayRotation = gesturePageRotation + view.Doc.PagesViewRotation;
            PXC_Rect pageRegion = new PXC_Rect();
            if (wasPicking && wasDragged)
            {
                tagPOINT first = new tagPOINT { x = selectionRect.left, y = selectionRect.top };
                tagPOINT last = new tagPOINT { x = selectionRect.right, y = selectionRect.bottom };
                PXC_Point a = view.Layout.DevicePointToPagePoint(pageIndex, ref first, true);
                PXC_Point b = view.Layout.DevicePointToPagePoint(pageIndex, ref last, true);
                pageRegion = new PXC_Rect { left = Math.Min(a.x, b.x), right = Math.Max(a.x, b.x),
                                            bottom = Math.Min(a.y, b.y), top = Math.Max(a.y, b.y) };
            }
            CancelGesture();
            if (wasPicking && wasDragged && pageRegion.right - pageRegion.left > 0.1 &&
                pageRegion.top - pageRegion.bottom > 0.1)
            {
                Plugin.Log("Gesture box page=" + pageIndex + " region=" +
                    pageRegion.left.ToString("0.###") + "," + pageRegion.bottom.ToString("0.###") + ".." +
                    pageRegion.right.ToString("0.###") + "," + pageRegion.top.ToString("0.###"));
                owner.Region(view.Doc, pageIndex, pageRegion, displayRotation);
            }
        }

        public void CheckGestureView()
        {
            if (!pressed)
                return;
            try
            {
                // 捕获被编辑器收走后鼠标抬起迟迟不来（真正的中断）：超时兜底取消手势。
                // 等待 UP 期间不再按 document.ActiveView 校验，避免分割视图切换窗格时误杀。
                if (captureLostAtUtc != DateTime.MinValue)
                {
                    DateTime anchor = GestureCapturePolicy.TimeoutAnchor(captureLostAtUtc, lastGestureEventUtc);
                    if (GestureCapturePolicy.ShouldAbort(pressed, anchor, DateTime.UtcNow))
                    {
                        Plugin.Log("Gesture cancel: no mouse-up after capture lost");
                        CancelGesture();
                    }
                    return;
                }
                IPXV_MainView main = owner.Instance == null ? null : owner.Instance.ActiveMainView;
                IPXV_Document document =
                    main == null || main.ActiveDocView == null ? null : main.ActiveDocView.Doc;
                IPXV_PagesView currentView =
                    document == null || document.ActiveView == null ? null : document.ActiveView.PagesView;
                if (drawingFailed || currentView == null || !MatchesGestureView(currentView))
                    CancelGesture();
            }
            catch (Exception exception)
            {
                Plugin.Log("Gesture view check " + exception.Message);
                CancelGesture();
            }
        }

        private bool MatchesGestureView(IPXV_PagesView view)
        {
            if (gestureView == null || view == null || !SameComObject(view, gestureView) || view.Doc == null ||
                view.Doc.ID != gestureDocument || owner.IsPicking != pickingGesture)
                return false;
            IPXV_PagesLayoutManager layout = view.Layout;
            if (layout.CurrentPage != gestureCurrentPage || layout.ViewRotation != gestureRotation ||
                view.Doc.CoreDoc.Pages[gesturePage].Rotation != gesturePageRotation ||
                !SameRect(layout.GetPageRect(gesturePage), gesturePageRect) ||
                !SameRect(view.Obj.ClientRect, gestureClientRect))
                return false;
            tagPOINT scroll;
            tagSIZE scrollSize;
            view.Obj.GetScrollInfo(out scroll, out scrollSize);
            if (scroll.x != gestureScroll.x || scroll.y != gestureScroll.y)
                return false;
            PXC_Matrix matrix = layout.GetPageToDeviceMatrix(gesturePage, true);
            return NearlyEqual(matrix.a, gestureMatrix.a) && NearlyEqual(matrix.b, gestureMatrix.b) &&
                   NearlyEqual(matrix.c, gestureMatrix.c) && NearlyEqual(matrix.d, gestureMatrix.d) &&
                   NearlyEqual(matrix.e, gestureMatrix.e) && NearlyEqual(matrix.f, gestureMatrix.f);
        }

        public void CancelGesture()
        {
            IPXV_PagesView oldView = gestureView;
            tagRECT oldRect = selectionDirtyRect;
            bool unregister = drawRegistered;
            bool release = captureOwned;
            pressed = false;
            dragged = false;
            pickingGesture = false;
            captureOwned = false;
            drawRegistered = false;
            drawingFailed = false;
            otherViewEventLogged = false;
            captureLostAtUtc = DateTime.MinValue;
            lastGestureEventUtc = DateTime.MinValue;
            gestureView = null;

            selectionRect = new tagRECT();
            selectionDirtyRect = new tagRECT();
            if (oldView == null)
                return;

            if (unregister)
            {
                try
                {
                    oldView.UnregisterDrawCallback(PXV_PagesViewDrawStage.PXV_PagesViewDraw_Foreground, this);
                }
                catch (Exception exception)
                {
                    Plugin.Log("Gesture unregister " + exception.Message);
                    try
                    {
                        oldView.UnregisterDrawCallback2(this);
                    }
                    catch (Exception fallback)
                    {
                        Plugin.Log("Gesture unregister fallback " + fallback.Message);
                    }
                }
            }
            if (release)
            {
                try
                {
                    if (oldView.Obj.HasMouseCapture)
                        oldView.Obj.ReleaseMouse();
                }
                catch (Exception exception)
                {
                    Plugin.Log("Gesture release " + exception.Message);
                }
            }
            RedrawSelection(oldView, oldRect);
        }

        public void OnDrawPagesView(IPXV_PagesView view, PXV_PagesViewDrawStage stage, IUIX_RenderContext context,
                                    IPXV_PagesLayoutRegions regions)
        {
            if (!pressed || !pickingGesture || !dragged ||
                stage != PXV_PagesViewDrawStage.PXV_PagesViewDraw_Foreground)
                return;
            try
            {
                if (!MatchesGestureView(view))
                {
                    drawingFailed = true;
                    return;
                }
                tagRECT clip = new tagRECT { left = Math.Max(gestureClientRect.left, gesturePageRect.left),
                                             right = Math.Min(gestureClientRect.right, gesturePageRect.right),
                                             top = Math.Max(gestureClientRect.top, gesturePageRect.top),
                                             bottom = Math.Min(gestureClientRect.bottom, gesturePageRect.bottom) };
                if (clip.left >= clip.right || clip.top >= clip.bottom)
                    return;
                tagRECT outline = selectionRect;
                context.DrawRect(ref outline, selectionBrush, selectionPen, ref clip, 1);
            }
            catch (Exception exception)
            {
                if (!drawingFailed)
                    Plugin.Log("Gesture drawing " + exception.Message);
                drawingFailed = true;
            }
        }

        private void RedrawSelection(IPXV_PagesView view, tagRECT rect)
        {
            if (view == null || rect.left >= rect.right || rect.top >= rect.bottom)
                return;
            try
            {
                int margin = Math.Max(2, view.Obj.Px96toPx(2));
                rect.left -= margin;
                rect.top -= margin;
                rect.right += margin;
                rect.bottom += margin;
                view.RedrawRect(ref rect);
            }
            catch (Exception exception)
            {
                Plugin.Log("Gesture redraw " + exception.Message);
            }
        }

        private static bool Contains(tagRECT rect, tagPOINT point)
        {
            return point.x >= rect.left && point.x < rect.right && point.y >= rect.top && point.y < rect.bottom;
        }

        private static bool SameRect(tagRECT first, tagRECT second)
        {
            return first.left == second.left && first.right == second.right && first.top == second.top &&
                   first.bottom == second.bottom;
        }

        private static bool NearlyEqual(double first, double second)
        {
            return Math.Abs(first - second) < 0.0000001;
        }

        private static bool SameComObject(object first, object second)
        {
            if (Object.ReferenceEquals(first, second))
                return true;
            if (first == null || second == null)
                return false;
            IntPtr a = IntPtr.Zero;
            IntPtr b = IntPtr.Zero;
            try
            {
                a = Marshal.GetIUnknownForObject(first);
                b = Marshal.GetIUnknownForObject(second);
                return a == b;
            }
            finally
            {
                if (b != IntPtr.Zero)
                    Marshal.Release(b);
                if (a != IntPtr.Zero)
                    Marshal.Release(a);
            }
        }
    }
}
