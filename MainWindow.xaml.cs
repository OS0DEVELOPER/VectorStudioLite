using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VectorStudioLite.Models;
using VectorStudioLite.Services;

namespace VectorStudioLite
{
    public partial class MainWindow : Window
    {
        private const int HOTKEY_ID = 0x5653;
        private const int WM_HOTKEY = 0x0312;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private AppSettings _settings;
        private List<MonitorDisplayInfo> _monitors = new();
        private List<CapturableWindowInfo> _openWindows = new();
        private EngineCapabilities? _engine;
        private readonly AudioMixerEngine _audioMixer = new();
        private readonly WgcWindowCaptureEngine _wgcEngine = new();

        private Process? _ffmpegProcess;
        private readonly DispatcherTimer _uiTimer;
        private readonly DispatcherTimer _previewTimer;
        private int _previewBusyFlag;
        private DateTime _startTime;
        private bool _isRecording;
        private bool _intentionalStop;
        private string? _currentOutputFile;
        private readonly List<string> _recentStderrLines = new();
        private HwndSource? _hwndSource;
        private IntPtr _ownHandle = IntPtr.Zero;
        private bool _isInitializingUi = true;

        public MainWindow()
        {
            InitializeComponent();
            _settings = AppSettings.Load();
            _monitors = DisplayService.GetConnectedMonitors();

            _audioMixer.WarningRaised += msg =>
            {
                Dispatcher.BeginInvoke(() => ShowAlert("Audio Device Notice", msg, isError: false));
            };

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _uiTimer.Tick += UiTimer_Tick;

            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _previewTimer.Tick += PreviewTimer_Tick;

            SourceInitialized += MainWindow_SourceInitialized;
            Loaded += async (_, _) => await InitializeStudioAsync();
        }

