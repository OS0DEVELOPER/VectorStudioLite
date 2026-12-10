using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using VectorStudioLite.Services;

namespace VectorStudioLite
{
    public partial class VideoMergeWindow : Window
    {
        private readonly string _ffmpegPath;
        private readonly string _defaultFolder;
        private readonly ObservableCollection<MergeClipInfo> _clips = new();
        private CancellationTokenSource? _mergeCts;
        private bool _isMerging;
        private bool _allCompatible;

        public VideoMergeWindow(string ffmpegPath, string defaultOutputDir)
        {
            InitializeComponent();
            _ffmpegPath = ffmpegPath;
            _defaultFolder = defaultOutputDir;
            GridClips.ItemsSource = _clips;
        }

        private async void BtnAddClips_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Recorded Video Parts to Merge (In Order)",
                Multiselect = true,
                Filter = "Video Files (*.mp4;*.mkv;*.mov;*.ts)|*.mp4;*.mkv;*.mov;*.ts|All Files (*.*)|*.*",
                InitialDirectory = Directory.Exists(_defaultFolder)
                    ? _defaultFolder
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
            };

            if (dlg.ShowDialog() != true) return;

            SetControlsEnabled(false);
            TxtProgress.Text = "Inspecting video codecs, resolution, FPS, and audio streams...";

