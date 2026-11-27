using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using CinematicMusic.Services;

namespace CinematicMusic.Controls;

/// <summary>Thin glowing slider used for the seek bar and volume.</summary>
public sealed class NeonSlider : Grid
{
    private readonly Border _track;
    private readonly Border _fill;
    private readonly Border _fillGlow;
    private readonly Ellipse _thumb;
    private readonly TranslateTransform _thumbPos = new();
    private double _value;
    private bool _dragging;

    public NeonSlider()
    {
        Background = Brushes.Transparent; // full-height hit area
        Height = 28;
        Cursor = Cursors.Hand;
        var theme = ThemeManager.Instance;

        _track = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _fillGlow = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = theme.AccentGradientBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Effect = new BlurEffect { Radius = 10, RenderingBias = RenderingBias.Performance },
            Opacity = 0.9,
        };
        _fill = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = theme.AccentGradientBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _thumb = new Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = _thumbPos,
            Opacity = 0,
            Effect = new DropShadowEffect { Color = Colors.White, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.8 },
        };

        Children.Add(_track);
        Children.Add(_fillGlow);
        Children.Add(_fill);
        Children.Add(_thumb);

        SizeChanged += (_, _) => Render();
        MouseEnter += (_, _) => FadeThumb(1);
        MouseLeave += (_, _) => { if (!_dragging) FadeThumb(0); };
        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        LostMouseCapture += (_, _) => EndDrag(commit: false);
        MouseWheel += OnWheel;
    }

    /// <summary>0..1. Ignored while the user is dragging.</summary>
    public double Value
    {
        get => _value;
        set
        {
            if (_dragging) return;
            _value = Math.Clamp(double.IsNaN(value) ? 0 : value, 0, 1);
            Render();
        }
    }

    public bool IsDragging => _dragging;

    /// <summary>Wheel step (0 disables wheel support).</summary>
    public double WheelStep { get; set; }

    /// <summary>Live value while dragging.</summary>
    public event EventHandler<double>? ValueChanging;

    /// <summary>Final value when the user releases (or scrolls).</summary>
    public event EventHandler<double>? ValueCommitted;

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsEnabled) return;
        _dragging = true;
        CaptureMouse();
        SetFromPointer(e.GetPosition(this).X);
        e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_dragging) SetFromPointer(e.GetPosition(this).X);
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        EndDrag(commit: true);
        e.Handled = true;
    }

    private void EndDrag(bool commit)
    {
        if (!_dragging) return;
        _dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (!IsMouseOver) FadeThumb(0);
        if (commit) ValueCommitted?.Invoke(this, _value);
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (WheelStep <= 0 || !IsEnabled) return;
        _value = Math.Clamp(_value + Math.Sign(e.Delta) * WheelStep, 0, 1);
        Render();
        ValueCommitted?.Invoke(this, _value);
        e.Handled = true;
    }

    private void SetFromPointer(double x)
    {
        var w = ActualWidth;
        if (w <= 0) return;
        _value = Math.Clamp(x / w, 0, 1);
        Render();
        ValueChanging?.Invoke(this, _value);
    }

    private void Render()
    {
        var w = ActualWidth;
        if (w <= 0) return;
        var x = w * _value;
        _fill.Width = Math.Max(0, x);
        _fillGlow.Width = Math.Max(0, x);
        _thumbPos.X = x - _thumb.Width / 2;
    }

    private void FadeThumb(double to) =>
        _thumb.BeginAnimation(OpacityProperty, new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(180))));
}
