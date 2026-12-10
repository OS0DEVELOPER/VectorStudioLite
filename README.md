# Vector Studio Lite

![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6?logo=windows)
![Framework](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4?logo=dotnet)
![Capture](https://img.shields.io/badge/Capture-WGC%20%7C%20DXGI%20%7C%20NVENC-76B900?logo=nvidia)
![License](https://img.shields.io/badge/License-MIT-green)

A lightweight, zero-bloat open-source Windows screen and game recorder built in **C# (.NET 8 WPF)** with isolated window capture, hardware NVENC encoding, dual WASAPI audio mixing, and an instant zero-reencode long-play video merger.

---

## Features

- **🎮 True Isolated Specific Window / Game Capture (`Windows.Graphics.Capture`):** Locks directly onto your target window's private DWM composition surface. Dragging browsers, Discord, or popups over your target window never appears in the recording or preview.
- **⚡ Instant Long-Play Video Merger (`-c copy`):** Built for 10–14+ hour YouTube gameplay walkthroughs. Stitches multi-part recordings at disk speed in minutes with **zero re-encoding and zero quality loss**, guarded by an automatic `ffprobe`/`ffmpeg` stream compatibility inspector (codec, resolution, FPS, pixel format, and audio parity).
- **🎧 OBS-Style WASAPI Dual Audio Mixer:** Captures Windows Desktop/Game Audio (`WasapiLoopbackCapture`) and Microphone Audio (`WasapiCapture`) simultaneously with live VU meters, mute toggles, `1 ms` timer-paced pipe sync, and a `±500 ms` Audio Sync Offset slider.
- **🖥 Dynamic Monitor & Resolution Discovery:** Reads connected monitors and hardware-supported display modes directly from the Windows Display Driver (`EnumDisplayDevices` / `EnumDisplaySettings`).
- **✛ OBS-Style Drag-to-Select Region Overlay:** Per-Monitor V2 DPI-aware screen region selector.
- **⌨ Global In-Game Hotkeys:** Start/stop recording while full-screen in any game (`F9`, `F10`, `Ctrl+Shift+R`, `Alt+F9`).

---

## Installation (End Users)

1. Go to the [**Releases**](https://github.com/OS0DEVELOPER/VectorStudioLite/releases) page and download **`VectorStudioLite-v3.1.0-Win64-Setup.exe`**.
2. Run the installer (no administrator privileges or external `.NET` / `FFmpeg` setup required).
3. Launch **Vector Studio Lite** from your Desktop or Start Menu.

---

## Building from Source (Developers)

### Prerequisites
- [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (Windows Desktop Runtime)
- [FFmpeg](https://ffmpeg.org/) (`ffmpeg.exe` and `ffprobe.exe` in `PATH` or placed inside `Engine\`)
- [NSIS 3](https://nsis.sourceforge.io/) *(optional — only needed to compile `Setup.exe`)*

### Run Locally
```cmd
dotnet restore
dotnet run