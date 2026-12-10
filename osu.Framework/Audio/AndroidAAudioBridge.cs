// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Runtime.InteropServices;
using System.Threading;
using ManagedBass;
using ManagedBass.Mix;
using osu.Framework.Logging;

namespace osu.Framework.Audio
{
    /// <summary>
    /// Low-latency Android audio output bridge backed by Google Oboe (<c>libtumthai_oboe.so</c>).
    /// Runs the real-time audio callback entirely in native C++ (calling <c>BASS_ChannelGetData</c>
    /// directly via <c>dlsym</c>) so it never enters managed code on the audio thread (avoiding both
    /// GC pauses and Android 16+/17 Cross-DSO CFI traps) while unlocking AAudio MMAP Exclusive mode.
    /// </summary>
    internal static class AndroidAAudioBridge
    {
        private const string oboe_lib = "tumthai_oboe";
        private const int channel_count = 2;
        private const int sharing_mode_exclusive = 0;

        private static readonly object syncLock = new object();

        private static int activeFlag;
        private static int activeMixerHandle;
        private static int activeSampleRate;
        private static int activeFramesPerBurst;
        private static int activeBufferSizeFrames;
        private static int activeSharingMode = 1;

        public static bool IsActive => Volatile.Read(ref activeFlag) != 0 && Volatile.Read(ref activeMixerHandle) != 0;

        public static int MixerHandle => Volatile.Read(ref activeMixerHandle);

        public static int SampleRate => Volatile.Read(ref activeSampleRate);

        public static bool IsExclusive => Volatile.Read(ref activeSharingMode) == sharing_mode_exclusive;

        public static bool ConsumeDisconnectRequest()
        {
            if (Volatile.Read(ref activeFlag) == 0)
                return false;

            try
            {
                return tumthai_oboe_consume_disconnect() != 0;
            }
            catch
            {
                return false;
            }
        }

        public static bool Start(int preferredSampleRate, out int mixerHandle)
        {
            mixerHandle = 0;

            if (RuntimeInfo.OS != RuntimeInfo.Platform.Android)
                return false;

            lock (syncLock)
            {
                Stop();

                int mixer = 0;

                try
                {
                    // Pause BASS's own output device so it doesn't hold an active AudioFlinger stream
                    // while Oboe requests AAudio MMAP Exclusive mode. Decode mixers continue working normally.
                    Bass.Pause();

                    int openRes = tumthai_oboe_open(
                        preferredSampleRate,
                        allowExclusive: 1,
                        out int actualSampleRate,
                        out int framesPerBurst,
                        out int bufferSizeFrames,
                        out int actualSharing,
                        out int actualApi,
                        out int actualPerf);

                    if (openRes != 0)
                    {
                        Logger.Log($"[Oboe] open failed (code {openRes}); falling back to BASS output.", LoggingTarget.Performance);
                        Bass.Start();
                        return false;
                    }

                    if (actualSampleRate <= 0)
                        actualSampleRate = preferredSampleRate > 0 ? preferredSampleRate : 48000;

                    mixer = BassMix.CreateMixerStream(actualSampleRate, channel_count, BassFlags.MixerNonStop | BassFlags.Decode | BassFlags.Float);

                    if (mixer == 0)
                    {
                        Logger.Log($"[Oboe] Failed to create BASS decode mixer at {actualSampleRate}Hz: {Bass.LastError}", LoggingTarget.Runtime, LogLevel.Error);
                        tumthai_oboe_stop();
                        Bass.Start();
                        return false;
                    }

                    Bass.ChannelSetAttribute(mixer, ChannelAttribute.Buffer, 0);

                    int startRes = tumthai_oboe_start(mixer);

                    if (startRes != 0)
                    {
                        Logger.Log($"[Oboe] start failed (code {startRes}); falling back to BASS output.", LoggingTarget.Performance);
                        tumthai_oboe_stop();
                        Bass.StreamFree(mixer);
                        Bass.Start();
                        return false;
                    }

                    Volatile.Write(ref activeMixerHandle, mixer);
                    Volatile.Write(ref activeSampleRate, actualSampleRate);
                    Volatile.Write(ref activeFramesPerBurst, Math.Max(0, framesPerBurst));
                    Volatile.Write(ref activeBufferSizeFrames, Math.Max(0, bufferSizeFrames));
                    Volatile.Write(ref activeSharingMode, actualSharing);
                    Volatile.Write(ref activeFlag, 1);

                    mixerHandle = mixer;
                    string apiName = actualApi == 2 ? "AAudio" : actualApi == 1 ? "OpenSLES" : $"API({actualApi})";
                    string sharingName = actualSharing == sharing_mode_exclusive ? "Exclusive" : "Shared";
                    double latMs = GetLatencyMs();

                    Logger.Log($"[Oboe] Started low-latency stream: api={apiName}, {actualSampleRate}Hz, burst={framesPerBurst}f, buffer={bufferSizeFrames}f, sharing={sharingName}, perfMode={actualPerf}, latency={latMs:F1}ms", LoggingTarget.Performance);
                    return true;
                }
                catch (DllNotFoundException ex)
                {
                    Logger.Log($"[Oboe] Native library libtumthai_oboe.so not available ({ex.Message}); falling back to BASS output.", LoggingTarget.Performance);
                    Bass.Start();
                    return false;
                }
                catch (Exception ex)
                {
                    Logger.Log($"[Oboe] Exception during stream start: {ex.Message}", LoggingTarget.Runtime, LogLevel.Important);

                    try { tumthai_oboe_stop(); }
                    catch { }

                    if (mixer != 0)
                        Bass.StreamFree(mixer);

                    Volatile.Write(ref activeFlag, 0);
                    Volatile.Write(ref activeMixerHandle, 0);
                    Bass.Start();
                    return false;
                }
            }
        }

