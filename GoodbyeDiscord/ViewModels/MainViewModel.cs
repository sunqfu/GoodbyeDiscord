using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using System.Windows.Input;
using System.Windows.Threading;
using GoodbyeDiscord.Models;
using GoodbyeDiscord.Services;
using ToolTipIcon = System.Windows.Forms.ToolTipIcon;

namespace GoodbyeDiscord.ViewModels
{
    public sealed class MainViewModel : ViewModelBase, IDisposable
    {
        private const string AppDisplayName = "Goodbye Discord";
        private const int MaxRestartsPerWindow = 3;
        private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(6);

        private readonly SettingsService _settingsService = new();
        private readonly GoodbyeDpiService _goodbyedpi = new();
        private readonly ZapretEngineService _zapret = new();
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
        private readonly DispatcherTimer _clock;
        private readonly DispatcherTimer _toastTimer;
        private readonly DispatcherTimer _updateTimer;

        private IDpiEngine ActiveEngine =>
            string.Equals(Settings.PreferredEngine, "zapret", StringComparison.OrdinalIgnoreCase) && _zapret.IsAvailable
                ? _zapret
                : _goodbyedpi;

        private string _activeArgumentSignature = "";
        private DateTime _connectedAt;
        private bool _wantRunning;
        private int _restartAttempts;
        private DateTime _restartWindowStart;
        private bool _autostartApplied;
        private bool _isWindowVisible = true;
        private bool _disposed;
        private string? _lastNetworkFingerprint;
        private CancellationTokenSource? _finderCts;
        private CancellationTokenSource? _networkReconnectCts;
        private CancellationTokenSource? _unexpectedRestartCts;
        private CancellationTokenSource? _healthCts;

        private UpdateService.UpdateInfo? _update;
        private string? _stagedUpdate;

        public MainViewModel()
        {
            _settingsService.Load();
            ApplyLogLevel();
            LocalizationService.Instance.CurrentLanguage = Settings.Language;
            _autostartApplied = Settings.LaunchOnStart;
            _goodbyedpi.UnexpectedExit += OnUnexpectedExit;
            _zapret.UnexpectedExit += OnUnexpectedExit;

            Presets = new ObservableCollection<Preset>(PresetService.GetPresets());
            foreach (var custom in PresetImportExportService.LoadCustom()) Presets.Add(Starred(custom));
            _selectedPreset = Presets.FirstOrDefault(Settings.Matches);
            ProfileHistory = ProfileHistoryService.Load();
            _hasRollbackAvailable = UpdateService.HasPreviousFiles(AppPaths.AppBaseDirectory);
            _lastNetworkFingerprint = NetworkContextService.GetCurrentNetworkFingerprint();

            ToggleCommand = new RelayCommand(async _ => await ToggleAsync(), _ => !IsBusy);
            OpenSettingsCommand = new RelayCommand(_ => IsSettingsOpen = true, _ => !IsBusy);
            CloseSettingsCommand = new RelayCommand(async _ => await CloseSettingsAsync());
            ResetSettingsCommand = new RelayCommand(async _ => await ResetSettingsAsync());
            FindProfileCommand = new RelayCommand(async _ => await FindProfileAsync(), _ => !IsBusy);
            CancelFinderCommand = new RelayCommand(_ => CancelFinder(), _ => IsFindingProfile);
            CheckUpdateCommand = new RelayCommand(async _ => await CheckForUpdateAsync(manual: true), _ => !IsUpdating);
            InstallUpdateCommand = new RelayCommand(async _ => await InstallUpdateAsync(hidden: false), _ => !IsUpdating && !IsBusy);
            ImportPresetsCommand = new RelayCommand(_ => ImportPresets());
            ExportPresetsCommand = new RelayCommand(_ => ExportPresets());
            DeleteCustomPresetCommand = new RelayCommand(_ => DeleteSelectedCustomPreset(), _ => CanDeleteSelectedPreset);
            OpenLogFolderCommand = new RelayCommand(_ => OpenLogFolder());
            ExportDiagnosticsCommand = new RelayCommand(async _ => await ExportDiagnosticsAsync(), _ => !IsBusy);
            CopyDiagnosticsCommand = new RelayCommand(_ => CopyDiagnostics());
            RepairWinDivertCommand = new RelayCommand(async _ => await RepairWinDivertAsync(), _ => !IsBusy);
            CheckHealthCommand = new RelayCommand(async _ => await CheckHealthAsync(), _ => !IsCheckingHealth);
            RollbackUpdateCommand = new RelayCommand(async _ => await RollbackUpdateAsync(), _ => HasRollbackAvailable && !IsBusy && !IsUpdating);

            _clock = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
                (_, _) => OnPropertyChanged(nameof(StatusDetail)), _dispatcher) { IsEnabled = false };
            _toastTimer = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Background,
                (_, _) => HideToast(), _dispatcher) { IsEnabled = false };
            _updateTimer = new DispatcherTimer(UpdateInterval, DispatcherPriority.Background,
                async (_, _) => { if (Settings.CheckForUpdates && UpdateService.IsConfigured) await CheckForUpdateAsync(manual: false); }, _dispatcher) { IsEnabled = false };

            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        /// <summary>Runs once after launch, whether or not the window is shown.</summary>
        public async Task InitializeAsync(bool autostarted, bool forceActivate)
        {
            _ = Task.Run(() =>
            {
                UpdateService.CleanUp();
                RefreshRollbackAvailability();
            });

            if (Settings.LaunchOnStart) await ApplyAutostartAsync();
            if (Settings.ActivateOnStart || forceActivate) await StartAsync(userInitiated: true);

            if (!UpdateService.IsConfigured) return;

            _updateTimer.Start();
            if (!Settings.CheckForUpdates) return;
            await CheckForUpdateAsync(manual: false);
        }