        private void MainWindow_SourceInitialized(object? sender, EventArgs e)
        {
            var helper = new WindowInteropHelper(this);
            _ownHandle = helper.Handle;
            _hwndSource = HwndSource.FromHwnd(_ownHandle);
            _hwndSource?.AddHook(WndProc);
            RegisterGlobalHotkey();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
            {
                Dispatcher.BeginInvoke(() => BtnStartStop_Click(this, new RoutedEventArgs()));
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void RegisterGlobalHotkey()
        {
            if (_hwndSource == null) return;
            UnregisterHotKey(_hwndSource.Handle, HOTKEY_ID);

            uint mods = 0;
            uint vk = 0x78; // F9

            switch (_settings.RecordHotkey)
            {
                case "F10": vk = 0x79; break;
                case "Ctrl+Shift+R": mods = 0x0002 | 0x0004; vk = 0x52; break;
                case "Alt+F9": mods = 0x0001; vk = 0x78; break;
                default: vk = 0x78; break;
            }

            RegisterHotKey(_hwndSource.Handle, HOTKEY_ID, mods, vk);
        }

        private async Task InitializeStudioAsync()
        {
            RefreshOpenWindowsList();
            ApplySettingsToMainUi();
            _isInitializingUi = false;

            _engine = await Task.Run(EngineResolver.ProbeEngine);
            if (!_engine.Found)
            {
                ShowAlert(
                    "Capture Engine Missing from App Bundle",
                    "The private video engine (Engine\\ffmpeg.exe) was not found. Run publish-shippable.bat so ffmpeg.exe is bundled automatically inside the Engine folder.");
                TxtStatus.Text = "Engine Missing";
            }
            else
            {
                AppendLog($"Engine loaded ({(_engine.IsBundled ? "Bundled" : "System PATH")}): {_engine.VersionSummary}");
                foreach (var m in _monitors)
                {
                    AppendLog($"Detected {m.FriendlyLabel} ({m.SupportedResolutions.Count} resolutions)");
                }

                bool selectedHwMissing =
                    (_settings.EncoderType is 0 or 1 && !_engine.SupportsNvenc) ||
                    (_settings.EncoderType is 3 or 4 && !_engine.SupportsAmf)   ||
                    (_settings.EncoderType is 5 or 6 && !_engine.SupportsQsv);

                if (selectedHwMissing)
                {
                    _settings.EncoderType = 2;
                    _settings.Save();
                    AppendLog("[Engine] Selected hardware GPU encoder unavailable on this PC. Switched to CPU x264.");
                }

                if (!_engine.SupportsDdagrab && _settings.CaptureEngine == 0)
                {
                    _settings.CaptureEngine = 1;
                    _settings.Save();
                }
            }

            RestartAudioMonitoring();
            UpdateProfileSummary();
            _uiTimer.Start();
            ConfigurePreviewTimer();
        }

        private void RefreshOpenWindowsList()
        {
            IntPtr prevHandle = (CmbTargetWindow.SelectedItem as CapturableWindowInfo)?.Handle ?? IntPtr.Zero;
            _openWindows = WindowCaptureService.GetOpenWindows(_ownHandle);
            CmbTargetWindow.ItemsSource = _openWindows;

            if (_openWindows.Count > 0)
            {
                int matchIdx = _openWindows.FindIndex(w => w.Handle == prevHandle);
                CmbTargetWindow.SelectedIndex = matchIdx >= 0 ? matchIdx : 0;
            }
        }

        private MonitorDisplayInfo GetSelectedMonitor()
        {
            int idx = Math.Clamp(_settings.SelectedMonitorIndex, 0, Math.Max(0, _monitors.Count - 1));
            return _monitors[idx];
        }

        private MonitorDisplayInfo FindMonitorContainingRect(Int32Rect rect)
        {
            int cx = rect.X + rect.Width / 2;
            int cy = rect.Y + rect.Height / 2;
            var match = _monitors.FirstOrDefault(m =>
                cx >= m.X && cx < m.X + m.Width && cy >= m.Y && cy < m.Y + m.Height);
            return match ?? GetSelectedMonitor();
        }

        private void ApplySettingsToMainUi()
        {
            CmbSourceMode.SelectedIndex = Math.Clamp(_settings.CaptureMode, 0, 3);
            ChkQuickCursor.IsChecked = _settings.DrawMouseCursor;
            UpdateSourceSubPanels();

            SldDesktopVol.Value = Math.Clamp(_settings.DesktopVolume * 100f, 0f, 100f);
            SldMicVol.Value = Math.Clamp(_settings.MicVolume * 100f, 0f, 100f);
            UpdateAudioControlsVisuals();
            UpdateRegionSummary();
            UpdateProfileSummary();
        }

        private void UpdateSourceSubPanels()
        {
            BtnDragRegion.Visibility = _settings.CaptureMode == 2 ? Visibility.Visible : Visibility.Collapsed;
            WindowPickerPanel.Visibility = _settings.CaptureMode == 3 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RestartAudioMonitoring()
        {
            _audioMixer.SetDesktopGain(_settings.DesktopVolume, _settings.DesktopMuted);
            _audioMixer.SetMicGain(_settings.MicVolume, _settings.MicMuted);
            _audioMixer.StartMonitoring(
                _settings.CaptureDesktopAudio, _settings.DesktopDeviceId,
                _settings.CaptureMicAudio, _settings.MicDeviceId,
                _settings.AudioSampleRate);
        }

        private void ConfigurePreviewTimer()
        {
            bool shouldRun = _settings.EnableLivePreview && !(_isRecording && _settings.PausePreviewWhileRecording);
            if (shouldRun)
            {
                int ms = Math.Clamp(1000 / Math.Max(1, _settings.PreviewFps), 100, 500);
                _previewTimer.Interval = TimeSpan.FromMilliseconds(ms);
                _previewTimer.Start();
                TxtPreviewPlaceholder.Visibility = Visibility.Collapsed;
            }
            else
            {
                _previewTimer.Stop();
                if (_isRecording && _settings.PausePreviewWhileRecording)
                {
                    TxtPreviewPlaceholder.Text = "● Recording Active — Live Preview Paused for Zero Alt-Tab Jitter";
                }
                else
                {
                    ImgPreview.Source = null;
                    TxtPreviewPlaceholder.Text = "Live Canvas Preview Disabled in Settings";
                }
                TxtPreviewPlaceholder.Visibility = Visibility.Visible;
            }
        }

        private void UpdateProfileSummary()
        {
            string enc = _settings.EncoderType switch
            {
                0 => "NVENC H.264",
                1 => "NVENC HEVC",
                3 => "AMD AMF H.264",
                4 => "AMD AMF HEVC",
                5 => "Intel QSV H.264",
                6 => "Intel QSV HEVC",
                _ => "CPU x264"
            };
            string audioLabel = (_settings.CaptureDesktopAudio, _settings.CaptureMicAudio) switch
            {
                (true, true) => "Desktop + Mic",
                (true, false) => "Desktop Only",
                (false, true) => "Mic Only",
                _ => "Muted"
            };

            TxtProfileSummary.Text = $"{_settings.Fps} FPS CFR  •  {enc}  •  {_settings.ContainerFormat.ToUpperInvariant()}  •  {audioLabel}";
            BtnStartStop.Content = _isRecording
                ? $"■  Stop Recording ({_settings.RecordHotkey})"
                : $"●  Start Recording ({_settings.RecordHotkey})";
        }

        private void UpdateRegionSummary()
        {
            var rect = GetCurrentCapturePhysicalRect();
            var mon = GetSelectedMonitor();
            var win = CmbTargetWindow.SelectedItem as CapturableWindowInfo;

            TxtRegionSummary.Text = _settings.CaptureMode switch
            {
                0 => $"{mon.FriendlyLabel}",
                1 => $"All Monitors: {rect.Width}×{rect.Height} px",
                2 => $"Region: {rect.Width}×{rect.Height} at ({rect.X}, {rect.Y})",
                3 => win != null
                    ? $"Isolated WGC: {win.ProcessName} ({rect.Width}×{rect.Height} px — no overlays)"
                    : "Click ↻ to detect open games or app windows",
                _ => ""
            };

            string outResLabel = string.Equals(_settings.OutputScale, "Native", StringComparison.OrdinalIgnoreCase)
                ? $"{rect.Width}×{rect.Height}"
                : _settings.OutputScale.Replace("x", "×");
            TxtCanvasInfo.Text = $"{outResLabel}  @  {_settings.Fps} FPS";
        }

        private Int32Rect GetCurrentCapturePhysicalRect()
        {
            if (_settings.CaptureMode == 1)
            {
                return DisplayService.GetVirtualDesktopPhysicalBounds(_monitors);
            }
            if (_settings.CaptureMode == 2)
            {
                return new Int32Rect(_settings.RegionX, _settings.RegionY, _settings.RegionW, _settings.RegionH);
            }
            if (_settings.CaptureMode == 3 && CmbTargetWindow.SelectedItem is CapturableWindowInfo win)
            {
                if (WindowCaptureService.TryGetWindowPhysicalRect(win.Handle, out Int32Rect liveRect, out bool isMin) && !isMin && liveRect.Width >= 64)
                {
                    return liveRect;
                }
                if (win.Width >= 64 && win.Height >= 64)
                {
                    return new Int32Rect(win.X, win.Y, win.Width, win.Height);
                }
            }

            var mon = GetSelectedMonitor();
            return new Int32Rect(mon.X, mon.Y, mon.Width, mon.Height);
        }

        private async void PreviewTimer_Tick(object? sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized || !_settings.EnableLivePreview) return;
            if (_isRecording && _settings.PausePreviewWhileRecording) return;
            if (Interlocked.Exchange(ref _previewBusyFlag, 1) == 1) return;

            try
            {
                System.Windows.Media.Imaging.BitmapSource? bmp;
                if (_settings.CaptureMode == 3 && CmbTargetWindow.SelectedItem is CapturableWindowInfo targetWin)
                {
                    IntPtr hWnd = targetWin.Handle;
                    bmp = await Task.Run(() => ScreenPreviewCapture.CaptureWindowIsolated(hWnd, 640));
                }
                else
                {
                    var rect = GetCurrentCapturePhysicalRect();
                    bmp = await Task.Run(() => ScreenPreviewCapture.CaptureScaledRegion(rect.X, rect.Y, rect.Width, rect.Height, 640));
                }
                if (bmp != null)
                {
                    ImgPreview.Source = bmp;
                }
            }
            finally
            {
                Interlocked.Exchange(ref _previewBusyFlag, 0);
            }
        }

        private void UiTimer_Tick(object? sender, EventArgs e)
        {
            if (_isRecording)
            {
                TxtTimer.Text = (DateTime.Now - _startTime).ToString(@"hh\:mm\:ss");
            }

            double maxBarWidth = 280;
            if (MeterDesktop.Parent is FrameworkElement parentD && parentD.ActualWidth > 10)
            {
                maxBarWidth = parentD.ActualWidth;
            }

            MeterDesktop.Width = maxBarWidth * Math.Clamp(_audioMixer.DesktopPeak, 0f, 1f);
            MeterMic.Width = maxBarWidth * Math.Clamp(_audioMixer.MicPeak, 0f, 1f);
            _audioMixer.DecayMeters();
        }

        private void CmbSourceMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializingUi) return;
            _settings.CaptureMode = CmbSourceMode.SelectedIndex;
            _settings.Save();
            UpdateSourceSubPanels();
            if (_settings.CaptureMode == 3)
            {
                RefreshOpenWindowsList();
            }
            UpdateRegionSummary();
        }

