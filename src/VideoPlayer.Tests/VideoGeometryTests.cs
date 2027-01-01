using MpvNet;
using Xunit;

namespace VideoPlayer.Tests;

/// <summary>
/// 视频输出几何模型单元测试（复刻 mpv aspect.c 的计算）。
/// 期望值由 aspect.c 算法手工推导（见 docs/10-第二阶段开发记录.md）。
/// </summary>
public class VideoGeometryTests
{
    static VideoGeometryInput PortraitDefault(int winW = 1920, int winH = 1080) => new()
    {
        WindowW = winW,
        WindowH = winH,
        SrcW = 1080,
        SrcH = 1920,
        DispW = 1080,
        DispH = 1920,
        Rotate = 0,
    };

    [Fact]
    public void Compute_LandscapeVideo_FillsWindow()
    {
        var input = new VideoGeometryInput
        {
            WindowW = 1920, WindowH = 1080,
            SrcW = 1920, SrcH = 1080,
            DispW = 1920, DispH = 1080,
        };

        var geo = VideoGeometry.Compute(input);

        Assert.Equal(0, geo.Display.X0, 3);
        Assert.Equal(0, geo.Display.Y0, 3);
        Assert.Equal(1920, geo.Display.X1, 3);
        Assert.Equal(1080, geo.Display.Y1, 3);
    }

    [Fact]
    public void Compute_PortraitVideo_LetterboxedCentered()
    {
        var geo = VideoGeometry.Compute(PortraitDefault());

        // 高度受限适配：607.5 x 1080，水平居中
        Assert.Equal(656.25, geo.Display.X0, 2);
        Assert.Equal(0, geo.Display.Y0, 2);
        Assert.Equal(1263.75, geo.Display.X1, 2);
        Assert.Equal(1080, geo.Display.Y1, 2);
        Assert.Equal(607.5, geo.DisplayW, 2);
        Assert.Equal(1080, geo.DisplayH, 2);
    }

    [Fact]
    public void Compute_Rotate90_SwapsDisplayAxes()
    {
        var input = new VideoGeometryInput
        {
            WindowW = 1920, WindowH = 1080,
            SrcW = 1920, SrcH = 1080,
            DispW = 1920, DispH = 1080,
            Rotate = 90,
        };

        var geo = VideoGeometry.Compute(input);

        // 与竖屏视频同样的高度受限适配
        Assert.Equal(656.25, geo.Display.X0, 2);
        Assert.Equal(1263.75, geo.Display.X1, 2);
    }

    [Fact]
    public void Compute_Zoom1_DoublesDisplayedSize()
    {
        var input = PortraitDefault();
        input.Zoom = 1;

        var geo = VideoGeometry.Compute(input);

        Assert.Equal(1215, geo.DisplayW, 2);
        Assert.Equal(2160, geo.DisplayH, 2);

        // 水平居中：(1920-1215)/2 = 352.5
        Assert.Equal(352.5, geo.Display.X0, 2);
    }

    [Fact]
    public void Compute_PanRight_ShiftsRight()
    {
        var input = PortraitDefault();
        input.PanX = 0.1;

        var geo = VideoGeometry.Compute(input);

        // 656.25 + 0.1*607.5 = 717
        Assert.Equal(717, geo.Display.X0, 2);
    }

    [Fact]
    public void ScreenToVideoNorm_CenterIsHalf()
    {
        var geo = VideoGeometry.Compute(PortraitDefault());

        var norm = VideoGeometry.ScreenToVideoNorm(geo, 960, 540);

        Assert.Equal(0.5, norm.X, 3);
        Assert.Equal(0.5, norm.Y, 3);
    }

    [Fact]
    public void FitSelection_QuarterZoomsAndCenters()
    {
        var input = PortraitDefault();

        // 选区 = 画面左上四分之一（屏幕坐标）
        var result = VideoGeometry.FitSelection(input, 656.25, 0, 656.25 + 303.75, 540);

        Assert.True(result.Valid);

        // 高度约束绑定：zoom +1；选区中心 (0.25,0.25) → pan = 0.5 - 0.25
        Assert.Equal(1, result.Zoom, 2);
        Assert.Equal(0.25, result.PanX, 2);
        Assert.Equal(0.25, result.PanY, 2);
    }

    [Fact]
    public void FitSelection_TooSmall_Invalid()
    {
        var input = PortraitDefault();

        var result = VideoGeometry.FitSelection(input, 700, 500, 710, 510);

        Assert.False(result.Valid);
    }

    [Fact]
    public void FitSelection_OutsideVideo_Invalid()
    {
        var input = PortraitDefault();

        // 选区在画面外的黑边区域
        var result = VideoGeometry.FitSelection(input, 0, 0, 100, 100);

        // 与黑边重叠部分裁剪后仍可能有效或无效——这里选区完全在画面左侧黑边内
        // （画面 X0=656.25），归一化后 fx≈0 → 无效
        Assert.False(result.Valid);
    }

    [Fact]
    public void PanDelta_SignAndScale()
    {
        var geo = VideoGeometry.Compute(PortraitDefault());

        var delta = VideoGeometry.PanDelta(geo, 60.75, -108);

        Assert.Equal(0.1, delta.PanX, 3);
        Assert.Equal(-0.1, delta.PanY, 3);
    }
}
