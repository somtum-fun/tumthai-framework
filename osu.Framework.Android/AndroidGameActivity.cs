// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.IO;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Webkit;
using ManagedBass;
using Org.Libsdl.App;
using osu.Framework.Audio;
using osu.Framework.Extensions.ObjectExtensions;
using osu.Framework.Logging;
using Debug = System.Diagnostics.Debug;
using Uri = Android.Net.Uri;

namespace osu.Framework.Android
{
    // since `ActivityAttribute` can't be inherited, the below is only provided as an illustrative example of how to setup an activity for best compatibility.
    [Activity(ConfigurationChanges = DEFAULT_CONFIG_CHANGES, Exported = true, LaunchMode = DEFAULT_LAUNCH_MODE, MainLauncher = true)]
    public abstract class AndroidGameActivity : SDLActivity
    {
        protected const ConfigChanges DEFAULT_CONFIG_CHANGES = ConfigChanges.Keyboard
                                                               | ConfigChanges.KeyboardHidden
                                                               | ConfigChanges.Navigation
                                                               | ConfigChanges.Orientation
                                                               | ConfigChanges.ScreenLayout
                                                               | ConfigChanges.ScreenSize
                                                               | ConfigChanges.SmallestScreenSize
                                                               | ConfigChanges.Touchscreen
                                                               | ConfigChanges.UiMode;

        protected const LaunchMode DEFAULT_LAUNCH_MODE = LaunchMode.SingleInstance;

        internal static AndroidGameSurface Surface => (AndroidGameSurface)MSurface!;

        internal int PreferredRefreshRateHz { get; private set; }

        internal int SurfaceFrameRateCapHz { get; private set; }

        internal int EffectiveSurfaceRefreshRateHz =>
            SurfaceFrameRateCapHz > 0
                ? (PreferredRefreshRateHz > 0 ? Math.Min(PreferredRefreshRateHz, SurfaceFrameRateCapHz) : SurfaceFrameRateCapHz)
                : PreferredRefreshRateHz;

        internal void SetPreferredRefreshRate(int targetHz)
        {
            PreferredRefreshRateHz = Math.Max(0, targetHz);

            if (!OperatingSystem.IsAndroidVersionAtLeast(23))
                return;

            RunOnUiThread(() =>
            {
                requestPreferredDisplayMode();
                (MSurface as AndroidGameSurface)?.RequestSurfaceFrameRate();
            });
        }

        internal void SetSurfaceFrameRateCap(int capHz)
        {
            SurfaceFrameRateCapHz = Math.Max(0, capHz);

            if (!OperatingSystem.IsAndroidVersionAtLeast(30))
                return;

            RunOnUiThread(() =>
            {
                (MSurface as AndroidGameSurface)?.RequestSurfaceFrameRate();
            });
        }

        protected abstract Game CreateGame();

        protected override string[] GetLibraries() => new string[] { "SDL3" };

        protected override SDLSurface CreateSDLSurface(Context? context) => new AndroidGameSurface(this, context);

        protected override void Main()
        {
            var host = new AndroidGameHost(this);
            host.Run(CreateGame());
        }

        protected override void OnCreate(Bundle? savedInstanceState)
        {
            Debug.Assert(RuntimeInfo.EntryAssembly.IsNull(), "RuntimeInfo.EntryAssembly should be null on Android and therefore needs to be manually updated.");
            RuntimeInfo.EntryAssembly = GetType().Assembly;

            // The default current directory on android is '/'.
            // On some devices '/' maps to the app data directory. On others it maps to the root of the internal storage.
            // In order to have a consistent current directory on all devices the full path of the app data directory is set as the current directory.
            System.Environment.CurrentDirectory = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);

            recycleTempContentDirectory();

            base.OnCreate(savedInstanceState);

            requestPreferredDisplayMode();
        }

        public override void OnWindowFocusChanged(bool hasFocus)
        {
            base.OnWindowFocusChanged(hasFocus);

            if (hasFocus)
                requestPreferredDisplayMode();
        }

