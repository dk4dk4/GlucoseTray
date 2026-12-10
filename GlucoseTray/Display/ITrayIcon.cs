using GlucoseTray.Enums;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace GlucoseTray.Display;

public interface ITrayIcon
{
    void ClearMenu();
    void AddAutoRunMenu(bool isAlreadyOn, EventHandler toggleCallback);
    void AddSettingsMenu();
    void AddExitMenu();
    void RefreshIcon(GlucoseDisplay display);
    void ShowNotification(string alertText);
    void Dispose();
}

public class NotificationIcon : ITrayIcon
{
    private readonly NotifyIcon _trayIcon;
    private GlucoseDisplay? _latestGlucose;
    private const string BalloonTipTitle = "Glucose Reading";

    public NotificationIcon()
    {
        _trayIcon = new NotifyIcon
        {
            ContextMenuStrip = new ContextMenuStrip(new Container()),
            Visible = true,
        };
        _trayIcon.DoubleClick += ShowBalloon;
    }

    public void ShowNotification(string alertText) => _trayIcon.ShowBalloonTip(2000, "Glucose Alert", alertText, ToolTipIcon.Warning);
    private void ShowBalloon(object? sender, EventArgs e) => _trayIcon?.ShowBalloonTip(2000, BalloonTipTitle, _latestGlucose?.GetDisplayMessage(DateTime.UtcNow) ?? "error", ToolTipIcon.Info);

    public void ClearMenu() => _trayIcon?.ContextMenuStrip?.Items.Clear();
    public void AddAutoRunMenu(bool isAlreadyOn, EventHandler toggleCallback) => _trayIcon?.ContextMenuStrip?.Items.Add(new ToolStripMenuItem(isAlreadyOn ? "Disable auto-start" : "Run on startup", null, toggleCallback));
    public void AddSettingsMenu() => _trayIcon?.ContextMenuStrip?.Items.Add(new ToolStripMenuItem("Settings", null, Settings));
    public void AddExitMenu() => _trayIcon?.ContextMenuStrip?.Items.Add(new ToolStripMenuItem("Exit", null, Exit));

