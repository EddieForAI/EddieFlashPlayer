using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace MpvNet.Windows;

// 使用逻辑坐标绘制，窗口按所在显示器的 DPI 缩放。
internal sealed class EngineWindow : Form
{
    internal static readonly bool Chinese = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";
    internal static string Localize(string zh, string en) => Chinese ? zh : en;
    readonly Button cancelButton;
    int progress;
    internal bool Accelerated { get; private set; } = CultureInfo.CurrentUICulture.Name == "zh-CN";
    internal event Action? SourceChanged;
    public bool Busy { get; set; } = true;

    public EngineWindow()
    {
        Text = "EddieFlashPlayer";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(19, 22, 28);
        ForeColor = Color.White;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(608, 432);
        cancelButton = new Button
        {
            Text = Localize("取消", "Cancel"), FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(40, 46, 57), ForeColor = Color.WhiteSmoke,
            Cursor = Cursors.Hand, TabIndex = 1
        };
        cancelButton.FlatAppearance.BorderSize = 0;
        cancelButton.Click += (_, _) => Close();
        CancelButton = cancelButton;
        Controls.Add(cancelButton);
        var source = new LinkLabel
        {
            Text = Localize("mpv.net 官方发布页  ↗", "mpv.net on GitHub  ↗"),
            LinkBehavior = LinkBehavior.HoverUnderline, LinkColor = Color.FromArgb(107, 192, 255),
            ActiveLinkColor = Color.White, TextAlign = ContentAlignment.MiddleLeft, TabIndex = 0
        };
        source.LinkClicked += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://github.com/mpvnet-player/mpv.net/releases/tag/v7.1.2.0")
                    { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text); }
        };
        Controls.Add(source);

        Button Choice(string text)
        {
            var b = new Button { Text = text, Cursor = Cursors.Hand, FlatStyle = FlatStyle.Flat,
                ForeColor = Color.WhiteSmoke, UseVisualStyleBackColor = false };
            Controls.Add(b);
            return b;
        }
        var fast = Choice(Localize("第三方加速  ·  gh-proxy.com", "Third-party  ·  gh-proxy.com"));
        var direct = Choice(Localize("GitHub 官方直连", "GitHub direct"));
        void Highlight(Button b, bool active)
        {
            b.BackColor = active ? Color.FromArgb(23,55,85) : Color.FromArgb(32,37,46);
            b.FlatAppearance.BorderColor = active ? Color.FromArgb(55,166,255) : Color.FromArgb(53,61,74);
        }
        void SelectSource(bool value)
        {
            Highlight(fast, value);
            Highlight(direct, !value);
            if (value == Accelerated) return;
            Accelerated = value;
            Report(0);
            SourceChanged?.Invoke();
        }
        fast.Click += (_, _) => SelectSource(true);
        direct.Click += (_, _) => SelectSource(false);
        SelectSource(Accelerated);

        void Arrange()
        {
            float scale = DeviceDpi / 96f;
            int Px(int value) => (int)Math.Round(scale * value);
            ClientSize = new Size(Px(608), Px(432));
            fast.SetBounds(Px(40), Px(187), Px(257), Px(40));
            direct.SetBounds(Px(311), Px(187), Px(257), Px(40));
            cancelButton.SetBounds(Px(476), Px(365), Px(92), Px(36));
            source.SetBounds(Px(38), Px(365), Px(260), Px(36));
        }
        HandleCreated += (_, _) =>
        {
            Arrange();
            WinForms.MainForm.ApplyCaption(Handle, true);
        };
        DpiChanged += (_, _) => BeginInvoke(Arrange);
        Shown += (_, _) => { Arrange(); CenterToScreen(); };
    }

    public void Report(int value)
    {
        if (!Busy || IsDisposed) return;
        progress = value;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.ScaleTransform(ClientSize.Width / 608f, ClientSize.Height / 372f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        var muted = Color.FromArgb(166, 178, 196);
        var bright = Color.FromArgb(242, 246, 253);
        using var face = new Font(Chinese ? "Microsoft YaHei UI" : "Segoe UI", 14, GraphicsUnit.Pixel);
        using var heading = new Font(face.FontFamily, 24, FontStyle.Bold, GraphicsUnit.Pixel);
        using var bold = new Font(face.FontFamily, 15, FontStyle.Bold, GraphicsUnit.Pixel);
        using var small = new Font(face.FontFamily, 13, GraphicsUnit.Pixel);
        void Draw(string text, Font font, Color color, float x, float y, bool right = false)
        {
            using var brush = new SolidBrush(color);
            using var fmt = new StringFormat { Alignment = right ? StringAlignment.Far : StringAlignment.Near };
            g.DrawString(text, font, brush, x, y, fmt);
        }

        var state = g.Save();
        g.TranslateTransform(34, 32);
        g.ScaleTransform(0.25f, 0.25f);
        using var mark = new GraphicsPath();
        mark.AddBezier(17,38,17,16,36,6,55,16);
        mark.AddLine(55,16,227,111);
        mark.AddBezier(227,111,244,120,244,136,227,145);
        mark.AddLine(227,145,55,240);
        mark.AddBezier(55,240,36,250,17,240,17,218);
        mark.CloseFigure();
        using var blue = new LinearGradientBrush(new Point(125,16), new Point(43,240),
            Color.FromArgb(0, 192, 255), Color.FromArgb(17, 45, 240));
        g.FillPath(blue, mark);
        g.FillPolygon(Brushes.White, new Point[] { new(153,70), new(68,143), new(110,143),
            new(38,226), new(170,122), new(128,122), new(161,75) });
        g.Restore(state);

        Draw("EddieFlashPlayer", small, muted, 111, 33);
        Draw(Localize("首次启动，正在准备播放引擎", "Setting up the playback engine"), heading, bright, 109, 53);
        Draw(Localize("为遵守开源分发要求，首次启动需获取 mpv.net 官方引擎包。",
            "For licensing compliance, setup fetches the official mpv.net package."), face, muted, 38, 116);
        Draw(Localize("请选择下载源，切换后将重新下载。校验通过后即可离线播放。",
            "Switching sources restarts the download. Playback then works offline."), face, muted, 38, 142);
        Draw(progress == 100 ? Localize("正在校验 SHA-256", "Verifying SHA-256") :
            progress == 0 ? Localize("正在连接下载源", "Connecting to source") :
            Localize("正在下载播放引擎", "Downloading playback engine"), bold, bright, 38, 256);
        Draw($"{progress}%", bold, Color.FromArgb(93, 189, 255), 570, 256, true);
        using var track = new Pen(Color.FromArgb(51, 61, 76), 7) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(track, 43, 296, 565, 296);
        if (progress > 0)
        {
            using var fill = new LinearGradientBrush(new Point(40,0), new Point(568,0),
                Color.FromArgb(40, 103, 255), Color.FromArgb(37, 208, 255));
            using var pen = new Pen(fill, 7) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, 43, 296, 43 + 522f * progress / 100, 296);
        }
        Draw("mpv.net  7.1.2.0   ·   Windows x64", small, muted, 38, 312);
        Draw("109 MiB", small, muted, 570, 312, true);
    }
}
