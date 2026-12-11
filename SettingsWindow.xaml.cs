using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VectorStudioLite.Models;
using VectorStudioLite.Services;

namespace VectorStudioLite
{
    public partial class SettingsWindow : Window
    {
        public AppSettings EditedSettings { get; private set; }
        private readonly List<MonitorDisplayInfo> _monitors;
        private readonly EngineCapabilities? _engine;

        public SettingsWindow(
            AppSettings currentSettings,
            List<MonitorDisplayInfo> monitors,
            int initialTabIndex = 0,
            EngineCapabilities? engine = null)
        {
            InitializeComponent();
            EditedSettings = currentSettings.Clone();
            _monitors = monitors;
            _engine = engine;

            PopulateAboutSection();
            PopulateDynamicDropdowns();
            LoadSettingsIntoUi(EditedSettings);

            NavList.SelectedIndex = Math.Clamp(initialTabIndex, 0, 5);
        }

        private void PopulateAboutSection()
        {
            TxtAboutAppName.Text = CreatorInfo.AppName;
            TxtAboutVersion.Text = CreatorInfo.AppVersion;
            TxtAboutCreator.Text = $"Created by {CreatorInfo.CreatorName}";
            TxtAboutBio.Text = CreatorInfo.CreatorBio;
        }

        private void PopulateDynamicDropdowns()
        {
            CmbMonitor.ItemsSource = _monitors;
            CmbDesktopDevice.ItemsSource = AudioMixerEngine.GetPlaybackDevices();
            CmbMicDevice.ItemsSource = AudioMixerEngine.GetCaptureDevices();
        }

        private void PopulateMonitorResolutions(MonitorDisplayInfo monitor, string preferredSelection)
        {
            CmbScale.Items.Clear();
            CmbScale.Items.Add(new ComboBoxItem
            {
                Content = $"Native ({monitor.Width}×{monitor.Height} — Zero-Copy Fastest)",
                Tag = "Native"
            });

            foreach (string res in monitor.SupportedResolutions)
            {
                string label = res == $"{monitor.Width}x{monitor.Height}"
                    ? $"{res.Replace("x", "×")} (Current Monitor Resolution)"
                    : res.Replace("x", "×");
                CmbScale.Items.Add(new ComboBoxItem { Content = label, Tag = res });
            }

            SelectComboByTag(CmbScale, preferredSelection);
        }

        private void LoadSettingsIntoUi(AppSettings s)
        {
            ChkMinimizeOnRecord.IsChecked = s.MinimizeOnRecord;
            ChkConfirmExit.IsChecked = s.ConfirmOnExitWhileRecording;
            ChkEnablePreview.IsChecked = s.EnableLivePreview;
            ChkPausePreviewOnRec.IsChecked = s.PausePreviewWhileRecording;
            SelectComboByTag(CmbPreviewFps, s.PreviewFps.ToString());

            TxtOutputDir.Text = s.OutputDirectory;
            TxtFilenamePrefix.Text = s.FilenamePrefix;
            SelectComboByTag(CmbContainer, s.ContainerFormat);
            ChkFragmentedMp4.IsChecked = s.CrashSafeFragmentedMp4;

            int monIdx = Math.Clamp(s.SelectedMonitorIndex, 0, Math.Max(0, _monitors.Count - 1));
            CmbMonitor.SelectedIndex = monIdx;
            if (_monitors.Count > 0)
            {
                PopulateMonitorResolutions(_monitors[monIdx], s.OutputScale);
            }
            CmbCaptureEngine.SelectedIndex = Math.Clamp(s.CaptureEngine, 0, 1);
            SelectComboByTag(CmbFps, s.Fps.ToString());
            ChkDrawMouse.IsChecked = s.DrawMouseCursor;

            CmbEncoder.SelectedIndex = Math.Clamp(s.EncoderType, 0, 6);
            ApplyEncoderCapabilities();
            CmbRateControl.SelectedIndex = Math.Clamp(s.RateControl, 0, 1);
            SldCq.Value = Math.Clamp(s.CqQuality, 14, 28);
            TxtCqLabel.Text = $"CQ Quality Level: {(int)SldCq.Value} (Lower = Sharper)";
            TxtBitrate.Text = s.BitrateKbps.ToString();
            SelectComboByTag(CmbPreset, s.NvencPreset);

            ChkDesktopAudio.IsChecked = s.CaptureDesktopAudio;
            CmbDesktopDevice.SelectedValue = s.DesktopDeviceId;
            if (CmbDesktopDevice.SelectedIndex < 0) CmbDesktopDevice.SelectedIndex = 0;

            ChkMicAudio.IsChecked = s.CaptureMicAudio;
            CmbMicDevice.SelectedValue = s.MicDeviceId;
            if (CmbMicDevice.SelectedIndex < 0) CmbMicDevice.SelectedIndex = 0;

            SelectComboByTag(CmbSampleRate, s.AudioSampleRate.ToString());
            SelectComboByTag(CmbAudioBitrate, s.AudioBitrateKbps.ToString());
            SldSyncOffset.Value = Math.Clamp(s.AudioSyncOffsetMs, -500, 500);
            TxtSyncOffsetLabel.Text = $"Audio Sync Offset: {(int)SldSyncOffset.Value} ms (Negative = Audio Earlier, Positive = Audio Later)";
            SelectComboByTag(CmbHotkey, s.RecordHotkey);
        }

