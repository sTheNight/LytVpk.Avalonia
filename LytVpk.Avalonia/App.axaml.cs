using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent2;
using Avalonia.Threading;
using LytVpk.Avalonia.Services;
using LytVpk.Avalonia.Views;

namespace LytVpk.Avalonia;

public sealed partial class App : Application {
    private static readonly Color DefaultAccent = Color.Parse("#0078D4");
    private static readonly Color DefaultLightTint = Color.Parse("#E7F1FA");
    private static readonly Color DefaultLightAccentText = Color.Parse("#005CA2");
    private static readonly Color DefaultDarkTint = Color.Parse("#23384A");
    private static readonly Color DefaultDarkAccentText = Color.Parse("#9CD3FF");
    private static readonly Color LightCardColor = Color.Parse("#FFFFFF");
    private static readonly Color DarkSurfaceColor = Color.Parse("#23272B");
    private static readonly Color DarkCardColor = Color.Parse("#2C3136");

    private bool _useSystemAccent = true;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted() {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
            var state = new StateStore();
            ApplyTheme(state.Settings.Theme);
            if (PlatformSettings is { } platformSettings)
                platformSettings.ColorValuesChanged += OnPlatformColorValuesChanged;
            ApplySystemAccent(state.Settings.UseSystemAccentColor != false);
            var window = new MainWindow();
            window.InitializeWorkspace(state, desktop.Args ?? []);
            desktop.MainWindow = window;
#if DEBUG
            this.AttachDevTools();
#endif
        }
        base.OnFrameworkInitializationCompleted();
    }

    internal static void ApplyTheme(AppTheme theme) {
        if (Current is { } app) {
            app.RequestedThemeVariant = theme switch {
                LightTheme => ThemeVariant.Light,
                DarkTheme => ThemeVariant.Dark,
                SystemTheme => ThemeVariant.Default
            };
        }
    }

    internal static void ApplySystemAccent(bool enabled) {
        if (Current is App app) {
            app._useSystemAccent = enabled;
            app.UpdateAccentColors(app.PlatformSettings?.GetColorValues());
        }
    }

    private void OnPlatformColorValuesChanged(object? sender, PlatformColorValues colors) {
        if (!_useSystemAccent)
            return;
        if (Dispatcher.UIThread.CheckAccess())
            UpdateAccentColors(colors);
        else
            Dispatcher.UIThread.Post(() => UpdateAccentColors(colors));
    }

    private void UpdateAccentColors(PlatformColorValues? colors) {
        var systemAccent = colors?.AccentColor1 is { A: > 0 } accent ? accent : (Color?)null;
        var useSystem = _useSystemAccent && systemAccent.HasValue;
        var activeAccent = useSystem ? systemAccent!.Value : DefaultAccent;

        if (Styles.OfType<Fluent2Theme>().FirstOrDefault() is { } fluent) {
            SetPaletteAccent(fluent, ThemeVariant.Light, activeAccent);
            SetPaletteAccent(fluent, ThemeVariant.Dark, activeAccent);
        }

        var lightTint = useSystem ? Blend(activeAccent, LightCardColor, 0.12) : DefaultLightTint;
        var lightText = useSystem ? DeriveLightAccentText(activeAccent) : DefaultLightAccentText;
        var darkTint = useSystem ? Blend(activeAccent, DarkSurfaceColor, 0.20) : DefaultDarkTint;
        var darkText = useSystem ? DeriveDarkAccentText(activeAccent) : DefaultDarkAccentText;

        UpdateThemeAccentBrushes(ThemeVariant.Light, lightTint, lightText);
        UpdateThemeAccentBrushes(ThemeVariant.Dark, darkTint, darkText);
    }

    private static void SetPaletteAccent(Fluent2Theme fluent, ThemeVariant variant, Color accent) {
        if (fluent.Palettes.TryGetValue(variant, out var palette))
            palette.Accent = accent;
        else
            fluent.Palettes[variant] = new ColorPaletteResources { Accent = accent };
    }

    private void UpdateThemeAccentBrushes(ThemeVariant variant, Color tint, Color accentText) {
        if (Resources.ThemeDictionaries.TryGetValue(variant, out var provider) && provider is ResourceDictionary dict) {
            dict["TintBrush"] = new SolidColorBrush(tint);
            dict["AccentTextBrush"] = new SolidColorBrush(accentText);
        }
    }

    private static Color Blend(Color foreground, Color background, double alpha) {
        var inv = 1.0 - alpha;
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(foreground.R * alpha + background.R * inv), 0, 255),
            (byte)Math.Clamp(Math.Round(foreground.G * alpha + background.G * inv), 0, 255),
            (byte)Math.Clamp(Math.Round(foreground.B * alpha + background.B * inv), 0, 255));
    }

    private static Color DeriveLightAccentText(Color accent) {
        var (h, s, l) = RgbToHsl(accent);
        l = Math.Min(l, 0.40);
        var candidate = HslToRgb(h, s, l);
        while (ContrastRatio(candidate, LightCardColor) < 4.8 && l > 0.14) {
            l = Math.Max(0.14, l - 0.02);
            candidate = HslToRgb(h, s, l);
        }
        return candidate;
    }

    private static Color DeriveDarkAccentText(Color accent) {
        var (h, s, l) = RgbToHsl(accent);
        l = Math.Max(l, 0.70);
        var candidate = HslToRgb(h, s, l);
        while (ContrastRatio(candidate, DarkCardColor) < 6.0 && l < 0.88) {
            l = Math.Min(0.88, l + 0.02);
            candidate = HslToRgb(h, s, l);
        }
        return candidate;
    }

    private static double ContrastRatio(Color a, Color b) {
        var l1 = RelativeLuminance(a);
        var l2 = RelativeLuminance(b);
        return l1 >= l2 ? (l1 + 0.05) / (l2 + 0.05) : (l2 + 0.05) / (l1 + 0.05);
    }

    private static double RelativeLuminance(Color c) {
        static double Linearize(byte channel) {
            var v = channel / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linearize(c.R) + 0.7152 * Linearize(c.G) + 0.0722 * Linearize(c.B);
    }

    private static (double H, double S, double L) RgbToHsl(Color c) {
        var r = c.R / 255.0;
        var g = c.G / 255.0;
        var b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2.0;
        if (Math.Abs(max - min) < 1e-6)
            return (0, 0, l);

        var d = max - min;
        var s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        double h;
        if (max == r)
            h = (g - b) / d + (g < b ? 6 : 0);
        else if (max == g)
            h = (b - r) / d + 2;
        else
            h = (r - g) / d + 4;
        return (h / 6.0, s, l);
    }

    private static Color HslToRgb(double h, double s, double l) {
        if (s <= 1e-6) {
            var gray = (byte)Math.Clamp(Math.Round(l * 255.0), 0, 255);
            return Color.FromRgb(gray, gray, gray);
        }

        static double HueToRgb(double p, double q, double t) {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
            return p;
        }

        var q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        var p = 2.0 * l - q;
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h + 1.0 / 3.0) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h - 1.0 / 3.0) * 255.0), 0, 255));
    }
}