// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Threading;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Textures;
using osuTK;

namespace osu.Framework.Graphics.SdlGpu
{
    internal sealed class SdlGpuFrameBuffer : IFrameBuffer
    {
        public Texture Texture { get; }

        public IntPtr ColorTextureHandle => colourTarget.NativeHandle;
        public IntPtr DepthTextureHandle { get; private set; }
        public SDL_GPUTextureFormat ColorFormat { get; }
        public SDL_GPUTextureFormat DepthFormat { get; }
        public bool HasDepthStencil => DepthFormat != SDL_GPUTextureFormat.Invalid;
        public int PixelWidth => (int)colourTarget.NativeWidth;
        public int PixelHeight => (int)colourTarget.NativeHeight;

        private readonly SdlGpuRenderer renderer;
        private readonly FrameBufferTexture colourTarget;
        private Vector2 size = Vector2.One;
        private int isDisposed;

        public Vector2 Size
        {
            get => size;
            set
            {
                if (value == size)
                    return;

                size = value;
                colourTarget.Width = (int)Math.Ceiling(size.X);
                colourTarget.Height = (int)Math.Ceiling(size.Y);
                if (colourTarget.Width == PixelWidth && colourTarget.Height == PixelHeight)
                    return;

                colourTarget.SetData(new TextureUpload());
                colourTarget.Upload();

                recreateDepthTarget();

                renderer.RefreshFrameBuffer(this);
            }
        }

        public SdlGpuFrameBuffer(SdlGpuRenderer renderer, TexturePixelFormat textureFormat = TexturePixelFormat.R8G8B8A8Float, RenderBufferFormat[]? renderBufferFormats = null, TextureFilteringMode filteringMode = TextureFilteringMode.Linear)
        {
            this.renderer = renderer;
            if (renderBufferFormats is { Length: > 1 })
                throw new ArgumentException("A framebuffer supports one depth target.", nameof(renderBufferFormats));

            ColorFormat = SdlGpuTexture.toSdlFormat(textureFormat);
            DepthFormat = renderBufferFormats is { Length: > 0 }
                ? renderer.ChooseDepthFormat(renderBufferFormats[0])
                : SDL_GPUTextureFormat.Invalid;

            colourTarget = new FrameBufferTexture(renderer, textureFormat, filteringMode);
            Texture = renderer.CreateTexture(colourTarget);

            recreateDepthTarget();
        }

        private void recreateDepthTarget()
        {
            releaseDepthTarget();

            if (!HasDepthStencil)
                return;

            var createInfo = new SDL_GPUTextureCreateInfo
            {
                Type = SDL_GPUTextureType.Texture2D,
                Format = DepthFormat,
                Usage = SDL_GPUTextureUsageFlags.DepthStencilTarget,
                Width = colourTarget.NativeWidth,
                Height = colourTarget.NativeHeight,
                LayerCountOrDepth = 1,
                NumLevels = 1,
                SampleCount = SDL_GPUSampleCount.Count1,
                Props = 0,
            };

            DepthTextureHandle = renderer.CreateTextureHandle(createInfo);
        }

        private void releaseDepthTarget()
        {
            if (DepthTextureHandle == IntPtr.Zero)
                return;

            renderer.ScheduleTextureRelease(DepthTextureHandle);
            DepthTextureHandle = IntPtr.Zero;
        }

        public void DeleteResources()
        {
            releaseDepthTarget();
            colourTarget?.Dispose();
        }

        public void Bind() => renderer.BindFrameBuffer(this);
        public void Unbind() => renderer.UnbindFrameBuffer(this);

        ~SdlGpuFrameBuffer() => Dispose();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref isDisposed, 1) != 0)
                return;

            renderer.ScheduleDisposal(static fb => fb.renderer.DeleteFrameBuffer(fb), this);
            GC.SuppressFinalize(this);
        }

        private sealed class FrameBufferTexture : SdlGpuTexture
        {
            protected override SDL_GPUTextureUsageFlags UsageFlags => SDL_GPUTextureUsageFlags.Sampler | SDL_GPUTextureUsageFlags.ColorTarget;

            public FrameBufferTexture(SdlGpuRenderer renderer, TexturePixelFormat textureFormat, TextureFilteringMode filteringMode)
                : base(renderer, 1, 1, textureFormat, manualMipmaps: true, filteringMode: filteringMode)
            {
                BypassTextureUploadQueueing = true;
                SetData(new TextureUpload());
                Upload();
            }

            protected override int CalculateMipmapLevels(int width, int height) => 1;

            public override int Width
            {
                get => base.Width;
                set => base.Width = Math.Clamp(value, 1, Renderer.MaxTextureSize);
            }

            public override int Height
            {
                get => base.Height;
                set => base.Height = Math.Clamp(value, 1, Renderer.MaxTextureSize);
            }
        }
    }
}
