namespace MpvNet;

/// <summary>
/// 主键盘 1~4 窗口尺寸布局计算（V0.5.2-R4，纯逻辑、无 WinForms/Win32 依赖，可单元测试）。
///
/// 坐标体系前提（R4 起成立）：进程以 PerMonitorV2 运行，GetWindowRect /
/// GetClientRect / Screen.WorkingArea / SetWindowPos / mpv 子窗与 osd-width/height
/// 全部处于同一物理像素空间（docs/19 实测）。所有输入输出均为同一空间。
///
/// 规则（任务书 §7/§8）：
/// - 1~4 为绝对倍率，基准 = 视频自然显示尺寸（PAR 校正、按总旋转交换后的物理尺寸），
///   不基于上一次缩放结果继续相乘。
/// - 目标外窗 = 目标视频区域 + 播放列表条带 + 非客户区占用。
/// - 情况A：工作区能完整容纳外窗——左上角不动，仅改宽高；放不下时做最小位置调整。
/// - 情况B：工作区无法容纳——普通窗口最大化（调用方处理），本函数仅报告。
/// - 幂等：当前窗口已恰好等于目标（且非最大化）时报告 SkipSet，调用方可跳过重设。
/// </summary>
public static class WindowSizeLayout
{
    /// <summary>
    /// 布局计算结果。
    /// CaseA=true：情况A（精确目标）；X/Y/WinW/WinH 为目标外窗矩形（同输入空间）。
    /// CaseA=false：情况B（最大化）；X/Y/WinW/WinH 无意义。
    /// TargetW/TargetH：目标视频区域尺寸（两种情况均有意义，供 OSD 回显）。
    /// SkipSet：情况A 且当前窗口已满足目标（含位置），可跳过 SetWindowPos。
    /// </summary>
    public readonly record struct Result(
        bool CaseA,
        int X, int Y, int WinW, int WinH,
        int TargetW, int TargetH,
        bool SkipSet);

    /// <param name="naturalW">视频自然显示宽（物理像素，旋转交换后）。</param>
    /// <param name="naturalH">视频自然显示高（物理像素，旋转交换后）。</param>
    /// <param name="factor">绝对倍率（0.5/1/1.5/2）。</param>
    /// <param name="strip">播放列表条带占用宽（关闭 = 0）。</param>
    /// <param name="borderW">外窗非客户区横向占用（窗口宽 - 客户宽）。</param>
    /// <param name="borderH">外窗非客户区纵向占用（窗口高 - 客户高）。</param>
    /// <param name="wa">实际工作区（Screen.WorkingArea，与窗口矩形同空间；不含 DWM 边框修正，
    /// 保证与窗口状态无关、确定性）。</param>
    /// <param name="cur">当前外窗矩形（GetWindowRect）。</param>
    /// <param name="curMaximized">当前是否最大化状态。</param>
    public static Result Compute(
        int naturalW, int naturalH, double factor, int strip,
        int borderW, int borderH,
        System.Drawing.Rectangle wa,
        System.Drawing.Rectangle cur, bool curMaximized)
    {
        int targetW = (int)Math.Round(naturalW * factor);
        int targetH = (int)Math.Round(naturalH * factor);

        int winW = targetW + strip + borderW;
        int winH = targetH + borderH;

        if (winW <= wa.Width && winH <= wa.Height)
        {
            // 情况A：保持左上角；仅当当前越界时做最小必要调整
            int x = cur.X;
            int y = cur.Y;

            if (x < wa.X) x = wa.X;
            if (x + winW > wa.Right) x = wa.Right - winW;
            if (y < wa.Y) y = wa.Y;
            if (y + winH > wa.Bottom) y = wa.Bottom - winH;

            bool skip = !curMaximized &&
                        cur.X == x && cur.Y == y &&
                        cur.Width == winW && cur.Height == winH;

            return new Result(true, x, y, winW, winH, targetW, targetH, skip);
        }

        return new Result(false, 0, 0, winW, winH, targetW, targetH, false);
    }
}
