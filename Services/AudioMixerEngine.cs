using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace VectorStudioLite.Services
{
    public record AudioDeviceOption(string Id, string FriendlyName);

    internal sealed class StereoNormalizerSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _srcChannels;
        private float[] _srcBuffer = Array.Empty<float>();

        public WaveFormat WaveFormat { get; }

        public StereoNormalizerSampleProvider(ISampleProvider source)
        {
            _source = source;
            _srcChannels = source.WaveFormat.Channels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int stereoFrames = count / 2;
            int srcSamplesNeeded = stereoFrames * _srcChannels;
            if (_srcBuffer.Length < srcSamplesNeeded)
            {
                _srcBuffer = new float[srcSamplesNeeded];
            }

            int srcRead = _source.Read(_srcBuffer, 0, srcSamplesNeeded);
            int framesRead = srcRead / _srcChannels;

            for (int f = 0; f < framesRead; f++)
            {
                int srcIdx = f * _srcChannels;
                int dstIdx = offset + f * 2;

                if (_srcChannels == 1)
                {
                    float mono = _srcBuffer[srcIdx];
                    buffer[dstIdx] = mono;
                    buffer[dstIdx + 1] = mono;
                }
                else
                {
                    buffer[dstIdx] = _srcBuffer[srcIdx];
                    buffer[dstIdx + 1] = _srcBuffer[srcIdx + 1];
                }
            }

            return framesRead * 2;
        }
    }

    public sealed class AudioMixerEngine : IDisposable
    {
        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        private WasapiLoopbackCapture? _desktopCapture;
        private WasapiCapture? _micCapture;

        private BufferedWaveProvider? _desktopBuffer;
        private BufferedWaveProvider? _micBuffer;

        private VolumeSampleProvider? _desktopVolumeProvider;
        private VolumeSampleProvider? _micVolumeProvider;
        private MixingSampleProvider? _mixer;

        private CancellationTokenSource? _pipeCts;
        private Task? _pipeTask;

        private int _targetSampleRate = 48000;
        private volatile float _desktopVolume = 1.0f;
        private volatile bool _desktopMuted;
        private volatile float _micVolume = 1.0f;
        private volatile bool _micMuted;

        public float DesktopPeak { get; private set; }
        public float MicPeak { get; private set; }
        public bool IsDesktopActive => _desktopCapture != null;
        public bool IsMicActive => _micCapture != null;
        public bool HasAnyActiveSource => IsDesktopActive || IsMicActive;

        public event Action<string>? WarningRaised;

        public static List<AudioDeviceOption> GetPlaybackDevices()
        {
            var list = new List<AudioDeviceOption> { new("", "Default Windows Output (Auto)") };
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    list.Add(new AudioDeviceOption(dev.ID, dev.FriendlyName));
                }
            }
            catch { }
            return list;
        }

        public static List<AudioDeviceOption> GetCaptureDevices()
        {
            var list = new List<AudioDeviceOption> { new("", "Default Windows Microphone (Auto)") };
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                {
                    list.Add(new AudioDeviceOption(dev.ID, dev.FriendlyName));
                }
            }
            catch { }
            return list;
        }

        public void SetDesktopGain(float volume, bool muted)
        {
            _desktopVolume = Math.Clamp(volume, 0f, 1.5f);
            _desktopMuted = muted;
            if (_desktopVolumeProvider != null)
            {
                _desktopVolumeProvider.Volume = muted ? 0f : _desktopVolume;
            }
        }

        public void SetMicGain(float volume, bool muted)
        {
            _micVolume = Math.Clamp(volume, 0f, 1.5f);
            _micMuted = muted;
            if (_micVolumeProvider != null)
            {
                _micVolumeProvider.Volume = muted ? 0f : _micVolume;
            }
        }

        public void StartMonitoring(
            bool enableDesktop, string desktopDeviceId,
            bool enableMic, string micDeviceId,
            int sampleRate)
        {
            StopAll();
            _targetSampleRate = sampleRate;

            var mixerInputs = new List<ISampleProvider>();
            using var enumerator = new MMDeviceEnumerator();

            if (enableDesktop)
            {
                try
                {
                    MMDevice? renderDev = ResolveDevice(enumerator, DataFlow.Render, desktopDeviceId);
                    if (renderDev != null)
                    {
                        _desktopCapture = new WasapiLoopbackCapture(renderDev);
                        _desktopBuffer = new BufferedWaveProvider(_desktopCapture.WaveFormat)
                        {
                            ReadFully = true,
                            DiscardOnBufferOverflow = true,
                            BufferDuration = TimeSpan.FromMilliseconds(120)
                        };

                        _desktopCapture.DataAvailable += (_, e) =>
                        {
                            if (e.BytesRecorded > 0)
                            {
                                _desktopBuffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
                                float rawPeak = ComputePeak(e.Buffer, e.BytesRecorded, _desktopCapture.WaveFormat);
                                DesktopPeak = _desktopMuted ? 0f : Math.Clamp(rawPeak * _desktopVolume, 0f, 1f);
                            }
                        };

                        ISampleProvider chain = NormalizeToTargetFormat(_desktopBuffer, _targetSampleRate);
                        _desktopVolumeProvider = new VolumeSampleProvider(chain)
                        {
                            Volume = _desktopMuted ? 0f : _desktopVolume
                        };
                        mixerInputs.Add(_desktopVolumeProvider);
                        _desktopCapture.StartRecording();
                    }
                }
                catch (Exception ex)
                {
                    WarningRaised?.Invoke($"Desktop audio capture unavailable ({ex.Message}). Check your Windows output device in Settings > Audio.");
                }
            }

            if (enableMic)
            {
                try
                {
                    MMDevice? captureDev = ResolveDevice(enumerator, DataFlow.Capture, micDeviceId);
                    if (captureDev != null)
                    {
                        _micCapture = new WasapiCapture(captureDev);
                        _micBuffer = new BufferedWaveProvider(_micCapture.WaveFormat)
                        {
                            ReadFully = true,
                            DiscardOnBufferOverflow = true,
                            BufferDuration = TimeSpan.FromMilliseconds(120)
                        };

                        _micCapture.DataAvailable += (_, e) =>
                        {
                            if (e.BytesRecorded > 0)
                            {
                                _micBuffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
                                float rawPeak = ComputePeak(e.Buffer, e.BytesRecorded, _micCapture.WaveFormat);
                                MicPeak = _micMuted ? 0f : Math.Clamp(rawPeak * _micVolume, 0f, 1f);
                            }
                        };

                        ISampleProvider chain = NormalizeToTargetFormat(_micBuffer, _targetSampleRate);
                        _micVolumeProvider = new VolumeSampleProvider(chain)
                        {
                            Volume = _micMuted ? 0f : _micVolume
                        };
                        mixerInputs.Add(_micVolumeProvider);
                        _micCapture.StartRecording();
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    WarningRaised?.Invoke("Windows Privacy settings blocked Microphone access. Enable Settings > Privacy & Security > Microphone for desktop apps.");
                }
                catch (Exception ex)
                {
                    WarningRaised?.Invoke($"Microphone unavailable ({ex.Message}). Desktop audio will still be recorded.");
                }
            }

            if (mixerInputs.Count > 0)
            {
                _mixer = new MixingSampleProvider(mixerInputs)
                {
                    ReadFully = true
                };
            }
        }

        public void DecayMeters()
        {
            DesktopPeak *= 0.80f;
            if (DesktopPeak < 0.005f) DesktopPeak = 0f;
            MicPeak *= 0.80f;
            if (MicPeak < 0.005f) MicPeak = 0f;
        }

      public void StartPipeStreaming(string pipeName)
        {
            StopPipeStreaming();
            if (_mixer == null) return;

            _pipeCts = new CancellationTokenSource();
            var token = _pipeCts.Token;
            var mixerRef = _mixer;
            int sampleRate = _targetSampleRate;

            const string pipePrefix = @"\\.\pipe\";
            string cleanPipeName = pipeName.StartsWith(pipePrefix, StringComparison.OrdinalIgnoreCase)
                ? pipeName.Substring(pipePrefix.Length)
                : pipeName;

            // Create the Named Pipe SYNCHRONOUSLY so \Device\NamedPipe\<pipeName> exists
            // before MainWindow launches ffmpeg.exe.
            var pipeServer = new NamedPipeServerStream(
                cleanPipeName,
                PipeDirection.Out,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                32768,
                32768);

            try
            {
                _pipeTask = Task.Run(async () =>
                {
                    timeBeginPeriod(1);
                    try
                    {
                        using (pipeServer)
                        {
                            await pipeServer.WaitForConnectionAsync(token).ConfigureAwait(false);

                            _desktopBuffer?.ClearBuffer();
                            _micBuffer?.ClearBuffer();

                            const double chunkDurationMs = 10.0;
                            int chunkFrames = sampleRate / 100;
                            int floatSamplesPerChunk = chunkFrames * 2;
                            float[] floatBuf = new float[floatSamplesPerChunk];
                            byte[] pcm16Buf = new byte[floatSamplesPerChunk * 2];

                            var sw = Stopwatch.StartNew();
                            long chunksSent = 0;

                            while (!token.IsCancellationRequested && pipeServer.IsConnected)
                            {
                                int read = mixerRef.Read(floatBuf, 0, floatSamplesPerChunk);
                                for (int i = 0; i < read; i++)
                                {
                                    float sample = Math.Clamp(floatBuf[i], -1.0f, 1.0f);
                                    short s16 = (short)(sample * 32767f);
                                    pcm16Buf[i * 2] = (byte)(s16 & 0xFF);
                                    pcm16Buf[i * 2 + 1] = (byte)((s16 >> 8) & 0xFF);
                                }

                                await pipeServer.WriteAsync(pcm16Buf.AsMemory(0, read * 2), token).ConfigureAwait(false);
                                chunksSent++;

                                double targetMs = chunksSent * chunkDurationMs;
                                while (!token.IsCancellationRequested)
                                {
                                    double remaining = targetMs - sw.Elapsed.TotalMilliseconds;
                                    if (remaining <= 0.3) break;
                                    if (remaining > 2.0)
                                        Thread.Sleep(1);
                                    else
                                        Thread.SpinWait(50);
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception) { }
                    finally
                    {
                        timeEndPeriod(1);
                    }
                });
            }
            catch
            {
                pipeServer.Dispose();
                throw;
            }
        }

        public void StopPipeStreaming()
        {
            try
            {
                _pipeCts?.Cancel();
                _pipeTask?.Wait(1000);
            }
            catch { }
            finally
            {
                _pipeCts?.Dispose();
                _pipeCts = null;
                _pipeTask = null;
            }
        }

        private static ISampleProvider NormalizeToTargetFormat(BufferedWaveProvider buffer, int targetSampleRate)
        {
            ISampleProvider sp = buffer.ToSampleProvider();
            if (sp.WaveFormat.Channels != 2)
            {
                sp = new StereoNormalizerSampleProvider(sp);
            }
            if (sp.WaveFormat.SampleRate != targetSampleRate)
            {
                sp = new WdlResamplingSampleProvider(sp, targetSampleRate);
            }
            return sp;
        }

        private static MMDevice? ResolveDevice(MMDeviceEnumerator enumerator, DataFlow flow, string deviceId)
        {
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                var match = enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active)
                    .FirstOrDefault(d => d.ID == deviceId);
                if (match != null) return match;
            }
            return enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
        }

        private static float ComputePeak(byte[] buffer, int bytesRecorded, WaveFormat fmt)
        {
            float max = 0f;
            if (fmt.Encoding == WaveFormatEncoding.IeeeFloat && fmt.BitsPerSample == 32)
            {
                for (int i = 0; i + 3 < bytesRecorded; i += 4)
                {
                    float v = Math.Abs(BitConverter.ToSingle(buffer, i));
                    if (v > max) max = v;
                }
            }
            else if (fmt.BitsPerSample == 16)
            {
                for (int i = 0; i + 1 < bytesRecorded; i += 2)
                {
                    short s = BitConverter.ToInt16(buffer, i);
                    float v = Math.Abs(s / 32768f);
                    if (v > max) max = v;
                }
            }
            return Math.Clamp(max, 0f, 1f);
        }

        public void StopAll()
        {
            StopPipeStreaming();

            try { _desktopCapture?.StopRecording(); } catch { }
            try { _desktopCapture?.Dispose(); } catch { }
            _desktopCapture = null;

            try { _micCapture?.StopRecording(); } catch { }
            try { _micCapture?.Dispose(); } catch { }
            _micCapture = null;

            _desktopBuffer = null;
            _micBuffer = null;
            _desktopVolumeProvider = null;
            _micVolumeProvider = null;
            _mixer = null;
            DesktopPeak = 0;
            MicPeak = 0;
        }

        public void Dispose()
        {
            StopAll();
        }
    }
}
