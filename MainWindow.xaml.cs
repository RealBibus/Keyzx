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
using Process = System.Diagnostics.Process;
using SelectionChangedEventArgs = System.Windows.Controls.SelectionChangedEventArgs;
using DrawingIcon = System.Drawing.Icon;
using Button = System.Windows.Controls.Button;
using Point = System.Windows.Point;
using NotifyIcon = System.Windows.Forms.NotifyIcon;
using DrawingBitmap = System.Drawing.Bitmap;
using WpfApplication = System.Windows.Application;

namespace Keyzx;

public partial class MainWindow : Window
{
    private sealed class ProcessListItem
    {
        public ProcessListItem(string name, ImageSource? icon)
        {
            Name = name;
            Icon = icon;
        }

        public string Name { get; }
        public ImageSource? Icon { get; }
        public override string ToString() => Name;
    }

    private enum KeyCaptureTarget
    {
        Key1,
        Key2
    }

    private readonly KeyboardRemapper _remapper;
    private readonly DispatcherTimer _focusTimer;
    private readonly NotifyIcon _trayIcon;
    private TrayMenuWindow? _trayMenu;
    private bool _allowActualExit;
    private bool _cleanedUp;
    private KeyCaptureTarget? _captureTarget;
    private Keys _key1 = Keys.A;
    private Keys _key2 = Keys.D;
    private bool _hookStarted;
    private bool _suppressProcessEvents;
    private bool _isDarkTheme;
    private bool _paused;
    private bool _targetFocused;

    public MainWindow()
    {
        InitializeComponent();
        ApplyTheme(isDark: false);

        _remapper = new KeyboardRemapper(_key1, _key2, ProcessNameComboBox.Text, SendMode.Random);
        _remapper.StateChanged += OnRemapperStateChanged;
        _remapper.Error += OnRemapperError;

        _focusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _focusTimer.Tick += (_, _) => _remapper.CheckForeground();

        ProcessNameComboBox.SelectionChanged += OnProcessSelectionChanged;
        ProcessNameComboBox.LostKeyboardFocus += OnProcessNameLostKeyboardFocus;
        ProcessNameComboBox.KeyDown += OnProcessNameKeyDown;
        RefreshProcessList();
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

        var processName = ProcessNameComboBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(processName) && ProcessNameComboBox.SelectedItem is ProcessListItem selectedProcess)
        {
            processName = selectedProcess.Name;
        }

        if (string.IsNullOrWhiteSpace(processName))
        {
            OnRemapperError("Enter a process name.");
            return false;
        }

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

    private void OnProcessSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_suppressProcessEvents)
        {
            ApplySettings();
        }
    }

    private void OnProcessNameLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplySettings();

    private void OnProcessNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplySettings();
            e.Handled = true;
        }
    }

    private void OnRefreshProcessesClick(object sender, RoutedEventArgs e) => RefreshProcessList();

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

    private void RefreshProcessList()
    {
        var currentName = ProcessNameComboBox.Text.Trim();
        var processItems = new SortedDictionary<string, ProcessListItem>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        // MainWindowHandle filters out background and console-only processes.
                        if (process.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(process.ProcessName))
                        {
                            continue;
                        }

                        var name = process.ProcessName;
                        if (!processItems.ContainsKey(name))
                        {
                            processItems.Add(name, new ProcessListItem(name, LoadProcessIcon(process)));
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        // The process exited while its window was being inspected.
                    }
                    catch (Win32Exception)
                    {
                        // Access to some system processes can be denied.
                    }
                    catch (NotSupportedException)
                    {
                        // Some remote or otherwise unsupported processes have no window info.
                    }
                }
            }
        }
        catch (Exception ex)
        {
            OnRemapperError($"Could not refresh processes: {ex.Message}");
        }

        _suppressProcessEvents = true;
        try
        {
            ProcessNameComboBox.ItemsSource = processItems.Values.ToArray();
            // Keep manually entered names, including names without .exe.
            ProcessNameComboBox.Text = currentName;
        }
        finally
        {
            _suppressProcessEvents = false;
        }
    }

    private static ImageSource? LoadProcessIcon(Process process)
    {
        try
        {
            var fileName = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return null;
            }

            using var icon = DrawingIcon.ExtractAssociatedIcon(fileName);
            if (icon == null)
            {
                return null;
            }

            var image = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch
        {
            // A process can be inaccessible or have no extractable icon.
            return null;
        }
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

        ThemeToggleButton.Content = isDark ? "☀" : "☾";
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
        var menu = new TrayMenuWindow(ToggleVisibility, ExitApplication);
        _trayMenu = menu;

        var cursor = System.Windows.Forms.Cursor.Position;
        var area = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
        menu.Left = Math.Max(area.Left, Math.Min(cursor.X - menu.Width, area.Right - menu.Width));
        menu.Top = Math.Max(area.Top, Math.Min(cursor.Y - menu.Height, area.Bottom - menu.Height));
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
        var glow = new Ellipse
        {
            Width = 46,
            Height = 46,
            Fill = new SolidColorBrush(Rgb(124, 58, 237)),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            Effect = new BlurEffect { Radius = 7 }
        };
        root.Children.Add(glow);

        var label = new TextBlock
        {
            Text = "K",
            Foreground = new SolidColorBrush(Color.FromRgb(255, 255, 255)),
            FontSize = 28,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };
        root.Children.Add(label);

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
