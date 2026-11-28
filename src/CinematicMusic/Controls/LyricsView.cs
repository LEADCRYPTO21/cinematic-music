using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using CinematicMusic.Core.Lyrics;
using CinematicMusic.Core.Settings;
using CinematicMusic.Services;

namespace CinematicMusic.Controls;

/// <summary>
/// Cinematic lyrics renderer. Lines float in a dark space: the active line is bright with a
/// colored glow and a soft light sweeping through its words; neighbouring lines recede with
/// depth blur and fade; on line changes every line glides to its new place with a slight
/// stagger, which gives the characteristic "floating" motion.
/// </summary>
public sealed class LyricsView : Grid
{
    private static readonly Brush SungBrush = Frozen(new SolidColorBrush(Colors.White));
    private static readonly Color UnsungColor = Color.FromArgb(0x5C, 0xFF, 0xFF, 0xFF);
    private static readonly Brush UnsungBrush = Frozen(new SolidColorBrush(UnsungColor));
    private static readonly Duration StateDuration = new(TimeSpan.FromMilliseconds(520));
    private static readonly Duration ScrollDuration = new(TimeSpan.FromMilliseconds(780));

    private readonly Grid _content = new() { ClipToBounds = false };
    private readonly Canvas _canvas = new();
    private readonly StackPanel _stack = new();
    private readonly StackPanel _status = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0 };
    private readonly TextBlock _statusHeadline = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White };
    private readonly TextBlock _statusSub = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 18, 0, 0) };
    private readonly TextBlock _statusHint = new() { TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 26, 0, 0), Foreground = new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)) };
    private readonly TextBlock _footer = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Foreground = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), Opacity = 0 };

    private readonly List<LineVisual> _lines = new();
    private LyricsDocument? _doc;
    private int _active = int.MinValue;
    private double _scroll;
    private bool _layoutDirty = true;
    private double _fontSize = 56;
    private Size _builtFor;
    private (string Headline, string Sub, string? Hint)? _statusArgs;

    public LyricsView()
    {
        ClipToBounds = true;
        _canvas.Children.Add(_stack);
        _content.Children.Add(_canvas);
        Children.Add(_content);

        _statusSub.Foreground = ThemeManager.Instance.AccentBrush;
        _statusSub.Effect = ThemeManager.Instance.TextGlow;
        _status.Children.Add(_statusHeadline);
        _status.Children.Add(_statusSub);
        _status.Children.Add(_statusHint);
        Children.Add(_status);
        Children.Add(_footer);

        _stack.LayoutUpdated += (_, _) => _layoutDirty = true;
        SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - _builtFor.Width) > 1 || Math.Abs(e.NewSize.Height - _builtFor.Height) > 1)
            {
                Rebuild(animate: false);
                LayoutStatus();
            }
        };
    }

    public LyricsStyle DisplayStyle { get; private set; } = LyricsStyle.Flow;
    public LyricsAlignment Alignment { get; private set; } = LyricsAlignment.Center;
    public FontFamily LyricsFont { get; private set; } = new("Segoe UI Variable Display, Segoe UI");
    public double Scale { get; private set; } = 1.0;
    public bool EstimateWords { get; private set; } = true;

    /// <summary>
    /// Line changes are triggered this much early: the glide/brighten animation then completes
    /// on the beat instead of trailing it. (Shared "Lyrics timing" setting with Messages mode.)
    /// </summary>
    public TimeSpan Lead { get; private set; } = TimeSpan.FromMilliseconds(150);

    public bool HasLyrics => _doc is { IsEmpty: false, IsInstrumental: false };

    public void Configure(AppSettings s)
    {
        var font = new FontFamily($"{s.LyricsFont}, Segoe UI Variable Display, Segoe UI");
        var changed = s.LyricsStyle != DisplayStyle || s.LyricsAlignment != Alignment || Math.Abs(s.LyricsScale - Scale) > 0.001 ||
                      font.Source != LyricsFont.Source || s.EstimateWordTiming != EstimateWords;
        DisplayStyle = s.LyricsStyle;
        Alignment = s.LyricsAlignment;
        LyricsFont = font;
        Scale = Math.Clamp(s.LyricsScale, 0.5, 2.0);
        EstimateWords = s.EstimateWordTiming;
        Lead = TimeSpan.FromMilliseconds(Math.Clamp(s.MessagesLeadMs, -1000, 2000));
        if (changed) Rebuild(animate: false);
    }

    // ------------------------------------------------------------------ public API

    public void SetDocument(LyricsDocument? doc)
    {
        _doc = doc;
        _statusArgs = null;
        HideStatus();
        Rebuild(animate: true);
    }

    /// <summary>Show a centered message instead of lyrics (loading / not found / idle).</summary>
    public void ShowStatus(string headline, string subtitle, string? hint = null)
    {
        _doc = null;
        Rebuild(animate: true);
        _statusArgs = (headline, subtitle, hint);
        LayoutStatus();

        var slide = new TranslateTransform(0, 18);
        _status.RenderTransform = slide;
        _status.BeginAnimation(OpacityProperty, new DoubleAnimation(1, new Duration(TimeSpan.FromMilliseconds(900))) { BeginTime = TimeSpan.FromMilliseconds(250), EasingFunction = new SineEase() });
        slide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(1100))) { BeginTime = TimeSpan.FromMilliseconds(250), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void LayoutStatus()
    {
        if (_statusArgs is not { } a) return;
        var (headline, subtitle, hint) = a;
        var baseSize = BaseFontSize();
        _statusHeadline.Text = headline;
        _statusHeadline.FontFamily = LyricsFont;
        _statusHeadline.FontWeight = FontWeights.SemiBold;
        _statusHeadline.FontSize = baseSize * 0.95;
        _statusHeadline.MaxWidth = Math.Max(200, ActualWidth * 0.8);
        _statusSub.Text = Spaced(subtitle.ToUpperInvariant());
        _statusSub.FontFamily = LyricsFont;
        _statusSub.FontSize = Math.Max(12, baseSize * 0.27);
        _statusHint.Text = hint ?? string.Empty;
        _statusHint.FontSize = Math.Max(11, baseSize * 0.22);
        _statusHint.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
    }

    public void HideStatus() =>
        _status.BeginAnimation(OpacityProperty, new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(300))));

    /// <summary>Per-frame update with the (offset-corrected) playback position.</summary>
    public void Update(TimeSpan position, TimeSpan duration)
    {
        if (_doc is null || _lines.Count == 0) return;
        if (_layoutDirty) MeasureLines();

        int active;
        if (_doc.IsSynced)
        {
            active = _doc.FindLineIndex(position + Lead);
        }
        else
        {
            // Unsynced lyrics: advance proportionally through the song as a gentle approximation.
            var progress = duration > TimeSpan.Zero ? position.TotalSeconds / duration.TotalSeconds : 0;
            active = Math.Clamp((int)(progress * _lines.Count), 0, _lines.Count - 1);
        }

        if (active != _active)
        {
            var previous = _active;
            _active = active;
            OnActiveChanged(previous, active);
        }

        // The word sweep has no animation delay of its own, so it only gets a small share of the lead.
        if (_doc.IsSynced && active >= 0 && active < _lines.Count)
            _lines[active].UpdateProgress(position + TimeSpan.FromMilliseconds(Math.Min(Lead.TotalMilliseconds, 60)));
    }

    // ------------------------------------------------------------------ building

    private double BaseFontSize()
    {
        var w = Math.Max(320, ActualWidth);
        var h = Math.Max(240, ActualHeight);
        var size = Math.Min(h * 0.058, w * 0.05) * Scale;
        if (DisplayStyle == LyricsStyle.Focus) size *= 1.3;
        return Math.Max(18, size);
    }

    private void Rebuild(bool animate)
    {
        _builtFor = new Size(ActualWidth, ActualHeight);
        if (animate && _lines.Count > 0)
        {
            // Fade out the old lyrics, then build and fade in the new ones.
            var fadeOut = new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(260)));
            fadeOut.Completed += (_, _) => BuildNow(fadeIn: true);
            _content.BeginAnimation(OpacityProperty, fadeOut);
        }
        else
        {
            BuildNow(fadeIn: animate);
        }
    }

    private void BuildNow(bool fadeIn)
    {
        _stack.Children.Clear();
        _lines.Clear();
        _active = int.MinValue;
        _footer.BeginAnimation(OpacityProperty, null);
        _footer.Opacity = 0;

        var doc = _doc;
        if (doc is null || doc.IsEmpty || doc.IsInstrumental || ActualWidth <= 0)
        {
            _content.BeginAnimation(OpacityProperty, null);
            _content.Opacity = 1;
            return;
        }

        _fontSize = BaseFontSize();
        var width = ActualWidth;
        var contentWidth = Alignment == LyricsAlignment.Center ? width * 0.8 : width * 0.7;
        _stack.Width = contentWidth;
        Canvas.SetLeft(_stack, Alignment == LyricsAlignment.Center ? (width - contentWidth) / 2 : width * 0.11);

        foreach (var line in doc.Lines)
        {
            var visual = new LineVisual(line, _fontSize, LyricsFont, Alignment, doc.IsSynced && (line.HasWordTiming || EstimateWords));
            _lines.Add(visual);
            _stack.Children.Add(visual);
        }

        foreach (var l in _lines) l.SetStateImmediate(LineState(int.MaxValue / 2, 0, doc.IsSynced));

        _layoutDirty = true;
        _stack.UpdateLayout();
        MeasureLines();

        // Start with the first line resting near the anchor.
        _scroll = _lines[0].Center - ActualHeight * Anchor + _fontSize;
        foreach (var l in _lines) l.SetScrollImmediate(-_scroll);

        if (!doc.IsSynced)
        {
            _footer.Text = Spaced("LYRICS NOT TIME-SYNCED");
            _footer.FontSize = Math.Max(11, _fontSize * 0.2);
            _footer.Margin = new Thickness(0, 0, 0, Math.Max(40, ActualHeight * 0.06));
            _footer.BeginAnimation(OpacityProperty, new DoubleAnimation(1, new Duration(TimeSpan.FromSeconds(1))));
        }

        _content.BeginAnimation(OpacityProperty, fadeIn
            ? new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(700))) { EasingFunction = new SineEase() }
            : null);
        if (!fadeIn) _content.Opacity = 1;
    }

    private double Anchor => DisplayStyle == LyricsStyle.Focus ? 0.47 : 0.42;

    private void MeasureLines()
    {
        _layoutDirty = false;
        double y = 0;
        foreach (var l in _lines)
        {
            l.Top = y;
            y += l.ActualHeight;
        }
    }

    // ------------------------------------------------------------------ animation

    private void OnActiveChanged(int previous, int active)
    {
        if (_lines.Count == 0) return;
        var synced = _doc?.IsSynced ?? false;

        var focusIndex = Math.Clamp(active < 0 ? 0 : active, 0, _lines.Count - 1);
        var target = _lines[focusIndex].Center - ActualHeight * Anchor;
        if (active < 0) target += _fontSize; // before the first line: rest slightly lower
        var jump = Math.Abs(target - _scroll) > ActualHeight * 1.5 || previous == int.MinValue;
        _scroll = target;

        for (var i = 0; i < _lines.Count; i++)
        {
            var d = i - active;
            var nearby = Math.Abs(d) <= 9 || (previous != int.MinValue && Math.Abs(i - previous) <= 9);
            var state = LineState(active < 0 ? i + 1 : d, i, synced);

            if (!nearby || jump)
            {
                _lines[i].SetStateImmediate(state);
                _lines[i].SetScrollImmediate(-target);
                continue;
            }

            // Lines below the active one follow with a slight delay → floating cascade.
            var delay = d <= 0 ? 0 : Math.Min(d, 6) * 45;
            _lines[i].AnimateState(state, TimeSpan.FromMilliseconds(delay));
            _lines[i].AnimateScroll(-target, TimeSpan.FromMilliseconds(delay));
        }

        if (previous >= 0 && previous < _lines.Count && previous != active)
            _lines[previous].ResetProgress();
        if (active >= 0 && active < _lines.Count)
            _lines[active].BeginActive();
    }

    private LineVisualState LineState(int distance, int index, bool synced)
    {
        var d = Math.Abs(distance);
        var above = distance < 0;
        var isInterlude = index >= 0 && index < _lines.Count && _lines[index].IsInterlude;

        if (DisplayStyle == LyricsStyle.Focus)
        {
            if (d == 0) return new LineVisualState(1, 1.0, 0, 1);
            if (distance == 1 && !isInterlude) return new LineVisualState(0.22, 0.82, 2, 0);
            return new LineVisualState(0, 0.8, 4, 0);
        }

        if (!synced)
        {
            var o = d switch { 0 => 0.95, 1 => 0.7, 2 => 0.5, 3 => 0.34, 4 => 0.22, 5 => 0.12, 6 => 0.06, _ => 0.0 };
            return new LineVisualState(o, 1.0, 0, 0);
        }

        if (isInterlude) return d == 0 ? new LineVisualState(1, 1, 0, 0) : new LineVisualState(0, 0.9, 0, 0);

        if (d == 0) return new LineVisualState(1, 1.0, 0, 1);
        var opacity = d switch { 1 => 0.42, 2 => 0.27, 3 => 0.17, 4 => 0.1, 5 => 0.05, _ => 0.0 } * (above ? 0.8 : 1.0);
        var blur = Math.Min(d, 4) * 1.6;
        return new LineVisualState(opacity, 0.93, blur, 0);
    }

    private static string Spaced(string s) => string.Join(" ", s.ToCharArray());

    private static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    // ==================================================================================
    // Line visual
    // ==================================================================================

    private readonly record struct LineVisualState(double Opacity, double Scale, double Blur, double Glow);

    private sealed class LineVisual : Border
    {
        private readonly LyricLine _line;
        private readonly double _fontSize;
        private readonly bool _wordFill;
        private readonly FrameworkElement _inner;
        private readonly List<TextBlock> _wordBlocks = new();
        private readonly List<TranslateTransform> _wordLifts = new();
        private readonly List<LinearGradientBrush?> _wordBrushes = new();
        private readonly IReadOnlyList<LyricWord> _words;
        private readonly ScaleTransform _scale = new(1, 1);
        private readonly TranslateTransform _translate = new();
        private readonly BlurEffect _blur = new() { Radius = 0, RenderingBias = RenderingBias.Performance };
        private readonly DropShadowEffect _glow;
        private readonly List<Ellipse> _dots = new();
        private int _lastWord = -1;

        public LineVisual(LyricLine line, double fontSize, FontFamily font, LyricsAlignment alignment, bool wordFill)
        {
            _line = line;
            _fontSize = fontSize;
            _wordFill = wordFill && !line.IsInterlude;
            _words = line.IsInterlude ? Array.Empty<LyricWord>() : line.GetWordsOrEstimate();
            IsInterlude = line.IsInterlude;

            Padding = new Thickness(0, fontSize * 0.3, 0, fontSize * 0.3);
            RenderTransformOrigin = alignment == LyricsAlignment.Center ? new Point(0.5, 0.5) : new Point(0, 0.5);
            RenderTransform = new TransformGroup { Children = { _scale, _translate } };

            _glow = new DropShadowEffect { BlurRadius = fontSize * 0.55, ShadowDepth = 0, Opacity = 0, RenderingBias = RenderingBias.Performance };
            BindingOperations.SetBinding(_glow, DropShadowEffect.ColorProperty,
                new Binding(nameof(SolidColorBrush.Color)) { Source = ThemeManager.Instance.AccentBrush });

            if (line.IsInterlude)
            {
                var dots = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = alignment == LyricsAlignment.Center ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new ScaleTransform(1, 1),
                };
                var size = fontSize * 0.26;
                for (var i = 0; i < 3; i++)
                {
                    var dot = new Ellipse { Width = size, Height = size, Fill = Brushes.White, Opacity = 0.25, Margin = new Thickness(i == 0 ? 0 : size * 0.9, 0, 0, 0) };
                    _dots.Add(dot);
                    dots.Children.Add(dot);
                }
                _inner = dots;
            }
            else
            {
                var wrap = new WrapPanel
                {
                    HorizontalAlignment = alignment == LyricsAlignment.Center ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                };
                var tokens = _words.Count > 0 ? _words.Select(w => w.Text).ToList() : line.Text.Split(' ').ToList();
                foreach (var token in tokens)
                {
                    var lift = new TranslateTransform();
                    var tb = new TextBlock
                    {
                        Text = token,
                        FontFamily = font,
                        FontSize = fontSize,
                        FontWeight = FontWeights.Bold,
                        Foreground = SungBrush,
                        Margin = new Thickness(0, 0, fontSize * 0.27, 0),
                        RenderTransform = lift,
                    };
                    TextOptions.SetTextFormattingMode(tb, TextFormattingMode.Ideal);
                    TextOptions.SetTextRenderingMode(tb, TextRenderingMode.Grayscale);
                    _wordBlocks.Add(tb);
                    _wordLifts.Add(lift);
                    _wordBrushes.Add(null);
                    wrap.Children.Add(tb);
                }
                _inner = wrap;
            }

            _inner.Effect = _glow;
            Child = _inner;
            Effect = _blur;
        }

        public bool IsInterlude { get; }
        public double Top { get; set; }
        public double Center => Top + ActualHeight / 2;

        public void SetStateImmediate(LineVisualState s)
        {
            BeginAnimation(OpacityProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _blur.BeginAnimation(BlurEffect.RadiusProperty, null);
            _glow.BeginAnimation(DropShadowEffect.OpacityProperty, null);
            Opacity = s.Opacity;
            _scale.ScaleX = _scale.ScaleY = s.Scale;
            _blur.Radius = s.Blur;
            _glow.Opacity = s.Glow * 0.85;
            UpdateEffects(s);
        }

        public void AnimateState(LineVisualState s, TimeSpan delay)
        {
            UpdateEffects(s);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            DoubleAnimation A(double to) => new(to, StateDuration) { BeginTime = delay, EasingFunction = ease };
            BeginAnimation(OpacityProperty, A(s.Opacity));
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, A(s.Scale));
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, A(s.Scale));
            _blur.BeginAnimation(BlurEffect.RadiusProperty, A(s.Blur));
            _glow.BeginAnimation(DropShadowEffect.OpacityProperty, A(s.Glow * 0.85));
        }

        /// <summary>Lines that are invisible don't need (costly) effects at all.</summary>
        private void UpdateEffects(LineVisualState s)
        {
            var visible = s.Opacity > 0.01 || Opacity > 0.01;
            Effect = visible && (s.Blur > 0.01 || _blur.Radius > 0.01) ? _blur : null;
            _inner.Effect = s.Glow > 0 || _glow.Opacity > 0.01 ? _glow : null;
        }

        public void SetScrollImmediate(double y)
        {
            _translate.BeginAnimation(TranslateTransform.YProperty, null);
            _translate.Y = y;
        }

        public void AnimateScroll(double y, TimeSpan delay)
        {
            var anim = new DoubleAnimation(y, ScrollDuration)
            {
                BeginTime = delay,
                EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut },
            };
            _translate.BeginAnimation(TranslateTransform.YProperty, anim, HandoffBehavior.SnapshotAndReplace);
        }

        public void BeginActive()
        {
            _lastWord = -1;
            if (!_wordFill) return;
            for (var i = 0; i < _wordBlocks.Count; i++) _wordBlocks[i].Foreground = UnsungBrush;
        }

        public void ResetProgress()
        {
            _lastWord = -1;
            for (var i = 0; i < _wordBlocks.Count; i++)
            {
                _wordBlocks[i].Foreground = SungBrush;
                _wordBrushes[i] = null;
                if (_wordLifts[i].Y != 0)
                    _wordLifts[i].BeginAnimation(TranslateTransform.YProperty,
                        new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(500))) { EasingFunction = new SineEase() });
            }
            foreach (var d in _dots) d.Opacity = 0.25;
        }

        public void UpdateProgress(TimeSpan position)
        {
            if (IsInterlude)
            {
                UpdateDots(position);
                return;
            }
            if (!_wordFill || _words.Count != _wordBlocks.Count) return;

            var lift = -_fontSize * 0.045;
            for (var i = 0; i < _words.Count; i++)
            {
                var w = _words[i];
                if (position >= w.End)
                {
                    if (i > _lastWord || _wordBrushes[i] != null)
                    {
                        _wordBlocks[i].Foreground = SungBrush;
                        _wordBrushes[i] = null;
                        _wordLifts[i].Y = lift;
                    }
                }
                else if (position >= w.Start)
                {
                    var span = Math.Max(1, (w.End - w.Start).TotalMilliseconds);
                    var p = Math.Clamp((position - w.Start).TotalMilliseconds / span, 0, 1);
                    var brush = _wordBrushes[i] ??= CreateFillBrush();
                    SetFill(brush, p);
                    _wordBlocks[i].Foreground = brush;
                    _wordLifts[i].Y = lift * (1 - Math.Pow(1 - p, 3));
                }
                else
                {
                    break; // later words are still unsung
                }
                _lastWord = Math.Max(_lastWord, i);
            }
        }

        private void UpdateDots(TimeSpan position)
        {
            var total = Math.Max(0.5, (_line.End - _line.Start).TotalSeconds);
            var p = Math.Clamp((position - _line.Start).TotalSeconds / total, 0, 1);
            for (var i = 0; i < _dots.Count; i++)
            {
                var local = Math.Clamp(p * 3 - i, 0, 1);
                _dots[i].Opacity = 0.25 + 0.75 * local;
            }
            if (_inner.RenderTransform is ScaleTransform st)
            {
                // Gentle breathing; collapses as the next line approaches.
                var breathe = 1 + 0.08 * Math.Sin(position.TotalSeconds * Math.PI * 1.2);
                var end = p > 0.92 ? 1 - (p - 0.92) / 0.08 : 1;
                st.ScaleX = st.ScaleY = breathe * Math.Max(0.05, end);
            }
        }

        private static LinearGradientBrush CreateFillBrush() => new()
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            GradientStops =
            {
                new GradientStop(Colors.White, 0),
                new GradientStop(Colors.White, 0),
                new GradientStop(UnsungColor, 0),
                new GradientStop(UnsungColor, 1),
            },
        };

        private static void SetFill(LinearGradientBrush brush, double p)
        {
            // Soft leading edge (~25 % of the word) that sweeps across.
            const double soft = 0.25;
            var edge = p * (1 + soft);
            brush.GradientStops[1].Offset = Math.Clamp(edge - soft, 0, 1);
            brush.GradientStops[2].Offset = Math.Clamp(edge, 0, 1);
        }
    }
}