        private void requestPreferredDisplayMode()
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(23) || Window == null)
                return;

            try
            {
#pragma warning disable CA1422
                Display? display = OperatingSystem.IsAndroidVersionAtLeast(30) ? Display : WindowManager?.DefaultDisplay;
#pragma warning restore CA1422

                var modes = display?.GetSupportedModes();
                if (modes == null || modes.Length == 0)
                    return;

                var currentMode = display?.GetMode();
                int targetHz = PreferredRefreshRateHz;
                Display.Mode? bestMode = null;

                bool isBetterCandidate(Display.Mode candidate, Display.Mode? currentBest)
                {
                    if (currentBest == null)
                        return true;

                    if (targetHz <= 0)
                        return candidate.RefreshRate > currentBest.RefreshRate;

                    float candidateDiff = Math.Abs(candidate.RefreshRate - targetHz);
                    float bestDiff = Math.Abs(currentBest.RefreshRate - targetHz);

                    if (Math.Abs(candidateDiff - bestDiff) > 0.5f)
                        return candidateDiff < bestDiff;

                    return candidate.RefreshRate > currentBest.RefreshRate;
                }

                foreach (var mode in modes)
                {
                    if (currentMode != null && (mode.PhysicalWidth != currentMode.PhysicalWidth || mode.PhysicalHeight != currentMode.PhysicalHeight))
                        continue;

                    if (isBetterCandidate(mode, bestMode))
                        bestMode = mode;
                }

                if (bestMode == null)
                {
                    foreach (var mode in modes)
                    {
                        if (isBetterCandidate(mode, bestMode))
                            bestMode = mode;
                    }
                }

                if (bestMode == null)
                    return;

                var attributes = Window.Attributes;
                if (attributes == null)
                    return;

                if (attributes.PreferredDisplayModeId != bestMode.ModeId || Math.Abs(attributes.PreferredRefreshRate - bestMode.RefreshRate) > 0.1f)
                {
                    attributes.PreferredDisplayModeId = bestMode.ModeId;
                    attributes.PreferredRefreshRate = bestMode.RefreshRate;
                    Window.Attributes = attributes;
                    Logger.Log($"[Android] Requested display mode #{bestMode.ModeId}: {bestMode.PhysicalWidth}x{bestMode.PhysicalHeight} @ {bestMode.RefreshRate:0.#}Hz (target={(targetHz > 0 ? $"{targetHz}Hz" : "Auto")})");
                }
            }
            catch (Exception e)
            {
                Logger.Log($"[Android] Failed to set preferred display mode: {e.Message}");
            }
        }

        protected override void OnStop()
        {
            base.OnStop();
            AndroidAAudioBridge.Pause();
            Bass.Pause();
        }

        protected override void OnRestart()
        {
            base.OnRestart();
            Bass.Start();
            AndroidAAudioBridge.Resume();
        }

        #region Activity result handling

        internal const int OPEN_DOCUMENT = 2;

        internal event Action<int, Result, Intent?>? ActivityResultReceived;

        protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
        {
            base.OnActivityResult(requestCode, resultCode, data);
            ActivityResultReceived?.Invoke(requestCode, resultCode, data);
        }

        #endregion

        #region Handling files

        /*
         * Android is unique among all platforms in that it somehow constrains storage even worse than iOS and iPadOS do.
         * It does so in a particular way, namely by *obscuring the actual physical paths* under which files live.
         * Instead, Android exposes "content URIs" (https://developer.android.com/guide/topics/providers/content-provider-basics#ContentURIs)
         * which only work with Android-bespoke APIs.
         * There's a very strong smell of "you're not supposed to know where this file even is, because it doesn't matter
         * if you use our functions and the magic URI to access it" here.
         *
         * This does not work well with the rest of framework, which expects, you know, *files* and *directories* and *paths*,
         * not magic tokens that only get you what you want when redirected through Android APIs.
         * To avoid redirecting all other platforms through Byzantine abstractions just to accomodate Android,
         * we employ a dirty hack wherein files identified by content URIs are *temporarily* copied to a location the path of which we *can* divine.
         *
         * This will only work with games using this framework as long as said games use the file paths provided to them as temporary pointers to a piece of data
         * and not as persistent identifiers which should work forever.
         * That assumption happens to hold with osu!; not so much with other potential games.
         * To this end, the temporary hack directory is purged on every game launch in order to rather loudly fail if someone starts to lean on these hack paths.
         */

        private string tempContentDirectory => Path.Combine(CacheDir!.AbsolutePath, "temp-content");

        private void recycleTempContentDirectory()
        {
            try
            {
                if (Directory.Exists(tempContentDirectory))
                    Directory.Delete(tempContentDirectory, true);
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to purge temporary content: {ex}");
            }

            Directory.CreateDirectory(tempContentDirectory);
        }

        public FileInfo CreateTemporaryFileFromContentUri(Uri contentUri)
        {
            // while content URIs are not real paths, in practice they *appear* to at least *sometimes* contain real filenames at the end.
            // try using that first, since it's the least likely thing to fail later.
            // the reason why this is important is that downstream consumers may depend on the *extension* of the file in particular,
            // and there's no guarantee that we can recover it safely from anywhere else.
            string? filename = Path.GetFileName(contentUri.Path);

            // if the content URI fails generate something else.
            if (string.IsNullOrEmpty(filename))
                filename = Path.GetRandomFileName();

            // check if we have an extension to use.
            // there are two cases where we might not:
            // - the content-providing app gave something resembling a filename but not an extension (known to happen in the wild)
            // - there was no actual filename to use at any point, and we just generated our own above
            // in both cases, attempt to synthesise an extension ourselves since there's nothing left to use anyway.
            if (string.IsNullOrEmpty(Path.GetExtension(filename)))
            {
                string? mimeType = ContentResolver?.GetType(contentUri);
                string? extension = MimeTypeMap.Singleton?.GetExtensionFromMimeType(mimeType);

                if (extension != null)
                    filename = Path.ChangeExtension(filename, extension);
            }

            string filePath = Path.Combine(tempContentDirectory, filename);

            using (var inStream = ContentResolver?.OpenInputStream(contentUri))
            using (var outStream = File.OpenWrite(filePath))
            {
                inStream?.CopyTo(outStream);
            }

            return new FileInfo(filePath);
        }

        #endregion
    }
}
