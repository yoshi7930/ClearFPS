using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClearFPS.Views;

/// <summary>
/// Blender で制作したアニメーション動画 (splash.mp4) を再生するスプラッシュ画面
/// </summary>
public partial class SplashWindow : Window
{
    private readonly DispatcherTimer _failsafeTimer;
    private bool _isClosing;

    public event Action? SplashFinished;

    public SplashWindow()
    {
        InitializeComponent();

        // 動画終了イベントが発火しない環境でも確実に閉じるフェイルセーフ
        _failsafeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(2600)
        };
        _failsafeTimer.Tick += (_, _) => BeginFadeOutAndClose();

        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        string assetsDir = Path.Combine(AppContext.BaseDirectory, "Assets");
        string posterPath = Path.Combine(assetsDir, "splash_poster.png");
        string videoPath = Path.Combine(assetsDir, "splash.mp4");

        if (File.Exists(posterPath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(posterPath, UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                PosterImage.Source = bmp;
            }
            catch
            {
                // ポスター読み込み失敗は無視
            }
        }

        _failsafeTimer.Start();

        if (File.Exists(videoPath))
        {
            try
            {
                SplashVideo.Source = new Uri(videoPath, UriKind.Absolute);
                SplashVideo.Play();
                StatusText.Text = "Starting ClearFPS v1.1...";
                return;
            }
            catch
            {
                // 動画再生失敗時はポスター表示のまま短時間で終了
            }
        }

        _failsafeTimer.Interval = TimeSpan.FromMilliseconds(1200);
    }

    private void SplashVideo_MediaEnded(object sender, RoutedEventArgs e)
    {
        BeginFadeOutAndClose();
    }

    private void SplashVideo_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        _failsafeTimer.Interval = TimeSpan.FromMilliseconds(1000);
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // クリックでスプラッシュをスキップ可能
        BeginFadeOutAndClose();
    }

    private void BeginFadeOutAndClose()
    {
        if (_isClosing) return;
        _isClosing = true;
        _failsafeTimer.Stop();

        var fadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        fadeOut.Completed += (_, _) =>
        {
            try
            {
                SplashVideo.Stop();
                SplashVideo.Close();
            }
            catch
            {
                // 無視
            }

            Close();
            SplashFinished?.Invoke();
        };

        BeginAnimation(OpacityProperty, fadeOut);
    }
}
