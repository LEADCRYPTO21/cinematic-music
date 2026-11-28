using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using CinematicMusic.Core.Lyrics;
using CinematicMusic.Core.Settings;
using CinematicMusic.Services;

namespace CinematicMusic.Controls;

/// <summary>
/// "Messages" lyrics mode, styled like an iPhone (dark mode) text conversation floating in
/// the middle of a black screen:
///  • each lyric line pops in as a chat bubble; lines from the same "sender" group tightly and
///    only the last bubble of a group has a tail
///  • the bubble currently being sung has a glowing outline and its words blur/pop in as sung
///  • a typing bubble with bouncing dots appears right before the next line
///  • the first message of a song is a "card" with the album art and a ♫ caption
///  • only the last few messages stay visible; older ones fade away upward
/// </summary>
public sealed class MessagesLyricsView : Grid
{
    private const int MaxBubbles = 6;

    private static readonly Brush ReceivedBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2E)));
    private static readonly Brush ReceivedText = Frozen(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF7)));
    private static readonly Brush SentBrush = Frozen(new LinearGradientBrush(Color.FromRgb(0x3E, 0x9B, 0xFF), Color.FromRgb(0x0A, 0x7A, 0xFF), 90));
    private static readonly Brush SentTail = Frozen(new SolidColorBrush(Color.FromRgb(0x0A, 0x7A, 0xFF)));
    private static readonly Brush CaptionBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush TypingDotBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)));

    private readonly Grid _column = new() { ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _stack = new() { VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TranslateTransform _push = new();
    private readonly List<Bubble> _bubbles = new();
    private Bubble? _typing;
    private LyricsDocument? _doc;
    private readonly Dictionary<int, bool> _sent = new();     // line index → right side ("sent")
    private readonly Dictionary<int, bool> _grouped = new();  // line index → same sender as previous line
    private int _firstLine = -1;
    private int _shownLine = int.MinValue;
    private double _fontSize = 30;
    private Size _builtFor;
    private BitmapSource? _artwork;
    private string _caption = string.Empty;

    public MessagesLyricsView()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        _stack.RenderTransform = _push;
        _column.Children.Add(_stack);
        _column.OpacityMask = Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 0.10),
                new GradientStop(Color.FromArgb(0xFF, 0, 0, 0), 0.32),
            },
        });
        Children.Add(_column);

        SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - _builtFor.Width) > 1 || Math.Abs(e.NewSize.Height - _builtFor.Height) > 1)
                Reset();
        };
    }

    public FontFamily BubbleFont { get; private set; } = new("Segoe UI Variable Text, Segoe UI");
    public double Scale { get; private set; } = 1.0;
    public bool EstimateWords { get; private set; } = true;
    public bool ThemeColors { get; private set; }
    public LyricsAlignment Alignment { get; private set; }

    /// <summary>How far ahead of the music animations are triggered.</summary>
    public TimeSpan Lead { get; private set; } = TimeSpan.FromMilliseconds(150);

    public void Configure(AppSettings s)
    {
        var font = new FontFamily($"{s.LyricsFont}, Segoe UI Variable Text, Segoe UI");
        var changed = Math.Abs(s.LyricsScale - Scale) > 0.001 || font.Source != BubbleFont.Source ||
                      s.EstimateWordTiming != EstimateWords || s.MessagesThemeColors != ThemeColors || s.LyricsAlignment != Alignment;
        BubbleFont = font;
        Scale = Math.Clamp(s.LyricsScale, 0.5, 2.0);
        EstimateWords = s.EstimateWordTiming;
        ThemeColors = s.MessagesThemeColors;
        Alignment = s.LyricsAlignment;
        Lead = TimeSpan.FromMilliseconds(Math.Clamp(s.MessagesLeadMs, -1000, 2000));
        if (changed) Reset();
    }

    /// <summary>Track info for the first message's "card" (artwork header + caption).</summary>
    public void SetNowPlaying(string title, string artist, BitmapSource? artwork)
    {
        _caption = string.IsNullOrWhiteSpace(artist) ? title : $"{title} · {artist}";
        _artwork = artwork;
    }

    public void SetDocument(LyricsDocument? doc)
    {
        _doc = doc;
        _sent.Clear();
        _grouped.Clear();
        _firstLine = -1;
        if (doc != null) AssignSenders(doc);
        Reset();
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(500))));
    }

    /// <summary>
    /// Decides who "sends" each line. Lines in the same phrase stay with one sender (max two in a
    /// row); a pause, an instrumental break or a full pair hands the conversation to the other side.
    /// </summary>
    private void AssignSenders(LyricsDocument doc)
    {
        var sent = false; // the song "starts" on the received side, like an incoming message
        var run = 0;
        var prevReal = -1;
        var breakSeen = false;
        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (line.IsInterlude)
            {
                breakSeen = true;
                continue;
            }

            if (prevReal >= 0)
            {
                var prev = doc.Lines[prevReal];
                var prevEnd = prev.HasWordTiming ? prev.Words[^1].End : prev.Start + TimeSpan.FromSeconds(Math.Clamp(prev.Text.Length * 0.08 + 0.8, 1.2, 6));
                var pause = doc.IsSynced && (line.Start - prevEnd).TotalSeconds >= 1.6;
                if (breakSeen || pause || run >= 2)
                {
                    sent = !sent;
                    run = 0;
                }
            }
            else
            {
                _firstLine = i;
            }

            _grouped[i] = run > 0;
            _sent[i] = sent;
            run++;
            prevReal = i;
            breakSeen = false;
        }
    }

    private void Reset()
    {
        _builtFor = new Size(ActualWidth, ActualHeight);
        _stack.Children.Clear();
        _bubbles.Clear();
        _typing = null;
        _shownLine = int.MinValue;
        _push.BeginAnimation(TranslateTransform.YProperty, null);
        _push.Y = 0;

        var w = Math.Max(320, ActualWidth);
        var h = Math.Max(240, ActualHeight);
        _fontSize = Math.Max(15, Math.Min(h * 0.034, w * 0.03) * Scale);
        _column.Width = Math.Min(w * 0.5, h * 1.0);
        _column.HorizontalAlignment = Alignment == LyricsAlignment.Left ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        _column.Margin = Alignment == LyricsAlignment.Left ? new Thickness(w * 0.12, 0, 0, 0) : new Thickness(0);
        // Newest message rests a little below the vertical middle of the screen.
        _stack.Margin = new Thickness(_fontSize * 0.5, 0, _fontSize * 0.5, h * 0.36);
    }

    // ------------------------------------------------------------------ per frame

    public void Update(TimeSpan position, TimeSpan duration)
    {
        position += Lead;
        var doc = _doc;
        if (doc is null || doc.Lines.Count == 0 || ActualWidth <= 0) return;

        int active;
        if (doc.IsSynced)
        {
            active = doc.FindLineIndex(position);
        }
        else
        {
            var progress = duration > TimeSpan.Zero ? position.TotalSeconds / duration.TotalSeconds : 0;
            active = Math.Clamp((int)(progress * doc.Lines.Count), 0, doc.Lines.Count - 1);
        }

        var latest = active;
        while (latest >= 0 && doc.Lines[latest].IsInterlude) latest--;
        if (latest < 0) latest = -1;

        if (latest != _shownLine)
        {
            var expectedNext = NextRealLine(_shownLine == int.MinValue ? -1 : _shownLine);
            // Animate only a genuine "next line". Everything else (seek, song restart, the clock
            // jumping back to 0:00 at a song change before the new lyrics arrive) rebuilds;
            // latest == -1 means "before the first line" and must never be added as a bubble.
            if (_shownLine != int.MinValue && latest >= 0 && latest == expectedNext)
                AddBubble(latest, animate: true);
            else
                RebuildTo(latest, position);
            _shownLine = latest;
        }

        if (_bubbles.Count > 0) _bubbles[^1].RevealUpTo(position, doc.IsSynced);
        UpdateTyping(position, latest);
    }

    private int NextRealLine(int after)
    {
        var doc = _doc!;
        for (var i = after + 1; i < doc.Lines.Count; i++)
            if (!doc.Lines[i].IsInterlude) return i;
        return -1;
    }

    private bool IsSent(int line) => _sent.TryGetValue(line, out var s) && s;
    private bool IsGrouped(int line) => _grouped.TryGetValue(line, out var g) && g;

    // ------------------------------------------------------------------ typing indicator

    private void UpdateTyping(TimeSpan position, int latest)
    {
        var doc = _doc!;
        var show = false;
        var next = NextRealLine(latest);
        if (doc.IsSynced && next >= 0)
        {
            var timeToNext = (doc.Lines[next].Start - position).TotalSeconds;
            var currentDone = latest < 0 || _bubbles.Count == 0 || position >= _bubbles[^1].SungUntil + TimeSpan.FromMilliseconds(300);
            show = currentDone && timeToNext > 0.12 && timeToNext <= 2.6;
        }

        if (show && _typing is null)
        {
            var sent = IsSent(next);
            var grouped = _bubbles.Count > 0 && _bubbles[^1].Sent == sent;
            if (grouped) _bubbles[^1].SetTail(false);
            _typing = Bubble.CreateTyping(this, sent, grouped);
            AppendAnimated(_typing, removed: 0);
        }
        else if (!show && _typing != null)
        {
            RemoveTyping(animate: true);
        }

        _typing?.AnimateDots();
    }

    private double RemoveTyping(bool animate)
    {
        var t = _typing;
        if (t is null) return 0;
        _typing = null;
        var h = t.Root.ActualHeight + t.Root.Margin.Top;
        _stack.Children.Remove(t.Root);
        if (_bubbles.Count > 0 && t.Grouped) _bubbles[^1].SetTail(true);
        if (animate)
        {
            var current = _push.Y;
            _push.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(current - h, current, new Duration(TimeSpan.FromMilliseconds(360))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        return h;
    }

    // ------------------------------------------------------------------ bubbles

    private void AddBubble(int lineIndex, bool animate)
    {
        var doc = _doc!;
        var line = doc.Lines[lineIndex];
        var wordFill = doc.IsSynced && (line.HasWordTiming || EstimateWords);
        var sent = IsSent(lineIndex);
        var grouped = _bubbles.Count > 0 && IsGrouped(lineIndex) && _bubbles[^1].Sent == sent;
        var card = lineIndex == _firstLine && _artwork != null;
        var bubble = Bubble.CreateLine(this, line, sent, grouped, wordFill, card ? _artwork : null, card ? _caption : null);

        var removed = _typing != null ? RemoveTyping(animate: false) : 0;

        if (_bubbles.Count > 0)
        {
            _bubbles[^1].SetActive(false, animate);
            if (grouped) _bubbles[^1].SetTail(false);
        }
        _bubbles.Add(bubble);
        bubble.SetActive(true, animate: false);

        if (animate)
        {
            AppendAnimated(bubble, removed);
            if (!wordFill) bubble.RevealAllStaggered();
        }
        else
        {
            _stack.Children.Add(bubble.Root);
            bubble.ShowInstant();
        }

        while (_bubbles.Count > MaxBubbles)
        {
            _stack.Children.Remove(_bubbles[0].Root);
            _bubbles.RemoveAt(0);
        }
        UpdateAging(animate);
    }

    private void AppendAnimated(Bubble bubble, double removed)
    {
        _stack.Children.Add(bubble.Root);
        _stack.UpdateLayout();
        var added = bubble.Root.ActualHeight + bubble.Root.Margin.Top;
        var from = _push.Y + added - removed;
        _push.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(from, 0, new Duration(TimeSpan.FromMilliseconds(480)))
            {
                EasingFunction = new BackEase { Amplitude = 0.18, EasingMode = EasingMode.EaseOut },
            });
        bubble.PopIn();
    }

    private void RebuildTo(int latest, TimeSpan position)
    {
        _stack.Children.Clear();
        _bubbles.Clear();
        _typing = null;
        _push.BeginAnimation(TranslateTransform.YProperty, null);
        _push.Y = 0;
        if (latest < 0) return;

        var doc = _doc!;
        var indices = new List<int>();
        for (var i = latest; i >= 0 && indices.Count < MaxBubbles - 1; i--)
            if (!doc.Lines[i].IsInterlude) indices.Insert(0, i);

        foreach (var i in indices)
        {
            AddBubble(i, animate: false);
            if (i != latest) _bubbles[^1].RevealAllInstant();
        }
        _bubbles[^1].RevealUpTo(position, doc.IsSynced, instant: true);
        UpdateAging(animate: false);
    }

    /// <summary>Only the last few messages stay readable; older ones fade out.</summary>
    private void UpdateAging(bool animate)
    {
        for (var k = 0; k < _bubbles.Count; k++)
        {
            var age = _bubbles.Count - 1 - k;
            var target = age switch { 0 => 1.0, 1 => 0.9, 2 => 0.62, 3 => 0.34, 4 => 0.14, _ => 0.0 };
            var el = _bubbles[k].Root;
            if (animate)
                el.BeginAnimation(OpacityProperty, new DoubleAnimation(target, new Duration(TimeSpan.FromMilliseconds(500))));
            else
            {
                el.BeginAnimation(OpacityProperty, null);
                el.Opacity = target;
            }
        }
    }

    private static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    // ==================================================================================
    // Bubble
    // ==================================================================================

    private sealed class Bubble
    {
        private static readonly Geometry TailGeometry = CreateTail();

        private readonly List<TextBlock> _words = new();
        private readonly List<LyricWord> _timings = new();
        private readonly List<Ellipse> _dots = new();
        private readonly ScaleTransform _pop = new(1, 1);
        private readonly Border _body;
        private readonly Path _tail;
        private readonly SolidColorBrush _outline = new(Color.FromArgb(0xE6, 0xFF, 0xF4, 0xE0)) { Opacity = 0 };
        private readonly bool _wordFill;
        private readonly double _fs;
        private readonly DropShadowEffect _activeGlow;
        private int _revealed;

        private Bubble(MessagesLyricsView owner, bool sent, bool grouped, bool wordFill)
        {
            _fs = owner._fontSize;
            var fs = _fs;
            _wordFill = wordFill;
            // Tight light halo around the outline (no colored haze on the black background).
            _activeGlow = new DropShadowEffect { Color = Color.FromRgb(0xFF, 0xF4, 0xE0), BlurRadius = fs * 0.45, ShadowDepth = 0, Opacity = 0.45, RenderingBias = RenderingBias.Performance };
            Sent = sent;
            Grouped = grouped;
            var theme = ThemeManager.Instance;
            var bg = sent ? (owner.ThemeColors ? theme.AccentGradientBrush : SentBrush) : ReceivedBrush;
            var tailFill = sent ? (owner.ThemeColors ? theme.Accent2Brush : SentTail) : ReceivedBrush;

            Root = new Grid
            {
                HorizontalAlignment = sent ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                MaxWidth = owner._column.Width * 0.8,
                Margin = new Thickness(0, grouped ? fs * 0.16 : fs * 0.6, 0, 0),
                RenderTransformOrigin = sent ? new Point(1, 1) : new Point(0, 1),
                RenderTransform = _pop,
            };

            _tail = new Path
            {
                Data = TailGeometry,
                Stretch = Stretch.Fill,
                Width = fs * 0.62,
                Height = fs * 0.72,
                Fill = tailFill,
                HorizontalAlignment = sent ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = sent ? new Thickness(0, 0, -fs * 0.24, 0) : new Thickness(-fs * 0.24, 0, 0, 0),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = sent ? Transform.Identity : new ScaleTransform(-1, 1),
            };

            _body = new Border
            {
                CornerRadius = new CornerRadius(fs * 0.9),
                Background = bg,
                BorderBrush = _outline,
                BorderThickness = new Thickness(Math.Max(1.2, fs * 0.055)),
                Padding = new Thickness(fs * 0.58, fs * 0.3, fs * 0.58, fs * 0.36),
                MinHeight = fs * 1.55,
            };

            Root.Children.Add(_tail);
            Root.Children.Add(_body);
        }

        public Grid Root { get; }
        public bool Sent { get; }
        public bool Grouped { get; }
        public TimeSpan SungUntil { get; private set; }

        public static Bubble CreateLine(MessagesLyricsView owner, LyricLine line, bool sent, bool grouped, bool wordFill, BitmapSource? cardArt, string? caption)
        {
            var b = new Bubble(owner, sent, grouped, wordFill);
            var fs = owner._fontSize;
            var content = new StackPanel();

            if (cardArt != null)
            {
                // Picture header bleeding to the bubble edges, like a shared photo/map card.
                var pad = b._body.Padding;
                content.Children.Add(new Border
                {
                    Height = fs * 3.4,
                    MinWidth = fs * 9,
                    Margin = new Thickness(-pad.Left, -pad.Top, -pad.Right, fs * 0.3),
                    CornerRadius = new CornerRadius(fs * 0.86, fs * 0.86, 0, 0),
                    Background = new ImageBrush(cardArt) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center },
                });
            }

            var wrap = new WrapPanel();
            var words = line.GetWordsOrEstimate();
            var tokens = words.Count > 0 ? words.Select(w => w.Text).ToList() : line.Text.Split(' ').ToList();
            for (var i = 0; i < tokens.Count; i++)
            {
                var tb = new TextBlock
                {
                    Text = tokens[i],
                    FontFamily = owner.BubbleFont,
                    FontSize = fs,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = sent ? Brushes.White : ReceivedText,
                    Margin = new Thickness(0, 0, fs * 0.24, 0),
                    RenderTransformOrigin = new Point(0.5, 1),
                    RenderTransform = new TransformGroup { Children = { new ScaleTransform(1, 1), new TranslateTransform() } },
                    Opacity = 0,
                };
                TextOptions.SetTextFormattingMode(tb, TextFormattingMode.Ideal);
                b._words.Add(tb);
                if (i < words.Count) b._timings.Add(words[i]);
                wrap.Children.Add(tb);
            }
            content.Children.Add(wrap);

            if (!string.IsNullOrWhiteSpace(caption))
            {
                content.Children.Add(new TextBlock
                {
                    Text = "♫  " + caption,
                    FontFamily = owner.BubbleFont,
                    FontSize = fs * 0.5,
                    Foreground = CaptionBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, fs * 0.08, 0, 0),
                });
            }

            b.SungUntil = words.Count > 0 ? words[^1].End : line.Start + TimeSpan.FromSeconds(1.5);
            b._body.Child = content;
            return b;
        }

        public static Bubble CreateTyping(MessagesLyricsView owner, bool sent, bool grouped)
        {
            var b = new Bubble(owner, sent, grouped, wordFill: false);
            var fs = owner._fontSize;
            var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(fs * 0.08, fs * 0.28, fs * 0.08, fs * 0.28) };
            for (var i = 0; i < 3; i++)
            {
                var d = new Ellipse
                {
                    Width = fs * 0.34,
                    Height = fs * 0.34,
                    Fill = TypingDotBrush,
                    Margin = new Thickness(i == 0 ? 0 : fs * 0.2, 0, 0, 0),
                    RenderTransform = new TranslateTransform(),
                };
                b._dots.Add(d);
                dots.Children.Add(d);
            }
            b._body.Child = dots;
            b._body.MinHeight = 0;
            return b;
        }

        /// <summary>Active = currently being sung: bright outline + accent glow.</summary>
        public void SetActive(bool active, bool animate)
        {
            _body.Effect = active ? _activeGlow : null;
            var to = active ? 1.0 : 0.0;
            if (animate)
                _outline.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(450))));
            else
            {
                _outline.BeginAnimation(Brush.OpacityProperty, null);
                _outline.Opacity = to;
            }
        }

        public void SetTail(bool visible) =>
            _tail.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(visible ? 1 : 0, new Duration(TimeSpan.FromMilliseconds(180))));

        public void PopIn()
        {
            Root.Opacity = 0;
            Root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(80))));
            var pop = new DoubleAnimation(0.4, 1, new Duration(TimeSpan.FromMilliseconds(560)))
            {
                EasingFunction = new ElasticEase { Oscillations = 1, Springiness = 6, EasingMode = EasingMode.EaseOut },
            };
            _pop.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            _pop.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }

        public void ShowInstant()
        {
            _pop.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _pop.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _pop.ScaleX = _pop.ScaleY = 1;
        }

        public void RevealUpTo(TimeSpan position, bool synced, bool instant = false)
        {
            if (!_wordFill || !synced)
            {
                if (instant) RevealAllInstant();
                return;
            }
            while (_revealed < _words.Count && _revealed < _timings.Count && position >= _timings[_revealed].Start)
            {
                if (instant) ShowWord(_words[_revealed]);
                else AnimateWord(_words[_revealed], TimeSpan.Zero);
                _revealed++;
            }
        }

        public void RevealAllStaggered()
        {
            for (var i = _revealed; i < _words.Count; i++)
                AnimateWord(_words[i], TimeSpan.FromMilliseconds(110 + 45 * (i - _revealed)));
            _revealed = _words.Count;
        }

        public void RevealAllInstant()
        {
            for (var i = _revealed; i < _words.Count; i++) ShowWord(_words[i]);
            _revealed = _words.Count;
        }

        private static void ShowWord(TextBlock tb)
        {
            tb.BeginAnimation(UIElement.OpacityProperty, null);
            tb.Opacity = 1;
            tb.Effect = null;
        }

        /// <summary>Word un-blurs and springs up into place.</summary>
        private void AnimateWord(TextBlock tb, TimeSpan delay)
        {
            var fs = _fs;
            tb.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.15, 1, new Duration(TimeSpan.FromMilliseconds(110))) { BeginTime = delay });

            var blur = new BlurEffect { Radius = fs * 0.25, RenderingBias = RenderingBias.Performance };
            tb.Effect = blur;
            var unblur = new DoubleAnimation(fs * 0.25, 0, new Duration(TimeSpan.FromMilliseconds(200))) { BeginTime = delay };
            unblur.Completed += (_, _) => tb.Effect = null;
            blur.BeginAnimation(BlurEffect.RadiusProperty, unblur);

            if (tb.RenderTransform is TransformGroup g && g.Children[0] is ScaleTransform s && g.Children[1] is TranslateTransform t)
            {
                var spring = new BackEase { Amplitude = 0.55, EasingMode = EasingMode.EaseOut };
                var grow = new DoubleAnimation(0.6, 1, new Duration(TimeSpan.FromMilliseconds(380))) { BeginTime = delay, EasingFunction = spring };
                s.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
                s.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
                t.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(fs * 0.4, 0, new Duration(TimeSpan.FromMilliseconds(420))) { BeginTime = delay, EasingFunction = spring });
            }
        }

        public void AnimateDots()
        {
            var t = Environment.TickCount64 / 1000.0;
            for (var i = 0; i < _dots.Count; i++)
            {
                var phase = ((t * 2.2 - i * 0.2) % 1.0 + 1.0) % 1.0;
                var bounce = phase < 0.4 ? Math.Sin(phase / 0.4 * Math.PI) : 0;
                if (_dots[i].RenderTransform is TranslateTransform tr) tr.Y = -bounce * _dots[i].Height * 0.55;
                _dots[i].Opacity = 0.4 + 0.6 * bounce;
            }
        }

        private static Geometry CreateTail()
        {
            var g = Geometry.Parse("M0,0 L4.5,0 C4.5,4.5 6.5,8.2 10,10 C6,10.4 2.2,9.6 0,8 Z");
            g.Freeze();
            return g;
        }
    }
}
