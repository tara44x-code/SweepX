using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace SweepX;

/// <summary>Plays the animated SweepX intro once (click to skip), then closes.</summary>
public sealed class SplashWindow : Window
{
    private readonly Image _img = new() { Stretch = Stretch.UniformToFill };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private int _frame;
    private bool _closing;

    public SplashWindow()
    {
        Title = "SweepX";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = 640;
        Height = 360;
        Topmost = true;
        Background = Brushes.Black;
        Cursor = System.Windows.Input.Cursors.Hand;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/SweepX.ico"));

        var credit = new TextBlock
        {
            Text = "تطوير: مهند سات لنك",
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xEC, 0xEC, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 16),
            Opacity = 0,
            Effect = new DropShadowEffect { Color = Color.FromRgb(0xFF, 0x2B, 0xD6), BlurRadius = 14, ShadowDepth = 0 },
        };
        var grid = new Grid();
        grid.Children.Add(_img);
        grid.Children.Add(credit);
        Content = grid;

        _img.Source = IntroFrames.All[0];
        MouseLeftButtonUp += (_, _) => Finish();
        _timer.Tick += (_, _) =>
        {
            _frame++;
            if (_frame < IntroFrames.Count) _img.Source = IntroFrames.All[_frame];
            if (_frame == 8) credit.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(600)));
            if (_frame >= IntroFrames.Count + 12) Finish();
        };
        Loaded += (_, _) => _timer.Start();
    }

    private void Finish()
    {
        if (_closing) return;
        _closing = true;
        _timer.Stop();
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300));
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
    }
}
