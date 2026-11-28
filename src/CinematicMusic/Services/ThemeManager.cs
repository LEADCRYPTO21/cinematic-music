using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using CinematicMusic.Core.Imaging;
using CinematicMusic.Core.Settings;

namespace CinematicMusic.Services;

/// <summary>
/// Owns the shared, animatable lighting resources (brushes, glow effect) used by every window,
/// and drives the per-frame glow level (pulse + audio reactivity). Because all windows share the
/// same brush instances, a color change animates in perfect sync across monitors.
/// </summary>
public sealed class ThemeManager
{
    public static ThemeManager Instance { get; } = new();

    private static readonly Duration ColorTransition = new(TimeSpan.FromMilliseconds(1600));
    private readonly RotateTransform _edgeRotation = new(0, 0.5, 0.5);
    private readonly GradientStop _edge0, _edge1, _edge2, _edge3;
    private readonly GradientStop _glow0, _glow1, _glow2_0, _glow2_1;
    private readonly GradientStop _h0, _h1;
    private AppSettings _settings = new();
    private (Rgb, Rgb)? _artPalette;
    private bool _active;
    private DateTime _start = DateTime.UtcNow;
    private double _smoothedAudio;

    private ThemeManager()
    {
        var (p, s) = PaletteExtractor.Fallback;
        Accent = ToColor(p);
        Accent2 = ToColor(s);

        AccentBrush = new SolidColorBrush(Accent);
        Accent2Brush = new SolidColorBrush(Accent2);

        _edge0 = new GradientStop(Accent2, 0);
        _edge1 = new GradientStop(Accent, 0.22);
        _edge2 = new GradientStop(Accent, 0.78);
        _edge3 = new GradientStop(Accent2, 1);
        EdgeBrush = new LinearGradientBrush(new GradientStopCollection { _edge0, _edge1, _edge2, _edge3 }, new Point(0, 0), new Point(1, 1))
        {
            RelativeTransform = _edgeRotation,
        };

        _h0 = new GradientStop(Accent, 0);
        _h1 = new GradientStop(Accent2, 1);
        AccentGradientBrush = new LinearGradientBrush(new GradientStopCollection { _h0, _h1 }, new Point(0, 0.5), new Point(1, 0.5));

        _glow0 = new GradientStop(WithAlpha(Accent, 0x80), 0);
        _glow1 = new GradientStop(WithAlpha(Accent, 0x00), 1);
        GlowBrush = new RadialGradientBrush(new GradientStopCollection { _glow0, _glow1 });

        _glow2_0 = new GradientStop(WithAlpha(Accent2, 0x70), 0);
        _glow2_1 = new GradientStop(WithAlpha(Accent2, 0x00), 1);
        Glow2Brush = new RadialGradientBrush(new GradientStopCollection { _glow2_0, _glow2_1 });

        TextGlow = new DropShadowEffect
        {
            Color = Accent,
            BlurRadius = 32,
            ShadowDepth = 0,
            Opacity = 0.9,
            RenderingBias = RenderingBias.Performance,
        };
    }

    public Color Accent { get; private set; }
    public Color Accent2 { get; private set; }

    public SolidColorBrush AccentBrush { get; }
    public SolidColorBrush Accent2Brush { get; }

    /// <summary>Diagonal two-tone gradient for neon outlines; slowly rotates when "edge flow" is on.</summary>
    public LinearGradientBrush EdgeBrush { get; }

    /// <summary>Horizontal accent → accent2 gradient (progress bars, buttons).</summary>
    public LinearGradientBrush AccentGradientBrush { get; }

    /// <summary>Soft radial light pools for the ambient background.</summary>
    public RadialGradientBrush GlowBrush { get; }
    public RadialGradientBrush Glow2Brush { get; }

    /// <summary>Glow applied to the active lyric line and highlighted controls.</summary>
    public DropShadowEffect TextGlow { get; }

    /// <summary>Current glow strength (0..~1.3), updated every frame while active.</summary>
    public double GlowLevel { get; private set; } = 0.75;

    /// <summary>Smoothed audio level 0..1 (0 when audio reactivity is off).</summary>
    public double AudioLevel => _smoothedAudio;

    public AudioLevelMonitor? Audio { get; set; }

    /// <summary>Raised once per rendered frame while any display window is visible.</summary>
    public event EventHandler? Frame;

    public event EventHandler? ColorsChanged;

    /// <summary>
    /// Makes the shared, animated lighting resources available to a window's DynamicResource lookups.
    /// Window-level dictionaries do not freeze their values (Application.Resources does).
    /// Call before InitializeComponent.
    /// </summary>
    public void Register(ResourceDictionary resources)
    {
        resources["AccentBrush"] = AccentBrush;
        resources["Accent2Brush"] = Accent2Brush;
        resources["EdgeBrush"] = EdgeBrush;
        resources["AccentGradientBrush"] = AccentGradientBrush;
        resources["TextGlow"] = TextGlow;
    }

    public static (Color, Color) PresetColors(LightingPreset preset) => preset switch
    {
        LightingPreset.PurpleDream => (C("#FF2DB4"), C("#8A3BFF")),
        LightingPreset.NeonPink => (C("#FF2E97"), C("#FF85C8")),
        LightingPreset.ElectricBlue => (C("#2E7BFF"), C("#00E5FF")),
        LightingPreset.Cyberpunk => (C("#FF2A6D"), C("#05D9E8")),
        LightingPreset.MinimalWhite => (C("#FFFFFF"), C("#C9D3E6")),
        _ => (C("#FF2DB4"), C("#8A3BFF")),
    };

