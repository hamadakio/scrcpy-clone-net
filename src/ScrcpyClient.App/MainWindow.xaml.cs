using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using ScrcpyClient.Adb;
using ScrcpyClient.Input;
using ScrcpyClient.Media;
using ScrcpyClient.Protocol;
using ScrcpyClient.UI;
using ScrcpyClient.Updates;

namespace ScrcpyClient;

public partial class MainWindow : Window
{
    private const double SidebarWidth = 64;

    private readonly AdbManager _adb = new();
    private readonly BluetoothA2dpSinkService _btAudio = new();
    private readonly LineInAudioBridgeService _lineInAudio = new();
    private readonly DispatcherTimer _toastTimer = new();
    private readonly DispatcherTimer _statsTimer = new();

    private ScrcpyConnection? _connection;
    private ControlChannel? _control;
    private VideoDecoder? _videoDecoder;
    private AudioPlayer? _audioPlayer;
    private CancellationTokenSource? _sessionCts;
    private Task? _videoLoopTask;
    private Task? _audioLoopTask;

    private AdbDevice? _activeDevice;
    private AdbBluetoothInfo? _activePhoneBtInfo;
    private WriteableBitmap? _bitmap;
    private byte[]? _latestFrameData;
    private int _latestFrameW;
    private int _latestFrameH;
    private int _latestFrameStride;
    private int _pendingFrameFlag;
    private readonly object _frameLock = new();

    private int _videoWidth;
    private int _videoHeight;
    private int _clientRotationDegrees;
    private bool _isSidebarVisible = true;
    private bool _isFullscreen;
    private bool _physicalScreenOff;
    private bool _androidNavBarHidden;
    private bool _isTouching;
    private bool _isConnecting;
    private bool _isClosing;
    private bool _nativeAudioActive;
    private string _activeAudioCodec = string.Empty;
    private string? _selectedOutputDeviceId;
    private int _fpsCounter;
    private int _lastFps;
    private DateTime _lastFpsTick = DateTime.UtcNow;
    private UpdateCheckResult? _cachedUpdateResult;

    private Rect _restoreBounds;
    private WindowState _restoreState = WindowState.Normal;
    private WindowChrome? _savedWindowChrome;

    private const int WM_GETMINMAXINFO = 0x0024;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    public MainWindow()
    {
        InitializeComponent();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        };