        private void CmbTargetWindow_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializingUi) return;
            UpdateRegionSummary();
        }

        private void BtnRefreshWindows_Click(object sender, RoutedEventArgs e)
        {
            RefreshOpenWindowsList();
            UpdateRegionSummary();
            TxtStatus.Text = $"Found {_openWindows.Count} open window(s)";
        }

        private void ChkQuickCursor_Click(object sender, RoutedEventArgs e)
        {
            _settings.DrawMouseCursor = ChkQuickCursor.IsChecked == true;
            _settings.Save();
        }

        private void BtnDragRegion_Click(object sender, RoutedEventArgs e)
        {
            if (_isRecording) return;
            WindowState prev = WindowState;
            WindowState = WindowState.Minimized;

            try
            {
                var overlay = new RegionOverlayWindow();
                if (overlay.ShowDialog() == true && overlay.HasSelection)
                {
                    var r = overlay.SelectedPhysicalRegion;
                    _settings.RegionX = r.X;
                    _settings.RegionY = r.Y;
                    _settings.RegionW = r.Width;
                    _settings.RegionH = r.Height;
                    _settings.Save();
                    UpdateRegionSummary();
                    TxtStatus.Text = $"Region set: {r.Width}×{r.Height}";
                }
            }
            finally
            {
                WindowState = prev == WindowState.Minimized ? WindowState.Normal : prev;
                Activate();
            }
        }

        private void SldDesktopVol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isInitializingUi) return;
            _settings.DesktopVolume = (float)(SldDesktopVol.Value / 100.0);
            _audioMixer.SetDesktopGain(_settings.DesktopVolume, _settings.DesktopMuted);
            UpdateAudioControlsVisuals();
            _settings.Save();
        }

        private void BtnMuteDesktop_Click(object sender, RoutedEventArgs e)
        {
            _settings.DesktopMuted = !_settings.DesktopMuted;
            _audioMixer.SetDesktopGain(_settings.DesktopVolume, _settings.DesktopMuted);
            UpdateAudioControlsVisuals();
            _settings.Save();
        }

        private void SldMicVol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isInitializingUi) return;
            _settings.MicVolume = (float)(SldMicVol.Value / 100.0);
            _audioMixer.SetMicGain(_settings.MicVolume, _settings.MicMuted);
            UpdateAudioControlsVisuals();
            _settings.Save();
        }

        private void BtnMuteMic_Click(object sender, RoutedEventArgs e)
        {
            _settings.MicMuted = !_settings.MicMuted;
            _audioMixer.SetMicGain(_settings.MicVolume, _settings.MicMuted);
            UpdateAudioControlsVisuals();
            _settings.Save();
        }

        private void UpdateAudioControlsVisuals()
        {
            TxtDesktopPct.Text = _settings.DesktopMuted ? "MUTED" : $"{(int)Math.Round(_settings.DesktopVolume * 100)}%";
            BtnMuteDesktop.Content = _settings.DesktopMuted ? "🔇" : "🔊";
            BtnMuteDesktop.BorderBrush = _settings.DesktopMuted
                ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
                : new SolidColorBrush(Color.FromRgb(63, 63, 70));

            TxtMicPct.Text = _settings.MicMuted ? "MUTED" : $"{(int)Math.Round(_settings.MicVolume * 100)}%";
            BtnMuteMic.Content = _settings.MicMuted ? "🔇" : "🎙";
            BtnMuteMic.BorderBrush = _settings.MicMuted
                ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
                : new SolidColorBrush(Color.FromRgb(63, 63, 70));
        }

        private void OpenSettingsDialog(int initialTabIndex)
        {
            if (_isRecording && initialTabIndex != 5)
            {
                ShowAlert("Settings Locked While Recording", "Stop the active recording before changing capture or audio settings.", isError: false);
                return;
            }

            _monitors = DisplayService.GetConnectedMonitors();
            var dlg = new SettingsWindow(_settings, _monitors, initialTabIndex, _engine) { Owner = this };
            if (dlg.ShowDialog() == true && !_isRecording)
            {
                _settings = dlg.EditedSettings;
                _settings.Save();
                _isInitializingUi = true;
                ApplySettingsToMainUi();
                _isInitializingUi = false;

                RegisterGlobalHotkey();
                RestartAudioMonitoring();
                ConfigurePreviewTimer();
                TxtStatus.Text = "Settings saved";
            }
        }

        private void BtnSettings_Click(object sender, RoutedEventArgs e) => OpenSettingsDialog(0);
        private void BtnAbout_Click(object sender, RoutedEventArgs e) => OpenSettingsDialog(5);

        private void BtnMergeParts_Click(object sender, RoutedEventArgs e)
        {
            if (_engine == null || !_engine.Found)
            {
                ShowAlert("Engine Missing", "FFmpeg engine is required for Instant Merge. Run publish-shippable.bat or ensure ffmpeg.exe is bundled in Engine\\.");
                return;
            }

            var mergeWin = new VideoMergeWindow(_engine.ExecutablePath, _settings.OutputDirectory) { Owner = this };
            mergeWin.ShowDialog();
        }

        private async void BtnStartStop_Click(object sender, RoutedEventArgs e)
        {
            if (_isRecording)
            {
                await StopRecordingAsync();
            }
            else
            {
                StartRecording();
            }
        }

        private void StartRecording()
        {
            AlertBanner.Visibility = Visibility.Collapsed;
            _recentStderrLines.Clear();

            if (_engine == null || !_engine.Found)
            {
                ShowAlert(
                    "Recording Engine Not Installed",
                    "The bundled Engine\\ffmpeg.exe file is missing. Run publish-shippable.bat or place ffmpeg.exe inside the Engine folder.");
                return;
            }

            try
            {
                Directory.CreateDirectory(_settings.OutputDirectory);
                string probe = Path.Combine(_settings.OutputDirectory, $".perm_{Guid.NewGuid():N}.tmp");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
            }
            catch (Exception ex)
            {
                ShowAlert(
                    "Cannot Save to Output Folder",
                    $"Windows blocked writing to '{_settings.OutputDirectory}' ({ex.Message}). Open Settings > Output and choose a writable folder.");
                return;
            }

            _monitors = DisplayService.GetConnectedMonitors();
            var virtualBounds = DisplayService.GetVirtualDesktopPhysicalBounds(_monitors);
            IntPtr targetWindowHwnd = IntPtr.Zero;
            Int32Rect captureRect;

            if (_settings.CaptureMode == 3)
            {
                if (CmbTargetWindow.SelectedItem is not CapturableWindowInfo selectedWin)
                {
                    ShowAlert("No Target Window Selected", "Click the ↻ button in the Sources dock and choose the game or app window you want to record.");
                    return;
                }

                if (!WindowCaptureService.TryGetWindowPhysicalRect(selectedWin.Handle, out Int32Rect liveWinRect, out bool isMin))
                {
                    ShowAlert("Target Window Was Closed", "That game or app window is no longer open. Click ↻ in Sources and pick an active window.");
                    RefreshOpenWindowsList();
                    return;
                }

                if (isMin || liveWinRect.Width < 64 || liveWinRect.Height < 64)
                {
                    ShowAlert(
                        "Target Window Is Minimized",
                        $"Restore '{selectedWin.ProcessName}' from your taskbar before pressing Start Recording (or use your global hotkey '{_settings.RecordHotkey}' while inside the game).");
                    return;
                }

                targetWindowHwnd = selectedWin.Handle;

                var hostMon = FindMonitorContainingRect(liveWinRect);
                int clampedX = Math.Clamp(liveWinRect.X, hostMon.X, hostMon.X + hostMon.Width - 64);
                int clampedY = Math.Clamp(liveWinRect.Y, hostMon.Y, hostMon.Y + hostMon.Height - 64);
                int clampedW = Math.Min(liveWinRect.Width, hostMon.X + hostMon.Width - clampedX);
                int clampedH = Math.Min(liveWinRect.Height, hostMon.Y + hostMon.Height - clampedY);
                clampedW -= clampedW % 2;
                clampedH -= clampedH % 2;
                captureRect = new Int32Rect(clampedX, clampedY, clampedW, clampedH);
            }
            else
            {
                captureRect = GetCurrentCapturePhysicalRect();
                if (_settings.CaptureMode == 2)
                {
                    if (captureRect.Width < 64 || captureRect.Height < 64 ||
                        captureRect.X < virtualBounds.X || captureRect.Y < virtualBounds.Y ||
                        captureRect.X + captureRect.Width > virtualBounds.X + virtualBounds.Width ||
                        captureRect.Y + captureRect.Height > virtualBounds.Y + virtualBounds.Height)
                    {
                        ShowAlert(
                            "Capture Region Out of Screen Bounds",
                            "Your selected region extends outside your monitor. Click 'Drag & Adjust Region on Screen' to select inside your display.");
                        return;
                    }
                }
            }

            // Start Isolated WGC Window Capture Pipe when in Specific Window / Game mode
            string? videoPipeName = null;
            if (_settings.CaptureMode == 3 && targetWindowHwnd != IntPtr.Zero)
            {
                try
                {
                    videoPipeName = $"VectorStudioVideo_{Guid.NewGuid():N}";
                    var (wgcW, wgcH) = _wgcEngine.Start(targetWindowHwnd, _settings.Fps, _settings.DrawMouseCursor, videoPipeName);
                    captureRect = new Int32Rect(captureRect.X, captureRect.Y, wgcW, wgcH);
                    AppendLog($"WGC Isolated Window Capture locked: {wgcW}×{wgcH} @ {_settings.Fps} FPS (overlapping apps excluded)");
                }
                catch (Exception ex)
                {
                    _wgcEngine.Stop();
                    ShowAlert("Isolated Window Capture Error", ex.Message);
                    return;
                }
            }

            string? audioPipeName = null;
            if (_audioMixer.HasAnyActiveSource)
            {
                audioPipeName = $"VectorStudioAudio_{Guid.NewGuid():N}";
                _audioMixer.StartPipeStreaming(audioPipeName);
            }

            string ext = _settings.ContainerFormat.ToLowerInvariant();
            string fileName = $"{_settings.FilenamePrefix}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.{ext}";
            _currentOutputFile = Path.Combine(_settings.OutputDirectory, fileName);

            string args = BuildFfmpegPipelineArguments(_currentOutputFile, captureRect, videoPipeName, audioPipeName);
            AppendLog($"Launch -> {fileName}");

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = _engine.ExecutablePath,
                    Arguments = args,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                _ffmpegProcess = new Process { StartInfo = psi, EnableRaisingEvents = true };
                _ffmpegProcess.ErrorDataReceived += (_, err) =>
                {
                    if (!string.IsNullOrEmpty(err.Data))
                    {
                        lock (_recentStderrLines)
                        {
                            _recentStderrLines.Add(err.Data);
                            if (_recentStderrLines.Count > 35) _recentStderrLines.RemoveAt(0);
                        }
                        Dispatcher.BeginInvoke(() => AppendLog(err.Data));
                    }
                };
                _ffmpegProcess.Exited += (_, _) => Dispatcher.BeginInvoke(OnProcessExitedUnexpectedly);

                if (!_ffmpegProcess.Start())
                {
                    _wgcEngine.Stop();
                    _audioMixer.StopPipeStreaming();
                    ShowAlert("Failed to Start Capture", "Windows could not start the recording engine process.");
                    return;
                }

                _ffmpegProcess.BeginErrorReadLine();
                _intentionalStop = false;
                _isRecording = true;
                _startTime = DateTime.Now;
                SetRecordingUiState(true);
                ConfigurePreviewTimer();
                TxtStatus.Text = $"Recording -> {fileName}";

                if (_settings.MinimizeOnRecord)
                {
                    WindowState = WindowState.Minimized;
                }
            }
            catch (Exception ex)
            {
                _wgcEngine.Stop();
                _audioMixer.StopPipeStreaming();
                ShowAlert("Startup Error", $"Could not launch recording: {ex.Message}");
            }
        }

  private string BuildFfmpegPipelineArguments(string outputPath, Int32Rect rect, string? videoPipeName, string? audioPipeName)
        {
            int fps = _settings.Fps;
            string drawMouse = _settings.DrawMouseCursor ? "1" : "0";
            bool useDxgi = _settings.CaptureEngine == 0;
            bool allMonitors = _settings.CaptureMode == 1;
            bool isWgcWindowPipe = !string.IsNullOrEmpty(videoPipeName);
            bool hasAudio = !string.IsNullOrEmpty(audioPipeName);
            bool isAmfOrQsv = _settings.EncoderType is >= 3 and <= 6;
            string targetPixFmt = isAmfOrQsv ? "nv12" : "yuv420p";

            var hostMon = _settings.CaptureMode == 2
                ? FindMonitorContainingRect(rect)
                : GetSelectedMonitor();

            bool needsScaling = false;
            string scaleFilter = "";
            if (!string.Equals(_settings.OutputScale, "Native", StringComparison.OrdinalIgnoreCase))
            {
                var parts = _settings.OutputScale.Split('x');
                if (parts.Length == 2 && int.TryParse(parts[0], out int tw) && int.TryParse(parts[1], out int th))
                {
                    tw -= tw % 2;
                    th -= th % 2;
                    if (tw != rect.Width || th != rect.Height)
                    {
                        needsScaling = true;
                        scaleFilter = $"scale={tw}:{th}:flags=fast_bilinear";
                    }
                }
            }

            string rateFlags = _settings.RateControl == 1
                ? $"-rc cbr -b:v {_settings.BitrateKbps}k -maxrate {_settings.BitrateKbps}k -bufsize {_settings.BitrateKbps * 2}k"
                : $"-rc vbr -cq {_settings.CqQuality} -b:v 0";

            string x264RateFlags = _settings.RateControl == 1
                ? $"-b:v {_settings.BitrateKbps}k -maxrate {_settings.BitrateKbps}k -bufsize {_settings.BitrateKbps * 2}k"
                : $"-crf {_settings.CqQuality}";

            string amfRateFlags = _settings.RateControl == 1
                ? $"-rc cbr -b:v {_settings.BitrateKbps}k -maxrate {_settings.BitrateKbps}k -bufsize {_settings.BitrateKbps * 2}k"
                : $"-rc cqp -qp_i {_settings.CqQuality} -qp_p {_settings.CqQuality}";

            string qsvRateFlags = _settings.RateControl == 1
                ? $"-b:v {_settings.BitrateKbps}k -maxrate {_settings.BitrateKbps}k -bufsize {_settings.BitrateKbps * 2}k"
                : $"-global_quality {_settings.CqQuality}";

            string BuildCodec(bool gdiCpuPreset) => _settings.EncoderType switch
            {
                0 => $"-c:v h264_nvenc -preset {_settings.NvencPreset} -tune ll -profile:v high -forced-idr 1 -bf 0 {rateFlags}",
                1 => $"-c:v hevc_nvenc -preset {_settings.NvencPreset} -tune ll -profile:v main -forced-idr 1 -bf 0 {rateFlags}",
                3 => $"-c:v h264_amf -usage transcoding -quality balanced -profile:v high -bf 0 {amfRateFlags}",
                4 => $"-c:v hevc_amf -usage transcoding -quality balanced -profile:v main {amfRateFlags}",
                5 => $"-c:v h264_qsv -preset veryfast -profile:v high -forced_idr 1 -bf 0 {qsvRateFlags}",
                6 => $"-c:v hevc_qsv -preset veryfast -profile:v main -forced_idr 1 -bf 0 {qsvRateFlags}",
                _ => gdiCpuPreset
                    ? $"-c:v libx264 -preset veryfast -profile:v main -bf 0 -x264-params \"scenecut=0:open-gop=0\" {x264RateFlags}"
                    : $"-c:v libx264 -preset superfast -tune zerolatency -profile:v main -x264-params \"scenecut=0:open-gop=0\" {x264RateFlags}"
            };

            string itsoffset = "";
            if (_settings.AudioSyncOffsetMs != 0)
            {
                double sec = _settings.AudioSyncOffsetMs / 1000.0;
                itsoffset = $"-itsoffset {sec.ToString("0.###", CultureInfo.InvariantCulture)} ";
            }

            string audioInput = hasAudio
                ? $"{itsoffset}-f s16le -ar {_settings.AudioSampleRate} -ac 2 -i \"\\\\.\\pipe\\{audioPipeName}\""
                : "";

            // Pad trailing audio to exact video duration to prevent cut-point pops during -c copy merges
            string audioOutputFlags = hasAudio
                ? $"-af \"aresample=async=1000:first_pts=0,apad\" -shortest -c:a aac -b:a {_settings.AudioBitrateKbps}k"
                : "-an";

            string movFlags = "";
            if (_settings.ContainerFormat is "mp4" or "mov")
            {
                movFlags = _settings.CrashSafeFragmentedMp4
                    ? "-movflags frag_keyframe+empty_moov+default_base_moof"
                    : "-movflags +faststart";
            }

            string cfrFlags = $"-fps_mode cfr -r {fps} -g {fps * 2}";

            // 1. TRUE ISOLATED SPECIFIC WINDOW PIPELINE (Windows.Graphics.Capture -> RawVideo Named Pipe)
            if (isWgcWindowPipe)
            {
                string rawVideoInput = $"-use_wallclock_as_timestamps 1 -f rawvideo -pixel_format bgr0 -video_size {rect.Width}x{rect.Height} -framerate {fps} -i \"\\\\.\\pipe\\{videoPipeName}\"";
                string vf = needsScaling
                    ? $"-vf \"setpts=PTS-STARTPTS,{scaleFilter},format={targetPixFmt}\""
                    : $"-vf \"setpts=PTS-STARTPTS,format={targetPixFmt}\"";

                string vCodec = BuildCodec(gdiCpuPreset: false);
                string maps = hasAudio ? "-map 0:v -map 1:a" : "-map 0:v";
                return $"-hide_banner -y {rawVideoInput} {audioInput} {vf} {maps} {cfrFlags} {vCodec} {audioOutputFlags} {movFlags} \"{outputPath}\"";
            }

            // 2. DXGI DESKTOP DUPLICATION GPU PIPELINE
            if (useDxgi)
            {
                int monIdx = allMonitors ? 0 : hostMon.OutputIndex;
                string dda;
                if (_settings.CaptureMode == 0 || allMonitors)
                {
                    dda = $"ddagrab=output_idx={monIdx}:framerate={fps}:draw_mouse={drawMouse}:dup_frames=1";
                }
                else
                {
                    int localX = Math.Max(0, rect.X - hostMon.X);
                    int localY = Math.Max(0, rect.Y - hostMon.Y);
                    dda = $"ddagrab=output_idx={monIdx}:framerate={fps}:draw_mouse={drawMouse}:dup_frames=1:offset_x={localX}:offset_y={localY}:video_size={rect.Width}x{rect.Height}";
                }

                string filterGraph;
                if (_settings.EncoderType is 0 or 1)
                {
                    // NVIDIA NVENC zero-copy D3D11 path when Native
                    filterGraph = needsScaling
                        ? $"{dda},hwdownload,format=bgra,{scaleFilter},format=yuv420p[v]"
                        : $"{dda}[v]";
                }
                else
                {
                    // CPU x264 (yuv420p) + AMD AMF / Intel QSV (nv12) safe download path
                    string scalePart = needsScaling ? $",{scaleFilter}" : "";
                    filterGraph = $"{dda},hwdownload,format=bgra{scalePart},format={targetPixFmt}[v]";
                }

                string vCodec = BuildCodec(gdiCpuPreset: false);
                string audioMap = hasAudio ? "-map 0:a" : "";
                return $"-hide_banner -y -init_hw_device d3d11va {audioInput} -filter_complex \"{filterGraph}\" -map \"[v]\" {audioMap} {cfrFlags} {vCodec} {audioOutputFlags} {movFlags} \"{outputPath}\"";
            }

            // 3. WINDOWS GDI FALLBACK PIPELINE
            {
                string gdiInput;
                if (allMonitors || (_settings.CaptureMode == 0 && _monitors.Count <= 1))
                {
                    gdiInput = $"-f gdigrab -framerate {fps} -draw_mouse {drawMouse} -i desktop";
                }
                else
                {
                    gdiInput = $"-f gdigrab -framerate {fps} -draw_mouse {drawMouse} -offset_x {rect.X} -offset_y {rect.Y} -video_size {rect.Width}x{rect.Height} -i desktop";
                }

                string vf = needsScaling
                    ? $"-vf \"{scaleFilter},format={targetPixFmt}\""
                    : $"-vf \"scale=trunc(iw/2)*2:trunc(ih/2)*2,format={targetPixFmt}\"";

                string vCodec = BuildCodec(gdiCpuPreset: true);
                string maps = hasAudio ? "-map 0:v -map 1:a" : "-map 0:v";
                return $"-hide_banner -y {gdiInput} {audioInput} {vf} {maps} {cfrFlags} {vCodec} {audioOutputFlags} {movFlags} \"{outputPath}\"";
            }
        }

        private async Task StopRecordingAsync()
        {
            if (!_isRecording || _ffmpegProcess == null) return;

            _intentionalStop = true;
            _isRecording = false;
            BtnStartStop.IsEnabled = false;
            TxtStatus.Text = "Finalizing video file...";

           try
            {
                if (!_ffmpegProcess.HasExited)
                {
                    await _ffmpegProcess.StandardInput.WriteLineAsync("q");
                    await _ffmpegProcess.StandardInput.FlushAsync();

                    bool exited = await Task.Run(() => _ffmpegProcess.WaitForExit(6000));
                    if (!exited && !_ffmpegProcess.HasExited)
                    {
                        _ffmpegProcess.Kill();
                    }
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[Stop Notice] {ex.Message}");
            }
            finally
            {
                _wgcEngine.Stop();
                _audioMixer.StopPipeStreaming();
                _ffmpegProcess?.Dispose();
                _ffmpegProcess = null;
                SetRecordingUiState(false);
                ConfigurePreviewTimer();
                TxtStatus.Text = $"Saved: {Path.GetFileName(_currentOutputFile)}";
                AppendLog($"Saved -> {_currentOutputFile}");
            }
        }

        private void OnProcessExitedUnexpectedly()
        {
            if (!_isRecording || _intentionalStop) return;

            _isRecording = false;
            _wgcEngine.Stop();
            _audioMixer.StopPipeStreaming();
            SetRecordingUiState(false);
            ConfigurePreviewTimer();
            TxtStatus.Text = "Recording stopped unexpectedly";

            string logs;
            string prevError = "";
            string lastError = "Unknown FFmpeg error. Click 'Diagnostics Log' for details.";

            lock (_recentStderrLines)
            {
                var sb = new System.Text.StringBuilder();
                foreach (var line in _recentStderrLines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    string trimmed = line.Trim();

                    // Ignore FFmpeg startup banner lines like "configuration: --enable-nvenc --enable-d3d11va"
                    if (trimmed.StartsWith("configuration:", StringComparison.OrdinalIgnoreCase)) continue;

                    sb.AppendLine(trimmed);
                    prevError = lastError;
                    lastError = trimmed;
                }
                logs = sb.ToString();
            }

            bool isHardwareSelected = _settings.EncoderType != 2;

            if (isHardwareSelected && (
                logs.Contains("h264_nvenc", StringComparison.OrdinalIgnoreCase) ||
                logs.Contains("hevc_nvenc", StringComparison.OrdinalIgnoreCase) ||
                logs.Contains("h264_amf", StringComparison.OrdinalIgnoreCase) ||
                logs.Contains("hevc_amf", StringComparison.OrdinalIgnoreCase) ||
                logs.Contains("h264_qsv", StringComparison.OrdinalIgnoreCase) ||
                logs.Contains("hevc_qsv", StringComparison.OrdinalIgnoreCase) ||
                logs.Contains("No capable devices", StringComparison.OrdinalIgnoreCase) ||
                logs.Contains("InitializeEncoder", StringComparison.OrdinalIgnoreCase) ||
                logs.Contains("Cannot load nvcuda", StringComparison.OrdinalIgnoreCase) ||
                logs.Contains("AMF failed", StringComparison.OrdinalIgnoreCase) ||
                logs.Contains("MFX session", StringComparison.OrdinalIgnoreCase) ||
                logs.Contains("minimum required Nvidia driver", StringComparison.OrdinalIgnoreCase)))
            {
                ShowAlert(
                    "GPU Hardware Encoder Rejected",
                    "Your GPU driver did not accept the selected hardware encoder. Open Settings > Encoder and switch to 'CPU x264 (Universal Default)', or update your GPU drivers.");
            }
            else if (logs.Contains("ddagrab", StringComparison.OrdinalIgnoreCase) ||
                     logs.Contains("DXGI_ERROR", StringComparison.OrdinalIgnoreCase))
            {
                ShowAlert(
                    "DXGI Capture Blocked on Display",
                    "Windows blocked DXGI capture (common on hybrid laptop GPUs or DRM-protected windows). Open Settings > Video and switch Capture Engine to 'Windows GDI'.");
            }
            else
            {
                string detail = string.IsNullOrEmpty(prevError) || prevError.StartsWith("Unknown FFmpeg")
                    ? lastError
                    : $"{prevError} | {lastError}";

                ShowAlert(
                    "Recording Interrupted",
                    $"FFmpeg stopped early: {detail}");
            }
        }

        private void SetRecordingUiState(bool recording)
        {
            BtnStartStop.IsEnabled = true;
            BtnStartStop.Background = recording
                ? new SolidColorBrush(Color.FromRgb(37, 99, 235))
                : new SolidColorBrush(Color.FromRgb(220, 38, 38));
            BtnStartStop.BorderBrush = recording
                ? new SolidColorBrush(Color.FromRgb(96, 165, 250))
                : new SolidColorBrush(Color.FromRgb(248, 113, 113));

            CmbSourceMode.IsEnabled = !recording;
            BtnDragRegion.IsEnabled = !recording;
            CmbTargetWindow.IsEnabled = !recording;
            BtnRefreshWindows.IsEnabled = !recording;
            ChkQuickCursor.IsEnabled = !recording;
            BtnSettings.IsEnabled = !recording;
            BtnMergeParts.IsEnabled = !recording;

            LiveBadge.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
            PreviewBorder.BorderBrush = recording
                ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
                : new SolidColorBrush(Color.FromRgb(42, 42, 50));
            RecIndicator.Fill = recording
                ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
                : new SolidColorBrush(Color.FromRgb(82, 82, 91));

            if (!recording)
            {
                TxtTimer.Text = "00:00:00";
            }

            UpdateProfileSummary();
        }

        private void ShowAlert(string title, string guide, bool isError = true)
        {
            TxtAlertTitle.Text = title;
            TxtAlertGuide.Text = guide;
            AlertBanner.Background = isError
                ? new SolidColorBrush(Color.FromRgb(42, 21, 23))
                : new SolidColorBrush(Color.FromRgb(42, 34, 15));
            AlertBanner.BorderBrush = isError
                ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
                : new SolidColorBrush(Color.FromRgb(245, 158, 11));
            AlertBanner.Visibility = Visibility.Visible;
        }

        private void BtnDismissAlert_Click(object sender, RoutedEventArgs e)
        {
            AlertBanner.Visibility = Visibility.Collapsed;
        }

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(_settings.OutputDirectory);
                Process.Start(new ProcessStartInfo
                {
                    FileName = _settings.OutputDirectory,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                ShowAlert("Cannot Open Folder", ex.Message);
            }
        }

        private void BtnToggleDiag_Click(object sender, RoutedEventArgs e)
        {
            bool show = DiagDrawer.Visibility != Visibility.Visible;
            DiagDrawer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            BtnToggleDiag.Content = show ? "Diagnostics Log ▴" : "Diagnostics Log ▾";
        }

        private void AppendLog(string line)
        {
            TxtLog.AppendText(line + Environment.NewLine);
            if (TxtLog.Text.Length > 12000)
            {
                TxtLog.Text = TxtLog.Text[^8000..];
            }
            TxtLog.ScrollToEnd();
        }

        private async void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_isRecording)
            {
                if (_settings.ConfirmOnExitWhileRecording)
                {
                    var res = MessageBox.Show(
                        "A recording is currently in progress. Stop and save before exiting?",
                        "Active Recording",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    if (res != MessageBoxResult.Yes)
                    {
                        e.Cancel = true;
                        return;
                    }
                }

                e.Cancel = true;
                await StopRecordingAsync();
                Close();
                return;
            }

            if (_hwndSource != null)
            {
                UnregisterHotKey(_hwndSource.Handle, HOTKEY_ID);
            }
            _uiTimer.Stop();
            _previewTimer.Stop();
            _wgcEngine.Dispose();
            _audioMixer.Dispose();
        }
    }
}
