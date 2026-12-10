# Third-Party Licenses & Distribution Notices

Vector Studio Lite's C# / WPF source code is licensed under the **MIT License** (see `LICENSE`).

When distributing pre-built binary releases (`Release-Ship\`), note the following third-party components:

1. **NAudio (`NAudio.Core`, `NAudio.Wasapi`)** — Licensed under the MIT License (Mark Heath).
2. **FFmpeg & FFprobe (`Engine\ffmpeg.exe`, `Engine\ffprobe.exe`)** —
   - FFmpeg is licensed under LGPL v2.1+ or GPL v2+/v3+ depending on the build flags enabled (`--enable-gpl`, `libx264`, `libx265`).
   - Do **not** commit binary `ffmpeg.exe` / `ffprobe.exe` files into your Git repository (excluded in `.gitignore`).
   - When uploading binary releases to GitHub Releases, include the exact FFmpeg build license and source link matching the FFmpeg build you bundled.
