using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace SweepX.Core;

public sealed record ThemePreset(string Name, string Primary, string Secondary);

public sealed class ThemeSettings
{
    public string Primary { get; set; } = "#00F0FF";
    public string Secondary { get; set; } = "#FF2BD6";
    public bool FrameOn { get; set; } = true;
    public double FrameThickness { get; set; } = 1.5;
    public double Glow { get; set; } = 18;   // 0 = no glow
}

/// <summary>Swaps the app-wide accent resources at runtime (all XAML uses DynamicResource for them).</summary>
public static class Theme
{
    public static readonly ThemePreset[] Presets =
    {
        new("نيون كلاسيك", "#00F0FF", "#FF2BD6"),
        new("أخضر ماتريكس", "#39FF14", "#00FFC8"),
        new("برتقالي ناري", "#FF8A00", "#FF2D55"),
        new("أحمر", "#FF1744", "#FF6E40"),
        new("أزرق ملكي", "#2979FF", "#7C4DFF"),
        new("ذهبي", "#FFD54F", "#FF9100"),
        new("بنفسجي", "#B388FF", "#FF4081"),
        new("ثلجي", "#E0F7FF", "#80D8FF"),
    };

    public static bool TryParse(string hex, out Color c)
    {
        c = default;
        try
        {
            if (string.IsNullOrWhiteSpace(hex)) return false;
            string h = hex.Trim();
            if (!h.StartsWith("#")) h = "#" + h;
            if (h.Length != 7) return false;
            c = (Color)ColorConverter.ConvertFromString(h);
            return true;
        }
        catch { return false; }
    }

    private static Color Mix(Color a, Color b) =>
        Color.FromRgb((byte)((a.R + b.R) / 2), (byte)((a.G + b.G) / 2), (byte)((a.B + b.B) / 2));

    private static Color Alpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    private static DropShadowEffect Glow(Color c, double blur, double opacity)
    {
        var e = new DropShadowEffect { Color = c, BlurRadius = blur, ShadowDepth = 0, Opacity = blur <= 0 ? 0 : opacity };
        e.Freeze();
        return e;
    }

    private static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static void Apply(ThemeSettings t)
    {
        var res = Application.Current?.Resources;
        if (res == null) return;
        if (!TryParse(t.Primary, out var p)) p = (Color)ColorConverter.ConvertFromString("#00F0FF");
        if (!TryParse(t.Secondary, out var s)) s = (Color)ColorConverter.ConvertFromString("#FF2BD6");
        var mid = Mix(p, s);
        double glow = Math.Clamp(t.Glow, 0, 40);

        res["CyanColor"] = p;
        res["MagentaColor"] = s;
        res["PurpleColor"] = mid;
        res["Cyan"] = Brush(p);
        res["Magenta"] = Brush(s);
        res["Purple"] = Brush(mid);
        res["CyanTint"] = Brush(Alpha(p, 0x14));
        res["CyanTint2"] = Brush(Alpha(p, 0x1F));
        res["CyanTint3"] = Brush(Alpha(p, 0x33));
        res["MagentaTint"] = Brush(Alpha(s, 0x14));
        res["MagentaTint3"] = Brush(Alpha(s, 0x33));

        var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        grad.GradientStops.Add(new GradientStop(p, 0));
        grad.GradientStops.Add(new GradientStop(mid, 0.55));
        grad.GradientStops.Add(new GradientStop(s, 1));
        grad.Freeze();
        res["NeonGradient"] = grad;

        res["GlowCyan"] = Glow(p, glow, 0.85);
        res["GlowMagenta"] = Glow(s, glow, 0.85);
        res["GlowSoft"] = Glow(mid, glow * 1.3, 0.35);
        res["GlowFrame"] = Glow(mid, glow * 0.9, 0.9);
        res["FrameThickness"] = new Thickness(t.FrameOn ? Math.Clamp(t.FrameThickness, 0.5, 5) : 0);
    }
}
