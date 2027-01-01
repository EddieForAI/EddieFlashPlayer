using MpvNet;
using Xunit;

namespace VideoPlayer.Tests;

/// <summary>
/// V0.5.2-R4 主键盘 1~4 窗口尺寸布局计算单元测试（WindowSizeLayout）。
///
/// 坐标语义：所有输入/输出为同一物理像素空间（PerMonitorV2）。
/// 工作区示例值取自本机实测（docs/19）：
///   主屏 3840×2160@150%：WorkingArea = 3840×2088@(0,0)
///   副屏 3840×2160@100%@(3840,0)：WorkingArea = 3840×2112@(3840,0)
/// 非客户区占用示例：150% 主屏 22×56；100% 副屏约 14×38。
/// </summary>
public class WindowSizeLayoutTests
{
    // 主屏工作区（物理像素）
    static readonly System.Drawing.Rectangle WaPrimary = new(0, 0, 3840, 2088);
    // 副屏工作区（非零原点）
    static readonly System.Drawing.Rectangle WaSecondary = new(3840, 0, 3840, 2112);

    const int BorderW = 22;
    const int BorderH = 56;

    // 用户场景：1920×960（2:1）自然显示尺寸
    const int NatW = 1920;
    const int NatH = 960;

    [Theory]
    [InlineData(0.5, 960, 480)]
    [InlineData(1.0, 1920, 960)]
    [InlineData(1.5, 2880, 1440)]
    [InlineData(2.0, 3840, 1920)]
    public void Compute_AbsoluteFactors_ExactTargets(double factor, int expW, int expH)
    {
        // 宽工作区（5000×3000）隔离倍率计算本身（不受主屏容纳边界影响）
        var wideWa = new System.Drawing.Rectangle(0, 0, 5000, 3000);
        var cur = new System.Drawing.Rectangle(651, 387, 2538, 1314);
        var r = WindowSizeLayout.Compute(NatW, NatH, factor, 0,
            BorderW, BorderH, wideWa, cur, false);

        Assert.True(r.CaseA);
        Assert.Equal(expW, r.TargetW);
        Assert.Equal(expH, r.TargetH);
        // 外窗 = 目标视频区域 + 边框（无播放列表）
        Assert.Equal(expW + BorderW, r.WinW);
        Assert.Equal(expH + BorderH, r.WinH);
    }

    [Fact]
    public void Compute_FactorIsAbsolute_NotCumulative()
    {
        // 连续两次相同输入（无论当前窗口处于何种状态）必须产生相同目标
        var cur1 = new System.Drawing.Rectangle(651, 387, 2538, 1314);
        var r1 = WindowSizeLayout.Compute(NatW, NatH, 2.0, 0,
            BorderW, BorderH, WaPrimary, cur1, false);

        var cur2 = new System.Drawing.Rectangle(0, 0, 982, 596);
        var r2 = WindowSizeLayout.Compute(NatW, NatH, 2.0, 0,
            BorderW, BorderH, WaPrimary, cur2, false);

        Assert.Equal(r1.TargetW, r2.TargetW);
        Assert.Equal(r1.TargetH, r2.TargetH);
        Assert.Equal(r1.WinW, r2.WinW);
        Assert.Equal(r1.WinH, r2.WinH);
    }

    [Fact]
    public void Compute_CaseA_KeepsTopLeft()
    {
        var cur = new System.Drawing.Rectangle(300, 200, 1000, 700);
        var r = WindowSizeLayout.Compute(NatW, NatH, 1.0, 0,
            BorderW, BorderH, WaPrimary, cur, false);

        Assert.True(r.CaseA);
        Assert.Equal(300, r.X);
        Assert.Equal(200, r.Y);
        Assert.Equal(1942, r.WinW);
        Assert.Equal(1016, r.WinH);
    }