    private void Settings(object? sender, EventArgs e)
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = Path.GetDirectoryName(AppContext.BaseDirectory) + "\\appsettings.json",
            UseShellExecute = true,
        };
        Process.Start(startInfo);
    }

    public void Dispose() => _trayIcon.Dispose();

    private void Exit(object? sender, EventArgs e)
    {
        Dispose();
        Application.ExitThread();
        Application.Exit();
    }

    public void RefreshIcon(GlucoseDisplay display)
    {
        _latestGlucose = display;
        CreateTextIcon(display);
        _trayIcon.Text = GetTooltipText(display);
    }

    private static string GetTooltipText(GlucoseDisplay display)
    {
        var text = ShowsTrendArrow(display) ? $"{display.DisplayValue} {display.Trend.GetTrendArrow()}" : display.DisplayValue;
        return text.Length > 127 ? text[..127] : text; // NotifyIcon.Text limit
    }

    private void CreateTextIcon(GlucoseDisplay display)
    {
        using var bitmapText = RenderIconBitmap(display);
        var hIcon = bitmapText.GetHicon();
        var myIcon = Icon.FromHandle(hIcon);
        _trayIcon.Icon = myIcon;

        DestroyMyIcon(myIcon.Handle);
        myIcon.Dispose();
    }

    private static bool ShowsTrendArrow(GlucoseDisplay display) => !display.IsStale && display.Trend != Trend.Unknown;

    // Flat is the default state, so the icon omits it to give the digits the full width (the tooltip still shows it).
    private static bool ShowsTrendArrowOnIcon(GlucoseDisplay display) => ShowsTrendArrow(display) && display.Trend != Trend.Flat;

    public static Bitmap RenderIconBitmap(GlucoseDisplay display)
    {
        const float bitmapSize = 64f;
        const float targetFontSize = 54f;
        const float margin = 2f;
        const float arrowColumnWidth = 11f;

        var showArrow = ShowsTrendArrowOnIcon(display);
        var textAreaWidth = showArrow ? bitmapSize - arrowColumnWidth : bitmapSize;

        var bitmapText = new Bitmap((int)bitmapSize, (int)bitmapSize);
        using var g = Graphics.FromImage(bitmapText);
        g.Clear(Color.Transparent);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var fontStyle = display.IsStale ? FontStyle.Strikeout : FontStyle.Regular;
        var format = StringFormat.GenericTypographic;
        using var font = new Font("Roboto", targetFontSize, fontStyle, GraphicsUnit.Pixel);
        var measured = g.MeasureString(display.DisplayValue, font, int.MaxValue, format);

        // If text is too wide, compress it horizontally only — preserving height for readability
        var scaleX = measured.Width > textAreaWidth - margin
            ? (textAreaWidth - margin) / measured.Width
            : 1f;

        var state = g.Save();
        if (scaleX < 1f)
            g.ScaleTransform(scaleX, 1f);

        var x = (textAreaWidth / scaleX - measured.Width) / 2f;
        var y = Math.Max(0f, (bitmapSize - measured.Height) / 2f);

        var mainColor = Convert(display.Color);
        DrawWithOutline(g, display.DisplayValue, font, format, mainColor, x, y);
        g.Restore(state);

        if (showArrow)
            DrawTrendArrow(g, display.Trend, mainColor, new RectangleF(textAreaWidth, 10f, arrowColumnWidth - 1f, bitmapSize - 20f));

        return bitmapText;
    }

    /// <summary>
    /// Draws the trend as a vector arrow (font arrow glyphs are unreliable and too thin at tray size).
    /// Angle shows direction; Double/Triple trends get 2/3 stacked arrowheads.
    /// </summary>
    private static void DrawTrendArrow(Graphics g, Trend trend, Color mainColor, RectangleF area)
    {
        var (angleDegrees, heads) = trend switch
        {
            Trend.TripleUp => (-90f, 3),
            Trend.DoubleUp => (-90f, 2),
            Trend.SingleUp => (-90f, 1),
            Trend.FortyFiveUp => (-45f, 1),
            Trend.Flat => (0f, 1),
            Trend.FortFiveDown => (45f, 1),
            Trend.SingleDown => (90f, 1),
            Trend.DoubleDown => (90f, 2),
            Trend.TripleDown => (90f, 3),
            _ => (0f, 0),
        };
        if (heads == 0)
            return;

        const float strokeWidth = 4f;
        const float headSize = 6f;
        const float headSpacing = 7f;

        var angle = angleDegrees * MathF.PI / 180f;
        var dx = MathF.Cos(angle);
        var dy = MathF.Sin(angle);

        // Longest arrow that fits inside the area at this angle, less room for the stroke
        var maxByWidth = Math.Abs(dx) > 0.001f ? (area.Width - strokeWidth) / Math.Abs(dx) : float.MaxValue;
        var maxByHeight = Math.Abs(dy) > 0.001f ? (area.Height - strokeWidth) / Math.Abs(dy) : float.MaxValue;
        var length = Math.Min(maxByWidth, maxByHeight);

        var cx = area.X + area.Width / 2f;
        var cy = area.Y + area.Height / 2f;
        var tail = new PointF(cx - dx * length / 2f, cy - dy * length / 2f);
        var tip = new PointF(cx + dx * length / 2f, cy + dy * length / 2f);

        // Arrowhead wings point back from the tip at ±40° off the shaft
        const float wingAngle = 40f * MathF.PI / 180f;
        var back = angle + MathF.PI;
        var wingA = new PointF(MathF.Cos(back - wingAngle) * headSize, MathF.Sin(back - wingAngle) * headSize);
        var wingB = new PointF(MathF.Cos(back + wingAngle) * headSize, MathF.Sin(back + wingAngle) * headSize);

        using var path = new GraphicsPath();
        path.AddLine(tail, tip);
        for (var i = 0; i < heads; i++)
        {
            var headTip = new PointF(tip.X - dx * headSpacing * i, tip.Y - dy * headSpacing * i);
            path.StartFigure();
            path.AddLines([
                new PointF(headTip.X + wingA.X, headTip.Y + wingA.Y),
                headTip,
                new PointF(headTip.X + wingB.X, headTip.Y + wingB.Y),
            ]);
        }

        var outlineColor = IsPerceivedLight(mainColor) ? Color.FromArgb(200, 0, 0, 0) : Color.FromArgb(200, 255, 255, 255);
        using var outlinePen = new Pen(outlineColor, strokeWidth + 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var mainPen = new Pen(mainColor, strokeWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawPath(outlinePen, path);
        g.DrawPath(mainPen, path);
    }

    private static void DrawWithOutline(Graphics g, string text, Font font, StringFormat format, Color mainColor, float x, float y)
    {
        // Outline color is the perceptual opposite of the text color for maximum contrast
        var outlineColor = IsPerceivedLight(mainColor) ? Color.FromArgb(200, 0, 0, 0) : Color.FromArgb(200, 255, 255, 255);
        using var outlineBrush = new SolidBrush(outlineColor);
        using var mainBrush = new SolidBrush(mainColor);

        // 1px outline at each diagonal to surround the glyph
        g.DrawString(text, font, outlineBrush, x - 1, y - 1, format);
        g.DrawString(text, font, outlineBrush, x + 1, y - 1, format);
        g.DrawString(text, font, outlineBrush, x - 1, y + 1, format);
        g.DrawString(text, font, outlineBrush, x + 1, y + 1, format);

        g.DrawString(text, font, mainBrush, x, y, format);
    }

    private static bool IsPerceivedLight(Color c) =>
        (c.R * 299 + c.G * 587 + c.B * 114) / 1000 >= 128;


    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool DestroyIcon(nint handle);

    private static void DestroyMyIcon(nint handle) => DestroyIcon(handle);

    private static Color Convert(IconTextColor color) => color switch
    {
        IconTextColor.White => Color.White,
        IconTextColor.Black => Color.Black,
        IconTextColor.Yellow => Color.Yellow,
        IconTextColor.Gold => Color.DarkGoldenrod,
        IconTextColor.Red => Color.OrangeRed,
        IconTextColor.Green => Color.FromArgb(52, 199, 89),     // #34C759 iOS green — bright on dark taskbar
        IconTextColor.DarkGreen => Color.FromArgb(40, 167, 69), // #28A745 — readable on light taskbar
        _ => Color.Black,
    };
}
