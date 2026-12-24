using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;

namespace Keyzx;

public partial class TrayMenuWindow : Window
{
    private readonly Action _showAction;
    private readonly Action _exitAction;
    private readonly UpdateService _updateService;
    private readonly DispatcherTimer _outsideTimer;
    private bool _closing;
    private bool _checking;

    public TrayMenuWindow(Action showAction, Action exitAction, UpdateService updateService)
    {
        _showAction = showAction ?? throw new ArgumentNullException(nameof(showAction));
        _exitAction = exitAction ?? throw new ArgumentNullException(nameof(exitAction));
        _updateService = updateService ?? throw new ArgumentNullException(nameof(updateService));
        InitializeComponent();

        _outsideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _outsideTimer.Tick += OnOutsideTimerTick;
        Deactivated += OnDeactivated;
        KeyDown += OnKeyDown;
        Closed += OnClosed;
    }

    public void PlayEntrance()
    {
        UpdateLayout();
        PlaceAtCursor();

        RootBorder.Opacity = 0;
        var shift = new TranslateTransform(0, 8);
        RootBorder.RenderTransform = shift;

        var opacity = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        RootBorder.BeginAnimation(UIElement.OpacityProperty, opacity);

        var slide = new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        shift.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void PlaceAtCursor()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0 || double.IsNaN(ActualHeight))
        {
            return;
        }

        var mousePos = System.Windows.Forms.Cursor.Position;
        var dpi = VisualTreeHelper.GetDpi(this);
        var mouseX = mousePos.X / dpi.DpiScaleX;
        var mouseY = mousePos.Y / dpi.DpiScaleY;
        var screen = System.Windows.Forms.Screen.FromPoint(mousePos);
        var area = screen.WorkingArea;
        var left = area.Left / dpi.DpiScaleX;
        var top = area.Top / dpi.DpiScaleY;
        var right = area.Right / dpi.DpiScaleX;
        var bottom = area.Bottom / dpi.DpiScaleY;

        var x = Math.Max(left, Math.Min(mouseX - ActualWidth, right - ActualWidth));
        var y = Math.Max(top, Math.Min(mouseY - ActualHeight, bottom - ActualHeight));
        Left = x;
        Top = y;
    }

    private void OnShowClick(object sender, RoutedEventArgs e)
    {
        CloseMenu();
        _showAction();
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        _closing = true;
        CloseMenu();
        _exitAction();
    }

    private async void OnCheckUpdateClick(object sender, MouseButtonEventArgs e)
    {
        if (_checking)
        {
            return;
        }

        _checking = true;
        _updateService.InstallOnExit = false;
        UpdateCard.Visibility = Visibility.Collapsed;
        UpdateProgress.Value = 0;
        UpdateProgressValue.Text = string.Empty;
        UpdateStatusValue.Text = "Checking…";

        try
        {
            var info = await _updateService.CheckForUpdateAsync();
            if (info == null)
            {
                UpdateStatusValue.Text = "Up to date";
                return;
            }

            UpdateStatusValue.Text = "Downloading…";
            var progress = new Progress<double>(value =>
            {
                UpdateProgress.Value = value;
                UpdateProgressValue.Text = $"{(int)Math.Round(value * 100)}%";
            });
            await _updateService.DownloadAndStageAsync(info, progress);
            ShowUpdateCard(info);
        }
        catch (Exception ex)
        {
            UpdateStatusValue.Text = "Check failed";
            UpdateCard.ToolTip = ex.Message;
        }
        finally
        {
            _checking = false;
        }
    }

    private void ShowUpdateCard(UpdateInfo info)
    {
        UpdateVersionText.Text = "Version " + info.Version;
        UpdateNotesText.Text = string.IsNullOrWhiteSpace(info.Notes) ? "No release notes." : info.Notes;
        UpdateProgress.Value = 1;
        UpdateProgressValue.Text = "100%";
        UpdateStatusValue.Text = "Ready · installs on shutdown";
        UpdateCard.Visibility = Visibility.Visible;
    }

    private void OnUpdateNowClick(object sender, RoutedEventArgs e)
    {
        try
        {
            UpdateNowButton.IsEnabled = false;
            DeferButton.IsEnabled = false;
            _updateService.InstallOnExit = false;
            _updateService.InstallAndRestart();
            _exitAction();
        }
        catch (Exception ex)
        {
            UpdateStatusValue.Text = "Failed";
            UpdateCard.ToolTip = ex.Message;
            UpdateNowButton.IsEnabled = true;
            DeferButton.IsEnabled = true;
        }
    }

    private void OnDeferClick(object sender, RoutedEventArgs e)
    {
        _updateService.InstallOnExit = true;
        UpdateStatusValue.Text = "On shutdown";
        CloseMenu();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (_closing)
        {
            return;
        }

        _outsideTimer.Stop();
        _outsideTimer.Start();
    }

    private void OnOutsideTimerTick(object? sender, EventArgs e)
    {
        _outsideTimer.Stop();
        if (!_closing && IsVisible)
        {
            CloseMenu();
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        CloseMenu();
    }

    private void CloseMenu()
    {
        _outsideTimer.Stop();
        Close();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closing = true;
        _outsideTimer.Stop();
    }

    private void OnSourceInitialized(object sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var blur = new DWM_BLURBEHIND
        {
            dwFlags = 1,
            fEnable = true,
            fTransitionOnMaximized = false
        };
        DwmEnableBlurBehindWindow(hwnd, ref blur);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_BLURBEHIND
    {
        public uint dwFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fEnable;
        public IntPtr hRgn;
        [MarshalAs(UnmanagedType.Bool)] public bool fTransitionOnMaximized;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, ref DWM_BLURBEHIND blurBehind);
}