    public void Apply(AppSettings settings)
    {
        _settings = settings;
        Audio?.SetEnabled(settings.AudioReactive && _active);

        if (_edgeRotation.IsFrozen)
        {
            Log.Error("Edge rotation is frozen; edge flow disabled");
        }
        else if (settings.EdgeFlow && _active)
        {
            if (!_edgeRotation.HasAnimatedProperties)
            {
                var spin = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(40))) { RepeatBehavior = RepeatBehavior.Forever };
                _edgeRotation.BeginAnimation(RotateTransform.AngleProperty, spin);
            }
        }
        else
        {
            _edgeRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        }

        UpdateColors();
    }

    public void SetArtworkPalette((Rgb Primary, Rgb Secondary)? palette)
    {
        _artPalette = palette;
        if (_settings.Lighting == LightingPreset.AlbumArtwork) UpdateColors();
    }

    /// <summary>Start/stop the frame loop (no CPU/GPU use while everything is hidden in the tray).</summary>
    public void SetActive(bool active)
    {
        if (active == _active) return;
        _active = active;
        if (active)
        {
            _start = DateTime.UtcNow;
            CompositionTarget.Rendering += OnRendering;
        }
        else
        {
            CompositionTarget.Rendering -= OnRendering;
        }
        Apply(_settings);
    }

    private void UpdateColors()
    {
        Color a, b;
        switch (_settings.Lighting)
        {
            case LightingPreset.AlbumArtwork when _artPalette is { } pal:
                a = ToColor(pal.Item1);
                b = ToColor(pal.Item2);
                break;
            case LightingPreset.AlbumArtwork:
                (a, b) = PresetColors(LightingPreset.PurpleDream);
                break;
            case LightingPreset.Custom:
                a = Rgb.TryParse(_settings.CustomPrimary, out var cp) ? ToColor(cp) : PresetColors(LightingPreset.PurpleDream).Item1;
                b = Rgb.TryParse(_settings.CustomSecondary, out var cs) ? ToColor(cs) : PresetColors(LightingPreset.PurpleDream).Item2;
                break;
            default:
                (a, b) = PresetColors(_settings.Lighting);
                break;
        }

        if (a == Accent && b == Accent2) return;
        Accent = a;
        Accent2 = b;

        Animate(AccentBrush, SolidColorBrush.ColorProperty, a);
        Animate(Accent2Brush, SolidColorBrush.ColorProperty, b);
        Animate(_edge0, GradientStop.ColorProperty, b);
        Animate(_edge1, GradientStop.ColorProperty, a);
        Animate(_edge2, GradientStop.ColorProperty, a);
        Animate(_edge3, GradientStop.ColorProperty, b);
        Animate(_h0, GradientStop.ColorProperty, a);
        Animate(_h1, GradientStop.ColorProperty, b);
        Animate(_glow0, GradientStop.ColorProperty, WithAlpha(a, 0x80));
        Animate(_glow1, GradientStop.ColorProperty, WithAlpha(a, 0x00));
        Animate(_glow2_0, GradientStop.ColorProperty, WithAlpha(b, 0x70));
        Animate(_glow2_1, GradientStop.ColorProperty, WithAlpha(b, 0x00));
        Animate(TextGlow, DropShadowEffect.ColorProperty, a);
        ColorsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void Animate(Animatable target, DependencyProperty property, Color to)
    {
        if (target.IsFrozen)
        {
            // Never crash over lighting: a frozen resource just keeps its current color.
            Log.Error($"Cannot animate frozen {target.GetType().Name}");
            return;
        }
        var anim = new ColorAnimation(to, ColorTransition)
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.HoldEnd,
        };
        target.BeginAnimation(property, anim, HandoffBehavior.SnapshotAndReplace);
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        try
        {
            UpdateGlow();
        }
        catch (Exception ex)
        {
            Log.Error("Glow update failed", ex);
        }
        RaiseFrame();
    }

    private void UpdateGlow()
    {
        var s = _settings;
        var t = (DateTime.UtcNow - _start).TotalSeconds;
        var intensity = s.GlowIntensity * (s.Lighting == LightingPreset.MinimalWhite ? 0.7 : 1.0);

        var pulse = 1.0;
        if (s.Pulse)
        {
            var period = Math.Max(1.5, s.PulseSeconds);
            pulse = 0.8 + 0.2 * Math.Sin(t * 2 * Math.PI / period);
        }

        var target = s.AudioReactive && Audio != null ? Audio.Level : 0.0;
        _smoothedAudio += (target - _smoothedAudio) * 0.25;

        GlowLevel = Math.Clamp(intensity * pulse * (0.82 + _smoothedAudio * 0.45), 0, 1.4);
    }

    private DateTime _lastFrameErrorLog;

    /// <summary>
    /// Calls every per-frame subscriber in isolation. An exception escaping a
    /// CompositionTarget.Rendering handler can stop WPF from scheduling further frames (the screens
    /// then only repaint on mouse input), so one failing visual must never break the render loop.
    /// </summary>
    private void RaiseFrame()
    {
        var handlers = Frame;
        if (handlers is null) return;
        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                if (DateTime.UtcNow - _lastFrameErrorLog > TimeSpan.FromSeconds(5))
                {
                    _lastFrameErrorLog = DateTime.UtcNow;
                    Log.Error($"Frame update failed in {handler.Target?.GetType().Name}: {ex}");
                }
            }
        }
    }

    public static Color ToColor(Rgb c) => Color.FromRgb(c.R, c.G, c.B);
    private static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