    [Fact]
    public void Compute_RepeatedSameInput_IdempotentSkip()
    {
        // 第一次：设置到目标
        var cur = new System.Drawing.Rectangle(651, 387, 2538, 1314);
        var r1 = WindowSizeLayout.Compute(NatW, NatH, 1.0, 0,
            BorderW, BorderH, WaPrimary, cur, false);

        Assert.False(r1.SkipSet);

        // 第二次：已处于目标 → 跳过
        var cur2 = new System.Drawing.Rectangle(r1.X, r1.Y, r1.WinW, r1.WinH);
        var r2 = WindowSizeLayout.Compute(NatW, NatH, 1.0, 0,
            BorderW, BorderH, WaPrimary, cur2, false);

        Assert.True(r2.SkipSet);
        Assert.Equal(r1.X, r2.X);
        Assert.Equal(r1.Y, r2.Y);
        Assert.Equal(r1.WinW, r2.WinW);
        Assert.Equal(r1.WinH, r2.WinH);

        // 第十次：仍跳过、位置尺寸不再变化（无累积漂移）
        var r10 = WindowSizeLayout.Compute(NatW, NatH, 1.0, 0,
            BorderW, BorderH, WaPrimary, cur2, false);
        Assert.True(r10.SkipSet);
    }

    [Fact]
    public void Compute_FromMaximized_NotSkipped()
    {
        // 最大化状态下即使矩形巧合一致也必须重设（需先回普通态）
        var target = new System.Drawing.Rectangle(651, 387, 1942, 1016);
        var r = WindowSizeLayout.Compute(NatW, NatH, 1.0, 0,
            BorderW, BorderH, WaPrimary, target, true);

        Assert.True(r.CaseA);
        Assert.False(r.SkipSet);
    }

    [Fact]
    public void Compute_CaseB_WhenWiderThanWorkingArea()
    {
        // 2 倍：外窗 3862 宽 > 工作区 3840 → 情况 B
        var cur = new System.Drawing.Rectangle(651, 387, 2538, 1314);
        var r = WindowSizeLayout.Compute(NatW, NatH, 2.0, 0,
            BorderW, BorderH, WaPrimary, cur, false);

        Assert.False(r.CaseA);
        Assert.Equal(3840, r.TargetW);
        Assert.Equal(1920, r.TargetH);
        Assert.False(r.SkipSet);
    }

    [Fact]
    public void Compute_CaseB_WhenTallerThanWorkingArea()
    {
        // 低工作区（高度不足）→ 情况 B
        var lowWa = new System.Drawing.Rectangle(0, 0, 3840, 1200);
        var cur = new System.Drawing.Rectangle(100, 100, 1000, 600);
        var r = WindowSizeLayout.Compute(NatW, NatH, 2.0, 0,
            BorderW, BorderH, lowWa, cur, false);

        Assert.False(r.CaseA);
    }

    [Fact]
    public void Compute_CaseA_ExactFitBoundary()
    {
        // 恰好等于工作区宽度 → 情况 A（含边界）
        // 目标外窗宽 = 3840：targetW = 3840 - 22 = 3818 → natural×factor = 3818
        // 取 natural=1909, factor=2 → target 3818，外窗 3818+22 = 3840
        var wa = new System.Drawing.Rectangle(0, 0, 3840, 2088);
        var cur = new System.Drawing.Rectangle(10, 10, 100, 100);
        var r = WindowSizeLayout.Compute(1909, 960, 2.0, 0,
            BorderW, BorderH, wa, cur, false);

        Assert.True(r.CaseA);
        Assert.Equal(3818, r.TargetW);
        Assert.Equal(3840, r.WinW);
        // 外窗恰占满工作区宽度时位置被钳到左缘
        Assert.Equal(0, r.X);
    }

    [Fact]
    public void Compute_ClampMinimalAdjustment_RightEdge()
    {
        // 窗口右侧越界：仅做容纳所需的最小右缘调整
        var cur = new System.Drawing.Rectangle(3000, 100, 500, 400);
        var r = WindowSizeLayout.Compute(NatW, NatH, 1.0, 0,
            BorderW, BorderH, WaPrimary, cur, false);

        Assert.True(r.CaseA);
        Assert.Equal(1898, r.X);   // 3840 - 1942
        Assert.Equal(100, r.Y);    // 纵向未越界，保持
    }

    [Fact]
    public void Compute_ClampMinimalAdjustment_BottomEdge()
    {
        var cur = new System.Drawing.Rectangle(100, 1900, 500, 400);
        var r = WindowSizeLayout.Compute(NatW, NatH, 1.0, 0,
            BorderW, BorderH, WaPrimary, cur, false);

        Assert.True(r.CaseA);
        Assert.Equal(100, r.X);
        Assert.Equal(1072, r.Y);   // 2088 - 1016
    }

