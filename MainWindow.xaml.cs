using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Keys = System.Windows.Forms.Keys;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using Color = System.Windows.Media.Color;
using DrawingIcon = System.Drawing.Icon;
using Button = System.Windows.Controls.Button;
using Point = System.Windows.Point;
using NotifyIcon = System.Windows.Forms.NotifyIcon;
using DrawingBitmap = System.Drawing.Bitmap;
using WpfApplication = System.Windows.Application;
using WpfPath = System.Windows.Shapes.Path;

namespace Keyzx;

public partial class MainWindow : Window
{
    private const string OsuProcessName = "osu!";

    private enum KeyCaptureTarget
    {
        Key1,
        Key2
    }

    private readonly KeyboardRemapper _remapper;
    private readonly UpdateService _updateService = new();
    private readonly DispatcherTimer _focusTimer;
    private readonly NotifyIcon _trayIcon;
    private TrayMenuWindow? _trayMenu;
    private bool _allowActualExit;
    private bool _cleanedUp;
    private KeyCaptureTarget? _captureTarget;
    private Keys _key1 = Keys.A;
    private Keys _key2 = Keys.D;
    private bool _hookStarted;
    private bool _isDarkTheme;
    private bool _paused;
    private bool _targetFocused;

    public MainWindow()
    {
        InitializeComponent();
        ApplyTheme(isDark: false);

        _remapper = new KeyboardRemapper(_key1, _key2, OsuProcessName, SendMode.Random);
        _remapper.StateChanged += OnRemapperStateChanged;
        _remapper.Error += OnRemapperError;

        _focusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _focusTimer.Tick += (_, _) => _remapper.CheckForeground();
        SettingsPopup.Closed += (_, _) =>
        {
            _captureTarget = null;
            UpdateKeyButtons();
        };

        _trayIcon = new NotifyIcon { Text = "Keyzx" };
        try
        {
            _trayIcon.Icon = CreateTrayIcon();
        }
        catch
        {
            _trayIcon.Icon = System.Drawing.SystemIcons.Application;
        }

        _trayIcon.MouseClick += OnTrayMouseClick;
        _trayIcon.Visible = true;

        Loaded += OnLoaded;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Cleanup();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => StartHook();

    private void StartHook()
    {
        if (_hookStarted)
        {
            return;
        }

        try
        {
            _remapper.Start();
            _hookStarted = true;
            _focusTimer.Start();
        }
        catch (Exception ex)
        {
            _focusTimer.Stop();
            OnRemapperError($"Could not start Keyzx: {ex.Message}");
        }

        UpdateUi(_remapper.IsPaused, _remapper.IsTargetFocused);
    }

    private void OnStatusClick(object sender, RoutedEventArgs e) => ToggleRemapping();

    private void ToggleRemapping()
    {
        if (!ApplySettings())
        {
            return;
        }

        if (!_hookStarted)
        {
            StartHook();
            return;
        }

        _remapper.TogglePause();
    }

    private bool ApplySettings()
    {
        if (_key1 == Keys.None || _key2 == Keys.None)
        {
            OnRemapperError("Choose valid keys for Key 1 and Key 2.");
            return false;
        }

        var processName = OsuProcessName;

        try
        {
            _remapper.UpdateSettings(_key1, _key2, processName, SendMode.Random);
            ErrorText.Text = string.Empty;
            SettingsErrorText.Text = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            OnRemapperError(ex.Message);
            return false;
        }
    }

    private void OnKeyCaptureClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }

