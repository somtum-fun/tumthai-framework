// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using osu.Framework.Development;
using osu.Framework.Extensions.ImageExtensions;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Textures;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osuTK.Graphics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace osu.Framework.Graphics.SdlGpu
{
    internal class SdlGpuTexture : INativeTexture
    {
        private static int nextId;

        private readonly Queue<ITextureUpload> uploadQueue = new Queue<ITextureUpload>();
        private volatile bool hasPendingUploads;

        protected readonly SdlGpuRenderer Renderer;
        private readonly bool manualMipmaps;
        private readonly TextureFilteringMode filteringMode;
        private readonly TexturePixelFormat pixelFormat;
        private readonly SDL_GPUTextureFormat nativeFormat;
        private readonly Color4? initialisationColour;
        private readonly string identifier;

        public IntPtr NativeHandle { get; protected set; }
        public IntPtr NativeSampler { get; protected set; }
        public uint NativeWidth { get; protected set; }
        public uint NativeHeight { get; protected set; }
        public uint NativeMipLevels { get; protected set; }

        public virtual int PlaneCount => 1;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public virtual void GetPlaneBinding(int plane, out IntPtr texture, out IntPtr sampler)
        {
            texture = NativeHandle;
            sampler = NativeSampler;
        }

        IRenderer INativeTexture.Renderer => Renderer;
        TextureFilteringMode INativeTexture.FilteringMode => filteringMode;
        TexturePixelFormat INativeTexture.PixelFormat => pixelFormat;
        public string Identifier => Available && NativeHandle != IntPtr.Zero ? identifier : "-";
        public int MaxSize => Renderer.MaxTextureSize;

        public virtual int Width { get; set; }
        public virtual int Height { get; set; }
        public virtual int GetByteSize() => Width * Height * BytesPerPixel;
        public bool Available { get; private set; } = true;
        ulong INativeTexture.TotalBindCount { get; set; }
        public bool BypassTextureUploadQueueing { get; set; }

        protected int BytesPerPixel => pixelFormat switch
        {
            TexturePixelFormat.R8Float => 1,
            TexturePixelFormat.R16Float => 2,
            _ => 4,
        };

        private bool canGenerateMipmaps => !manualMipmaps && Renderer.SupportsMipmapGeneration(nativeFormat);

        protected virtual SDL_GPUTextureUsageFlags UsageFlags
        {
            get
            {
                // SDL_GenerateMipmapsForGPUTexture requires both SAMPLER and COLOR_TARGET.
                var usage = SDL_GPUTextureUsageFlags.Sampler;
                if (canGenerateMipmaps)
                    usage |= SDL_GPUTextureUsageFlags.ColorTarget;
                return usage;
            }
        }

        private int? mipLevel;
        private int maximumUploadedLod;
        private NativeMemoryTracker.NativeMemoryLease? memoryLease;
        private int disposed;

        public int? MipLevel
        {
            get => mipLevel;
            set
            {
                if (mipLevel == value)
                    return;

                mipLevel = value;
                if (NativeHandle != IntPtr.Zero)
                    updateSampler();
            }
        }

        public SdlGpuTexture(SdlGpuRenderer renderer, int width, int height, TexturePixelFormat textureFormat = TexturePixelFormat.R8G8B8A8Float, bool manualMipmaps = false, TextureFilteringMode filteringMode = TextureFilteringMode.Linear, Color4? initialisationColour = null)
        {
            Renderer = renderer;
            Width = width;
            Height = height;
            pixelFormat = textureFormat;
            nativeFormat = toSdlFormat(textureFormat);
            this.manualMipmaps = manualMipmaps;
            this.filteringMode = filteringMode;
            this.initialisationColour = initialisationColour;
            identifier = $"SdlGpuTex-{Interlocked.Increment(ref nextId)}";
        }

        internal static SDL_GPUTextureFormat toSdlFormat(TexturePixelFormat fmt) => fmt switch
        {
            TexturePixelFormat.R8G8B8A8Float => SDL_GPUTextureFormat.R8G8B8A8Unorm,
            TexturePixelFormat.R16Float => SDL_GPUTextureFormat.R16Float,
            TexturePixelFormat.R8Float => SDL_GPUTextureFormat.R8Unorm,
            _ => throw new ArgumentOutOfRangeException(nameof(fmt), fmt, null),
        };

        public bool UploadComplete => !hasPendingUploads;

        public void FlushUploads()
        {
            lock (uploadQueue)
            {
                while (uploadQueue.Count > 0)
                    uploadQueue.Dequeue().Dispose();
                hasPendingUploads = false;
            }
        }

        public void SetData(ITextureUpload upload)
        {
            lock (uploadQueue)
            {
                if (uploadQueue.Count >= 100 && uploadQueue.Count % 100 == 0)
                    Logger.Log($"Texture {Identifier}'s upload queue is large ({uploadQueue.Count})");

                bool requireQueue = uploadQueue.Count == 0;
                uploadQueue.Enqueue(upload);
                hasPendingUploads = true;

                if (requireQueue && !BypassTextureUploadQueueing)
                    Renderer.EnqueueTextureUpload(this);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Upload()
        {
            // Avoid locking the upload queue when the texture is already up to date.
            if (!hasPendingUploads || !Available)
                return false;

            return uploadSlow();
        }

        private bool uploadSlow()
        {
            ThreadSafety.EnsureDrawThread();

            bool anyUploaded = false;

            while (tryDequeueUpload(out ITextureUpload? upload))
            {
                using (upload)
                {
                    DoUpload(upload);
                    anyUploaded = true;
                }
            }

            if (anyUploaded && maximumUploadedLod == 0 && NativeMipLevels > 1 && canGenerateMipmaps)
                Renderer.QueueMipmapGeneration(NativeHandle);

            return anyUploaded;
        }

        private bool tryDequeueUpload([NotNullWhen(true)] out ITextureUpload? upload)
        {
            lock (uploadQueue)
            {
                if (uploadQueue.Count == 0)
                {
                    hasPendingUploads = false;
                    upload = null;
                    return false;
                }

                upload = uploadQueue.Dequeue();
                if (uploadQueue.Count == 0)
                    hasPendingUploads = false;
                return true;
            }
        }

        protected virtual void DoUpload(ITextureUpload upload)
        {
            uint w = (uint)Math.Max(1, Width);
            uint h = (uint)Math.Max(1, Height);

            if (NativeHandle == IntPtr.Zero || NativeWidth != w || NativeHeight != h)
            {
                // Manual uploads can supply higher levels in a later frame.
                uint mipLevels = manualMipmaps || canGenerateMipmaps ? (uint)CalculateMipmapLevels((int)w, (int)h) : 1;

                var createInfo = new SDL_GPUTextureCreateInfo
                {
                    Type = SDL_GPUTextureType.Texture2D,
                    Format = nativeFormat,
                    Usage = UsageFlags,
                    Width = w,
                    Height = h,
                    LayerCountOrDepth = 1,
                    NumLevels = mipLevels,
                    SampleCount = SDL_GPUSampleCount.Count1,
                    Props = 0,
                };

                IntPtr replacement = Renderer.CreateTextureHandle(createInfo);
                Renderer.InvalidateTextureBinding(this);
                if (NativeHandle != IntPtr.Zero)
                    Renderer.ScheduleTextureRelease(NativeHandle);

                NativeHandle = replacement;
                NativeWidth = w;
                NativeHeight = h;
                NativeMipLevels = mipLevels;
                maximumUploadedLod = 0;

                memoryLease?.Dispose();
                memoryLease = NativeMemoryTracker.AddMemory(this, (long)w * h * BytesPerPixel);

                if (initialisationColour != null)
                    initialiseLevel(0, (int)w, (int)h);

                updateSampler();
            }

            if (!upload.Data.IsEmpty)
            {
                int level = upload.Level;
                if ((uint)level >= NativeMipLevels)
                    throw new ArgumentOutOfRangeException(nameof(upload), $"Invalid mip level {level} for {w}x{h} texture.");

                var bounds = upload.Bounds;
                if (bounds.X < 0 || bounds.Y < 0 || bounds.Width <= 0 || bounds.Height <= 0 ||
                    (long)bounds.X + bounds.Width > w || (long)bounds.Y + bounds.Height > h)
                    throw new ArgumentOutOfRangeException(nameof(upload), $"Upload region {bounds} exceeds {w}x{h} texture.");

                if (level > maximumUploadedLod)
                {
                    if (initialisationColour != null)
                    {
                        for (int i = maximumUploadedLod + 1; i <= level; i++)
                            initialiseLevel(i, Math.Max(1, (int)w >> i), Math.Max(1, (int)h >> i));
                    }

                    if (!manualMipmaps && maximumUploadedLod == 0)
                        Renderer.CancelMipmapGeneration(NativeHandle);

                    maximumUploadedLod = level;
                    updateSampler();
                }

                int x = bounds.X >> level;
                int y = bounds.Y >> level;
                int rw = Math.Max(1, bounds.Width >> level);
                int rh = Math.Max(1, bounds.Height >> level);
                if (x + rw > Math.Max(1, Width >> level) || y + rh > Math.Max(1, Height >> level))
                    throw new ArgumentOutOfRangeException(nameof(upload), "Upload exceeds the selected mip level.");

                Renderer.QueueTextureUpload(NativeHandle, level, x, y, rw, rh, upload.Data);
            }
        }

        private void initialiseLevel(int level, int w, int h)
        {
            if (initialisationColour == null)
                return;

            var c = initialisationColour.Value;
            var rgba = new Rgba32(new System.Numerics.Vector4(c.R, c.G, c.B, c.A));
            using var img = new Image<Rgba32>(w, h, rgba);
            using var pixels = img.CreateReadOnlyPixelSpan();
            Renderer.QueueTextureUpload(NativeHandle, level, 0, 0, w, h, pixels.Span);
        }

        private void updateSampler()
        {
            bool useUploadMipmaps = manualMipmaps || maximumUploadedLod > 0;
            int maxLod = useUploadMipmaps ? maximumUploadedLod : Math.Min(IRenderer.MAX_MIPMAP_LEVELS, (int)NativeMipLevels - 1);
            int minLod = Math.Clamp(MipLevel ?? 0, 0, maxLod);
            int effectiveMaxLod = MipLevel.HasValue ? minLod : maxLod;

            IntPtr sampler = Renderer.GetCachedSampler(filteringMode, minLod, effectiveMaxLod);
            if (NativeSampler != sampler)
            {
                Renderer.InvalidateTextureBinding(this);
                NativeSampler = sampler;
            }
        }

        protected virtual int CalculateMipmapLevels(int width, int height)
        {
            int fullLevels = 1 + System.Numerics.BitOperations.Log2((uint)Math.Max(width, height));
            return manualMipmaps ? fullLevels : Math.Min(IRenderer.MAX_MIPMAP_LEVELS + 1, fullLevels);
        }

        ~SdlGpuTexture() => Dispose();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;

            Renderer.ScheduleDisposal(static texture => texture.ReleaseResources(), this);
            GC.SuppressFinalize(this);
        }

        protected virtual void ReleaseResources()
        {
            FlushUploads();
            memoryLease?.Dispose();
            memoryLease = null;
            Renderer.ReleaseTexture(NativeHandle);
            NativeHandle = IntPtr.Zero;
            Available = false;
        }
    }
}
