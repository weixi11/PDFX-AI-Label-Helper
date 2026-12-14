using System;
using PDFXEdit;

namespace AIAnnotation
{
    /// <summary>
    /// 页面视图鼠标手势的生命周期策略。
    ///
    /// PDF-XChange 的页面工具是文档级的：分割视图（同一文档两个窗格）下，两个窗格的
    /// 焦点、滚动、布局事件都会送进同一个 OnProcessViewEvent。旧逻辑在手势进行中收到
    /// 另一个窗格的事件（实测为 UIX `e_Notify`，0x1952）就把本次手势取消，导致分割
    /// 视图里框选识别完全失效；此外按下左键取得捕获后编辑器还会立刻发一次捕获丢失
    /// （WM_CAPTURECHANGED / e_MouseCaptureLost），但鼠标抬起仍会送到同一页面视图，
    /// 旧逻辑把这次捕获丢失也当成中断。这里把判定抽成纯逻辑，便于离线回归。
    /// </summary>
    public static class GestureCapturePolicy
    {
        /// <summary>捕获丢失后继续等鼠标抬起的时长；超过后视为真正中断并取消手势。</summary>
        public const int MouseUpTimeoutMs = 800;

        /// <summary>手势进行中收到其它页面视图的事件时忽略它（不要取消本窗格的手势）。</summary>
        public static bool ShouldIgnoreEvent(bool pressed, bool sameView)
        {
            return pressed && !sameView;
        }

        /// <summary>只有鼠标活动（按下/移动/抬起/捕获变化）才刷新超时计时；UI 通知不刷新。</summary>
        public static bool IsMouseActivityCode(int eventCode)
        {
            return eventCode == 0x0200 || eventCode == 0x0201 || eventCode == 0x0202 ||
                eventCode == 0x0203 || eventCode == 0x0215 ||
                eventCode == (int)UIX_EventCodes.e_MouseCaptureLost;
        }

        /// <summary>超时计时基准：取“捕获丢失时刻”和“最后一次鼠标事件时刻”里较晚的一个。</summary>
        public static DateTime TimeoutAnchor(DateTime captureLostAtUtc, DateTime lastGestureEventUtc)
        {
            return lastGestureEventUtc > captureLostAtUtc ? lastGestureEventUtc : captureLostAtUtc;
        }

        /// <summary>捕获丢失后是否已经等到超时（需要放弃手势）。</summary>
        public static bool ShouldAbort(bool pressed, DateTime anchorUtc, DateTime nowUtc)
        {
            if (!pressed || anchorUtc == DateTime.MinValue)
                return false;
            return (nowUtc - anchorUtc).TotalMilliseconds > MouseUpTimeoutMs;
        }
    }
}