        _captureTarget = string.Equals(button.Tag as string, "Key2", StringComparison.Ordinal)
            ? KeyCaptureTarget.Key2
            : KeyCaptureTarget.Key1;
        UpdateKeyButtons();
        button.Focus();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_captureTarget == null)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            _captureTarget = null;
            UpdateKeyButtons();
            e.Handled = true;
            return;
        }

        // Keep Tab available for keyboard navigation and cancel capture.
        if (e.Key == Key.Tab)
        {
            _captureTarget = null;
            UpdateKeyButtons();
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.None)
        {
            return;
        }

        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        if (virtualKey == 0)
        {
            return;
        }

        var capturedKey = (Keys)virtualKey;
        if (_captureTarget.Value == KeyCaptureTarget.Key1)
        {
            _key1 = capturedKey;
        }
        else
        {
            _key2 = capturedKey;
        }

        _captureTarget = null;
        UpdateKeyButtons();
        e.Handled = true;
        ApplySettings();
    }

    private void UpdateKeyButtons()
    {
        Key1Button.Content = _captureTarget == KeyCaptureTarget.Key1 ? "Press key…" : _key1.ToString();
        Key2Button.Content = _captureTarget == KeyCaptureTarget.Key2 ? "Press key…" : _key2.ToString();
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        InstallUpdateButton.Visibility = Visibility.Collapsed;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateProgressBar.Value = 0;
        UpdateStatusText.Text = "Checking for updates...";

        try
        {
            var info = await _updateService.CheckForUpdateAsync();
            if (info == null)
            {
                UpdateProgressBar.Visibility = Visibility.Collapsed;
                UpdateStatusText.Text = "You're up to date.";
                return;
            }

            UpdateStatusText.Text = $"Version {info.Version} found. Downloading...";
            var progress = new Progress<double>(value => UpdateProgressBar.Value = value);
            await _updateService.DownloadAndStageAsync(info, progress);
            UpdateProgressBar.Value = 1;
            UpdateStatusText.Text = $"Version {info.Version} is ready to install.";
            InstallUpdateButton.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            UpdateStatusText.Text = ex.Message;
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void OnInstallUpdateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            InstallUpdateButton.IsEnabled = false;
            _updateService.InstallOnExit = false;
            _updateService.InstallAndRestart();
            ExitApplication();
        }
        catch (Exception ex)
        {
            InstallUpdateButton.IsEnabled = true;
            UpdateStatusText.Text = ex.Message;
        }
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (!SettingsPopup.IsOpen)
        {
            var buttonOffset = SettingsButton.TranslatePoint(new Point(0, 0), MainBorder).X;
            SettingsPopup.HorizontalOffset = 18 - buttonOffset;
        }

        SettingsPopup.IsOpen = !SettingsPopup.IsOpen;
    }

    private void OnSettingsCloseClick(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = false;
    }

    private void OnThemeToggleClick(object sender, RoutedEventArgs e)
    {
        ApplyTheme(!_isDarkTheme);
    }

    private void ApplyTheme(bool isDark)
    {
        _isDarkTheme = isDark;

        if (isDark)
        {
            SetBrush("WindowBrush", Rgb(18, 19, 22));
            SetBrush("TextBrush", Rgb(244, 244, 245));
            SetBrush("MutedBrush", Rgb(139, 143, 152));
            SetBrush("FieldBrush", Rgb(27, 29, 34));
            SetBrush("FieldBorderBrush", Rgb(43, 46, 53));
            SetBrush("PopupBrush", Rgb(27, 29, 34));
            SetBrush("HoverBrush", Rgb(38, 40, 46));
            SetBrush("SelectedBrush", Rgb(52, 42, 73));
            SetBrush("ScrollTrackBrush", Rgb(23, 24, 28));
            SetBrush("ScrollThumbBrush", Rgb(63, 63, 70));
            SetBrush("ErrorBrush", Rgb(248, 113, 113));
            SetBrush("AccentBrush", Rgb(139, 92, 246));
        }
        else
        {
            SetBrush("WindowBrush", Rgb(247, 247, 248));
            SetBrush("TextBrush", Rgb(24, 24, 27));
            SetBrush("MutedBrush", Rgb(113, 113, 122));
            SetBrush("FieldBrush", Rgb(255, 255, 255));
            SetBrush("FieldBorderBrush", Rgb(212, 212, 216));
            SetBrush("PopupBrush", Rgb(255, 255, 255));
            SetBrush("HoverBrush", Rgb(240, 240, 242));
            SetBrush("SelectedBrush", Rgb(237, 233, 254));
            SetBrush("ScrollTrackBrush", Rgb(244, 244, 245));
            SetBrush("ScrollThumbBrush", Rgb(212, 212, 216));
            SetBrush("ErrorBrush", Rgb(220, 38, 38));
            SetBrush("AccentBrush", Rgb(124, 58, 237));
        }

        ThemeSunIcon.Visibility = isDark ? Visibility.Visible : Visibility.Collapsed;
        ThemeMoonIcon.Visibility = isDark ? Visibility.Collapsed : Visibility.Visible;
        ThemeToggleButton.ToolTip = isDark ? "Switch to light theme" : "Switch to dark theme";
        UpdateStatusAppearance();
    }

    private void SetBrush(string key, Color color) => Resources[key] = new SolidColorBrush(color);

    private static Color Rgb(byte red, byte green, byte blue) => Color.FromRgb(red, green, blue);

    private void OnRemapperStateChanged(bool paused, bool targetFocused)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => UpdateUi(paused, targetFocused)));
            return;
        }

        UpdateUi(paused, targetFocused);
    }

    private void UpdateUi(bool paused, bool targetFocused)
    {
        _paused = paused;
        _targetFocused = targetFocused;
        UpdateStatusAppearance();
    }

    private void UpdateStatusAppearance()
    {
        if (!_hookStarted)
        {
            StatusDot.Fill = new SolidColorBrush(Rgb(113, 118, 128));
            StatusText.Text = "Hook unavailable";
            StatusText.Foreground = new SolidColorBrush(Rgb(113, 118, 128));
            StatusButton.ToolTip = "Hook unavailable - click to retry";
            return;
        }

        var statusColor = _paused ? Rgb(251, 191, 36) : Rgb(74, 222, 128);
        StatusDot.Fill = new SolidColorBrush(statusColor);
        StatusText.Text = _paused ? "Paused" : "Active";
        StatusText.Foreground = new SolidColorBrush(statusColor);
        StatusButton.ToolTip = _paused
            ? "Paused - click to resume"
            : _targetFocused ? "Active - target focused - click to pause" : "Active - target not focused - click to pause";
    }

    private void OnRemapperError(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnRemapperError(message)));
            return;
        }

        ErrorText.Text = message;
        SettingsErrorText.Text = message;
        Console.Error.WriteLine(message);
    }

    private void OnTrayMouseClick(object? sender, System.Windows.Forms.MouseEventArgs e)
    {
        if (e.Button != System.Windows.Forms.MouseButtons.Left
            && e.Button != System.Windows.Forms.MouseButtons.Right)
        {
            return;
        }

        if (_trayMenu?.IsVisible == true)
        {
            _trayMenu.Close();
            return;
        }

        OpenTrayMenu();
    }

    private void OpenTrayMenu()
    {
        _trayMenu?.Close();
        var menu = new TrayMenuWindow(ToggleVisibility, ExitApplication, _updateService);
        _trayMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_trayMenu, menu))
            {
                _trayMenu = null;
            }
        };
        menu.Show();
        menu.Activate();
        menu.PlayEntrance();
    }

    private void HideToTray()
    {
        SettingsPopup.IsOpen = false;
        Hide();
        _trayIcon.Visible = true;
    }

    private void RestoreFromTray()
    {
        Show();
        Activate();
    }

    private void ToggleVisibility()
    {
        if (IsVisible)
        {
            HideToTray();
        }
        else
        {
            RestoreFromTray();
        }
    }

    private void ExitApplication()
    {
        if (_updateService.InstallOnExit && _updateService.HasStagedUpdate)
        {
            try
            {
                _updateService.InstallAndRestart();
            }
            catch (Exception ex)
            {
                OnRemapperError($"Update installation failed: {ex.Message}");
                return;
            }
        }

        _allowActualExit = true;
        _trayMenu?.Close();
        Cleanup();
        WpfApplication.Current.Shutdown();
    }

    private void Cleanup()
    {
        if (_cleanedUp)
        {
            return;
        }

        _cleanedUp = true;
        _focusTimer.Stop();
        _remapper.Dispose();
        _trayMenu?.Close();
        _trayIcon.Dispose();
    }

    private static DrawingIcon CreateTrayIcon()
    {
        const int size = 64;
        var root = new Grid { Width = size, Height = size };
        var tile = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(16),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Rgb(91, 140, 255), 0),
                    new GradientStop(Rgb(139, 92, 246), 1)
                }
            },
            Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 0, Opacity = 0.3 }
        };

        tile.Child = new WpfPath
        {
            Data = Geometry.Parse("M18,16V48M18,32L44,16M18,32L46,48"),
            Width = 44,
            Height = 44,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Colors.White),
            StrokeThickness = 6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };
        root.Children.Add(tile);

        root.Children.Add(new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = new SolidColorBrush(Rgb(74, 222, 128)),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = System.Windows.VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 5, 5),
            Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.35 }
        });

        root.Measure(new System.Windows.Size(size, size));
        root.Arrange(new System.Windows.Rect(0, 0, size, size));
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        stream.Position = 0;
        using var drawingBitmap = new DrawingBitmap(stream);
        var handle = drawingBitmap.GetHicon();
        try
        {
            return (DrawingIcon)DrawingIcon.FromHandle(handle).Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnTitleBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // DragMove can fail if the mouse button was already released.
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowActualExit)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        Cleanup();
        base.OnClosing(e);
    }
}