    [Fact]
    public void Compute_ClampMinimalAdjustment_LeftEdge_NonZeroOrigin()
    {
        // 副屏（非零原点）：窗口左缘越入主屏 → 调整到工作区左缘
        var cur = new System.Drawing.Rectangle(3000, 100, 500, 400);
        var r = WindowSizeLayout.Compute(NatW, NatH, 1.0, 0,
            BorderW, BorderH, WaSecondary, cur, false);

        Assert.True(r.CaseA);
        Assert.Equal(3840, r.X);   // wa.X
        Assert.Equal(100, r.Y);
    }

    [Fact]
    public void Compute_PlaylistStrip_SubtractedOnce()
    {
        // 播放列表打开：目标外窗 = 视频区域 + 条带 + 边框（只扣一次）
        var cur = new System.Drawing.Rectangle(3840 + 100, 100, 2247, 1016);
        var r = WindowSizeLayout.Compute(NatW, NatH, 1.0, 305,
            BorderW, BorderH, WaSecondary, cur, false);

        Assert.True(r.CaseA);
        Assert.Equal(1920 + 305 + BorderW, r.WinW);  // 2247
        Assert.Equal(960 + BorderH, r.WinH);          // 1016
    }

    [Fact]
    public void Compute_PlaylistStrip_PushesCaseB()
    {
        // 主屏：1.5 倍 + 条带 900 → 外窗宽 2880+900+22 = 3802 ≤ 3840 仍 A；
        // 条带 960 → 3862 > 3840 → B
        var cur = new System.Drawing.Rectangle(100, 100, 1000, 800);
        var rA = WindowSizeLayout.Compute(NatW, NatH, 1.5, 900,
            BorderW, BorderH, WaPrimary, cur, false);
        var rB = WindowSizeLayout.Compute(NatW, NatH, 1.5, 960,
            BorderW, BorderH, WaPrimary, cur, false);

        Assert.True(rA.CaseA);
        Assert.Equal(2880 + 900 + BorderW, rA.WinW);
        Assert.False(rB.CaseA);
    }

    [Fact]
    public void Compute_Portrait_AfterRotationSwap()
    {
        // 竖屏视频（已按总旋转交换为 1080×1920）：1 倍目标 = 1080×1920
        var cur = new System.Drawing.Rectangle(100, 100, 1100, 1980);
        var r = WindowSizeLayout.Compute(1080, 1920, 1.0, 0,
            BorderW, BorderH, WaPrimary, cur, false);

        Assert.True(r.CaseA);
        Assert.Equal(1080, r.TargetW);
        Assert.Equal(1920, r.TargetH);
        Assert.Equal(1080 + BorderW, r.WinW);
        Assert.Equal(1920 + BorderH, r.WinH);
    }

    [Fact]
    public void Compute_Rounding_HalfUpToEven()
    {
        // Math.Round 银行家舍入：1001×1.5 = 1501.5 → 1502；501×1.5 = 751.5 → 752
        var cur = new System.Drawing.Rectangle(100, 100, 100, 100);
        var r = WindowSizeLayout.Compute(1001, 501, 1.5, 0,
            BorderW, BorderH, WaPrimary, cur, false);

        Assert.Equal(1502, r.TargetW);
        Assert.Equal(752, r.TargetH);
    }

    [Fact]
    public void Compute_Stability_TenRepeats_NoDrift()
    {
        // 任务书 §8：相同输入产生相同结果——模拟连续 10 次按 2
        var cur = new System.Drawing.Rectangle(651, 387, 2538, 1314);
        System.Drawing.Rectangle last = cur;

        for (int i = 0; i < 10; i++)
        {
            var r = WindowSizeLayout.Compute(NatW, NatH, 1.0, 0,
                BorderW, BorderH, WaPrimary, last, false);

            Assert.True(r.CaseA);
            Assert.Equal(1942, r.WinW);
            Assert.Equal(1016, r.WinH);

            // 应用结果后窗口进入下一轮输入
            last = new System.Drawing.Rectangle(r.X, r.Y, r.WinW, r.WinH);
        }

        // 10 次之后位置与首次完全一致（无累积漂移）
        Assert.Equal(651, last.X);
        Assert.Equal(387, last.Y);
        Assert.Equal(1942, last.Width);
        Assert.Equal(1016, last.Height);
    }
}
