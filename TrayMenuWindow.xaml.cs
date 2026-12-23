using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Keyzx;

public partial class TrayMenuWindow : Window
{
    private readonly Action _showAction;
    private readonly Action _exitAction;
    private readonly DispatcherTimer _outsideTimer;
    private bool _closing;

    public TrayMenuWindow(Action showAction, Action exitAction)
    {
        _showAction = showAction ?? throw new ArgumentNullException(nameof(showAction));
        _exitAction = exitAction ?? throw new ArgumentNullException(nameof(exitAction));
        InitializeComponent();

        _outsideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _outsideTimer.Tick += OnOutsideTimerTick;
        Deactivated += OnDeactivated;
        KeyDown += OnKeyDown;
        Closed += OnClosed;
    }

    public void PlayEntrance()
    {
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

    private void OnShowClick(object sender, RoutedEventArgs e)
    {
        CloseMenu();
        _showAction();
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        CloseMenu();
        _exitAction();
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
            dwFlags = 1, // DWM_BB_ENABLE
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