        _toastTimer.Interval = TimeSpan.FromSeconds(2.8);
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBorder.Visibility = Visibility.Collapsed;
        };

        _statsTimer.Interval = TimeSpan.FromSeconds(1);
        _statsTimer.Tick += (_, _) => UpdateStatsDisplay();

        _btAudio.StatusChanged += (_, msg) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                UpdateAudioVisualState();
                UpdateStatsDisplay();
                ShowToast(msg);
            });
        };

        _lineInAudio.StatusChanged += (_, msg) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                UpdateAudioVisualState();
                UpdateStatsDisplay();
                ShowToast(msg);
            });
        };

        Loaded += async (_, _) =>
        {
            LauncherUpdateButton.Content = $"v{GitHubUpdateService.GetCurrentVersionString()} • Atualizações";
            RefreshAudioEndpoints();
            await RefreshDevicesAsync();
            await RefreshBluetoothDevicesAsync();
            _ = CheckUpdatesSilentlyAsync();
        };
    }

    // ================= DEVICE DISCOVERY & CONNECTION =================

    private async Task RefreshDevicesAsync()
    {
        SetStatus("Procurando dispositivos ADB...");
        try
        {
            var devices = await _adb.ListDevicesAsync();
            DevicesListBox.ItemsSource = devices;

            var firstOnline = devices.FirstOrDefault(d => d.IsOnline);
            if (firstOnline is not null)
            {
                DevicesListBox.SelectedItem = firstOnline;
                SetStatus($"{devices.Count} dispositivo(s) encontrado(s). Pronto para conectar.");
            }
            else if (devices.Count > 0)
            {
                DevicesListBox.SelectedIndex = 0;
                SetStatus("Dispositivo detectado, mas não autorizado/offline. Verifique a tela do celular.");
            }
            else
            {
                SetStatus("Nenhum dispositivo encontrado. Conecte via USB com Depuração USB ativa.");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Erro ADB: {ex.Message}");
        }
    }

    private async void RefreshDevicesButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshDevicesAsync();
    }

    private void DevicesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DevicesListBox.SelectedItem is AdbDevice device && device.IsOnline)
        {
            if (device.SupportsNativeScrcpyAudio)
            {
                AudioModeHintText.Text = $"{device.DisplayName} ({device.VersionLabel}): Áudio nativo suportado — 100% no PC e mudo no celular.";
                OptAudioPcOnlyCheck.IsChecked = true;
            }
            else
            {
                AudioModeHintText.Text = $"{device.DisplayName} ({device.VersionLabel}): Android < 11 — Bluetooth A2DP automático/1 clique ou Cabo P2 (zero latência).";
            }

            _ = UpdatePhoneBluetoothInfoAsync(device, autoConnectIfPaired: false);
        }
    }

    private async void ConnectWifiButton_Click(object sender, RoutedEventArgs e)
    {
        var addr = WifiAddressTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(addr))
            return;

        SetStatus($"Conectando via Wi-Fi em {addr}...");
        var res = await _adb.ConnectTcpIpAsync(addr);
        if (res.Success)
        {
            ShowToast(res.StdOut.Trim());
            await RefreshDevicesAsync();
        }
        else
        {
            SetStatus($"Falha Wi-Fi: {res.StdErr} {res.StdOut}".Trim());
        }
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isConnecting)
            return;

        if (DevicesListBox.SelectedItem is not AdbDevice device)
        {
            ShowToast("Selecione um dispositivo da lista.");
            return;
        }

        if (!device.IsOnline)
        {
            ShowToast($"Dispositivo não está pronto ({device.State}). Autorize a Depuração USB no celular.");
            return;
        }

        await StartSessionAsync(device);
    }

    private async Task StartSessionAsync(AdbDevice device)
    {
        _isConnecting = true;
        ConnectButton.IsEnabled = false;

        try
        {
            bool audioOnly = OptAudioOnlyCheck.IsChecked == true;
            bool wantAudio = OptAudioPcOnlyCheck.IsChecked == true;

            bool useNativeAudio = wantAudio && device.SupportsNativeScrcpyAudio;

            if (audioOnly && !useNativeAudio)
            {
                ShowToast("Android < 11: use o painel de áudio (🎧) para Bluetooth A2DP ou Cabo P2.");
                AudioPopup.IsOpen = true;
                return;
            }

            int maxSize = 1280;
            if (MaxSizeCombo.SelectedItem is ComboBoxItem sizeItem && int.TryParse(sizeItem.Tag?.ToString(), out int parsedSize))
                maxSize = parsedSize;

            int maxFps = 60;
            if (MaxFpsCombo.SelectedItem is ComboBoxItem fpsItem && int.TryParse(fpsItem.Tag?.ToString(), out int parsedFps))
                maxFps = parsedFps;

            var options = new ScrcpyOptions
            {
                Video = !audioOnly,
                Audio = useNativeAudio,
                Control = !audioOnly,
                MaxSize = maxSize,
                MaxFps = maxFps,
                StayAwake = OptStayAwakeCheck.IsChecked == true,
                TurnScreenOffOnStart = OptScreenOffCheck.IsChecked == true,
                AudioOnly = audioOnly,
            };

            _sessionCts = new CancellationTokenSource();
            var ct = _sessionCts.Token;

            _activeDevice = device;
            _activePhoneBtInfo = null;
            _clientRotationDegrees = 0;
            VideoRotateTransform.Angle = 0;
            _physicalScreenOff = false;
            _androidNavBarHidden = false;
            _nativeAudioActive = false;
            _activeAudioCodec = string.Empty;

            _connection = await ScrcpyConnection.ConnectAsync(
                _adb,
                device.Serial,
                options,
                onStatus: msg => Dispatcher.BeginInvoke(() => SetStatus(msg)),
                onServerLog: line => Debug.WriteLine($"[scrcpy-server] {line}"),
                ct: ct);

            var titleName = string.IsNullOrWhiteSpace(_connection.DeviceName)
                ? device.DisplayName
                : _connection.DeviceName;
            DeviceHeaderText.Text = $"{titleName}  •  {device.VersionLabel}";
            Title = $"{titleName} — Scrcpy Client";

            if (_connection.ControlStream is not null)
            {
                _control = new ControlChannel(_connection.ControlStream);
                _control.ClipboardReceived += text =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        try { Clipboard.SetText(text); } catch { }
                    });
                };
                _control.Faulted += ex =>
                {
                    Debug.WriteLine($"[control] fault: {ex.Message}");
                };

                if (options.TurnScreenOffOnStart)
                {
                    _control.SetDisplayPower(false);
                    _physicalScreenOff = true;
                }
            }

            // Switch UI to clean, unobstructed active session
            ConnectionPanel.Visibility = Visibility.Collapsed;
            if (audioOnly)
            {
                VideoContainer.Visibility = Visibility.Collapsed;
                AudioOnlyPanel.Visibility = Visibility.Visible;
                AudioOnlySubtitle.Text = $"Reproduzindo áudio de {titleName} exclusivamente no PC (mudo no celular).";
            }
            else
            {
                AudioOnlyPanel.Visibility = Visibility.Collapsed;
                VideoContainer.Visibility = Visibility.Visible;
            }

            if (_connection.VideoStream is not null)
                _videoLoopTask = Task.Run(() => RunVideoLoopAsync(_connection.VideoStream, ct));

            if (_connection.AudioStream is not null)
                _audioLoopTask = Task.Run(() => RunAudioLoopAsync(_connection.AudioStream, ct));

            _fpsCounter = 0;
            _lastFps = 0;
            _lastFpsTick = DateTime.UtcNow;
            _statsTimer.Start();
            UpdateAudioVisualState();
            UpdateStatsDisplay();
            _ = RefreshAndroidNavBarStateAsync(device);

            if (wantAudio && !device.SupportsNativeScrcpyAudio)
            {
                // Automatically check phone BT MAC/name and connect if already paired.
                _ = UpdatePhoneBluetoothInfoAsync(device, autoConnectIfPaired: true);
            }
            else if (useNativeAudio)
            {
                ShowToast("Conectado! Áudio exclusivo no PC ativado.");
            }
            else
            {
                ShowToast($"Conectado a {titleName}.");
            }
        }
        catch (Exception ex)
        {
            await StopSessionAsync(returnToLauncher: true);
            SetStatus($"Erro ao conectar: {ex.Message}");
            ShowToast($"Falha ao conectar: {ex.Message}");
        }
        finally
        {
            _isConnecting = false;
            ConnectButton.IsEnabled = true;
        }
    }

    private async Task UpdatePhoneBluetoothInfoAsync(AdbDevice device, bool autoConnectIfPaired)
    {
        try
        {
            var btInfo = await _adb.GetBluetoothInfoAsync(device.Serial);
            _activePhoneBtInfo = btInfo;

            await Dispatcher.InvokeAsync(() =>
            {
                if (!string.IsNullOrWhiteSpace(btInfo.MacAddress))
                {
                    var btName = string.IsNullOrWhiteSpace(btInfo.Name) ? device.DisplayName : btInfo.Name;
                    var stateText = btInfo.IsEnabled ? "BT ligado" : "BT desligado";
                    DetectedPhoneBtText.Text = $"Celular: {btName} ({btInfo.MacAddress}) • {stateText}";
                }
                else
                {
                    DetectedPhoneBtText.Text = $"Celular: {device.DisplayName} (MAC BT não detectado)";
                }
            });

            if (autoConnectIfPaired && _btAudio.Status != BluetoothSinkStatus.Connected && !_lineInAudio.IsRunning)
            {
                var (connected, matched) = await _btAudio.TryAutoConnectForPhoneAsync(btInfo, device.DisplayName);
                await Dispatcher.InvokeAsync(() =>
                {
                    if (connected && matched is not null)
                    {
                        ShowToast($"Áudio Bluetooth conectado automaticamente: {matched.Name}");
                    }
                    else
                    {
                        ShowToast("Android < 11: clique no ícone 🎧 para parear Bluetooth em 1 clique ou usar Cabo P2.");
                    }
                    UpdateAudioVisualState();
                });
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[bt-info] {ex.Message}");
        }
    }

    private async Task StopSessionAsync(bool returnToLauncher)
    {
        _statsTimer.Stop();

        var cts = _sessionCts;
        _sessionCts = null;
        if (cts is not null)
        {
            try { await cts.CancelAsync(); } catch { }
        }

        if (_control is not null)
        {
            await _control.DisposeAsync();
            _control = null;
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }

        if (_videoLoopTask is not null)
        {
            try { await _videoLoopTask; } catch { }
            _videoLoopTask = null;
        }

        if (_audioLoopTask is not null)
        {
            try { await _audioLoopTask; } catch { }
            _audioLoopTask = null;
        }

        _videoDecoder?.Dispose();
        _videoDecoder = null;
        _audioPlayer?.Dispose();
        _audioPlayer = null;
        _nativeAudioActive = false;
        _activeAudioCodec = string.Empty;
        _videoWidth = 0;
        _videoHeight = 0;
        cts?.Dispose();

        if (!_isClosing && returnToLauncher)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                VideoContainer.Visibility = Visibility.Collapsed;
                AudioOnlyPanel.Visibility = Visibility.Collapsed;
                ConnectionPanel.Visibility = Visibility.Visible;
                DeviceHeaderText.Text = "Nenhum dispositivo conectado";
                StatsText.Text = "—";
                SidebarDragGrip.ToolTip = "Arraste para mover a janela • Duplo clique para tela cheia";
                Title = "Scrcpy Client (.NET 8)";
                UpdateAudioVisualState();
            });
        }
    }

    // ================= VIDEO & AUDIO DEMUX/DECODE LOOPS =================

    private async Task RunVideoLoopAsync(System.IO.Stream stream, CancellationToken ct)
    {
        try
        {
            var codecRes = await StreamDemuxer.ReadCodecIdAsync(stream, ct).ConfigureAwait(false);
            if (codecRes.Status != CodecIdStatus.Ok)
            {
                await Dispatcher.InvokeAsync(() => SetStatus($"Stream de vídeo encerrado ({codecRes.Status})."));
                return;
            }

            _videoDecoder = new VideoDecoder(codecRes.CodecId);
            _videoDecoder.FrameReady += OnVideoFrameReady;

            var merger = ScrcpyCodecIds.RequiresConfigPacketMerge(codecRes.CodecId)
                ? new H26xPacketMerger()
                : null;

            var headerBuf = new byte[StreamDemuxer.HeaderSize];
            bool firstSession = true;

            while (!ct.IsCancellationRequested)
            {
                var header = await StreamDemuxer.ReadHeaderAsync(stream, headerBuf, ct).ConfigureAwait(false);
                if (header is null)
                    break;

                if (header.Value.Kind == PacketHeaderKind.Session)
                {
                    int w = (int)header.Value.Width;
                    int h = (int)header.Value.Height;
                    _videoWidth = w;
                    _videoHeight = h;
                    _videoDecoder.UpdateSessionSize(w, h);

                    await Dispatcher.InvokeAsync(() =>
                    {
                        AdjustWindowToAspectRatio(w, h, forceResize: firstSession);
                        UpdateStatsDisplay();
                    });
                    firstSession = false;
                }
                else
                {
                    var payload = await StreamDemuxer.ReadPayloadAsync(stream, header.Value.PacketSize, ct).ConfigureAwait(false);
                    if (payload is null)
                        break;

                    if (merger is not null)
                        payload = merger.Merge(header.Value.IsConfig, header.Value.IsKeyFrame, payload);

                    _videoDecoder.DecodePacket(payload, header.Value.Pts, header.Value.IsConfig);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal close
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                await Dispatcher.InvokeAsync(() => ShowToast($"Vídeo desconectado: {ex.Message}"));
            }
        }
        finally
        {
            if (!ct.IsCancellationRequested && !_isClosing)
            {
                await StopSessionAsync(returnToLauncher: true);
            }
        }
    }

    private async Task RunAudioLoopAsync(System.IO.Stream stream, CancellationToken ct)
    {
        try
        {
            var codecRes = await StreamDemuxer.ReadCodecIdAsync(stream, ct).ConfigureAwait(false);
            if (codecRes.Status == CodecIdStatus.DisabledByDevice)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    _nativeAudioActive = false;
                    UpdateAudioVisualState();
                    ShowToast("Áudio nativo desabilitado pelo dispositivo. Clique em 🎧 para BT A2DP ou Cabo P2.");
                });
                return;
            }
            if (codecRes.Status != CodecIdStatus.Ok)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    _nativeAudioActive = false;
                    UpdateAudioVisualState();
                    ShowToast($"Falha ao iniciar áudio nativo ({codecRes.Status}).");
                });
                return;
            }

            string? outDevId = _selectedOutputDeviceId;
            float vol = 1.0f;
            bool muted = false;
            await Dispatcher.InvokeAsync(() =>
            {
                vol = (float)(PcVolumeSlider.Value / 100.0);
                muted = MutePcCheck.IsChecked == true;
            });

            _audioPlayer = new AudioPlayer(codecRes.CodecId, outDevId)
            {
                Volume = vol,
                IsMuted = muted,
            };
            _nativeAudioActive = true;
            _activeAudioCodec = _audioPlayer.CodecDisplayName;
            await Dispatcher.InvokeAsync(() =>
            {
                UpdateAudioVisualState();
                UpdateStatsDisplay();
            });

            var headerBuf = new byte[StreamDemuxer.HeaderSize];
            while (!ct.IsCancellationRequested)
            {
                var header = await StreamDemuxer.ReadHeaderAsync(stream, headerBuf, ct).ConfigureAwait(false);
                if (header is null)
                    break;

                if (header.Value.Kind == PacketHeaderKind.Session)
                    continue;

                var payload = await StreamDemuxer.ReadPayloadAsync(stream, header.Value.PacketSize, ct).ConfigureAwait(false);
                if (payload is null)
                    break;

                _audioPlayer.FeedPacket(payload, header.Value.Pts, header.Value.IsConfig);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal close
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                await Dispatcher.InvokeAsync(() => ShowToast($"Áudio interrompido: {ex.Message}"));
            }
        }
        finally
        {
            _nativeAudioActive = false;
            _activeAudioCodec = string.Empty;
            if (!_isClosing)
                await Dispatcher.InvokeAsync(UpdateAudioVisualState);
        }
    }

    private void OnVideoFrameReady(byte[] bgraBuffer, int width, int height, int stride)
    {
        lock (_frameLock)
        {
            int required = stride * height;
            if (_latestFrameData is null || _latestFrameData.Length < required)
                _latestFrameData = new byte[required];

            Buffer.BlockCopy(bgraBuffer, 0, _latestFrameData, 0, required);
            _latestFrameW = width;
            _latestFrameH = height;
            _latestFrameStride = stride;
        }

        Interlocked.Increment(ref _fpsCounter);

        if (Interlocked.Exchange(ref _pendingFrameFlag, 1) == 0)
        {
            Dispatcher.BeginInvoke(RenderLatestFrame, DispatcherPriority.Render);
        }
    }

    private void RenderLatestFrame()
    {
        try
        {
            Interlocked.Exchange(ref _pendingFrameFlag, 0);

            byte[]? frameData;
            int w, h, stride;
            lock (_frameLock)
            {
                frameData = _latestFrameData;
                w = _latestFrameW;
                h = _latestFrameH;
                stride = _latestFrameStride;
            }

            if (frameData is null || w <= 0 || h <= 0)
                return;

            if (_bitmap is null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
            {
                _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
                VideoImage.Source = _bitmap;
            }

            _bitmap.WritePixels(new Int32Rect(0, 0, w, h), frameData, stride, 0);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[render] {ex.Message}");
        }
    }

    private void UpdateStatsDisplay()
    {
        var now = DateTime.UtcNow;
        double secs = Math.Max(0.1, (now - _lastFpsTick).TotalSeconds);
        _lastFps = (int)Math.Round(Interlocked.Exchange(ref _fpsCounter, 0) / secs);
        _lastFpsTick = now;

        string res = (_videoWidth > 0 && _videoHeight > 0) ? $"{_videoWidth}×{_videoHeight}" : "";
        string audioTag = _nativeAudioActive
            ? $"Áudio {_activeAudioCodec} (PC)"
            : (_btAudio.Status == BluetoothSinkStatus.Connected
                ? "BT A2DP (PC)"
                : (_lineInAudio.IsRunning ? "Cabo P2 (PC)" : "Sem áudio no PC"));

        var parts = new[] { res, _lastFps > 0 ? $"{_lastFps} fps" : "", audioTag }.Where(s => !string.IsNullOrEmpty(s));
        string summary = string.Join("  •  ", parts);
        StatsText.Text = string.IsNullOrEmpty(summary) ? "—" : summary;

        if (_activeDevice is not null)
        {
            string devLabel = _connection?.DeviceName is { Length: > 0 } name ? name : _activeDevice.DisplayName;
            Title = string.IsNullOrEmpty(res)
                ? $"{devLabel} — Scrcpy Client"
                : $"{devLabel} ({res}) — Scrcpy Client";
            SidebarDragGrip.ToolTip = $"{devLabel} • {_activeDevice.VersionLabel}\n{summary}\nArraste para mover • Alt+Arrastar na tela";
        }
    }

    private void AdjustWindowToAspectRatio(int videoW, int videoH, bool forceResize = false)
    {
        if (_isFullscreen || videoW <= 0 || videoH <= 0)
            return;

        double aspect = CoordinateMapper.GetDisplayAspectRatio(videoW, videoH, _clientRotationDegrees);
        double sidebarW = _isSidebarVisible ? SidebarWidth : 0;

        var workArea = SystemParameters.WorkArea;
        double maxH = workArea.Height * 0.88;
        double maxW = workArea.Width * 0.88 - sidebarW;

        double targetH = forceResize ? Math.Min(820, maxH) : Math.Clamp(ActualHeight, 360, maxH);
        double targetW = targetH * aspect;

        if (targetW > maxW)
        {
            targetW = maxW;
            targetH = targetW / aspect;
        }

        Width = Math.Round(targetW + sidebarW);
        Height = Math.Round(targetH);
    }

    // ================= SIDEBAR & WINDOW CONTROLS =================

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e) => ToggleSidebar();

    private void ToggleSidebar()
    {
        MorePopup.IsOpen = false;
        AudioPopup.IsOpen = false;
        _isSidebarVisible = !_isSidebarVisible;

        if (_isSidebarVisible)
        {
            SidebarColumn.Width = new GridLength(SidebarWidth);
            SidebarPanel.Visibility = Visibility.Visible;
            ShowSidebarTab.Visibility = Visibility.Collapsed;
            if (!_isFullscreen && WindowState == WindowState.Normal)
                Width += SidebarWidth;
        }
        else
        {
            SidebarColumn.Width = new GridLength(0);
            SidebarPanel.Visibility = Visibility.Collapsed;
            ShowSidebarTab.Visibility = Visibility.Visible;
            if (!_isFullscreen && WindowState == WindowState.Normal && Width > MinWidth + SidebarWidth)
                Width -= SidebarWidth;
            ShowToast("Barra oculta — aba lateral ou Alt+B • Alt+Arrastar move a janela");
        }
    }

    private void DragArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not Button)
        {
            if (e.ClickCount == 2)
                ToggleFullscreen();
            else
                DragMove();
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void PowerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_control is null)
            return;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            TogglePhysicalScreen();
        else
            _control.TapKey(AndroidKeycode.Power);
    }

    private void VolumeUpButton_Click(object sender, RoutedEventArgs e) => _control?.TapKey(AndroidKeycode.VolumeUp);
    private void VolumeDownButton_Click(object sender, RoutedEventArgs e) => _control?.TapKey(AndroidKeycode.VolumeDown);

    private async void RotateLeftButton_Click(object sender, RoutedEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            RotateClientVisual(-90);
        else
            await RotateDeviceAsync(+1);
    }

    private async void RotateRightButton_Click(object sender, RoutedEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            RotateClientVisual(+90);
        else
            await RotateDeviceAsync(-1);
    }

    private async Task RotateDeviceAsync(int androidDeltaSteps)
    {
        if (_activeDevice is null)
        {
            RotateClientVisual(androidDeltaSteps > 0 ? -90 : +90);
            return;
        }

        try
        {
            await _adb.RotateDeviceStepAsync(_activeDevice.Serial, androidDeltaSteps);
            ShowToast(androidDeltaSteps > 0 ? "Rotacionado para a esquerda" : "Rotacionado para a direita");
        }
        catch
        {
            _control?.RotateDevice();
        }
    }

    private void RotateClientVisual(int deltaDegrees)
    {
        _clientRotationDegrees = ((_clientRotationDegrees + deltaDegrees) % 360 + 360) % 360;
        VideoRotateTransform.Angle = _clientRotationDegrees;
        AdjustWindowToAspectRatio(_videoWidth, _videoHeight);
        ShowToast($"Visualização: {_clientRotationDegrees}°");
    }

    private void ScreenshotButton_Click(object sender, RoutedEventArgs e) => CaptureScreenshot();

    private void CaptureScreenshot()
    {
        if (_bitmap is null)
        {
            ShowToast("Nenhum frame de vídeo para capturar.");
            return;
        }

        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ScrcpyClient");
            Directory.CreateDirectory(dir);
            var fileName = $"screenshot_{DateTime.Now:yyyyMMdd_HHmmss}.png";
            var fullPath = Path.Combine(dir, fileName);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(_bitmap));
            using (var fs = File.Create(fullPath))
            {
                encoder.Save(fs);
            }

            try { Clipboard.SetImage(_bitmap); } catch { }
            ShowToast($"Screenshot salva: {fileName}");
        }
        catch (Exception ex)
        {
            ShowToast($"Erro ao salvar screenshot: {ex.Message}");
        }
    }

    private void ZoomFullscreenButton_Click(object sender, RoutedEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            ToggleFullscreen();
        }
        else if (_videoWidth > 0 && _videoHeight > 0)
        {
            AdjustWindowToAspectRatio(_videoWidth, _videoHeight, forceResize: true);
            ShowToast("Janela ajustada à proporção do celular");
        }
        else
        {
            ToggleFullscreen();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO)
        {
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref monitorInfo))
                {
                    var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                    var rcMonitor = monitorInfo.rcMonitor;
                    var rcWork = monitorInfo.rcWork;

                    if (_isFullscreen)
                    {
                        mmi.ptMaxPosition.X = 0;
                        mmi.ptMaxPosition.Y = 0;
                        mmi.ptMaxSize.X = rcMonitor.Right - rcMonitor.Left;
                        mmi.ptMaxSize.Y = rcMonitor.Bottom - rcMonitor.Top;
                    }
                    else
                    {
                        mmi.ptMaxPosition.X = rcWork.Left - rcMonitor.Left;
                        mmi.ptMaxPosition.Y = rcWork.Top - rcMonitor.Top;
                        mmi.ptMaxSize.X = rcWork.Right - rcWork.Left;
                        mmi.ptMaxSize.Y = rcWork.Bottom - rcWork.Top;
                    }

                    Marshal.StructureToPtr(mmi, lParam, true);
                    handled = true;
                }
            }
        }

        return IntPtr.Zero;
    }

    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        if (_isFullscreen)
        {
            _restoreState = WindowState;
            _restoreBounds = new Rect(Left, Top, Width, Height);
            _savedWindowChrome ??= WindowChrome.GetWindowChrome(this);

            WindowChrome.SetWindowChrome(this, null);
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            if (WindowState == WindowState.Maximized)
                WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
            ShowToast("Tela cheia — pressione F11 para sair");
        }
        else
        {
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.CanResize;
            WindowChrome.SetWindowChrome(this, _savedWindowChrome ?? new WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(6),
                CornerRadius = new CornerRadius(8),
                GlassFrameThickness = new Thickness(0),
            });

            if (_restoreBounds.Width > 0 && _restoreBounds.Height > 0)
            {
                Left = _restoreBounds.Left;
                Top = _restoreBounds.Top;
                Width = _restoreBounds.Width;
                Height = _restoreBounds.Height;
            }
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => _control?.TapKey(AndroidKeycode.Back);
    private void HomeButton_Click(object sender, RoutedEventArgs e) => _control?.TapKey(AndroidKeycode.Home);
    private void RecentsButton_Click(object sender, RoutedEventArgs e) => _control?.TapKey(AndroidKeycode.AppSwitch);

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        AudioPopup.IsOpen = false;
        MorePopup.IsOpen = !MorePopup.IsOpen;
    }

    private async void OpenAudioPopup_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        RefreshAudioEndpoints();
        await RefreshBluetoothDevicesAsync();
        AudioPopup.IsOpen = true;
    }

    // ================= AUDIO QUICK-PANEL (NATIVE + BT A2DP + LINE-IN) =================

    private async void AudioSidebarButton_Click(object sender, RoutedEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            bool nextMuted = MutePcCheck.IsChecked != true;
            MutePcCheck.IsChecked = nextMuted;
            ShowToast(nextMuted ? "Áudio do PC silenciado" : "Áudio do PC reativado");
            return;
        }

        MorePopup.IsOpen = false;
        if (!AudioPopup.IsOpen)
        {
            RefreshAudioEndpoints();
            await RefreshBluetoothDevicesAsync();
            AudioPopup.IsOpen = true;
        }
        else
        {
            AudioPopup.IsOpen = false;
        }
    }

    private void RefreshAudioEndpoints()
    {
        var previousOutId = _selectedOutputDeviceId;
        var outputs = AudioDeviceHelper.GetOutputDevices();
        OutputDeviceCombo.ItemsSource = outputs;
        var matchOut = outputs.FirstOrDefault(o => string.Equals(o.Id, previousOutId, StringComparison.Ordinal)) ?? outputs[0];
        OutputDeviceCombo.SelectedItem = matchOut;

        var previousInId = (InputDeviceCombo.SelectedItem as AudioEndpointItem)?.Id;
        var inputs = AudioDeviceHelper.GetInputDevices();
        InputDeviceCombo.ItemsSource = inputs;
        if (inputs.Count > 0)
        {
            var preferred = inputs.FirstOrDefault(i => string.Equals(i.Id, previousInId, StringComparison.Ordinal))
                            ?? inputs.FirstOrDefault(i => i.Name.Contains("Linha", StringComparison.OrdinalIgnoreCase)
                                                       || i.Name.Contains("Line", StringComparison.OrdinalIgnoreCase))
                            ?? inputs[0];
            InputDeviceCombo.SelectedItem = preferred;
        }
    }

    private void RefreshAudioDevices_Click(object sender, RoutedEventArgs e)
    {
        RefreshAudioEndpoints();
        ShowToast($"{InputDeviceCombo.Items.Count} entrada(s) de áudio detectada(s).");
    }

    private void OutputDeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OutputDeviceCombo.SelectedItem is not AudioEndpointItem item)
            return;

        _selectedOutputDeviceId = item.Id;

        try
        {
            _audioPlayer?.ChangeOutputDevice(_selectedOutputDeviceId);
        }
        catch (Exception ex)
        {
            ShowToast($"Erro ao trocar saída nativa: {ex.Message}");
        }

        try
        {
            _lineInAudio.ChangeOutputDevice(_selectedOutputDeviceId);
        }
        catch (Exception ex)
        {
            ShowToast($"Erro ao trocar saída P2: {ex.Message}");
        }
    }

    private void UpdateAudioVisualState()
    {
        bool muted = MutePcCheck.IsChecked == true;
        bool activeAny = _nativeAudioActive
                         || _btAudio.Status == BluetoothSinkStatus.Connected
                         || _lineInAudio.IsRunning;

        var activeGreen = (Brush)FindResource("AccentGreenBrush");
        var normalFg = (Brush)FindResource("TextPrimaryBrush");
        var amber = (Brush)FindResource("AccentAmberBrush");
        var idleDot = new SolidColorBrush(Color.FromRgb(0x5B, 0x69, 0x73));

        if (activeAny && !muted)
        {
            AudioSidebarIcon.Fill = activeGreen;
            AudioStatusDot.Fill = activeGreen;
            AudioPopupStatusDot.Fill = activeGreen;
            AudioBadgeDot.Fill = activeGreen;
            AudioBadgeDot.Visibility = Visibility.Visible;
        }
        else if (activeAny && muted)
        {
            AudioSidebarIcon.Fill = amber;
            AudioStatusDot.Fill = amber;
            AudioPopupStatusDot.Fill = amber;
            AudioBadgeDot.Fill = amber;
            AudioBadgeDot.Visibility = Visibility.Visible;
        }
        else
        {
            AudioSidebarIcon.Fill = normalFg;
            AudioStatusDot.Fill = idleDot;
            AudioPopupStatusDot.Fill = idleDot;
            AudioBadgeDot.Visibility = Visibility.Collapsed;
        }

        if (_nativeAudioActive)
        {
            PopupAudioStatusText.Text = $"Ativo (USB/Wi-Fi Nativo {_activeAudioCodec}) — mudo no celular e saindo só no PC.";
            NativeAudioInfoText.Text = $"Transmitindo em {_activeAudioCodec} (48 kHz estéreo, baixa latência).";
        }
        else if (_btAudio.Status == BluetoothSinkStatus.Connected)
        {
            PopupAudioStatusText.Text = $"Ativo (Bluetooth A2DP) — {_btAudio.ConnectedDeviceName} (som só no PC).";
        }
        else if (_lineInAudio.IsRunning)
        {
            PopupAudioStatusText.Text = $"Ativo (Cabo P2 / Line-In) — {_lineInAudio.ActiveInputName} (zero latência).";
        }
        else if (_activeDevice is { SupportsNativeScrcpyAudio: false })
        {
            PopupAudioStatusText.Text = $"Android {_activeDevice.AndroidVersion} (API {_activeDevice.ApiLevel}) não permite captura interna via USB. Use Bluetooth (1 clique) ou Cabo P2 abaixo.";
            NativeAudioInfoText.Text = "Indisponível neste aparelho (requer Android 11+).";
        }
        else
        {
            PopupAudioStatusText.Text = "Inativo. Em Android 11+ ativa automaticamente ao conectar; em Android < 11 use Bluetooth ou Cabo P2.";
            NativeAudioInfoText.Text = "Redireciona 100% do áudio para o PC e silencia o celular automaticamente.";
        }

        BtConnectButton.Content = _btAudio.Status == BluetoothSinkStatus.Connected
            ? "Desconectar BT"
            : "Conectar selecionado";

        BtOneClickButton.Content = _btAudio.Status == BluetoothSinkStatus.Connected
            ? "Bluetooth A2DP Ativo ✓ (Desconectar)"
            : "Parear e Conectar Bluetooth (1 clique)";

        LineInToggleButton.Content = _lineInAudio.IsRunning
            ? "Parar Monitoramento P2"
            : "Iniciar Monitoramento P2";
    }

    private void PcVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        float vol = (float)(e.NewValue / 100.0);
        if (PcVolumeValueText is not null)
            PcVolumeValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
        if (_audioPlayer is not null)
            _audioPlayer.Volume = vol;
        _lineInAudio.Volume = vol;
    }

    private void MutePcCheck_Changed(object sender, RoutedEventArgs e)
    {
        bool muted = MutePcCheck.IsChecked == true;
        if (_audioPlayer is not null)
            _audioPlayer.IsMuted = muted;
        _lineInAudio.IsMuted = muted;
        UpdateAudioVisualState();
    }

    private async Task RefreshBluetoothDevicesAsync()
    {
        var btDevices = await _btAudio.GetPairedDevicesAsync();
        BluetoothDevicesCombo.ItemsSource = btDevices;
        if (btDevices.Count > 0)
        {
            var targetMac = AdbParser.NormalizeMacHex(_activePhoneBtInfo?.MacAddress);
            BluetoothAudioDevice? match = null;
            if (targetMac is not null)
                match = btDevices.FirstOrDefault(b => string.Equals(b.MacHex, targetMac, StringComparison.OrdinalIgnoreCase));
            if (match is null && !string.IsNullOrWhiteSpace(_activePhoneBtInfo?.Name))
                match = btDevices.FirstOrDefault(b => b.Name.Contains(_activePhoneBtInfo.Name, StringComparison.OrdinalIgnoreCase));
            if (match is null && _activeDevice is not null)
                match = btDevices.FirstOrDefault(b => b.Name.Contains(_activeDevice.DisplayName, StringComparison.OrdinalIgnoreCase));
            BluetoothDevicesCombo.SelectedItem = match ?? btDevices[0];
        }
    }

    private async void RefreshBtDevices_Click(object sender, RoutedEventArgs e)
    {
        await RefreshBluetoothDevicesAsync();
        ShowToast($"Bluetooth: {BluetoothDevicesCombo.Items.Count} dispositivo(s) pareado(s).");
    }

    private async void BtOneClickButton_Click(object sender, RoutedEventArgs e)
    {
        if (_btAudio.Status == BluetoothSinkStatus.Connected)
        {
            _btAudio.Disconnect();
            UpdateAudioVisualState();
            return;
        }

        var targetDevice = _activeDevice ?? (DevicesListBox.SelectedItem as AdbDevice);
        if (targetDevice is null || !targetDevice.IsOnline)
        {
            ShowToast("Conecte o celular via USB primeiro para pareamento automático.");
            return;
        }

        BtOneClickButton.IsEnabled = false;
        BtConnectButton.IsEnabled = false;
        try
        {
            var btInfo = await _adb.GetBluetoothInfoAsync(targetDevice.Serial);
            _activePhoneBtInfo = btInfo;

            if (string.IsNullOrWhiteSpace(btInfo.MacAddress))
            {
                ShowToast("MAC Bluetooth não encontrado. Abrindo Config. Bluetooth do Windows...");
                BluetoothA2dpSinkService.OpenWindowsBluetoothSettings();
                return;
            }

            string btName = string.IsNullOrWhiteSpace(btInfo.Name) ? targetDevice.DisplayName : btInfo.Name;
            var existing = await _btAudio.FindMatchingDeviceAsync(btInfo.MacAddress, btName, targetDevice.DisplayName);
            if (existing is not null)
            {
                if (!btInfo.IsEnabled)
                    await _adb.RunAdbAsync(["-s", targetDevice.Serial, "shell", "svc", "bluetooth", "enable"]);
                await _btAudio.ConnectAsync(existing);
                await RefreshBluetoothDevicesAsync();
                return;
            }

            ShowToast("Ativando Bluetooth visível no celular...");
            await _adb.EnableBluetoothAndDiscoverableAsync(targetDevice.Serial, seconds: 120);

            await _btAudio.PairAndConnectByMacAsync(
                btInfo.MacAddress,
                btName,
                onProgress: msg => Dispatcher.BeginInvoke(() => ShowToast(msg)));

            await RefreshBluetoothDevicesAsync();
        }
        catch (Exception ex)
        {
            ShowToast($"Erro no pareamento Bluetooth: {ex.Message}");
        }
        finally
        {
            BtOneClickButton.IsEnabled = true;
            BtConnectButton.IsEnabled = true;
            UpdateAudioVisualState();
        }
    }

    private async void BtConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_btAudio.Status == BluetoothSinkStatus.Connected)
        {
            _btAudio.Disconnect();
            UpdateAudioVisualState();
            return;
        }

        if (BluetoothDevicesCombo.SelectedItem is not BluetoothAudioDevice btDev)
        {
            ShowToast("Nenhum celular Bluetooth pareado. Use o botão de 1 clique acima.");
            return;
        }

        BtConnectButton.IsEnabled = false;
        try
        {
            await _btAudio.ConnectAsync(btDev);
        }
        finally
        {
            BtConnectButton.IsEnabled = true;
            UpdateAudioVisualState();
        }
    }

    private void LineInToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lineInAudio.IsRunning)
        {
            _lineInAudio.Stop();
            UpdateAudioVisualState();
            return;
        }

        if (InputDeviceCombo.SelectedItem is not AudioEndpointItem inputItem || string.IsNullOrWhiteSpace(inputItem.Id))
        {
            ShowToast("Selecione uma entrada de áudio (Cabo P2 / Line-In).");
            return;
        }

        try
        {
            _lineInAudio.Volume = (float)(PcVolumeSlider.Value / 100.0);
            _lineInAudio.IsMuted = MutePcCheck.IsChecked == true;
            _lineInAudio.Start(inputItem.Id, _selectedOutputDeviceId);
        }
        catch (Exception ex)
        {
            ShowToast($"Erro ao iniciar cabo P2 / Line-In: {ex.Message}");
        }
        finally
        {
            UpdateAudioVisualState();
        }
    }

    private void OpenBluetoothSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            BluetoothA2dpSinkService.OpenWindowsBluetoothSettings();
        }
        catch (Exception ex)
        {
            ShowToast($"Não foi possível abrir Configurações de Bluetooth: {ex.Message}");
        }
    }

    // ================= MORE POPUP ACTIONS =================

    private async Task RefreshAndroidNavBarStateAsync(AdbDevice device)
    {
        try
        {
            bool hidden = await _adb.GetAndroidNavBarHiddenAsync(device.Serial, device.ApiLevel);
            _androidNavBarHidden = hidden;
            await Dispatcher.InvokeAsync(UpdateNavBarToggleVisual);
        }
        catch
        {
            // Ignore read failure
        }
    }

    private async void ToggleAndroidNavBar_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        await ToggleAndroidNavBarAsync();
    }

    private async Task ToggleAndroidNavBarAsync()
    {
        var device = GetTargetDeviceOrWarn();
        if (device is null)
            return;

        bool nextHidden = !_androidNavBarHidden;
        var res = await _adb.SetAndroidNavBarHiddenAsync(device.Serial, device.ApiLevel, nextHidden);
        if (res.Success)
        {
            _androidNavBarHidden = nextHidden;
            UpdateNavBarToggleVisual();
            ShowToast(nextHidden
                ? "Botões do celular ocultos (Alt+N para mostrar)"
                : "Botões do celular visíveis");
        }
        else
        {
            ShowToast($"Não foi possível alterar os botões do celular: {res.StdErr} {res.StdOut}".Trim());
        }
    }

    private void UpdateNavBarToggleVisual()
    {
        var accent = (Brush)FindResource("AccentBlueBrush");
        var normal = (Brush)FindResource("TextPrimaryBrush");

        if (_androidNavBarHidden)
        {
            NavBarToggleIcon.Fill = accent;
            NavBarHiddenDot.Visibility = Visibility.Visible;
            NavBarToggleButton.ToolTip = "Mostrar botões de navegação do celular (Alt+N)";
            MoreNavBarToggleButton.Content = "Mostrar botões do celular (Alt+N)";
        }
        else
        {
            NavBarToggleIcon.Fill = normal;
            NavBarHiddenDot.Visibility = Visibility.Collapsed;
            NavBarToggleButton.ToolTip = "Esconder botões de navegação do celular (Alt+N)";
            MoreNavBarToggleButton.Content = "Esconder botões do celular (Alt+N)";
        }
    }

    private void TogglePhysicalScreen_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        TogglePhysicalScreen();
    }

    private void TogglePhysicalScreen()
    {
        if (_control is null)
            return;
        _physicalScreenOff = !_physicalScreenOff;
        _control.SetDisplayPower(!_physicalScreenOff);
        ShowToast(_physicalScreenOff ? "Tela física desligada (espelhando)" : "Tela física ligada");
    }

    private void ExpandNotifications_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        _control?.ExpandNotificationPanel();
    }

    private void ExpandSettings_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        _control?.ExpandSettingsPanel();
    }

    private void CollapsePanels_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        _control?.CollapsePanels();
    }

    private void RotateClientOnly_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        RotateClientVisual(90);
    }

    private void SendClipboard_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        if (_control is null)
            return;
        try
        {
            if (Clipboard.ContainsText())
            {
                _control.SetClipboard(Clipboard.GetText(), paste: true);
                ShowToast("Clipboard enviado e colado no celular");
            }
        }
        catch { }
    }

    private void AlwaysOnTopCheck_Changed(object sender, RoutedEventArgs e)
    {
        Topmost = AlwaysOnTopCheck.IsChecked == true;
    }

    private async Task CheckUpdatesSilentlyAsync()
    {
        try
        {
            var result = await GitHubUpdateService.CheckForUpdateAsync();
            _cachedUpdateResult = result;
            if (result.IsUpdateAvailable && result.Latest is not null)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    LauncherUpdateButton.Content = $"Atualização {result.Latest.TagName} disponível!";
                    LauncherUpdateButton.Foreground = (Brush)FindResource("AccentGreenBrush");
                    ShowToast($"Nova versão {result.Latest.TagName} disponível! Abra Atualizações para instalar.");
                });
            }
        }
        catch
        {
            // Ignore silent update check failures (e.g. offline)
        }
    }

    private void OpenUpdates_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        AudioPopup.IsOpen = false;
        var win = new UpdateWindow(Close, _cachedUpdateResult) { Owner = this };
        win.ShowDialog();
    }

    private AdbDevice? GetTargetDeviceOrWarn()
    {
        var device = _activeDevice ?? (DevicesListBox.SelectedItem as AdbDevice);
        if (device is null || !device.IsOnline)
        {
            ShowToast("Selecione um dispositivo Android online primeiro.");
            return null;
        }
        return device;
    }

    private void OpenFileTransfer_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        AudioPopup.IsOpen = false;
        var device = GetTargetDeviceOrWarn();
        if (device is null)
            return;

        var win = new FileTransferWindow(_adb, device, initialTabIndex: 0) { Owner = this };
        win.Show();
    }

    private void InstallApkMenu_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        AudioPopup.IsOpen = false;
        var device = GetTargetDeviceOrWarn();
        if (device is null)
            return;

        var win = new FileTransferWindow(_adb, device, initialTabIndex: 1) { Owner = this };
        win.Show();
    }

    private async void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        AudioPopup.IsOpen = false;
        await StopSessionAsync(returnToLauncher: true);
        SetStatus("Desconectado.");
    }

    // ================= MOUSE, TOUCH, SCROLL & DRAG-DROP =================

    private bool TryMapMouseEvent(MouseEventArgs e, out int devX, out int devY)
    {
        var pos = e.GetPosition(VideoContainer);
        return CoordinateMapper.TryMapToDevice(
            pos.X,
            pos.Y,
            VideoContainer.ActualWidth,
            VideoContainer.ActualHeight,
            _videoWidth,
            _videoHeight,
            _clientRotationDegrees,
            out devX,
            out devY);
    }

    private void VideoContainer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Alt+Drag anywhere on the phone screen moves the window (handy when sidebar is hidden).
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            DragMove();
            e.Handled = true;
            return;
        }

        if (_control is null || _videoWidth <= 0 || _videoHeight <= 0)
            return;

        if (TryMapMouseEvent(e, out int x, out int y))
        {
            _isTouching = true;
            VideoContainer.CaptureMouse();
            _control.SendTouch(
                AndroidMotionEventAction.Down,
                PointerIds.Mouse,
                x, y,
                (ushort)_videoWidth, (ushort)_videoHeight,
                pressure: 1.0f,
                AndroidMotionEventButtons.Primary,
                AndroidMotionEventButtons.Primary);
        }
    }

    private void VideoContainer_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isTouching || _control is null || _videoWidth <= 0 || _videoHeight <= 0)
            return;

        if (TryMapMouseEvent(e, out int x, out int y))
        {
            _control.SendTouch(
                AndroidMotionEventAction.Move,
                PointerIds.Mouse,
                x, y,
                (ushort)_videoWidth, (ushort)_videoHeight,
                pressure: 1.0f,
                AndroidMotionEventButtons.None,
                AndroidMotionEventButtons.Primary);
        }
    }

    private void VideoContainer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isTouching || _control is null)
            return;

        _isTouching = false;
        VideoContainer.ReleaseMouseCapture();

        var pos = e.GetPosition(VideoContainer);
        CoordinateMapper.TryMapToDevice(
            pos.X, pos.Y,
            VideoContainer.ActualWidth, VideoContainer.ActualHeight,
            _videoWidth, _videoHeight, _clientRotationDegrees,
            out int x, out int y);

        _control.SendTouch(
            AndroidMotionEventAction.Up,
            PointerIds.Mouse,
            x, y,
            (ushort)_videoWidth, (ushort)_videoHeight,
            pressure: 0.0f,
            AndroidMotionEventButtons.Primary,
            AndroidMotionEventButtons.None);
    }

    private void VideoContainer_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_control is null)
            return;
        _control.SendBackOrScreenOn();
        e.Handled = true;
    }

    private void VideoContainer_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_control is not null && e.ChangedButton == MouseButton.Middle)
        {
            _control.TapKey(AndroidKeycode.Home);
            e.Handled = true;
        }
    }

    private void VideoContainer_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_control is null || _videoWidth <= 0 || _videoHeight <= 0)
            return;

        if (TryMapMouseEvent(e, out int x, out int y))
        {
            float vScroll = e.Delta / 120.0f;
            _control.SendScroll(x, y, (ushort)_videoWidth, (ushort)_videoHeight, 0f, vScroll);
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (_activeDevice is not null && e.Data.GetDataPresent(DataFormats.FileDrop))
            e.Effects = DragDropEffects.Copy;
        else
            e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_activeDevice is null || !e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files)
            return;

        foreach (var file in files)
        {
            if (file.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            {
                ShowToast($"Instalando {Path.GetFileName(file)}...");
                var res = await _adb.InstallApkAsync(_activeDevice.Serial, file);
                ShowToast(res.Success ? $"APK instalado: {Path.GetFileName(file)}" : $"Erro ao instalar APK: {res.StdErr}".Trim());
            }
            else
            {
                ShowToast($"Enviando {Path.GetFileName(file)} para /sdcard/Download/...");
                var res = await _adb.PushFileAsync(_activeDevice.Serial, file);
                ShowToast(res.Success ? $"Arquivo enviado: {Path.GetFileName(file)}" : $"Erro ao enviar: {res.StdErr}".Trim());
            }
        }
    }

    // ================= KEYBOARD & SHORTCUTS =================

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        if (key == Key.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }

        if ((mods & ModifierKeys.Alt) != 0)
        {
            switch (key)
            {
                case Key.B:
                    ToggleSidebar();
                    e.Handled = true;
                    return;
                case Key.R when _control is not null:
                    await RotateDeviceAsync(+1);
                    e.Handled = true;
                    return;
                case Key.Left when _control is not null:
                    RotateClientVisual(-90);
                    e.Handled = true;
                    return;
                case Key.Right when _control is not null:
                    RotateClientVisual(+90);
                    e.Handled = true;
                    return;
                case Key.O when _control is not null:
                    TogglePhysicalScreen();
                    e.Handled = true;
                    return;
                case Key.N:
                    await ToggleAndroidNavBarAsync();
                    e.Handled = true;
                    return;
                case Key.S when _bitmap is not null:
                    CaptureScreenshot();
                    e.Handled = true;
                    return;
                case Key.H when _control is not null:
                    _control.TapKey(AndroidKeycode.Home);
                    e.Handled = true;
                    return;
                case Key.P when _control is not null:
                    _control.TapKey(AndroidKeycode.Power);
                    e.Handled = true;
                    return;
            }
        }

        if (_control is null || ConnectionPanel.Visibility == Visibility.Visible)
            return;

        if ((mods & ModifierKeys.Control) != 0 && key == Key.V)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    _control.SetClipboard(Clipboard.GetText(), paste: true);
                    e.Handled = true;
                    return;
                }
            }
            catch { }
        }

        if (KeyboardMapper.TryMapControlKey(key, mods, out var androidKey))
        {
            _control.SendKeyEvent(AndroidKeyEventAction.Down, androidKey, e.IsRepeat ? 1u : 0u, KeyboardMapper.ToMetaState(mods));
            e.Handled = true;
        }
    }

    private void Window_KeyUp(object sender, KeyEventArgs e)
    {
        if (_control is null || ConnectionPanel.Visibility == Visibility.Visible)
            return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (KeyboardMapper.TryMapControlKey(key, mods, out var androidKey))
        {
            _control.SendKeyEvent(AndroidKeyEventAction.Up, androidKey, 0, KeyboardMapper.ToMetaState(mods));
            e.Handled = true;
        }
    }

    private void Window_TextInput(object sender, TextCompositionEventArgs e)
    {
        if (_control is null || ConnectionPanel.Visibility == Visibility.Visible)
            return;

        if (!string.IsNullOrEmpty(e.Text) && !char.IsControl(e.Text[0]))
        {
            _control.SendText(e.Text);
            e.Handled = true;
        }
    }

    // ================= HELPERS =================

    private void SetStatus(string text) => StatusTextBlock.Text = text;

    private void ShowToast(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;
        ToastText.Text = message;
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isClosing)
            return;
        _isClosing = true;
        _lineInAudio.Dispose();
        _btAudio.Dispose();
        await StopSessionAsync(returnToLauncher: false);
    }
}
