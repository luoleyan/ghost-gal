using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GhostGal.Core.Theming;
using DrawingColor = System.Drawing.Color;
using DrawingPen = System.Drawing.Pen;
using DrawingBrush = System.Drawing.SolidBrush;
using DrawingLinearBrush = System.Drawing.Drawing2D.LinearGradientBrush;
using DrawingMatrix = System.Drawing.Drawing2D.Matrix;

namespace GhostGal.App.Theming;

/// <summary>
/// Provides the frozen WPF Window icon (loaded from embedded multi-size ghostgal.ico)
/// and crisp supersampled state-aware System Tray icons without leaking GDI HICON handles.
/// </summary>
public static class AppIconFactory
{
    private static readonly Uri PackIconUri = new("pack://application:,,,/GhostGal.App;component/Assets/ghostgal.ico", UriKind.Absolute);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    /// <summary>
    /// Creates a Dispatcher-local BitmapFrame for the calling Window's UI thread.
    /// Avoids sharing a BitmapFrame across STA threads because WPF's internal IconHelper
    /// accesses the underlying IconBitmapDecoder which has Dispatcher thread affinity.
    /// </summary>
    public static ImageSource? GetWpfWindowIcon()
    {
        try
        {
            return BitmapFrame.Create(PackIconUri, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
        catch
        {
            return null;
        }
    }

    public static Dictionary<TrayVisualState, Icon> CreateTrayIconSet(int sizePx = 32)
    {
        var map = new Dictionary<TrayVisualState, Icon>(4);
        foreach (var state in Enum.GetValues<TrayVisualState>())
        {
            map[state] = RenderStateIcon(state, sizePx);
        }
        return map;
    }

    public static Icon RenderStateIcon(TrayVisualState state, int sizePx = 32)
    {
        using var bmp = RenderBitmap(sizePx, state);
        nint hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static Bitmap RenderBitmap(int targetSize, TrayVisualState state)
    {
        bool compact = targetSize <= 24;
        int ss = Math.Max(targetSize * 4, 128);
        using var hi = new Bitmap(ss, ss, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(hi))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(DrawingColor.Transparent);

            float s = ss / 512f;
            float pad = compact ? 16f : 24f;
            float tileW = 512f - (pad * 2f);
            float tileR = compact ? 124f : 112f;

            using var tilePath = CreateRoundedRect(pad * s, pad * s, tileW * s, tileW * s, tileR * s);
            DrawingColor bgStart = state == TrayVisualState.BossHidden ? DrawingColor.FromArgb(245, 22, 28, 42) : DrawingColor.FromArgb(255, 9, 17, 36);
            DrawingColor bgEnd = state == TrayVisualState.BossHidden ? DrawingColor.FromArgb(245, 34, 42, 60) : DrawingColor.FromArgb(255, 24, 18, 54);

            using (var bg = new DrawingLinearBrush(new PointF(pad * s, pad * s), new PointF((512f - pad) * s, (512f - pad) * s), bgStart, bgEnd))
            {
                g.FillPath(bg, tilePath);
            }

            var prevClip = g.Clip;
            g.SetClip(tilePath, CombineMode.Intersect);

            if (state != TrayVisualState.BossHidden)
            {
                var glowA = state == TrayVisualState.Disguise ? DrawingColor.FromArgb(84, 45, 212, 191) : DrawingColor.FromArgb(90, 56, 189, 248);
                var glowB = state == TrayVisualState.Disguise ? DrawingColor.FromArgb(78, 99, 102, 241) : DrawingColor.FromArgb(86, 168, 85, 247);
                DrawSoftGlow(g, 92f * s, 72f * s, 390f * s, glowA);
                DrawSoftGlow(g, 430f * s, 440f * s, 390f * s, glowB);
            }

            if (!compact)
            {
                using var backPath = CreateRoundedRect(80f * s, 86f * s, 230f * s, 184f * s, 34f * s);
                using var backBrush = new DrawingLinearBrush(new PointF(80f * s, 86f * s), new PointF(310f * s, 270f * s),
                    DrawingColor.FromArgb(120, 51, 65, 85), DrawingColor.FromArgb(108, 30, 27, 75));
                using var backPen = new DrawingPen(DrawingColor.FromArgb(118, 147, 197, 253), 3f * s);
                g.FillPath(backBrush, backPath);
                g.DrawPath(backPen, backPath);
            }

            using (var shadow = CreateGhostPath(s, compact))
            using (var m = new DrawingMatrix())
            using (var sb = new DrawingBrush(DrawingColor.FromArgb(105, 2, 6, 23)))
            {
                m.Translate(0f, 12f * s);
                shadow.Transform(m);
                g.FillPath(sb, shadow);
            }

            using (var ghost = CreateGhostPath(s, compact))
            {
                var cTop = state == TrayVisualState.BossHidden ? DrawingColor.FromArgb(228, 156, 163, 175)
                    : state == TrayVisualState.Disguise ? DrawingColor.FromArgb(248, 167, 243, 208)
                    : DrawingColor.FromArgb(250, 236, 250, 255);
                var cMid = state == TrayVisualState.BossHidden ? DrawingColor.FromArgb(220, 100, 116, 139)
                    : state == TrayVisualState.Disguise ? DrawingColor.FromArgb(242, 45, 212, 191)
                    : DrawingColor.FromArgb(244, 56, 189, 248);
                var cBot = state == TrayVisualState.BossHidden ? DrawingColor.FromArgb(212, 71, 85, 105)
                    : state == TrayVisualState.Disguise ? DrawingColor.FromArgb(244, 99, 102, 241)
                    : DrawingColor.FromArgb(246, 129, 140, 248);

                using var gb = new DrawingLinearBrush(new PointF(140f * s, 86f * s), new PointF(404f * s, 376f * s), cTop, cBot);
                gb.InterpolationColors = new ColorBlend
                {
                    Colors = [cTop, cMid, cBot],
                    Positions = [0f, 0.50f, 1f],
                };
                g.FillPath(gb, ghost);

                using var rim = new DrawingPen(DrawingColor.FromArgb(220, 232, 248, 255), (compact ? 9f : 4f) * s);
                g.DrawPath(rim, ghost);
            }

            using (var eyeB = new DrawingBrush(DrawingColor.FromArgb(255, 11, 19, 43)))
            using (var sparkW = new DrawingBrush(DrawingColor.FromArgb(250, 255, 255, 255)))
            {
                float exL = compact ? 184f : 226f;
                float exR = compact ? 284f : 308f;
                float ey = compact ? 176f : 186f;
                float ew = compact ? 44f : 26f;
                float eh = compact ? 72f : 44f;
                using var eL = CreateRoundedRect(exL * s, ey * s, ew * s, eh * s, (ew * 0.5f) * s);
                using var eR = CreateRoundedRect(exR * s, ey * s, ew * s, eh * s, (ew * 0.5f) * s);
                g.FillPath(eyeB, eL);
                g.FillPath(eyeB, eR);
                float sr = compact ? 18f : 12f;
                g.FillEllipse(sparkW, (exL + 4f) * s, (ey + 8f) * s, sr * s, sr * s);
                g.FillEllipse(sparkW, (exR + 4f) * s, (ey + 8f) * s, sr * s, sr * s);
            }

            // Floating Galgame ADV HUD bar
            using (var hud = CreateRoundedRect((compact ? 76f : 88f) * s, (compact ? 326f : 318f) * s, (compact ? 360f : 336f) * s, (compact ? 108f : 96f) * s, (compact ? 32f : 26f) * s))
            using (var hudBg = new DrawingBrush(DrawingColor.FromArgb(236, 11, 19, 43)))
            using (var hudPen = new DrawingPen(DrawingColor.FromArgb(215, 125, 211, 252), (compact ? 12f : 3.5f) * s))
            using (var bar = CreateRoundedRect((compact ? 118f : 114f) * s, (compact ? 364f : 358f) * s, (compact ? 210f : 216f) * s, (compact ? 30f : 14f) * s, (compact ? 15f : 7f) * s))
            using (var barB = new DrawingBrush(state == TrayVisualState.Disguise ? DrawingColor.FromArgb(255, 45, 212, 191) : DrawingColor.FromArgb(255, 56, 189, 248)))
            using (var dotB = new DrawingBrush(DrawingColor.FromArgb(255, 52, 211, 153)))
            {
                g.FillPath(hudBg, hud);
                g.DrawPath(hudPen, hud);
                g.FillPath(barB, bar);
                g.FillEllipse(dotB, (compact ? 356f : 362f) * s, (compact ? 360f : 354f) * s, (compact ? 38f : 22f) * s, (compact ? 38f : 22f) * s);
            }

            g.Clip = prevClip;

            using (var borderGrad = new DrawingLinearBrush(new PointF(pad * s, pad * s), new PointF((512f - pad) * s, (512f - pad) * s),
                DrawingColor.FromArgb(145, 224, 242, 254), DrawingColor.FromArgb(118, 192, 132, 252)))
            using (var borderPen = new DrawingPen(borderGrad, (compact ? 12f : 4.5f) * s))
            {
                g.DrawPath(borderPen, tilePath);
            }

            if (state == TrayVisualState.Attached)
            {
                float r = compact ? 96f * s : 72f * s;
                float cx = (512f - pad) * s - (r * 0.72f);
                float cy = (512f - pad) * s - (r * 0.72f);
                using var ring = new DrawingBrush(DrawingColor.FromArgb(255, 9, 17, 36));
                using var green = new DrawingBrush(DrawingColor.FromArgb(255, 16, 185, 129));
                g.FillEllipse(ring, cx - (r * 0.68f), cy - (r * 0.68f), r * 1.36f, r * 1.36f);
                g.FillEllipse(green, cx - (r * 0.50f), cy - (r * 0.50f), r, r);
            }
        }

        var dst = new Bitmap(targetSize, targetSize, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var dg = Graphics.FromImage(dst))
        {
            dg.SmoothingMode = SmoothingMode.AntiAlias;
            dg.InterpolationMode = InterpolationMode.HighQualityBicubic;
            dg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            dg.CompositingQuality = CompositingQuality.HighQuality;
            dg.DrawImage(hi, new Rectangle(0, 0, targetSize, targetSize));
        }
        return dst;
    }

    private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
    {
        float d = Math.Min(r * 2f, Math.Min(w, h));
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath CreateGhostPath(float s, bool compact)
    {
        float left = compact ? 116f : 160f;
        float right = compact ? 396f : 400f;
        float top = compact ? 80f : 98f;
        float midY = compact ? 216f : 228f;
        float botY = compact ? 344f : 340f;
        float cx = (left + right) * 0.5f;
        float w = right - left;

        var p = new GraphicsPath();
        p.AddBezier(left * s, midY * s, left * s, (top + ((midY - top) * 0.34f)) * s, (cx - (w * 0.30f)) * s, top * s, cx * s, top * s);
        p.AddBezier(cx * s, top * s, (cx + (w * 0.30f)) * s, top * s, right * s, (top + ((midY - top) * 0.34f)) * s, right * s, midY * s);
        p.AddLine(right * s, midY * s, right * s, botY * s);

        float waveDepth = compact ? 26f : 22f;
        float seg = w / 3f;
        p.AddBezier(right * s, botY * s, right * s, (botY + waveDepth) * s, (right - (seg * 0.65f)) * s, (botY + waveDepth) * s, (right - seg) * s, (botY + 3f) * s);
        p.AddBezier((right - seg) * s, (botY + 3f) * s, (right - (seg * 1.25f)) * s, (botY + waveDepth) * s, (right - (seg * 1.75f)) * s, (botY + waveDepth) * s, (right - (seg * 2f)) * s, (botY + 3f) * s);
        p.AddBezier((right - (seg * 2f)) * s, (botY + 3f) * s, (left + (seg * 0.65f)) * s, (botY + waveDepth) * s, left * s, (botY + waveDepth) * s, left * s, botY * s);
        p.CloseFigure();
        return p;
    }

    private static void DrawSoftGlow(Graphics g, float cx, float cy, float radius, DrawingColor centerColor)
    {
        using var gp = new GraphicsPath();
        gp.AddEllipse(cx - radius, cy - radius, radius * 2f, radius * 2f);
        using var pgb = new PathGradientBrush(gp);
        var mid = DrawingColor.FromArgb((int)(centerColor.A * 0.32f), centerColor.R, centerColor.G, centerColor.B);
        var outer = DrawingColor.FromArgb(0, centerColor.R, centerColor.G, centerColor.B);
        pgb.InterpolationColors = new ColorBlend
        {
            Colors = [outer, outer, mid, centerColor],
            Positions = [0f, 0.25f, 0.62f, 1f],
        };
        g.FillPath(pgb, gp);
    }
}
