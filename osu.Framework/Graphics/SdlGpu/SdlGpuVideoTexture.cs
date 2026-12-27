// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Textures;
using osu.Framework.Graphics.Video;
using osu.Framework.Platform;

namespace osu.Framework.Graphics.SdlGpu
{
    internal sealed unsafe class SdlGpuVideoTexture : SdlGpuTexture
    {
        private IntPtr[]? planes;
        private NativeMemoryTracker.NativeMemoryLease? videoLease;
        private int totalBytes;

        public override int PlaneCount => 3;
        public override int GetByteSize() => totalBytes;

        public SdlGpuVideoTexture(SdlGpuRenderer renderer, int width, int height)
            : base(renderer, width, height, TexturePixelFormat.R8Float, manualMipmaps: true)
        {
        }

        public override void GetPlaneBinding(int plane, out IntPtr texture, out IntPtr sampler)
        {
            if (planes == null || (uint)plane >= 3u)
            {
                texture = IntPtr.Zero;
                sampler = IntPtr.Zero;
                return;
            }

            texture = planes[plane];
            sampler = NativeSampler;
        }

        protected override void DoUpload(ITextureUpload upload)
        {
            if (upload is not VideoTextureUpload videoUpload)
                return;

            if (planes != null && (videoUpload.GetPlaneWidth(0) != Width || videoUpload.GetPlaneHeight(0) != Height))
            {
                Renderer.InvalidateTextureBinding(this);
                foreach (IntPtr plane in planes)
                    Renderer.ScheduleTextureRelease(plane);

                videoLease?.Dispose();
                planes = null;
            }

            if (planes == null)
            {
                Renderer.InvalidateTextureBinding(this);
                Width = videoUpload.GetPlaneWidth(0);
                Height = videoUpload.GetPlaneHeight(0);
                totalBytes = 0;
                planes = new IntPtr[3];
                NativeSampler = Renderer.GetCachedSampler(TextureFilteringMode.Linear, 0, 0);

                for (uint i = 0; i < 3; i++)
                {
                    int w = videoUpload.GetPlaneWidth(i);
                    int h = videoUpload.GetPlaneHeight(i);

                    var createInfo = new SDL_GPUTextureCreateInfo
                    {
                        Type = SDL_GPUTextureType.Texture2D,
                        Format = SDL_GPUTextureFormat.R8Unorm,
                        Usage = SDL_GPUTextureUsageFlags.Sampler,
                        Width = (uint)w,
                        Height = (uint)h,
                        LayerCountOrDepth = 1,
                        NumLevels = 1,
                        SampleCount = SDL_GPUSampleCount.Count1,
                        Props = 0,
                    };

                    planes[i] = Renderer.CreateTextureHandle(createInfo);
                    totalBytes += w * h;
                }

                NativeHandle = planes[0];
                videoLease = NativeMemoryTracker.AddMemory(this, totalBytes);
            }

            for (uint i = 0; i < 3; i++)
            {
                int w = videoUpload.GetPlaneWidth(i);
                int h = videoUpload.GetPlaneHeight(i);
                int stride = videoUpload.Frame->linesize[i];
                Renderer.QueueTextureUploadRaw(planes[i], 0, 0, 0, w, h, 1, (IntPtr)videoUpload.Frame->data[i], stride);
            }
        }

        protected override void ReleaseResources()
        {
            // The base texture owns plane zero.
            if (planes != null)
            {
                for (int i = 1; i < planes.Length; i++)
                    Renderer.ReleaseTexture(planes[i]);

                planes = null;
            }

            videoLease?.Dispose();
            videoLease = null;
            base.ReleaseResources();
        }
    }
}
