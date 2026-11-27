using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CinematicMusic.Services;

namespace CinematicMusic.Windows;

/// <summary>Briefly shows a big glowing number on each monitor.</summary>
public sealed class IdentifyWindow : Window
{
    private IdentifyWindow(MonitorInfo monitor)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Background = Brushes.Black;
        Opacity = 0;

        var theme = ThemeManager.Instance;
        Content = new Border
        {
            BorderBrush = theme.EdgeBrush,
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(24),
            Child = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = (monitor.Index + 1).ToString(),
                        FontSize = 150,
                        FontWeight = FontWeights.Bold,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Effect = theme.TextGlow,
                    },
                    new TextBlock
                    {
                        Text = monitor.FriendlyName,
                        FontSize = 20,
                        Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                },
            },
        };

        var size = (int)(380 * monitor.Scale);
        var b = monitor.Bounds;
        var rect = new Int32Rect(b.X + (b.Width - size) / 2, b.Y + (b.Height - size) / 2, size, size);
        SourceInitialized += (_, _) => WindowPlacement.Place(this, rect);
        Loaded += (_, _) =>
        {
            WindowPlacement.Place(this, rect);
            BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames
            {
                KeyFrames =
                {
                    new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(250))),
                    new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2200))),
                    new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2700))),
                },
            });
            var close = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2800) };
            close.Tick += (_, _) =>
            {
                close.Stop();
                Close();
            };
            close.Start();
        };
    }

    public static void ShowAll(IEnumerable<MonitorInfo> monitors)
    {
        foreach (var m in monitors) new IdentifyWindow(m).Show();
    }
}
