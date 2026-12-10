using System;
using System.Diagnostics;
using System.IO;

namespace VectorStudioLite.Services
{
    public record EngineCapabilities(
        bool Found,
        string ExecutablePath,
        bool IsBundled,
        string VersionSummary,
        bool SupportsNvenc,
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
                    return new EngineCapabilities(false, "", false, "", false, false);

                string stdout = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(5000);
                if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
                    return new EngineCapabilities(false, "", false, "", false, false);

                string firstLine = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
                bool hasNvenc = stdout.Contains("ffnvcodec", StringComparison.OrdinalIgnoreCase) ||
                                stdout.Contains("nvenc", StringComparison.OrdinalIgnoreCase);

                var psiFilters = new ProcessStartInfo
                {
                    FileName = candidate,
                    WorkingDirectory = workDir,
                    Arguments = "-hide_banner -filters",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var procF = Process.Start(psiFilters);
                string filtersOut = procF?.StandardOutput.ReadToEnd() ?? "";
                procF?.WaitForExit(5000);
                bool hasDdagrab = filtersOut.Contains("ddagrab", StringComparison.OrdinalIgnoreCase);

                return new EngineCapabilities(true, candidate, isBundled, firstLine, hasNvenc, hasDdagrab);
            }
            catch
            {
                return new EngineCapabilities(false, "", false, "", false, false);
            }
        }
    }
}