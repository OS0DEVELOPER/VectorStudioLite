using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VectorStudioLite.Services
{
    public class MergeClipInfo
    {
        public int Order { get; set; }
        public string FilePath { get; set; } = "";
        public string FileName => Path.GetFileName(FilePath);
        public long FileSizeBytes { get; set; }
        public string FileSizeDisplay => FileSizeBytes >= 1_073_741_824
            ? $"{FileSizeBytes / 1_073_741_824.0:F2} GB"
            : $"{FileSizeBytes / 1_048_576.0:F1} MB";

        public double DurationSeconds { get; set; }
        public string DurationDisplay => TimeSpan.FromSeconds(Math.Max(0, DurationSeconds)).ToString(@"hh\:mm\:ss");

        public string VideoCodec { get; set; } = "unknown";
        public string VideoProfile { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public string PixelFormat { get; set; } = "unknown";
        public double Fps { get; set; }

        public bool HasAudio { get; set; }
        public string AudioCodec { get; set; } = "none";
        public int AudioSampleRate { get; set; }
        public int AudioChannels { get; set; }

        public string VideoSummary => Width > 0
            ? $"{VideoCodec.ToUpperInvariant()}  •  {Width}×{Height}  •  {Fps:0.##} FPS  •  {PixelFormat}"
            : "Unreadable Video";

        public string AudioSummary => HasAudio
            ? $"{AudioCodec.ToUpperInvariant()}  •  {AudioSampleRate} Hz  •  {AudioChannels}ch"
            : "No Audio";

        public bool IsCompatible { get; set; } = true;
        public string StatusText { get; set; } = "✅ Ready";
        public string MismatchReason { get; set; } = "";
    }

    public static class VideoMergeService
    {
        public static string? ResolveFfprobePath(string ffmpegPath)
        {
            try
            {
                if (File.Exists(ffmpegPath))
                {
                    string? dir = Path.GetDirectoryName(ffmpegPath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        string sibling = Path.Combine(dir, "ffprobe.exe");
                        if (File.Exists(sibling)) return sibling;
                    }
                }

                var psi = new ProcessStartInfo
                {
                    FileName = "ffprobe",
                    Arguments = "-version",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p != null)
                {
                    p.WaitForExit(1500);
                    if (p.ExitCode == 0) return "ffprobe";
                }
            }
            catch { }
            return null;
        }

        public static MergeClipInfo ProbeClip(string filePath, string ffmpegPath)
        {
            var clip = new MergeClipInfo
            {
                FilePath = filePath,
                FileSizeBytes = File.Exists(filePath) ? new FileInfo(filePath).Length : 0
            };

            string? ffprobe = ResolveFfprobePath(ffmpegPath);
            if (!string.IsNullOrEmpty(ffprobe) && TryProbeWithFfprobe(filePath, ffprobe, clip))
            {
                return clip;
            }

            ProbeWithFfmpegFallback(filePath, ffmpegPath, clip);
            return clip;
        }

        private static bool TryProbeWithFfprobe(string filePath, string ffprobePath, MergeClipInfo clip)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffprobePath,
                    Arguments = $"-v quiet -print_format json -show_format -show_streams \"{filePath}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc == null) return false;
                string json = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(5000);
                if (string.IsNullOrWhiteSpace(json)) return false;

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("format", out var fmt) &&
                    fmt.TryGetProperty("duration", out var durEl) &&
                    double.TryParse(durEl.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double dur))
                {
                    clip.DurationSeconds = dur;
                }

                if (doc.RootElement.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in streams.EnumerateArray())
                    {
                        string codecType = s.TryGetProperty("codec_type", out var ct) ? ct.GetString() ?? "" : "";
                        if (codecType == "video" && clip.Width == 0)
                        {
                            clip.VideoCodec = s.TryGetProperty("codec_name", out var cn) ? cn.GetString() ?? "unknown" : "unknown";
                            clip.VideoProfile = s.TryGetProperty("profile", out var pr) ? pr.GetString() ?? "" : "";
                            clip.Width = s.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                            clip.Height = s.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                            clip.PixelFormat = s.TryGetProperty("pix_fmt", out var pf) ? pf.GetString() ?? "unknown" : "unknown";

                            string rateStr = s.TryGetProperty("avg_frame_rate", out var afr) ? afr.GetString() ?? "0/1" : "0/1";
                            double fps = ParseFraction(rateStr);
                            if (fps <= 0.1 && s.TryGetProperty("r_frame_rate", out var rfr))
                            {
                                fps = ParseFraction(rfr.GetString() ?? "0/1");
                            }
                            clip.Fps = Math.Round(fps, 2);
                        }
                        else if (codecType == "audio" && !clip.HasAudio)
                        {
                            clip.HasAudio = true;
                            clip.AudioCodec = s.TryGetProperty("codec_name", out var ac) ? ac.GetString() ?? "unknown" : "unknown";
                            if (s.TryGetProperty("sample_rate", out var sr) && int.TryParse(sr.GetString(), out int hz))
                                clip.AudioSampleRate = hz;
                            if (s.TryGetProperty("channels", out var ch))
                                clip.AudioChannels = ch.GetInt32();
                        }
                    }
                }

                return clip.Width > 0;
            }
            catch
            {
                return false;
            }
        }

        private static void ProbeWithFfmpegFallback(string filePath, string ffmpegPath, MergeClipInfo clip)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = $"-hide_banner -i \"{filePath}\"",
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi);
                if (proc == null) return;
                string stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit(5000);

                var durMatch = Regex.Match(stderr, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
                if (durMatch.Success)
                {
                    int hh = int.Parse(durMatch.Groups[1].Value);
                    int mm = int.Parse(durMatch.Groups[2].Value);
                    double ss = double.Parse(durMatch.Groups[3].Value, CultureInfo.InvariantCulture);
                    clip.DurationSeconds = hh * 3600 + mm * 60 + ss;
                }

                var vMatch = Regex.Match(stderr, @"Video:\s*([a-zA-Z0-9_]+)[^\r\n]*?,\s*(yuv[a-z0-9_]+|nv12|bgra)[^\r\n]*?,\s*(\d+)x(\d+)[^\r\n]*?,\s*(\d+(?:\.\d+)?)\s*fps");
                if (vMatch.Success)
                {
                    clip.VideoCodec = vMatch.Groups[1].Value.ToLowerInvariant();
                    clip.PixelFormat = vMatch.Groups[2].Value.ToLowerInvariant();
                    clip.Width = int.Parse(vMatch.Groups[3].Value);
                    clip.Height = int.Parse(vMatch.Groups[4].Value);
                    clip.Fps = Math.Round(double.Parse(vMatch.Groups[5].Value, CultureInfo.InvariantCulture), 2);
                }

                var aMatch = Regex.Match(stderr, @"Audio:\s*([a-zA-Z0-9_]+)[^\r\n]*?,\s*(\d+)\s*Hz,\s*([a-zA-Z0-9\.]+)");
                if (aMatch.Success)
                {
                    clip.HasAudio = true;
                    clip.AudioCodec = aMatch.Groups[1].Value.ToLowerInvariant();
                    clip.AudioSampleRate = int.Parse(aMatch.Groups[2].Value);
                    string layout = aMatch.Groups[3].Value.ToLowerInvariant();
                    clip.AudioChannels = layout.Contains("mono") ? 1 : layout.Contains("5.1") ? 6 : 2;
                }
            }
            catch { }
        }

        private static double ParseFraction(string frac)
        {
            var parts = frac.Split('/');
            if (parts.Length == 2 &&
                double.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out double num) &&
                double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double den) &&
                den > 0)
            {
                return num / den;
            }
            return double.TryParse(frac, NumberStyles.Any, CultureInfo.InvariantCulture, out double val) ? val : 0;
        }

        public static (bool allCompatible, List<string> issues) ValidateCompatibility(IList<MergeClipInfo> clips)
        {
            var issues = new List<string>();
            if (clips.Count == 0) return (false, issues);

            var master = clips[0];
            master.Order = 1;
            master.IsCompatible = master.Width > 0;
            master.MismatchReason = master.Width > 0 ? "" : "Could not read video stream";
            master.StatusText = master.IsCompatible ? "✅ Reference #1" : "❌ Unreadable";

            if (!master.IsCompatible)
            {
                issues.Add($"Clip #1 ({master.FileName}) has an unreadable video stream.");
            }

            for (int i = 1; i < clips.Count; i++)
            {
                var c = clips[i];
                c.Order = i + 1;
                var reasons = new List<string>();

                if (c.Width <= 0)
                {
                    reasons.Add("Unreadable video");
                }
                else
                {
                    if (!string.Equals(c.VideoCodec, master.VideoCodec, StringComparison.OrdinalIgnoreCase))
                        reasons.Add($"Video codec mismatch ({c.VideoCodec} vs {master.VideoCodec})");

                    if (c.Width != master.Width || c.Height != master.Height)
                        reasons.Add($"Resolution mismatch ({c.Width}×{c.Height} vs {master.Width}×{master.Height})");

                    if (Math.Abs(c.Fps - master.Fps) > 0.75)
                        reasons.Add($"FPS mismatch ({c.Fps:0.##} vs {master.Fps:0.##} FPS)");

                    if (!string.Equals(c.PixelFormat, master.PixelFormat, StringComparison.OrdinalIgnoreCase))
                        reasons.Add($"Pixel format mismatch ({c.PixelFormat} vs {master.PixelFormat})");

                    if (c.HasAudio != master.HasAudio)
                    {
                        reasons.Add(c.HasAudio ? "Has audio (Clip #1 has no audio)" : "Missing audio track");
                    }
                    else if (c.HasAudio)
                    {
                        if (!string.Equals(c.AudioCodec, master.AudioCodec, StringComparison.OrdinalIgnoreCase))
                            reasons.Add($"Audio codec mismatch ({c.AudioCodec} vs {master.AudioCodec})");
                        if (c.AudioSampleRate != master.AudioSampleRate)
                            reasons.Add($"Sample rate mismatch ({c.AudioSampleRate}Hz vs {master.AudioSampleRate}Hz)");
                        if (c.AudioChannels != master.AudioChannels)
                            reasons.Add($"Audio channels mismatch ({c.AudioChannels}ch vs {master.AudioChannels}ch)");
                    }
                }

                c.IsCompatible = reasons.Count == 0;
                c.MismatchReason = string.Join("; ", reasons);
                c.StatusText = c.IsCompatible ? "✅ Match" : $"❌ {reasons[0]}";

                if (!c.IsCompatible)
                {
                    issues.Add($"Clip #{c.Order} ({c.FileName}): {c.MismatchReason}");
                }
            }

            return (issues.Count == 0 && clips.Count >= 2, issues);
        }

        public static async Task<(bool success, string errorLog)> MergeLosslessAsync(
            IList<MergeClipInfo> clips,
            string outputPath,
            string ffmpegPath,
            Action<double, string> onProgress,
            CancellationToken ct)
        {
            string tempListFile = Path.Combine(Path.GetTempPath(), $"vector_concat_{Guid.NewGuid():N}.txt");
            var errBuilder = new StringBuilder();

            try
            {
                var sb = new StringBuilder();
                foreach (var clip in clips)
                {
                    string escapedPath = clip.FilePath.Replace("\\", "/").Replace("'", "'\\''");
                    sb.AppendLine($"file '{escapedPath}'");
                }
                await File.WriteAllTextAsync(tempListFile, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);

                double totalSeconds = Math.Max(1.0, clips.Sum(c => c.DurationSeconds));
                string ext = Path.GetExtension(outputPath).ToLowerInvariant();
                string extraFlags = ext is ".mp4" or ".mov" ? "-movflags +faststart" : "";

                string args = $"-hide_banner -y -fflags +genpts -f concat -safe 0 -i \"{tempListFile}\" -c copy -avoid_negative_ts make_zero -movflags +faststart \"{outputPath}\"";

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = args,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = new Process { StartInfo = psi };
                proc.ErrorDataReceived += (_, e) =>
                {
                    if (string.IsNullOrEmpty(e.Data)) return;
                    errBuilder.AppendLine(e.Data);

                    var timeMatch = Regex.Match(e.Data, @"time=(\d+):(\d+):(\d+(?:\.\d+)?)");
                    if (timeMatch.Success)
                    {
                        int hh = int.Parse(timeMatch.Groups[1].Value);
                        int mm = int.Parse(timeMatch.Groups[2].Value);
                        double ss = double.Parse(timeMatch.Groups[3].Value, CultureInfo.InvariantCulture);
                        double currentSec = hh * 3600 + mm * 60 + ss;
                        double pct = Math.Clamp((currentSec / totalSeconds) * 100.0, 0, 99.5);
                        onProgress(pct, $"Stream copying {TimeSpan.FromSeconds(currentSec):hh\\:mm\\:ss} / {TimeSpan.FromSeconds(totalSeconds):hh\\:mm\\:ss} (No Re-Encoding)...");
                    }
                };

                if (!proc.Start())
                    return (false, "Could not start FFmpeg process.");

                proc.BeginErrorReadLine();

                using var reg = ct.Register(() =>
                {
                    try { if (!proc.HasExited) proc.Kill(); } catch { }
                });

                await proc.WaitForExitAsync(ct);

                if (ct.IsCancellationRequested)
                    return (false, "Merge cancelled by user.");

                if (proc.ExitCode == 0 && File.Exists(outputPath))
                {
                    onProgress(100.0, "Completed — Zero Quality Loss!");
                    return (true, "");
                }

                return (false, errBuilder.ToString());
            }
            catch (OperationCanceledException)
            {
                return (false, "Merge cancelled.");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
            finally
            {
                try { if (File.Exists(tempListFile)) File.Delete(tempListFile); } catch { }
            }
        }
    }
}