            try
            {
                var selectedPaths = dlg.FileNames.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (string path in selectedPaths)
                {
                    var info = await Task.Run(() => VideoMergeService.ProbeClip(path, _ffmpegPath));
                    _clips.Add(info);
                }

                RevalidateClips();
            }
            finally
            {
                TxtProgress.Text = "Ready";
                SetControlsEnabled(true);
            }
        }

        private void BtnMoveUp_Click(object sender, RoutedEventArgs e)
        {
            int idx = GridClips.SelectedIndex;
            if (idx <= 0) return;
            _clips.Move(idx, idx - 1);
            GridClips.SelectedIndex = idx - 1;
            RevalidateClips();
        }

        private void BtnMoveDown_Click(object sender, RoutedEventArgs e)
        {
            int idx = GridClips.SelectedIndex;
            if (idx < 0 || idx >= _clips.Count - 1) return;
            _clips.Move(idx, idx + 1);
            GridClips.SelectedIndex = idx + 1;
            RevalidateClips();
        }

        private void BtnRemove_Click(object sender, RoutedEventArgs e)
        {
            int idx = GridClips.SelectedIndex;
            if (idx < 0) return;
            _clips.RemoveAt(idx);
            RevalidateClips();
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            _clips.Clear();
            RevalidateClips();
        }

        private void ChkForceOverride_Click(object sender, RoutedEventArgs e)
        {
            UpdateMergeButtonState();
        }

        private void RevalidateClips()
        {
            var (allOk, issues) = VideoMergeService.ValidateCompatibility(_clips);
            _allCompatible = allOk;
            GridClips.Items.Refresh();

            double totalSec = _clips.Sum(c => c.DurationSeconds);
            long totalBytes = _clips.Sum(c => c.FileSizeBytes);
            string sizeStr = totalBytes >= 1_073_741_824
                ? $"{totalBytes / 1_073_741_824.0:F2} GB"
                : $"{totalBytes / 1_048_576.0:F1} MB";
            TxtTotals.Text = $"{_clips.Count} Part(s)  •  Total Length: {TimeSpan.FromSeconds(totalSec):hh\\:mm\\:ss}  •  {sizeStr}";

            if (_clips.Count < 2)
            {
                VerdictBanner.Background = new SolidColorBrush(Color.FromRgb(30, 30, 36));
                VerdictBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(63, 63, 70));
                TxtVerdict.Foreground = new SolidColorBrush(Color.FromRgb(212, 212, 216));
                TxtVerdict.Text = "Add at least 2 recorded parts to verify stream compatibility for zero-reencode merging.";
            }
            else if (allOk)
            {
                VerdictBanner.Background = new SolidColorBrush(Color.FromRgb(16, 40, 24));
                VerdictBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(34, 197, 94));
                TxtVerdict.Foreground = new SolidColorBrush(Color.FromRgb(187, 247, 208));
                TxtVerdict.Text = $"✅ ALL {_clips.Count} PARTS MATCH PERFECTLY ({_clips[0].VideoSummary} | {_clips[0].AudioSummary}). Ready for instant zero-reencode stream copy!";
            }
            else
            {
                VerdictBanner.Background = new SolidColorBrush(Color.FromRgb(42, 21, 23));
                VerdictBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
                TxtVerdict.Foreground = new SolidColorBrush(Color.FromRgb(254, 202, 202));
                string summary = string.Join("\n", issues.Take(4));
                if (issues.Count > 4) summary += $"\n...and {issues.Count - 4} more mismatch(es).";
                TxtVerdict.Text = $"❌ STREAM MISMATCH DETECTED — Cannot safely stream-copy without re-encoding:\n{summary}\nRemove mismatched parts or record all parts using identical Encoder, FPS, Resolution, and Audio settings.";
            }

            UpdateMergeButtonState();
        }

        private void UpdateMergeButtonState()
        {
            BtnMergeNow.IsEnabled = !_isMerging && _clips.Count >= 2 && (_allCompatible || ChkForceOverride.IsChecked == true);
        }

        private async void BtnMergeNow_Click(object sender, RoutedEventArgs e)
        {
            if (_clips.Count < 2) return;

            string defaultExt = Path.GetExtension(_clips[0].FilePath).TrimStart('.').ToLowerInvariant();
            if (defaultExt is not ("mp4" or "mkv" or "mov")) defaultExt = "mp4";

            var saveDlg = new SaveFileDialog
            {
                Title = "Save Merged Long-Play Video",
                FileName = $"Merged_FullVideo_{DateTime.Now:yyyy-MM-dd_HH-mm}.{defaultExt}",
                DefaultExt = $".{defaultExt}",
                Filter = "MP4 Video (*.mp4)|*.mp4|MKV Video (*.mkv)|*.mkv|MOV Video (*.mov)|*.mov",
                InitialDirectory = Directory.Exists(_defaultFolder)
                    ? _defaultFolder
                    : Path.GetDirectoryName(_clips[0].FilePath) ?? ""
            };

            if (saveDlg.ShowDialog() != true) return;

            _isMerging = true;
            _mergeCts = new CancellationTokenSource();
            SetControlsEnabled(false);
            BtnCancelMerge.Visibility = Visibility.Visible;
            ProgressBarMerge.Value = 0;

            var sw = Stopwatch.StartNew();
            var (ok, errorLog) = await VideoMergeService.MergeLosslessAsync(
                _clips.ToList(),
                saveDlg.FileName,
                _ffmpegPath,
                (pct, msg) => Dispatcher.BeginInvoke(() =>
                {
                    ProgressBarMerge.Value = pct;
                    TxtProgress.Text = msg;
                }),
                _mergeCts.Token);

            sw.Stop();
            _isMerging = false;
            BtnCancelMerge.Visibility = Visibility.Collapsed;
            SetControlsEnabled(true);
            UpdateMergeButtonState();

            if (ok)
            {
                var res = MessageBox.Show(
                    $"Merged {_clips.Count} parts cleanly with ZERO re-encoding in {sw.Elapsed:mm\\:ss}!\n\nSaved to:\n{saveDlg.FileName}\n\nOpen folder now?",
                    "Instant Merge Complete",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (res == MessageBoxResult.Yes)
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{saveDlg.FileName}\"",
                        UseShellExecute = true
                    });
                }
            }
            else
            {
                TxtProgress.Text = "Merge failed or cancelled";
                string shortErr = errorLog.Length > 700 ? errorLog[^700..] : errorLog;
                MessageBox.Show(
                    $"Could not complete lossless merge.\n\nMake sure all parts share the exact same codec, resolution, FPS, and container compatibility.\n\nDetails:\n{shortErr}",
                    "Merge Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void BtnCancelMerge_Click(object sender, RoutedEventArgs e)
        {
            _mergeCts?.Cancel();
        }

        private void SetControlsEnabled(bool enabled)
        {
            BtnAddClips.IsEnabled = enabled;
            BtnMoveUp.IsEnabled = enabled;
            BtnMoveDown.IsEnabled = enabled;
            BtnRemove.IsEnabled = enabled;
            BtnClear.IsEnabled = enabled;
            ChkForceOverride.IsEnabled = enabled;
            if (!enabled) BtnMergeNow.IsEnabled = false;
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_isMerging)
            {
                var res = MessageBox.Show("A lossless video merge is currently running. Cancel it and close?", "Merge Active", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (res != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                _mergeCts?.Cancel();
            }
        }
    }
}