        public static void Pause()
        {
            if (RuntimeInfo.OS != RuntimeInfo.Platform.Android)
                return;

            lock (syncLock)
            {
                if (Volatile.Read(ref activeFlag) == 0)
                    return;

                try { tumthai_oboe_pause(); }
                catch { }
            }
        }

        public static void Resume()
        {
            if (RuntimeInfo.OS != RuntimeInfo.Platform.Android)
                return;

            lock (syncLock)
            {
                if (Volatile.Read(ref activeFlag) == 0)
                    return;

                try { tumthai_oboe_resume(); }
                catch { }
            }
        }

        public static void Stop()
        {
            if (RuntimeInfo.OS != RuntimeInfo.Platform.Android)
                return;

            lock (syncLock)
            {
                bool wasActive = Interlocked.Exchange(ref activeFlag, 0) != 0;
                int mixer = Interlocked.Exchange(ref activeMixerHandle, 0);

                if (wasActive)
                {
                    try { tumthai_oboe_stop(); }
                    catch { }
                }

                if (mixer != 0)
                {
                    try { Bass.StreamFree(mixer); }
                    catch { }
                }

                if (wasActive)
                {
                    try { Bass.Start(); }
                    catch { }
                }
            }
        }

        public static double GetLatencyMs()
        {
            if (Volatile.Read(ref activeFlag) == 0)
                return 0;

            try
            {
                double latency = tumthai_oboe_get_latency_ms();
                if (latency >= 0.5 && latency <= 250.0)
                    return latency;
            }
            catch
            {
            }

            int sampleRate = Volatile.Read(ref activeSampleRate);
            int bufferFrames = Volatile.Read(ref activeBufferSizeFrames);
            return sampleRate > 0 && bufferFrames > 0 ? bufferFrames * 1000.0 / sampleRate : 0;
        }

        [DllImport(oboe_lib, ExactSpelling = true)]
        private static extern int tumthai_oboe_open(
            int preferredSampleRate,
            int allowExclusive,
            out int outSampleRate,
            out int outFramesPerBurst,
            out int outBufferFrames,
            out int outSharingMode,
            out int outApi,
            out int outPerfMode);

        [DllImport(oboe_lib, ExactSpelling = true)]
        private static extern int tumthai_oboe_start(int bassMixerHandle);

        [DllImport(oboe_lib, ExactSpelling = true)]
        private static extern void tumthai_oboe_pause();

        [DllImport(oboe_lib, ExactSpelling = true)]
        private static extern int tumthai_oboe_resume();

        [DllImport(oboe_lib, ExactSpelling = true)]
        private static extern void tumthai_oboe_stop();

        [DllImport(oboe_lib, ExactSpelling = true)]
        private static extern double tumthai_oboe_get_latency_ms();

        [DllImport(oboe_lib, ExactSpelling = true)]
        private static extern int tumthai_oboe_consume_disconnect();

        [DllImport(oboe_lib, ExactSpelling = true)]
        private static extern int tumthai_oboe_get_xrun_count();
    }
}
