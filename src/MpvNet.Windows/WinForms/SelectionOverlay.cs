using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using Imaging = System.Drawing.Imaging;

namespace MpvNet.Windows.WinForms;

/// <summary>
/// Ctrl+左键框选放大的实时选择矩形覆盖层（任务书 §10.2）。
///
/// 实现：主窗口的子窗口（与 mpv 视频子窗口同级，Z 序在其上），
/// WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE，
/// 通过 UpdateLayeredWindow 逐像素 Alpha 绘制：细边框 + 低透明度填充，
/// 不拦截鼠标、不抢占焦点、不遮挡播放控制。
/// </summary>
public class SelectionOverlay : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SIZE
    {
        public int Cx, Cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int BiSize, BiWidth, BiHeight;
        public short BiPlanes;
        public short BiBitCount;
        public int BiCompression, BiSizeImage, BiXPelsPerMeter, BiYPelsPerMeter,
                    BiClrUsed, BiClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO
    {
        public BITMAPINFOHEADER BmiHeader;
        public int BmiColors; // RGBQUAD[1]
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BLENDFUNCTION
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASS
    {
        public uint Style;
        public WndProcPtr LpfnWndProc;
        public int CbClsExtra;
        public int CbWndExtra;
        public IntPtr HInstance;
        public IntPtr HIcon;
        public IntPtr HCursor;
        public IntPtr HbrBackground;
        public IntPtr LpszMenuName;
        public string LpszClassName;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate IntPtr WndProcPtr(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    // 保持委托存活，防止被 GC 回收导致窗口过程失效
    static readonly WndProcPtr WndProcInstance = WndProcImpl;

    const int WS_CHILD = 0x40000000;
    const int WS_EX_LAYERED = 0x00080000;
    const int WS_EX_TRANSPARENT = 0x00000020;
    const int WS_EX_NOACTIVATE = 0x08000000;
    const int ULW_ALPHA = 0x00000002;
    const byte AC_SRC_OVER = 0x00;
    const byte AC_SRC_ALPHA = 0x01;
    const uint SWP_NOACTIVATE = 0x0010;
    const uint SWP_SHOWWINDOW = 0x0040;
    const string ClassName = "EddieFlashPlayerSelectionOverlay";

    readonly IntPtr _parent;
    IntPtr _hwnd;
    bool _disposed;

    public SelectionOverlay(IntPtr parent)
    {
        _parent = parent;

        var wc = new WNDCLASS
        {
            LpfnWndProc = WndProcInstance,
            LpszClassName = ClassName,
        };

        // 重复注册时 RegisterClass 失败但无害；user32 无 "GetClass" 导出，
        // 不做已注册检查（此前误用 GetClass 导致 EntryPointNotFound 崩溃）
        RegisterClass(ref wc);

        _hwnd = CreateWindowEx(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE,
            ClassName, null, WS_CHILD, 0, 0, 1, 1, _parent, IntPtr.Zero,
            IntPtr.Zero, IntPtr.Zero);
    }

    public bool IsVisible => _hwnd != IntPtr.Zero && IsWindowVisible(_hwnd);

    /// <summary>在父窗口客户区坐标中显示选择矩形（任意拖动方向）。</summary>
    public void ShowRect(int x0, int y0, int x1, int y1)
    {
        if (_hwnd == IntPtr.Zero)
            return;

        int left = Math.Min(x0, x1);
        int top = Math.Min(y0, y1);
        int w = Math.Max(Math.Abs(x1 - x0) + 1, 2);
        int h = Math.Max(Math.Abs(y1 - y0) + 1, 2);

        // 定位并保持 Z 序在最上层
        SetWindowPos(_hwnd, IntPtr.Zero, left, top, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);

        // 绘制：低透明度填充 + 细边框（逐像素 Alpha）
        using var bitmap = new Drawing.Bitmap(w, h, Imaging.PixelFormat.Format32bppArgb);

        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.Clear(Drawing.Color.Transparent);

            using var fill = new Drawing.SolidBrush(Drawing.Color.FromArgb(36, 255, 255, 255));
            graphics.FillRectangle(fill, 1, 1, w - 2, h - 2);

            using var pen = new Drawing.Pen(Drawing.Color.FromArgb(220, 90, 190, 255), 2);
            graphics.DrawRectangle(pen, 1, 1, w - 3, h - 3);
        }

        var bmi = new BITMAPINFO();
        bmi.BmiHeader.BiSize = Marshal.SizeOf<BITMAPINFOHEADER>();
        bmi.BmiHeader.BiWidth = w;
        bmi.BmiHeader.BiHeight = -h; // top-down
        bmi.BmiHeader.BiPlanes = 1;
        bmi.BmiHeader.BiBitCount = 32;

        IntPtr hdcScreen = GetDC(IntPtr.Zero);
        IntPtr hdcMem = CreateCompatibleDC(hdcScreen);
        IntPtr hbmp = bitmap.GetHbitmap();
        IntPtr bmpOld = SelectObject(hdcMem, hbmp);

        try
        {
            var dstPos = new POINT { X = left, Y = top };
            var srcPos = new POINT { X = 0, Y = 0 };
            var size = new SIZE { Cx = w, Cy = h };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AC_SRC_ALPHA,
            };

            UpdateLayeredWindow(_hwnd, hdcScreen, ref dstPos, ref size,
                hdcMem, ref srcPos, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            SelectObject(hdcMem, bmpOld);
            DeleteDC(hdcMem);
            ReleaseDC(IntPtr.Zero, hdcScreen);
            DeleteObject(hbmp);
        }
    }

    public void Hide()
    {
        if (_hwnd != IntPtr.Zero && IsWindowVisible(_hwnd))
            ShowWindow(_hwnd, 0 /*SW_HIDE*/);
    }

    // 覆盖层窗口过程：内容完全由 UpdateLayeredWindow 提供
    static IntPtr WndProcImpl(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        const uint WM_ERASEBKGND = 0x0014;
        const uint WM_PAINT = 0x000F;

        if (msg == WM_ERASEBKGND || msg == WM_PAINT)
            return 1;

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }

    #region P/Invoke

    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowEx(int dwExStyle, string lpClassName, string? lpWindowName,
        int dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent,
        IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern ushort RegisterClass(ref WNDCLASS lpWndClass);

    [DllImport("user32")]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst,
        ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend,
        int dwFlags);

    [DllImport("user32")]
    static extern IntPtr SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y,
        int cx, int cy, uint uFlags);

    [DllImport("user32")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32")]
    static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32")]
    static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32")]
    static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32")]
    static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32")]
    static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);

    [DllImport("gdi32")]
    static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32")]
    static extern IntPtr SelectObject(IntPtr hdc, IntPtr bmp);

    [DllImport("gdi32")]
    static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32")]
    static extern bool DeleteObject(IntPtr bmp);

    #endregion
}
