using System;
using System.IO;
using System.Text.Json;

namespace VectorStudioLite.Models
{
    public class AppSettings
    {
        // General
        public bool MinimizeOnRecord { get; set; } = false;
        public bool ConfirmOnExitWhileRecording { get; set; } = true;
        public bool EnableLivePreview { get; set; } = true;
        public bool PausePreviewWhileRecording { get; set; } = true;
        public int PreviewFps { get; set; } = 5;

        // Output
        public string OutputDirectory { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "VectorStudioRecordings");
        public string FilenamePrefix { get; set; } = "Recording";
        public string ContainerFormat { get; set; } = "mp4"; // mp4, mkv, mov
        public bool CrashSafeFragmentedMp4 { get; set; } = false;

        // Video & Sources
        public int CaptureMode { get; set; } = 0; // 0=Selected Monitor, 1=All Monitors, 2=Custom Region, 3=Specific Window / Game
        public int SelectedMonitorIndex { get; set; } = 0;
        public int RegionX { get; set; } = 0;
        public int RegionY { get; set; } = 0;
        public int RegionW { get; set; } = 1280;
        public int RegionH { get; set; } = 720;
        public int CaptureEngine { get; set; } = 0; // 0=DXGI ddagrab, 1=Windows GDI
        public int Fps { get; set; } = 60;
        public string OutputScale { get; set; } = "Native";
        public bool DrawMouseCursor { get; set; } = true;

        // Encoder
        public int EncoderType { get; set; } = 0; // 0=NVENC H.264, 1=NVENC HEVC, 2=CPU x264
        public int RateControl { get; set; } = 0; // 0=CQP/VBR, 1=CBR
        public int CqQuality { get; set; } = 21;
        public int BitrateKbps { get; set; } = 12000;
        public string NvencPreset { get; set; } = "p4";

        // Audio (WASAPI)
        public bool CaptureDesktopAudio { get; set; } = true;
        public string DesktopDeviceId { get; set; } = "";
        public float DesktopVolume { get; set; } = 1.0f;
        public bool DesktopMuted { get; set; } = false;

        public bool CaptureMicAudio { get; set; } = true;
        public string MicDeviceId { get; set; } = "";
        public float MicVolume { get; set; } = 1.0f;
        public bool MicMuted { get; set; } = false;

        public int AudioSampleRate { get; set; } = 48000;
        public int AudioBitrateKbps { get; set; } = 192;
        public int AudioSyncOffsetMs { get; set; } = 0;

        // Hotkeys
        public string RecordHotkey { get; set; } = "F9";

        private static string SettingsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "VectorStudioLite",
            "settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    string json = File.ReadAllText(SettingsPath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                    if (loaded != null) return loaded;
                }
            }
            catch { }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                string? dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(SettingsPath, json);
            }
            catch { }
        }

        public AppSettings Clone()
        {
            string json = JsonSerializer.Serialize(this);
            return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
    }
}