        private void ApplyEncoderCapabilities()
        {
            if (_engine == null) return;

            if (!_engine.SupportsNvenc)
            {
                DisableEncoderOption(0, "NVIDIA NVENC H.264 (Not detected on this PC)");
                DisableEncoderOption(1, "NVIDIA NVENC HEVC (Not detected on this PC)");
            }

            if (!_engine.SupportsAmf)
            {
                DisableEncoderOption(3, "AMD AMF H.264 (Not detected on this PC)");
                DisableEncoderOption(4, "AMD AMF HEVC (Not detected on this PC)");
            }

            if (!_engine.SupportsQsv)
            {
                DisableEncoderOption(5, "Intel Quick Sync H.264 (Not detected on this PC)");
                DisableEncoderOption(6, "Intel Quick Sync HEVC (Not detected on this PC)");
            }

            if (CmbEncoder.SelectedItem is ComboBoxItem selected && !selected.IsEnabled)
                CmbEncoder.SelectedIndex = 2;
        }

        private void DisableEncoderOption(int index, string label)
        {
            if (index < CmbEncoder.Items.Count && CmbEncoder.Items[index] is ComboBoxItem item)
            {
                item.IsEnabled = false;
                item.Content = label;
            }
        }

        private void CmbMonitor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbMonitor.SelectedItem is MonitorDisplayInfo mon)
            {
                string currentTag = GetSelectedTag(CmbScale, "Native");
                PopulateMonitorResolutions(mon, currentTag);
            }
        }

        private static void SelectComboByTag(ComboBox cb, string tagValue)
        {
            for (int i = 0; i < cb.Items.Count; i++)
            {
                if (cb.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString(), tagValue, StringComparison.OrdinalIgnoreCase))
                {
                    cb.SelectedIndex = i;
                    return;
                }
            }
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        }

        private static string GetSelectedTag(ComboBox cb, string fallback)
        {
            return (cb.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;
        }

        private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (PanelGeneral == null) return;
            PanelGeneral.Visibility = NavList.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            PanelOutput.Visibility = NavList.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            PanelVideo.Visibility = NavList.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            PanelEncoder.Visibility = NavList.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            PanelAudio.Visibility = NavList.SelectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
            PanelAbout.Visibility = NavList.SelectedIndex == 5 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SldCq_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtCqLabel != null)
            {
                TxtCqLabel.Text = $"CQ Quality Level: {(int)SldCq.Value} (Lower = Sharper)";
            }
        }

        private void SldSyncOffset_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtSyncOffsetLabel != null)
            {
                int val = (int)SldSyncOffset.Value;
                string sign = val > 0 ? "+" : "";
                TxtSyncOffsetLabel.Text = $"Audio Sync Offset: {sign}{val} ms (Negative = Audio Earlier, Positive = Audio Later)";
            }
        }

        private void BtnBrowseOutput_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog
            {
                Title = "Select Recording Folder",
                InitialDirectory = Directory.Exists(TxtOutputDir.Text)
                    ? TxtOutputDir.Text
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
            };
            if (dlg.ShowDialog() == true)
            {
                TxtOutputDir.Text = dlg.FolderName;
            }
        }

        private void BtnResetDefaults_Click(object sender, RoutedEventArgs e)
        {
            LoadSettingsIntoUi(new AppSettings());
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(TxtBitrate.Text.Trim(), out int bitrate) || bitrate < 1000 || bitrate > 100000)
            {
                MessageBox.Show("CBR Bitrate must be a number between 1000 and 100000 Kbps.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string prefix = TxtFilenamePrefix.Text.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                prefix = prefix.Replace(c, '_');
            }
            if (string.IsNullOrWhiteSpace(prefix)) prefix = "Recording";

            EditedSettings.MinimizeOnRecord = ChkMinimizeOnRecord.IsChecked == true;
            EditedSettings.ConfirmOnExitWhileRecording = ChkConfirmExit.IsChecked == true;
            EditedSettings.EnableLivePreview = ChkEnablePreview.IsChecked == true;
            EditedSettings.PausePreviewWhileRecording = ChkPausePreviewOnRec.IsChecked == true;
            EditedSettings.PreviewFps = int.Parse(GetSelectedTag(CmbPreviewFps, "5"));

            EditedSettings.OutputDirectory = TxtOutputDir.Text.Trim();
            EditedSettings.FilenamePrefix = prefix;
            EditedSettings.ContainerFormat = GetSelectedTag(CmbContainer, "mp4");
            EditedSettings.CrashSafeFragmentedMp4 = ChkFragmentedMp4.IsChecked == true;

            EditedSettings.SelectedMonitorIndex = Math.Max(0, CmbMonitor.SelectedIndex);
            EditedSettings.CaptureEngine = CmbCaptureEngine.SelectedIndex;
            EditedSettings.Fps = int.Parse(GetSelectedTag(CmbFps, "60"));
            EditedSettings.OutputScale = GetSelectedTag(CmbScale, "Native");
            EditedSettings.DrawMouseCursor = ChkDrawMouse.IsChecked == true;

            EditedSettings.EncoderType = CmbEncoder.SelectedIndex;
            EditedSettings.RateControl = CmbRateControl.SelectedIndex;
            EditedSettings.CqQuality = (int)SldCq.Value;
            EditedSettings.BitrateKbps = bitrate;
            EditedSettings.NvencPreset = GetSelectedTag(CmbPreset, "p4");

            EditedSettings.CaptureDesktopAudio = ChkDesktopAudio.IsChecked == true;
            EditedSettings.DesktopDeviceId = CmbDesktopDevice.SelectedValue?.ToString() ?? "";
            EditedSettings.CaptureMicAudio = ChkMicAudio.IsChecked == true;
            EditedSettings.MicDeviceId = CmbMicDevice.SelectedValue?.ToString() ?? "";
            EditedSettings.AudioSampleRate = int.Parse(GetSelectedTag(CmbSampleRate, "48000"));
            EditedSettings.AudioBitrateKbps = int.Parse(GetSelectedTag(CmbAudioBitrate, "192"));
            EditedSettings.AudioSyncOffsetMs = (int)SldSyncOffset.Value;
            EditedSettings.RecordHotkey = GetSelectedTag(CmbHotkey, "F9");

            DialogResult = true;
            Close();
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open link: {ex.Message}", "Link Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnOpenLinkedIn_Click(object sender, RoutedEventArgs e) => OpenUrl(CreatorInfo.LinkedInUrl);
        private void BtnOpenGitHub_Click(object sender, RoutedEventArgs e) => OpenUrl(CreatorInfo.GitHubUrl);
        private void BtnOpenPortfolio_Click(object sender, RoutedEventArgs e) => OpenUrl(CreatorInfo.PortfolioUrl);
        private void BtnOpenYouTube_Click(object sender, RoutedEventArgs e) => OpenUrl(CreatorInfo.YouTubeUrl);
    }
}