using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using CinematicMusic.Services;

namespace CinematicMusic.Controls;

/// <summary>
/// Pure-black background with slowly drifting pools of colored light and an optional,
/// heavily blurred copy of the album artwork that crossfades between songs.
/// </summary>
public sealed class AmbientBackdrop : Grid
{
    private readonly Image _artA = CreateArtLayer();
    private readonly Image _artB = CreateArtLayer();
    private readonly Grid _artHost;
    private readonly Ellipse _orb1;
    private readonly Ellipse _orb2;
    private bool _aIsFront;
    private double _artOpacity = 0.22;
    private bool _artEnabled = true;
    private bool _ambient = true;

    public AmbientBackdrop()
    {
        Background = Brushes.Black;
        ClipToBounds = true;
        IsHitTestVisible = false;

        _artHost = new Grid
        {
            // Cached once: the blur is not recomputed every frame.
            CacheMode = new BitmapCache { RenderAtScale = 0.5 },
            Effect = new BlurEffect { Radius = 90, RenderingBias = RenderingBias.Performance },
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1.15, 1.15),
        };
        _artHost.Children.Add(_artA);
        _artHost.Children.Add(_artB);

        var theme = ThemeManager.Instance;
        _orb1 = new Ellipse { Fill = theme.GlowBrush, Opacity = 0.5, RenderTransform = new TranslateTransform() };
        _orb2 = new Ellipse { Fill = theme.Glow2Brush, Opacity = 0.45, RenderTransform = new TranslateTransform() };

        var vignette = new Rectangle
        {
            Fill = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.75,
                RadiusY = 0.75,
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 0.35),
                    new GradientStop(Color.FromArgb(0xD0, 0, 0, 0), 1.0),
                },
            },
        };

        Children.Add(_artHost);
        Children.Add(new Canvas { Children = { _orb1, _orb2 } });
        Children.Add(vignette);

        SizeChanged += (_, _) => LayoutOrbs();
        Loaded += (_, _) =>
        {
            ThemeManager.Instance.Frame += OnFrame;
            StartDrift();
        };
        Unloaded += (_, _) => ThemeManager.Instance.Frame -= OnFrame;
    }

    /// <summary>How bright the ambient light pools are relative to the glow level.</summary>
    public double OrbStrength { get; set; } = 1.0;

    public void SetArtwork(BitmapSource? image)
    {
        var front = _aIsFront ? _artA : _artB;
        var back = _aIsFront ? _artB : _artA;
        back.Source = image;
        var target = image is null || !_artEnabled ? 0 : _artOpacity;
        var d = new Duration(TimeSpan.FromMilliseconds(1400));
        back.BeginAnimation(OpacityProperty, new DoubleAnimation(target, d) { EasingFunction = new SineEase() });
        front.BeginAnimation(OpacityProperty, new DoubleAnimation(0, d) { EasingFunction = new SineEase() });
        _aIsFront = !_aIsFront;

        // Slow "breathing" zoom on the backdrop for a living feel.
        var scale = (ScaleTransform)_artHost.RenderTransform;
        var zoom = new DoubleAnimation(1.12, 1.24, new Duration(TimeSpan.FromSeconds(28)))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, zoom);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, zoom);
    }

    public void Configure(bool artEnabled, double artOpacity, bool ambientLight)
    {
        _ambient = ambientLight;
        // Pure black: hide the whole effects stack (art, light pools, vignette).
        foreach (UIElement child in Children)
            child.Visibility = artEnabled || ambientLight ? Visibility.Visible : Visibility.Collapsed;
        _orb1.Visibility = _orb2.Visibility = ambientLight ? Visibility.Visible : Visibility.Collapsed;
        _artEnabled = artEnabled;
        _artOpacity = Math.Clamp(artOpacity, 0, 1);
        var front = _aIsFront ? _artA : _artB; // the most recently shown layer
        var visible = front.Source != null && _artEnabled ? _artOpacity : 0;
        front.BeginAnimation(OpacityProperty, new DoubleAnimation(visible, new Duration(TimeSpan.FromMilliseconds(500))));
    }

    private void LayoutOrbs()
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var size = Math.Max(w, h) * 0.85;
        _orb1.Width = _orb1.Height = size;
        _orb2.Width = _orb2.Height = size * 0.9;
        Canvas.SetLeft(_orb1, -size * 0.35);
        Canvas.SetTop(_orb1, -size * 0.35);
        Canvas.SetLeft(_orb2, w - size * 0.55);
        Canvas.SetTop(_orb2, h - size * 0.55);
        StartDrift();
    }

    private void StartDrift()
    {
        var w = Math.Max(200, ActualWidth);
        var h = Math.Max(200, ActualHeight);
        Drift((TranslateTransform)_orb1.RenderTransform, w * 0.12, h * 0.10, 23);
        Drift((TranslateTransform)_orb2.RenderTransform, -w * 0.10, -h * 0.12, 31);
    }

    private static void Drift(TranslateTransform t, double dx, double dy, double seconds)
    {
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, dx, new Duration(TimeSpan.FromSeconds(seconds)))
        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, dy, new Duration(TimeSpan.FromSeconds(seconds * 1.3)))
        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (!_ambient) return;
        var g = ThemeManager.Instance.GlowLevel * OrbStrength;
        _orb1.Opacity = Math.Clamp(0.18 + g * 0.42, 0, 0.9);
        _orb2.Opacity = Math.Clamp(0.14 + g * 0.38, 0, 0.9);
    }

    private static Image CreateArtLayer()
    {
        var img = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.LowQuality);
        return img;
    }
}