        public async Task HandleCliCommandAsync(string command)
        {
            if (_disposed || string.IsNullOrWhiteSpace(command)) return;
            if (command.Equals("connect", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsRunning && !IsBusy) await StartAsync(userInitiated: true);
            }
            else if (command.Equals("disconnect", StringComparison.OrdinalIgnoreCase))
            {
                if (IsRunning && !IsBusy) await StopAsync();
            }
            else if (command.Equals("toggle", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsBusy) await ToggleAsync();
            }
            else if (command.StartsWith("profile:", StringComparison.OrdinalIgnoreCase))
            {
                var targetName = command[8..].Trim();
                var match = Presets.FirstOrDefault(p =>
                    p.Name.TrimStart('★', ' ').Equals(targetName, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    SelectedPreset = match;
                    if (!IsRunning && !IsBusy) await StartAsync(userInitiated: true);
                }
            }
        }

        public void SetWindowVisibility(bool visible)
        {
            _isWindowVisible = visible;
            _clock.IsEnabled = IsRunning && _isWindowVisible;
            if (visible) OnPropertyChanged(nameof(StatusDetail));
        }

        private void ApplyLogLevel()
        {
            Logger.MinLevel = Settings.VerboseLogging
                ? Logger.Level.Debug
                :
#if DEBUG
                Logger.Level.Debug;
#else
                Logger.Level.Info;
#endif
        }

        private void RefreshRollbackAvailability()
        {
            var available = UpdateService.HasPreviousFiles(AppPaths.AppBaseDirectory);
            _dispatcher.InvokeAsync(() =>
            {
                if (_disposed) return;
                if (SetProperty(ref _hasRollbackAvailable, available, nameof(HasRollbackAvailable)))
                    CommandManager.InvalidateRequerySuggested();
            });
        }

        private static string L(string key) => LocalizationService.Instance[key];
        private static string L(string key, params object[] args) => string.Format(L(key), args);

        // ── Commands ──────────────────────────────────────────

        public ICommand ToggleCommand { get; }
        public ICommand OpenSettingsCommand { get; }
        public ICommand CloseSettingsCommand { get; }
        public ICommand ResetSettingsCommand { get; }
        public ICommand FindProfileCommand { get; }
        public ICommand CancelFinderCommand { get; }
        public ICommand CheckUpdateCommand { get; }
        public ICommand InstallUpdateCommand { get; }
        public ICommand ImportPresetsCommand { get; }
        public ICommand ExportPresetsCommand { get; }
        public ICommand DeleteCustomPresetCommand { get; }
        public ICommand OpenLogFolderCommand { get; }
        public ICommand ExportDiagnosticsCommand { get; }
        public ICommand CopyDiagnosticsCommand { get; }
        public ICommand RepairWinDivertCommand { get; }
        public ICommand CheckHealthCommand { get; }
        public ICommand RollbackUpdateCommand { get; }

        // ── State ─────────────────────────────────────────────

        public SettingsFile Settings => _settingsService.Data;
        public ObservableCollection<Preset> Presets { get; }
        public IReadOnlyList<ProfileHistoryEntry> ProfileHistory { get; private set; }
        public List<LanguageInfo> AvailableLanguages => LocalizationService.Instance.AvailableLanguages;
        public IReadOnlyList<string> TargetProfiles => ["All Sites", "Custom", "Discord", "Gaming", "Social"];
        public IReadOnlyList<string> AvailableEngines => _zapret.IsAvailable
            ? ["goodbyedpi", "zapret"]
            : ["goodbyedpi"];

        public bool CanDeleteSelectedPreset => _selectedPreset != null && _selectedPreset.Name.StartsWith("★ ", StringComparison.Ordinal);

        private bool _hasRollbackAvailable;
        public bool HasRollbackAvailable => _hasRollbackAvailable;

        public string VersionText => $"{AppDisplayName} {UpdateService.CurrentVersion}";
        public bool IsUpdateConfigured => UpdateService.IsConfigured;
        public string ActiveModeText => Settings.TargetedMode ? L("ModeTargetedBadge") : L("ModeAllSitesBadge");
        public string ActivePresetName => _selectedPreset?.Name ?? L("CustomProfile");

        public string SelectedEngine
        {
            get => Settings.PreferredEngine;
            set
            {
                if (string.IsNullOrWhiteSpace(value) || Settings.PreferredEngine == value) return;
                Settings.PreferredEngine = value;
                OnPropertyChanged();
                TrySave();
            }
        }

        private bool _isRunning;
        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                if (!SetProperty(ref _isRunning, value)) return;
                _connectedAt = DateTime.UtcNow;
                _clock.IsEnabled = value && _isWindowVisible;
                RefreshStatus();
                UpdateTrayStatus();
            }
        }

        private void UpdateTrayStatus() =>
            NotificationService.Instance.SetStatus($"{AppDisplayName}: {L(IsRunning ? "Connected" : "Disconnected")}");

        private ConnectionHealth _connectionHealth = ConnectionHealth.Unknown;
        public ConnectionHealth ConnectionHealth
        {
            get => _connectionHealth;
            private set
            {
                if (!SetProperty(ref _connectionHealth, value)) return;
                OnPropertyChanged(nameof(ConnectionHealthText));
            }
        }

        public string ConnectionHealthText => ConnectionHealth switch
        {
            ConnectionHealth.Healthy => L("HealthHealthy"),
            ConnectionHealth.Degraded => L("HealthDegraded"),
            _ => L("HealthUnknown"),
        };

        private int _healthSuccessful;
        private int _healthTotal;
        private bool _voiceUdpReachable;
        private bool? _dnsPoisoningSuspected;
        public string HealthDetail
        {
            get
            {
                if (!IsRunning) return L("HealthDisconnected");
                if (IsCheckingHealth) return L("HealthChecking");
                var baseText = L("HealthDetail", _healthSuccessful, _healthTotal);
                var suffix = _voiceUdpReachable ? " • UDP OK" : "";
                if (_dnsPoisoningSuspected == true) suffix += " • DNS!";
                return baseText + suffix;
            }
        }

        private bool _isCheckingHealth;
        public bool IsCheckingHealth
        {
            get => _isCheckingHealth;
            private set
            {
                if (!SetProperty(ref _isCheckingHealth, value)) return;
                OnPropertyChanged(nameof(HealthDetail));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (!SetProperty(ref _isBusy, value)) return;
                RefreshStatus();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private bool _isFindingProfile;
        public bool IsFindingProfile
        {
            get => _isFindingProfile;
            private set
            {
                if (!SetProperty(ref _isFindingProfile, value)) return;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private string? _finderStatus;
        public string StatusTitle =>
            _finderStatus != null ? L("FinderTitle") :
            IsBusy && _wantRunning ? L("Connecting") :
            L(IsRunning ? "Connected" : "Disconnected");

        public string StatusDetail =>
            _finderStatus ?? (IsBusy ? (_wantRunning ? L("ConnectingDetail") : "") :
            IsRunning ? L("ConnectedFor", FormatElapsed(DateTime.UtcNow - _connectedAt)) : L("PressToConnect"));

        private static string FormatElapsed(TimeSpan t) =>
            t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

        private void RefreshStatus()
        {
            OnPropertyChanged(nameof(StatusTitle));
            OnPropertyChanged(nameof(StatusDetail));
            OnPropertyChanged(nameof(ActiveModeText));
            OnPropertyChanged(nameof(ActivePresetName));
            OnPropertyChanged(nameof(HealthDetail));
        }

        private bool _isSettingsOpen;
        public bool IsSettingsOpen
        {
            get => _isSettingsOpen;
            private set
            {
                if (!SetProperty(ref _isSettingsOpen, value)) return;
                OnPropertyChanged(nameof(ShowUpdateBanner));
            }
        }

        public bool ShowUpdateBanner => IsUpdateAvailable && !IsSettingsOpen;

        public string SelectedLanguage
        {
            get => Settings.Language;
            set
            {
                if (value == null || Settings.Language == value) return;
                Settings.Language = value;
                LocalizationService.Instance.CurrentLanguage = value;
                OnPropertyChanged();
                RefreshStatus();
                UpdateTrayStatus();
                TrySave();
            }
        }

        public string SelectedTargetProfile
        {
            get => Settings.TargetProfile;
            set
            {
                if (string.IsNullOrWhiteSpace(value) || Settings.TargetProfile == value) return;
                Settings.TargetProfile = value;
                Settings.TargetedMode = value is not ("All Sites" or "Custom");
                Settings.TargetSites = value switch
                {
                    "Discord" => string.Join('\n',
                        "discord.com", "discord.gg", "discordapp.com", "discordapp.net", "discord.media",
                        "discordcdn.com", "discord.app", "discordstatus.com", "dis.gd",
                        "discord.co", "discord.new", "discord.gift", "discord.gifts", "discord.store",
                        "discord.dev", "discordsays.com", "discordactivities.com", "discord-activities.com",
                        "discordpartygames.com"),
                    "Gaming" => "roblox.com\nrbxcdn.com\ndiscord.com\ndiscord.gg\nsteampowered.com\nsteamcommunity.com",
                    "Social" => "discord.com\ndiscord.gg\nyoutube.com\nwattpad.com\npastebin.com\nreddit.com",
                    _ => Settings.TargetSites,
                };
                OnPropertyChanged();
                OnPropertyChanged(nameof(ActiveModeText));
                TrySave();
            }
        }

        private Preset? _selectedPreset;
        public Preset? SelectedPreset
        {
            get => _selectedPreset;
            set
            {
                if (!SetProperty(ref _selectedPreset, value) || value == null) return;
                Settings.UsePreset(value);
                OnPropertyChanged(nameof(ActivePresetName));
                OnPropertyChanged(nameof(CanDeleteSelectedPreset));
                CommandManager.InvalidateRequerySuggested();
                if (!IsSettingsOpen) _ = CommitSafeAsync();
            }
        }

        private async Task CommitSafeAsync()
        {
            try { await CommitAsync(); }
            catch (Exception ex)
            {
                Logger.Error("Failed to apply preset change.", ex);
                ShowToast(L("StartFailed", DescribeDriverError(ex)));
            }
        }

        // ── Toast ─────────────────────────────────────────────

        private string _toast = "";
        public string Toast { get => _toast; private set => SetProperty(ref _toast, value); }

        private bool _isToastVisible;
        public bool IsToastVisible { get => _isToastVisible; private set => SetProperty(ref _isToastVisible, value); }

        public void ShowToast(string message)
        {
            Toast = message;
            IsToastVisible = true;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void HideToast()
        {
            _toastTimer.Stop();
            IsToastVisible = false;
        }

        // ── Connection ────────────────────────────────────────

        private async Task ToggleAsync()
        {
            if (IsBusy) return;
            if (IsRunning)
            {
                await StopAsync();
                Notify(L("Disconnected"), ToolTipIcon.Info);
            }
            else
            {
                await StartAsync(userInitiated: true);
            }
        }

        private async Task StartAsync(bool userInitiated)
        {
            if (IsBusy) return;

            if (Settings.AutoPauseOnVpn)
            {
                var vpn = NetworkContextService.GetActiveVpnAdapterName();
                if (vpn != null)
                {
                    var vpnMsg = L("VpnConflictPaused", vpn);
                    Logger.Info($"[Network] {vpnMsg}");
                    ShowToast(vpnMsg);
                    return;
                }
            }

            CancelUnexpectedRestart();
            _wantRunning = true;
            IsBusy = true;
            if (userInitiated) _restartAttempts = 0;

            try
            {
                var (arguments, signature) = await Task.Run(BuildActiveArgumentsAndSignature);
                var engine = ActiveEngine;
                await Task.Run(() =>
                {
                    // Stop the other engine if switching engines.
                    if (!ReferenceEquals(engine, _goodbyedpi)) _goodbyedpi.Stop();
                    if (!ReferenceEquals(engine, _zapret)) _zapret.Stop();
                    engine.Start(arguments);
                });
                _activeArgumentSignature = signature;
                IsRunning = true;
                ConnectionHealth = ConnectionHealth.Unknown;
                _ = CheckConnectionHealthAsync(manual: false);

                if (_selectedPreset != null)
                    _ = Task.Run(() => NetworkContextService.RememberPresetForCurrentNetwork(_selectedPreset.Name));

                if (userInitiated && Settings.LaunchDiscordOnConnect)
                    _ = Task.Run(DiscordLauncherService.TryLaunchIfNotRunning);

                Notify(L("Connected"), ToolTipIcon.Info);
            }
            catch (Exception ex)
            {
                Logger.Error("Error starting DPI bypass.", ex);
                _wantRunning = false;
                IsRunning = false;
                var message = App.IsAdmin
                    ? L("StartFailed", DescribeDriverError(ex))
                    : L("NotAdminWarning");
                ShowToast(message);
                Notify(message, ToolTipIcon.Error);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task StopAsync()
        {
            if (IsBusy) return;
            CancelUnexpectedRestart();
            CancelHealthCheck();
            _wantRunning = false;
            IsBusy = true;
            try
            {
                await Task.Run(() =>
                {
                    _goodbyedpi.Stop();
                    _zapret.Stop();
                });
            }
            finally
            {
                IsRunning = false;
                ConnectionHealth = ConnectionHealth.Unknown;
                _healthSuccessful = 0;
                _healthTotal = 0;
                _voiceUdpReachable = false;
                _dnsPoisoningSuspected = null;
                OnPropertyChanged(nameof(HealthDetail));
                IsBusy = false;
            }
        }

        private (List<string> Arguments, string Signature) BuildActiveArgumentsAndSignature()
        {
            var targetPath = GoodbyeDpiService.WriteTargetList(Settings);
            var engine = ActiveEngine;
            var args = ReferenceEquals(engine, _zapret)
                ? ZapretEngineService.BuildArguments(Settings, targetPath)
                : GoodbyeDpiService.BuildArguments(Settings, targetPath);

            // Include normalized TargetSites content hash + EngineId so editing TargetSites
            // or switching engines while connected always triggers a live restart.
            var targetContentHash = "";
            if (Settings.TargetedMode)
            {
                var hosts = InputValidator.ParseHosts(Settings.TargetSites);
                var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', hosts)));
                targetContentHash = Convert.ToHexString(bytes);
            }
            var signature = $"{engine.EngineId}\0{string.Join('\0', args)}\0{targetContentHash}";
            return (args, signature);
        }

        private static void Notify(string message, ToolTipIcon icon)
        {
            if (System.Windows.Application.Current?.MainWindow?.IsVisible == true) return;
            NotificationService.Instance.ShowNotification(AppDisplayName, message, icon);
        }

        private static string DescribeDriverError(Exception ex)
        {
            if (ex is PlatformNotSupportedException)
                return L("DriverErrorArm64");

            var text = ex.Message;
            var nativeCode = ex is System.ComponentModel.Win32Exception win32
                ? win32.NativeErrorCode
                : ex.InnerException is System.ComponentModel.Win32Exception innerWin32
                    ? innerWin32.NativeErrorCode
                    : 0;
            if (nativeCode == 5 || text.Contains("access denied", StringComparison.OrdinalIgnoreCase))
                return L("DriverErrorAccessDenied");
            if (nativeCode == 577 || text.Contains("577", StringComparison.OrdinalIgnoreCase) || text.Contains("signature", StringComparison.OrdinalIgnoreCase))
                return L("DriverErrorSignature");
            if (nativeCode == 740 || text.Contains("740", StringComparison.OrdinalIgnoreCase))
                return L("DriverErrorElevation");
            if (nativeCode == 2 || text.Contains("not found", StringComparison.OrdinalIgnoreCase))
                return L("DriverErrorMissingFiles");
            return text;
        }

        private void OnNetworkChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(
            () => ScheduleReconnect(TimeSpan.FromSeconds(2), "network change"));

        private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) =>
            _dispatcher.InvokeAsync(() => ScheduleReconnect(TimeSpan.FromSeconds(2), "network availability change"));

        private void ScheduleReconnect(TimeSpan delay, string reason)
        {
            if (_disposed || !_wantRunning || !IsRunning) return;
            var prev = _networkReconnectCts;
            var next = new CancellationTokenSource();
            _networkReconnectCts = next;
            if (prev != null)
            {
                try { prev.Cancel(); } catch { }
            }
            _ = ReconnectAfterDelayAsync(next, delay, reason);
        }

        private async Task ReconnectAfterDelayAsync(CancellationTokenSource cts, TimeSpan delay, string reason)
        {
            var token = cts.Token;
            try
            {
                await Task.Delay(delay, token);
                if (_disposed || !_wantRunning || !IsRunning || token.IsCancellationRequested) return;

                if (Settings.AutoPauseOnVpn)
                {
                    var vpn = NetworkContextService.GetActiveVpnAdapterName();
                    if (vpn != null)
                    {
                        Logger.Info($"[Network] VPN '{vpn}' detected; pausing bypass.");
                        await StopAsync();
                        ShowToast(L("VpnConflictPaused", vpn));
                        return;
                    }
                }

                // Debounce unrelated virtual adapter churn when network fingerprint hasn't changed on address events.
                var fp = NetworkContextService.GetCurrentNetworkFingerprint();
                if (reason == "network change" && fp != null && fp == _lastNetworkFingerprint)
                {
                    Logger.Debug("[Reliability] Ignoring virtual/unchanged network adapter event.");
                    return;
                }
                var networkChanged = fp != null && fp != _lastNetworkFingerprint;
                _lastNetworkFingerprint = fp;

                if (networkChanged)
                {
                    var remembered = NetworkContextService.GetPreferredPresetForCurrentNetwork();
                    if (!string.IsNullOrWhiteSpace(remembered))
                    {
                        var match = Presets.FirstOrDefault(p => p.Name.Equals(remembered, StringComparison.OrdinalIgnoreCase));
                        if (match != null && !ReferenceEquals(match, _selectedPreset))
                        {
                            Logger.Info($"[Network] Auto-switching to remembered profile '{match.Name}' for this network.");
                            _selectedPreset = match;
                            Settings.UsePreset(match);
                            OnPropertyChanged(nameof(SelectedPreset));
                            OnPropertyChanged(nameof(ActivePresetName));
                            TrySave();
                        }
                    }
                }

                Logger.Info($"[Reliability] {reason}; refreshing DNS and connection.");
                GoodbyeDpiService.FlushDns();
                await StartAsync(userInitiated: false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            finally
            {
                if (ReferenceEquals(_networkReconnectCts, cts))
                    _networkReconnectCts = null;
                cts.Dispose();
            }
        }

        private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e) => _dispatcher.InvokeAsync(() =>
        {
            if (e.Mode != PowerModes.Resume) return;
            ScheduleReconnect(TimeSpan.FromSeconds(3), "system resume");
        });

        private void CancelHealthCheck()
        {
            var cts = _healthCts;
            _healthCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
            }
        }

        private async Task CheckConnectionHealthAsync(bool manual = false)
        {
            if (manual && !IsRunning)
            {
                ShowToast(L("HealthDisconnected"));
                return;
            }
            if (IsCheckingHealth) return;

            CancelHealthCheck();
            var cts = new CancellationTokenSource();
            _healthCts = cts;
            var token = cts.Token;

            IsCheckingHealth = true;
            if (manual)
            {
                ConnectionHealth = ConnectionHealth.Unknown;
                ShowToast(L("HealthChecking"));
            }

            try
            {
                var result = await HealthCheckService.CheckAsync(token);
                if (!IsRunning || token.IsCancellationRequested) return;
                _healthSuccessful = result.Successful;
                _healthTotal = result.Total;
                _voiceUdpReachable = result.VoiceUdpReachable;
                _dnsPoisoningSuspected = result.DnsPoisoningSuspected;
                ConnectionHealth = result.Health;
                OnPropertyChanged(nameof(HealthDetail));
                if (result.Health == ConnectionHealth.Degraded)
                {
                    var message = L("HealthDegraded");
                    ShowToast(manual ? L("HealthCheckResult", result.Successful, result.Total) : message);
                    Notify(message, ToolTipIcon.Warning);
                }
                else if (manual)
                {
                    ShowToast(L("HealthCheckResult", result.Successful, result.Total));
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Logger.Warn("[Health] Connection health check failed.", ex);
                if (manual) ShowToast(L("HealthCheckFailed", ex.Message));
            }
            finally
            {
                if (ReferenceEquals(_healthCts, cts))
                    _healthCts = null;
                cts.Dispose();
                IsCheckingHealth = false;
            }
        }

        private Task CheckHealthAsync() => CheckConnectionHealthAsync(manual: true);

        private void CancelUnexpectedRestart()
        {
            var cts = _unexpectedRestartCts;
            _unexpectedRestartCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
            }
        }

        private void OnUnexpectedExit(object? sender, GoodbyeDpiExitedEventArgs e) => _dispatcher.InvokeAsync(async () =>
        {
            if (_disposed || !_wantRunning) return;
            IsRunning = false;
            ConnectionHealth = ConnectionHealth.Unknown;
            _healthSuccessful = 0;
            _healthTotal = 0;
            _voiceUdpReachable = false;
            _dnsPoisoningSuspected = null;
            OnPropertyChanged(nameof(HealthDetail));
            var message = L("GoodbyeDpiCrashed", e.ExitCode);
            ShowToast(message);
            Notify(message, ToolTipIcon.Warning);

            if (!Settings.AutoRestartOnCrash) return;
            var now = DateTime.UtcNow;
            if (now - _restartWindowStart > RestartWindow)
            {
                _restartWindowStart = now;
                _restartAttempts = 0;
            }
            if (_restartAttempts >= MaxRestartsPerWindow)
            {
                Logger.Warn("[Watchdog] Restart limit reached.");
                var limitMsg = L("WatchdogLimitReached");
                ShowToast(limitMsg);
                Notify(limitMsg, ToolTipIcon.Error);
                return;
            }

            _restartAttempts++;
            CancelUnexpectedRestart();
            var cts = new CancellationTokenSource();
            _unexpectedRestartCts = cts;
            var token = cts.Token;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, _restartAttempts)), token);
                if (_wantRunning && !IsRunning && !_disposed && !token.IsCancellationRequested)
                    await StartAsync(userInitiated: false);
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (ReferenceEquals(_unexpectedRestartCts, cts))
                    _unexpectedRestartCts = null;
                cts.Dispose();
            }
        });

        // ── Profile finder ────────────────────────────────────

        private void CancelFinder()
        {
            try { _finderCts?.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        private async Task FindProfileAsync()
        {
            if (IsSettingsOpen && !await CloseSettingsAsync()) return;
            if (IsBusy) return;

            var wasRunning = IsRunning;
            if (wasRunning) await StopAsync();
            IsBusy = true;
            IsFindingProfile = true;
            _finderCts = new CancellationTokenSource();
            Preset? best = null;
            var finderScore = 0;
            var finderCompleted = false;
            string message;
            try
            {
                var candidates = PresetService.GetPresets();
                var progress = new Progress<(int Index, Preset Preset)>(p =>
                {
                    if (!IsBusy) return;
                    _finderStatus = $"{p.Preset.Name} ({p.Index + 1}/{candidates.Count})";
                    RefreshStatus();
                });
                (best, var score) = await ProfileFinder.FindAsync(_goodbyedpi, candidates, progress, Settings, _finderCts.Token);
                finderScore = score;
                finderCompleted = true;
                message = best != null
                    ? L("FinderDone", best.Name, score, ProfileFinder.MaxScore)
                    : L("NoProfileSucceeded");
            }
            catch (OperationCanceledException)
            {
                Logger.Info("[Finder] Cancelled by user.");
                best = null;
                message = L("FinderCancelled");
            }
            catch (Exception ex)
            {
                Logger.Error("[Finder] Failed.", ex);
                best = null;
                message = App.IsAdmin ? L("StartFailed", DescribeDriverError(ex)) : L("NotAdminWarning");
            }
            finally
            {
                _finderCts?.Dispose();
                _finderCts = null;
                _finderStatus = null;
                IsFindingProfile = false;
                IsBusy = false;
            }

            if (finderCompleted)
            {
                ProfileHistoryService.Record(best?.Name ?? L("NoProfileSucceeded"), finderScore, ProfileFinder.MaxScore);
                ProfileHistory = ProfileHistoryService.Load();
                OnPropertyChanged(nameof(ProfileHistory));
            }

            if (best != null)
            {
                Settings.UsePreset(best);
                SyncSelectedPreset();
                TrySave();
            }
            if (best != null || wasRunning) await StartAsync(userInitiated: true);
            ShowToast(message);
        }

        // ── Settings ──────────────────────────────────────────

        private async Task<bool> CloseSettingsAsync()
        {
            var error = ValidateSettings();
            if (error != null)
            {
                ShowToast(error);
                return false;
            }
            HideToast();
            IsSettingsOpen = false;
            ApplyLogLevel();
            SyncSelectedPreset();
            await CommitAsync();
            return true;
        }

        private async Task CommitAsync()
        {
            TrySave();
            if (Settings.LaunchOnStart != _autostartApplied) await ApplyAutostartAsync();
            if (IsRunning && !IsBusy)
            {
                var (_, nextSignature) = await Task.Run(BuildActiveArgumentsAndSignature);
                if (nextSignature != _activeArgumentSignature)
                    await StartAsync(userInitiated: true);
            }
        }

        private async Task ApplyAutostartAsync()
        {
            var enabled = Settings.LaunchOnStart;
            try
            {
                await Task.Run(() => AutostartService.Apply(enabled));
                _autostartApplied = enabled;
            }
            catch (Exception ex)
            {
                Logger.Error("[Autostart] Could not update the scheduled task.", ex);
                ShowToast(L("AutostartFailed"));
            }
        }

        private void SyncSelectedPreset()
        {
            _selectedPreset = Presets.FirstOrDefault(Settings.Matches);
            OnPropertyChanged(nameof(SelectedPreset));
            OnPropertyChanged(nameof(ActivePresetName));
            OnPropertyChanged(nameof(ActiveModeText));
            OnPropertyChanged(nameof(CanDeleteSelectedPreset));
            CommandManager.InvalidateRequerySuggested();
        }

        private bool TrySave()
        {
            try
            {
                _settingsService.Save();
                return true;
            }
            catch (Exception ex)
            {
                ShowToast(L("ErrorSavingSettings", ex.Message));
                return false;
            }
        }

        private string? ValidateSettings()
        {
            static bool Bad(string value, Func<string?, bool> check) => !string.IsNullOrWhiteSpace(value) && !check(value);

            if (Bad(Settings.Modeset, InputValidator.IsModeset)) return L("ValidationModeset");
            if (Bad(Settings.TTL, InputValidator.IsTtl)) return L("ValidationTtl");
            if (!InputValidator.TryNormalizeExtraArgs(Settings.ExtraArgs, out _)) return L("ValidationExtraArgs");
            if (InputValidator.HasTtlConflict(Settings.TTL, Settings.ExtraArgs)) return L("ValidationTtlConflict");
            if (Bad(Settings.V4Address, InputValidator.IsIp)) return L("ValidationIpV4");
            if (Bad(Settings.V6Address, InputValidator.IsIp)) return L("ValidationIpV6");
            if (Bad(Settings.V4Port, InputValidator.IsPort)) return L("ValidationPortV4");
            if (Bad(Settings.V6Port, InputValidator.IsPort)) return L("ValidationPortV6");
            if (!string.IsNullOrWhiteSpace(Settings.V4Port) && string.IsNullOrWhiteSpace(Settings.V4Address)) return L("ValidationIpV4");
            if (!string.IsNullOrWhiteSpace(Settings.V6Port) && string.IsNullOrWhiteSpace(Settings.V6Address)) return L("ValidationIpV6");
            if (Settings.TargetedMode && InputValidator.ParseHosts(Settings.TargetSites).Count == 0) return L("ValidationTargets");
            return null;
        }

        private async Task ResetSettingsAsync()
        {
            _settingsService.ResetToDefaults();
            ApplyLogLevel();
            OnPropertyChanged(nameof(Settings));
            OnPropertyChanged(nameof(SelectedTargetProfile));
            OnPropertyChanged(nameof(SelectedEngine));
            SyncSelectedPreset();
            await CommitAsync();
            ShowToast(L("SettingsReset"));
        }

        private void OpenLogFolder()
        {
            try
            {
                Directory.CreateDirectory(Logger.LogDirectory);
                var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                psi.ArgumentList.Add(Logger.LogDirectory);
                using var _ = Process.Start(psi);
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not open log folder.", ex);
                ShowToast(L("UnexpectedError"));
            }
        }

        private async Task ExportDiagnosticsAsync()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "ZIP (*.zip)|*.zip",
                FileName = $"GoodbyeDiscord-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var dest = dialog.FileName;
                await Task.Run(() => DiagnosticsService.Export(dest, Settings));
                ShowToast(L("DiagnosticsExported"));
            }
            catch (Exception ex)
            {
                Logger.Error("[Diagnostics] Export failed.", ex);
                ShowToast(L("DiagnosticsFailed", ex.Message));
            }
        }

        private void CopyDiagnostics()
        {
            try
            {
                var summary = DiagnosticsService.BuildTextSummary(Settings);
                System.Windows.Clipboard.SetText(summary);
                ShowToast(L("DiagnosticsCopied"));
            }
            catch (Exception ex)
            {
                Logger.Warn("[Diagnostics] Copy failed.", ex);
                ShowToast(L("DiagnosticsFailed", ex.Message));
            }
        }

        private async Task RepairWinDivertAsync()
        {
            if (IsBusy) return;
            var wasRunning = IsRunning;
            if (wasRunning) await StopAsync();
            IsBusy = true;
            try
            {
                var ok = await Task.Run(WinDivertService.RepairDriver);
                ShowToast(L(ok ? "WinDivertRepaired" : "WinDivertRepairFailed"));
            }
            catch (Exception ex)
            {
                Logger.Error("[WinDivert] Repair failed.", ex);
                ShowToast(L("WinDivertRepairFailed"));
            }
            finally
            {
                IsBusy = false;
            }
            if (wasRunning) await StartAsync(userInitiated: true);
        }

        // ── Presets ───────────────────────────────────────────

        private static Preset Starred(Preset p)
        {
            var copy = new SettingsFile();
            copy.UsePreset(p);
            return Snapshot(copy, $"★ {p.Name}");
        }

        private static Preset Snapshot(SettingsFile s, string name) => new()
        {
            Name = name,
            Modeset = s.Modeset,
            TTL = s.TTL,
            ExtraArgs = s.ExtraArgs,
            DNSV4Address = s.V4Address,
            DNSV4Port = s.V4Port,
            DNSV6Address = s.V6Address,
            DNSV6Port = s.V6Port,
        };

        private void ImportPresets()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var imported = PresetImportExportService.ImportFromFile(dialog.FileName);
                var stored = PresetImportExportService.LoadCustom();
                var existingNames = new HashSet<string>(stored.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
                var added = 0;
                foreach (var p in imported)
                {
                    if (!existingNames.Add(p.Name)) continue;
                    stored.Add(p);
                    Presets.Add(Starred(p));
                    added++;
                }
                PresetImportExportService.SaveCustom(stored);
                ShowToast(L("PresetsImported", added));
            }
            catch (Exception ex)
            {
                Logger.Error("Preset import failed.", ex);
                ShowToast(L("ImportFailed", ex.Message));
            }
        }

        private void ExportPresets()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "goodbye-discord-presets.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var presets = PresetImportExportService.LoadCustom();
                presets.Add(Snapshot(Settings, L("ExportedConfigurationName")));
                PresetImportExportService.ExportToFile(dialog.FileName, presets);
                ShowToast(L("PresetsExported"));
            }
            catch (Exception ex)
            {
                Logger.Error("Preset export failed.", ex);
                ShowToast(L("ExportFailed", ex.Message));
            }
        }

        private void DeleteSelectedCustomPreset()
        {
            if (!CanDeleteSelectedPreset || _selectedPreset == null) return;
            var rawName = _selectedPreset.Name[2..];
            var stored = PresetImportExportService.LoadCustom();
            var removed = stored.RemoveAll(p => p.Name.Equals(rawName, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                PresetImportExportService.SaveCustom(stored);
                Presets.Remove(_selectedPreset);
                SyncSelectedPreset();
                ShowToast(L("PresetDeleted"));
            }
        }

        // ── Updates ───────────────────────────────────────────

        private bool _isUpdateAvailable;
        public bool IsUpdateAvailable
        {
            get => _isUpdateAvailable;
            private set
            {
                if (!SetProperty(ref _isUpdateAvailable, value)) return;
                OnPropertyChanged(nameof(ShowUpdateBanner));
            }
        }

        private string _updateText = "";
        public string UpdateText { get => _updateText; private set => SetProperty(ref _updateText, value); }

        private double _updateProgress;
        public double UpdateProgress { get => _updateProgress; private set => SetProperty(ref _updateProgress, value); }

        private bool _isUpdating;
        public bool IsUpdating
        {
            get => _isUpdating;
            private set
            {
                if (SetProperty(ref _isUpdating, value)) CommandManager.InvalidateRequerySuggested();
            }
        }

        private async Task CheckForUpdateAsync(bool manual)
        {
            if (IsUpdating) return;
            if (!UpdateService.IsConfigured)
            {
                if (manual) ShowToast(L("UpToDate"));
                return;
            }

            IsUpdating = true;
            try
            {
                var found = await UpdateService.CheckAsync();
                if (found == null)
                {
                    if (manual) ShowToast(L("UpToDate"));
                    return;
                }
                if (found.Version != _update?.Version) _stagedUpdate = null;
                _update = found;
                UpdateText = L("UpdateAvailable", found.Version);
                IsUpdateAvailable = true;

                if (Settings.CheckForUpdates && _stagedUpdate == null) await DownloadUpdateAsync(found);
            }
            catch (Exception ex)
            {
                Logger.Warn("[Update] Check or download failed.", ex);
                if (manual) ShowToast(L("UpdateFailed", ex.Message));
            }
            finally
            {
                IsUpdating = false;
            }
        }

        private async Task DownloadUpdateAsync(UpdateService.UpdateInfo update)
        {
            try
            {
                UpdateText = L("UpdateDownloading", update.Version);
                _stagedUpdate = await UpdateService.DownloadAsync(update, new Progress<double>(p => UpdateProgress = p));
                UpdateText = L("UpdateReady", update.Version);
            }
            catch
            {
                UpdateText = L("UpdateAvailable", update.Version);
                throw;
            }
            finally
            {
                UpdateProgress = 0;
            }
        }

        private async Task InstallUpdateAsync(bool hidden)
        {
            if (_update == null || IsUpdating) return;
            if (!hidden && System.Windows.MessageBox.Show(
                    L("ConfirmUpdate"),
                    AppDisplayName,
                    System.Windows.MessageBoxButton.YesNo,
                    System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes)
                return;
            if (!UpdateService.CanInstall &&
                _update.PackageKind != UpdateService.UpdatePackageKind.Setup)
            {
                ShowToast(L("UpdateNeedsExe"));
                return;
            }

            IsUpdating = true;
            var wasRunning = IsRunning;
            try
            {
                if (_stagedUpdate == null) await DownloadUpdateAsync(_update);
                if (IsRunning) await StopAsync();
                var staged = _stagedUpdate!;
                if (_update.PackageKind == UpdateService.UpdatePackageKind.Setup)
                {
                    // Re-verify SHA-256 right before launching to prevent TOCTOU tampering in %LOCALAPPDATA%.
                    if (!UpdateService.VerifyFileSha256(staged, _update.Sha256))
                        throw new InvalidDataException("Staged setup package failed pre-launch SHA-256 verification.");

                    var psi = new ProcessStartInfo(staged) { UseShellExecute = true };
                    if (Process.Start(psi) == null)
                        throw new InvalidOperationException("Could not launch the setup package.");
                    System.Windows.Application.Current.Shutdown();
                    return;
                }
                await Task.Run(() => UpdateService.ReplaceFiles(staged, AppPaths.AppBaseDirectory));
                RefreshRollbackAvailability();
                UpdateService.Relaunch(hidden, wasRunning);
                System.Windows.Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                Logger.Error("[Update] Installation failed.", ex);
                _stagedUpdate = null;
                ShowToast(L("UpdateFailed", ex.Message));
                if (wasRunning && !IsRunning) await StartAsync(userInitiated: true);
            }
            finally
            {
                IsUpdating = false;
            }
        }

        private async Task RollbackUpdateAsync()
        {
            if (IsBusy || IsUpdating) return;
            var wasRunning = IsRunning;
            if (wasRunning) await StopAsync();

            IsUpdating = true;
            try
            {
                var restored = await Task.Run(() => UpdateService.RestorePreviousFiles(AppPaths.AppBaseDirectory));
                RefreshRollbackAvailability();
                if (!restored)
                {
                    ShowToast(L("RollbackFailed"));
                    if (wasRunning) await StartAsync(userInitiated: true);
                    return;
                }
                ShowToast(L("RollbackReady"));
                UpdateService.Relaunch(hidden: false, activate: wasRunning);
                System.Windows.Application.Current.Shutdown();
            }
            finally
            {
                IsUpdating = false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelFinder();
            CancelUnexpectedRestart();
            CancelHealthCheck();
            _finderCts?.Dispose();
            _finderCts = null;
            _clock.Stop();
            _toastTimer.Stop();
            _updateTimer.Stop();
            _goodbyedpi.UnexpectedExit -= OnUnexpectedExit;
            _zapret.UnexpectedExit -= OnUnexpectedExit;
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _networkReconnectCts?.Cancel();
            _networkReconnectCts?.Dispose();
            _networkReconnectCts = null;
            _goodbyedpi.Dispose();
            _zapret.Dispose();
        }
    }
}
