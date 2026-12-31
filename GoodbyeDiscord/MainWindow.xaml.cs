using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GoodbyeDiscord.Services;
using GoodbyeDiscord.ViewModels;

namespace GoodbyeDiscord;

public partial class MainWindow : Window
{
    private const int HotkeyIdToggle = 0x4744;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint VkG = 0x47;
    private const int WmHotkey = 0x0312;

    private readonly MainViewModel _vm;
    private HwndSource? _hwndSource;
    private bool _hotkeyRegistered;
    private bool _forceExit;

    public MainWindow(MainViewModel viewModel)
    {
        _vm = viewModel;
        DataContext = viewModel;
        InitializeComponent();

        var tray = NotificationService.Instance;
        tray.SetDoubleClickAction(ShowFromTray);
        tray.SetMenu(
            ("Show", ShowFromTray),
            ("ToggleConnection", () => { if (_vm.ToggleCommand.CanExecute(null)) _vm.ToggleCommand.Execute(null); }),
            ("Exit", ExitApplication));

        _vm.PropertyChanged += OnViewModelChanged;
        Activated += (_, _) => UpdatePacketFieldPause();
        Deactivated += (_, _) => UpdatePacketFieldPause();
        IsVisibleChanged += (_, _) =>
        {
            _vm.SetWindowVisibility(IsVisible);
            UpdatePacketFieldPause();
        };
    }

    public void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        _vm.SetWindowVisibility(true);
        UpdatePacketFieldPause();
    }

    private void ExitApplication()
    {
        _forceExit = true;
        Close();
    }

    private void UpdatePacketFieldPause()
    {
        PacketCanvas.IsPaused = !IsVisible || _vm.IsSettingsOpen || !IsActive;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsRunning):
                AnimateConnection(_vm.IsRunning);
                break;
            case nameof(MainViewModel.IsSettingsOpen):
                AnimateSettings(_vm.IsSettingsOpen);
                UpdatePacketFieldPause();
                break;
        }
    }

    // ── Motion ────────────────────────────────────────────

    private static bool MotionEnabled => SystemParameters.ClientAreaAnimation;

    private static void Animate(IAnimatable target, DependencyProperty property, double to, double seconds, IEasingFunction? ease = null, double? from = null)
        => target.BeginAnimation(property, new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromSeconds(MotionEnabled ? seconds : 0),
            EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut },
        });

    /// <summary>The connected colour floods the window from the switch, or drains back into it.</summary>
    private void AnimateConnection(bool on)
    {
        var ease = new CubicEase { EasingMode = on ? EasingMode.EaseOut : EasingMode.EaseInOut };
        Animate(FloodScale, ScaleTransform.ScaleXProperty, on ? 1 : 0, on ? 0.55 : 0.35, ease);
        Animate(FloodScale, ScaleTransform.ScaleYProperty, on ? 1 : 0, on ? 0.55 : 0.35, ease);

        if (on && MotionEnabled)
        {
            Animate(PulseScale, ScaleTransform.ScaleXProperty, 2.2, 0.7, from: 1);
            Animate(PulseScale, ScaleTransform.ScaleYProperty, 2.2, 0.7, from: 1);
            Animate(Pulse, OpacityProperty, 0, 0.7, from: 0.75);
        }

        Animate(StatusShift, TranslateTransform.YProperty, 0, 0.3, new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut }, from: MotionEnabled ? 12 : 0);
        Animate(StatusText, OpacityProperty, 1, 0.25, from: 0);
    }

    private void AnimateSettings(bool open)
    {
        if (open)
        {
            SettingsPanel.Visibility = Visibility.Visible;
            SettingsScroll.ScrollToTop();
        }

        var width = ActualWidth > 0 ? ActualWidth : Width;
        var slide = new DoubleAnimation(open ? 0 : width, TimeSpan.FromSeconds(MotionEnabled ? 0.34 : 0))
        {
            From = open ? width : null,
            EasingFunction = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn },
        };
        if (!open)
        {
            slide.Completed += (_, _) =>
            {
                if (!_vm.IsSettingsOpen) SettingsPanel.Visibility = Visibility.Collapsed;
            };
        }
        SettingsShift.BeginAnimation(TranslateTransform.XProperty, slide);
        Animate(HomeShift, TranslateTransform.XProperty, open ? -70 : 0, 0.34);
        HomeView.IsEnabled = !open;
    }

    // ── Window chrome & Global Hotkey ─────────────────────

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        const int cornerPreference = 33;
        var round = 2;
        _ = DwmSetWindowAttribute(handle, cornerPreference, ref round, sizeof(int));

        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProc);
        _hotkeyRegistered = RegisterHotKey(handle, HotkeyIdToggle, ModControl | ModAlt, VkG);
        if (!_hotkeyRegistered)
            Logger.Debug("[Hotkey] Could not register global hotkey Ctrl+Alt+G (already in use).");

        if (_vm.IsRunning) AnimateConnection(true);
        UpdatePacketFieldPause();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyIdToggle)
        {
            if (_vm.ToggleCommand.CanExecute(null))
                _vm.ToggleCommand.Execute(null);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Settings.CloseToTray)
        {
            Hide();
            _vm.SetWindowVisibility(false);
            return;
        }
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_forceExit && _vm.Settings.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            _vm.SetWindowVisibility(false);
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        if (ctrl && e.Key == Key.T)
        {
            if (_vm.ToggleCommand.CanExecute(null)) _vm.ToggleCommand.Execute(null);
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.OemComma)
        {
            if (_vm.OpenSettingsCommand.CanExecute(null)) _vm.OpenSettingsCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.F11)
        {
            WindowState = WindowState.Minimized;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _vm.IsSettingsOpen)
        {
            if (_vm.CloseSettingsCommand.CanExecute(null)) _vm.CloseSettingsCommand.Execute(null);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            Hide();
            _vm.SetWindowVisibility(false);
        }
        base.OnStateChanged(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_hotkeyRegistered && _hwndSource != null)
        {
            _ = UnregisterHotKey(_hwndSource.Handle, HotkeyIdToggle);
            _hotkeyRegistered = false;
        }
        _hwndSource?.RemoveHook(WndProc);
        _vm.PropertyChanged -= OnViewModelChanged;
        base.OnClosed(e);
        System.Windows.Application.Current.Shutdown();
    }

    // ── Numeric fields ────────────────────────────────────

    private void NumericOnly_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Space) e.Handled = true;
    }

    private void NumericOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        => e.Handled = !InputValidator.IsDigitsOnly(e.Text);

    private void NumericOnly_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(typeof(string)) is not string text || !InputValidator.IsDigitsOnly(text))
            e.CancelCommand();
    }
}
