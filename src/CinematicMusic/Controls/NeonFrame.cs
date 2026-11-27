using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using CinematicMusic.Services;

namespace CinematicMusic.Controls;

/// <summary>
/// Screen-edge neon lighting: a thin crisp outline, a soft halo around it and a wide,
/// faint light spill bleeding inward from every edge. All layers share the theme's
/// gradient brush and their intensity follows <see cref="ThemeManager.GlowLevel"/>.
/// </summary>
public sealed class NeonFrame : Grid
{
    private readonly Rectangle _line;
    private readonly Rectangle _halo;
    private readonly Grid _spill;

    public NeonFrame()
    {
        IsHitTestVisible = false;
        var theme = ThemeManager.Instance;

        _spill = new Grid { Opacity = 0.3 };
        foreach (var (dock, start, end) in new[]
                 {
                     (VerticalAlignment.Top, new Point(0.5, 0), new Point(0.5, 1)),
                     (VerticalAlignment.Bottom, new Point(0.5, 1), new Point(0.5, 0)),
                 })
        {
            _spill.Children.Add(new Rectangle
            {
                Fill = theme.EdgeBrush,
                VerticalAlignment = dock,
                Height = 220,
                OpacityMask = Fade(start, end),
            });
        }
        foreach (var (dock, start, end) in new[]
                 {
                     (HorizontalAlignment.Left, new Point(0, 0.5), new Point(1, 0.5)),
                     (HorizontalAlignment.Right, new Point(1, 0.5), new Point(0, 0.5)),
                 })
        {
            _spill.Children.Add(new Rectangle
            {
                Fill = theme.EdgeBrush,
                HorizontalAlignment = dock,
                Width = 220,
                OpacityMask = Fade(start, end),
            });
        }

        _halo = new Rectangle
        {
            Stroke = theme.EdgeBrush,
            StrokeThickness = 12,
            Effect = new BlurEffect { Radius = 26, RenderingBias = RenderingBias.Performance, KernelType = KernelType.Gaussian },
            Opacity = 0.8,
        };

        _line = new Rectangle
        {
            Stroke = theme.EdgeBrush,
            StrokeThickness = 4,
            Opacity = 1,
        };

        Children.Add(_spill);
        Children.Add(_halo);
        Children.Add(_line);

        ApplyGeometry();
        Loaded += (_, _) => ThemeManager.Instance.Frame += OnFrame;
        Unloaded += (_, _) => ThemeManager.Instance.Frame -= OnFrame;
    }

    /// <summary>Distance of the outline from the screen edge (DIPs).</summary>
    public double Inset
    {
        get => _inset;
        set { _inset = value; ApplyGeometry(); }
    }
    private double _inset = 3;

    public double CornerRadius
    {
        get => _corner;
        set { _corner = value; ApplyGeometry(); }
    }
    private double _corner = 8;

    /// <summary>Overall multiplier so a window can dim its frame (e.g. split-screen layouts).</summary>
    public double Strength { get; set; } = 1.0;

    private void ApplyGeometry()
    {
        foreach (var r in new[] { _line, _halo })
        {
            r.Margin = new Thickness(_inset);
            r.RadiusX = r.RadiusY = _corner;
        }
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var g = ThemeManager.Instance.GlowLevel * Strength;
        _line.Opacity = Math.Clamp(0.7 + g * 0.3, 0, 1);
        _halo.Opacity = Math.Clamp(g * 0.95, 0, 1);
        _spill.Opacity = Math.Clamp(g * 0.16, 0, 0.4);
    }

    private static LinearGradientBrush Fade(Point start, Point end)
    {
        var b = new LinearGradientBrush
        {
            StartPoint = start,
            EndPoint = end,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0xFF, 0, 0, 0), 0),
                new GradientStop(Color.FromArgb(0x55, 0, 0, 0), 0.25),
                new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 1),
            },
        };
        b.Freeze();
        return b;
    }
}
