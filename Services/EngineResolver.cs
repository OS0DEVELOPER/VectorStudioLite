using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace VectorStudioLite.Services
{
    public record EngineCapabilities(
        bool Found,
        string ExecutablePath,
        bool IsBundled,
        string VersionSummary,
        bool SupportsNvenc,
        bool SupportsAmf,
        bool SupportsQsv,
        bool SupportsDdagrab);

    public static class EngineResolver
    {
        public static EngineCapabilities ProbeEngine()
        {
            string baseDir = AppContext.BaseDirectory;
            string bundled1 = Path.Combine(baseDir, "Engine", "ffmpeg.exe");
            string bundled2 = Path.Combine(baseDir, "ffmpeg.exe");

            string candidate;
            bool isBundled;

            if (File.Exists(bundled1))
            {
                candidate = bundled1;
                isBundled = true;
            }
            else if (File.Exists(bundled2))
            {
                candidate = bundled2;
                isBundled = true;
            }
            else
            {
                candidate = "ffmpeg";
                isBundled = false;
            }

            string workDir = isBundled
                ? (Path.GetDirectoryName(candidate) ?? baseDir)
                : baseDir;

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = candidate,
                    WorkingDirectory = workDir,
                    Arguments = "-hide_banner -version",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc == null)
                    return new EngineCapabilities(false, "", false, "", false, false, false, false);

                string stdout = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(5000);
                if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
                    return new EngineCapabilities(false, "", false, "", false, false, false, false);

                string firstLine = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];

                // Probe all 3 GPU vendors + ddagrab in parallel so startup stays snappy
                var nvencTask = Task.Run(() => ProbeHardwareEncoder(candidate, workDir, "h264_nvenc"));
                var amfTask   = Task.Run(() => ProbeHardwareEncoder(candidate, workDir, "h264_amf"));
                var qsvTask   = Task.Run(() => ProbeHardwareEncoder(candidate, workDir, "h264_qsv"));
                var ddaTask   = Task.Run(() => ProbeDdagrab(candidate, workDir));

                Task.WaitAll(nvencTask, amfTask, qsvTask, ddaTask);

                return new EngineCapabilities(
                    true,
                    candidate,
                    isBundled,
                    firstLine,
                    nvencTask.Result,
                    amfTask.Result,
                    qsvTask.Result,
                    ddaTask.Result);
            }
            catch
            {
                return new EngineCapabilities(false, "", false, "", false, false, false, false);
            }
        }

        private static bool ProbeHardwareEncoder(string ffmpegPath, string workDir, string codec)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    WorkingDirectory = workDir,
                    // nv12 works cleanly across NVENC, AMD AMF, and Intel QSV
                    Arguments = $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=256x256:d=0.1 -frames:v 1 -pix_fmt nv12 -c:v {codec} -f null -",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var p = Process.Start(psi);
                if (p == null) return false;
                p.StandardError.ReadToEnd();
                p.WaitForExit(4500);
                return p.HasExited && p.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        private static bool ProbeDdagrab(string ffmpegPath, string workDir)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    WorkingDirectory = workDir,
                    Arguments = "-hide_banner -filters",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var p = Process.Start(psi);
                string outText = p?.StandardOutput.ReadToEnd() ?? "";
                p?.WaitForExit(5000);
                return outText.Contains("ddagrab", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }
}