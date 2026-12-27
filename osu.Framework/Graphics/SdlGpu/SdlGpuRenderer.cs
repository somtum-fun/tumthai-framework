// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Rendering.Vertices;
using osu.Framework.Graphics.Shaders;
using osu.Framework.Graphics.Textures;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Framework.Platform.SDL3;
using osuTK;
using osuTK.Graphics;
using SDL;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Image = SixLabors.ImageSharp.Image;
using static SDL.SDL3;

namespace osu.Framework.Graphics.SdlGpu
{
    internal sealed unsafe class SdlGpuRenderer : Renderer, IDisposable
    {
        private const int default_vertex_chunk_bytes = 8 * 1024 * 1024;
        private const int default_tex_upload_chunk_bytes = 4 * 1024 * 1024;
        private const int initial_uniform_arena_bytes = 512 * 1024;
        private const int tex_upload_offset_alignment = 512;
        private const int tex_upload_row_pitch_alignment = 256;
        private const int max_mipmaps_per_command_buffer = 64;
        private const int max_frames_in_flight = 3;
        private const int tex_upload_chunk_idle_frames = 120;
        internal const int MAX_TEXTURE_UNITS = 4;
        internal const int MAX_UNIFORM_SLOTS = 4;

        public IntPtr Device { get; private set; }
        public SDL_GPUShaderFormat ActiveShaderFormat { get; private set; }

        // Shader loading can finish on a background thread while the window is closing.
        private readonly Lock shaderLock = new Lock();
        private bool usesShaderCross;
        private ShadercCompiler? compiler;
        internal ShadercCompiler Compiler => compiler ??= new ShadercCompiler();
        private readonly HashSet<IntPtr> shaders = new HashSet<IntPtr>();
        private readonly HashSet<IntPtr> textures = new HashSet<IntPtr>();

        private readonly Dictionary<SDL_GPUTextureFormat, bool> mipmapFormatSupport = new Dictionary<SDL_GPUTextureFormat, bool>();
        private bool isDisposed;

        private SDL_Window* sdlWindow;
        private bool windowClaimed;
        private SDL_GPUTextureFormat swapchainFormat;
        private SDL_GPUTextureFormat backbufferDepthFormat;
        private IntPtr backbufferDepthTexture;
        private uint backbufferWidth;
        private uint backbufferHeight;
        private int frameWidth;
        private int frameHeight;

        private bool supportsImmediatePresent;
        private bool supportsMailboxPresent;
        private volatile bool verticalSync = true;
        private volatile bool swapchainParamsDirty;
        private uint allowedFramesInFlight = 2;
        private readonly IntPtr[] inFlightFences = new IntPtr[max_frames_in_flight];
        private int inFlightHead;
        private int inFlightCount;

        private int effectiveFrameLimit => (int)(verticalSync ? Math.Min(allowedFramesInFlight, 2u) : allowedFramesInFlight);

        private SdlGpuPipelineCache pipelineCache = null!;
        private readonly Dictionary<(TextureFilteringMode Mode, int MinLod, int MaxLod), IntPtr> samplerCache = new Dictionary<(TextureFilteringMode, int, int), IntPtr>();

        private IntPtr dummyTexture;
        private IntPtr dummySampler;
        private IntPtr quadIndexBuffer;

        // Active state tracked during DrawNode recording.
        private SdlGpuShader? currentShader;
        private SdlGpuFrameBuffer? currentFrameBuffer;
        private BlendingParameters currentBlend = BlendingParameters.None;
        private BlendingMask currentBlendMask = BlendingMask.All;
        private DepthInfo currentDepth = DepthInfo.Default;
        private StencilInfo currentStencil = StencilInfo.Default;
        private RectangleI currentViewport;
        private RectangleI currentScissor;
        private bool currentScissorEnabled = true;

        // Fast dirty tracking so DrawVerticesImplementation skips redundant work.
        private bool pipelineStateDirty = true;
        private int lastResolvedVertexLayoutId = -1;
        private SDL_GPUPrimitiveType lastResolvedPrimType;
        private IntPtr resolvedPipeline;

        private bool viewportDirty = true;
        private bool scissorCacheDirty = true;
        private SDL_Rect cachedClampedScissor;
        private bool cachedScissorCulled;
        private int cachedTargetW;
        private int cachedTargetH;

        private IntPtr boundTex0;
        private IntPtr boundSamp0;
        private readonly IntPtr[] boundTextures = new IntPtr[MAX_TEXTURE_UNITS];
        private readonly IntPtr[] boundSamplers = new IntPtr[MAX_TEXTURE_UNITS];
        private SdlGpuUniformBufferBase? globalUniformBuffer;
        private SdlGpuUniformBufferBase?[] boundUniforms = new SdlGpuUniformBufferBase?[64];

        private readonly (int BufferId, uint Version)[] lastRecordedVertUbo = new (int, uint)[MAX_UNIFORM_SLOTS];
        private readonly (int BufferId, uint Version)[] lastRecordedFragUbo = new (int, uint)[MAX_UNIFORM_SLOTS];

        // Per-pass replay shadow state tracked at record time to emit exact DirtyFlags.
        private IntPtr passShadowPipeline;
        private IntPtr passShadowVertexBuf;
        private bool passShadowIndexBound;
        private bool passShadowVpSet;
        private SDL_GPUViewport passShadowVp;
        private bool passShadowScSet;
        private SDL_Rect passShadowSc;
        private int passShadowStencilRef;
        private int passShadowSampCount;
        private IntPtr passShadowTex0, passShadowSamp0;
        private IntPtr passShadowTex1, passShadowSamp1;
        private IntPtr passShadowTex2, passShadowSamp2;
        private IntPtr passShadowTex3, passShadowSamp3;

        private int pendingVertexLayoutId;
        private int pendingVertexChunkIndex;
        private bool pendingDrawIsQuad;

        // Vertex streaming chunks (direct mapped SDL_GPU transfer buffer -> device-local vertex buffer).
        private struct VertexChunk
        {
            public IntPtr TransferBuffer;
            public IntPtr GpuBuffer;
            public int Capacity;
            public int UsedBytes;
            public byte* MappedPtr;
        }

        private VertexChunk[] vertexChunks = new VertexChunk[4];
        private int vertexChunkCount;
        private int activeVertexChunk;
        private byte* activeVertexPtr;
        private int activeVertexOffset;

        // Texture upload streaming chunks.
        private struct TexUploadChunk
        {
            public IntPtr TransferBuffer;
            public int Capacity;
            public int UsedBytes;
            public int IdleFrames;
            public byte* MappedPtr;
        }

        private struct PendingTexUpload
        {
            public IntPtr Texture;
            public int ChunkIndex;
            public uint Offset;
            public uint PixelsPerRow;
            public uint MipLevel;
            public uint X;
            public uint Y;
            public uint W;
            public uint H;
        }

        private TexUploadChunk[] texUploadChunks = new TexUploadChunk[4];
        private int texUploadChunkCount;
        private int activeTexUploadChunk;
        private PendingTexUpload[] pendingTexUploads = new PendingTexUpload[64];
        private int pendingTexUploadCount;

        private IntPtr[] pendingMipmaps = new IntPtr[32];
        private int pendingMipmapCount;

        // Flat unmanaged uniform snapshot arena.
        private byte* uniformArena;
        private int uniformArenaCapacity;
        private int uniformArenaOffset;

        private struct UniformPushRec
        {
            public byte IsFragment;
            public byte Slot;
            public uint ArenaOffset;
            public uint ByteSize;
        }

        private UniformPushRec* uniformPushes;
        private int uniformPushCapacity;
        private int uniformPushCount;

        // Side tables for rare state changes (multi-texture draws, viewports).
        private SDL_GPUTextureSamplerBinding* extraSamplers;
        private int extraSamplerCapacity;
        private int extraSamplerCount;

        private SDL_GPUViewport* viewports;
        private int viewportCapacity;
        private int viewportCount;

        // Flat unmanaged render passes & compact 64-byte (1 cache line) draw commands with precomputed dirty flags.
        [Flags]
        private enum DrawDirtyFlags : byte
        {
            None = 0,
            Uniforms = 1 << 0,
            Pipeline = 1 << 1,
            VertexBuffer = 1 << 2,
            IndexBuffer = 1 << 3,
            Viewport = 1 << 4,
            Scissor = 1 << 5,
            StencilRef = 1 << 6,
            Samplers = 1 << 7,
        }

        private struct RenderPassRec
        {
            public IntPtr ColorTexture;
            public IntPtr DepthTexture;
            public int TargetWidth;
            public int TargetHeight;
            public SDL_GPUTextureFormat ColorFormat;
            public SDL_GPUTextureFormat DepthFormat;
            public byte IsBackbuffer;
            public byte HasDepth;
            public byte ClearColor;
            public byte ClearDepthStencil;
            public byte NeedsDepthStore;
            public SDL_FColor ClearColorValue;
            public float ClearDepthValue;
            public byte ClearStencilValue;
            public int FirstDrawIndex;
            public int DrawCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DrawCmdRec
        {
            public SDL_GPUTextureSamplerBinding Sampler0; // 16
            public SDL_Rect Scissor;                      // 16
            public IntPtr Pipeline;                       // 8
            public int VertexStart;                       // 4
            public int DrawCount;                         // 4
            public int FirstUniformPush;                  // 4
            public ushort UniformPushCount;               // 2
            public ushort ExtraSamplerOffset;             // 2
            public ushort ViewportIndex;                  // 2
            public DrawDirtyFlags DirtyFlags;             // 1
            public byte IsIndexed;                        // 1
            public ushort VertexChunkIndex;               // 2
            public byte StencilRef;                       // 1
            public byte SamplerCount;                     // 1
        }

        private RenderPassRec* passes;
        private int passCapacity;
        private int passCount;

        private DrawCmdRec* drawCmds;
        private int drawCmdCapacity;
        private int drawCmdCount;

        private readonly HashSet<IntPtr> touchedOffscreenTargets = new HashSet<IntPtr>();

        public override bool IsDepthRangeZeroToOne => true;
        public override bool IsUvOriginTopLeft => true;
        public override bool IsClipSpaceYInverted => false;

        protected internal override bool AllowTearing { get; set; }

        protected internal override void WaitUntilIdle()
        {
            if (Device != IntPtr.Zero)
                SdlGpuNative.SDL_WaitForGPUIdle(Device);
        }

        // SDL_GPU owns its graphics context and waits on fences in SwapBuffers.
        protected internal override void WaitUntilNextFrameReady() { }
        protected internal override void MakeCurrent() { }
        protected internal override void ClearCurrent() { }

        protected internal override bool VerticalSync
        {
            get => verticalSync;
            set
            {
                if (verticalSync == value)
                    return;

                verticalSync = value;
                swapchainParamsDirty = true;
            }
        }

        protected override void Initialise(IGraphicsSurface graphicsSurface)
        {
            if (graphicsSurface is not SDL3GraphicsSurface sdlSurface || sdlSurface.SDLWindowHandle == null)
                throw new InvalidOperationException($"{nameof(SdlGpuRenderer)} requires an SDL3 window surface.");

            // Resolve the Vulkan compiler during renderer selection so a missing library can trigger fallback.
            _ = Compiler;
            sdlWindow = sdlSurface.SDLWindowHandle;

            bool debugMode = Environment.GetEnvironmentVariable("OSU_SDLGPU_DEBUG") == "1";

            bool hasFramesInFlightOverride = uint.TryParse(Environment.GetEnvironmentVariable("OSU_SDLGPU_FRAMES_IN_FLIGHT"), out uint fif) && fif >= 1 && fif <= 3;
            if (hasFramesInFlightOverride)
                allowedFramesInFlight = fif;

            (string preferredDriver, SDL_GPUShaderFormat requestedFormats) = graphicsSurface.Type switch
            {
                GraphicsSurfaceType.Metal => ("metal", SDL_GPUShaderFormat.Msl),
                GraphicsSurfaceType.Vulkan => ("vulkan", SDL_GPUShaderFormat.Spirv),
                _ => throw new NotSupportedException($"Unsupported SDL_GPU surface {graphicsSurface.Type}."),
            };

            if (requestedFormats != SDL_GPUShaderFormat.Spirv)
            {
                requestedFormats &= SdlShaderCross.Acquire();
                usesShaderCross = true;
                if (requestedFormats == 0)
                    throw new NotSupportedException($"SDL_shadercross cannot compile shaders for {preferredDriver}.");
            }

            if (preferredDriver == "vulkan" && OperatingSystem.IsMacOS())
                configureMacOSMoltenVKHint();

            Device = requireHandle(SdlGpuNative.SDL_CreateGPUDevice(requestedFormats, debugMode ? (byte)1 : (byte)0, preferredDriver), nameof(SdlGpuNative.SDL_CreateGPUDevice));

            if (SdlGpuNative.SDL_ClaimWindowForGPUDevice(Device, sdlWindow) == 0)
                throw new InvalidOperationException($"SDL_ClaimWindowForGPUDevice failed: {SDL_GetError()}");

            windowClaimed = true;

            ActiveShaderFormat = selectActiveShaderFormat(SdlGpuNative.SDL_GetGPUShaderFormats(Device) & requestedFormats);
            backbufferDepthFormat = ChooseDepthFormat(RenderBufferFormat.D24S8);

            supportsImmediatePresent = SdlGpuNative.SDL_WindowSupportsGPUPresentMode(Device, sdlWindow, SDL_GPUPresentMode.Immediate) != 0;
            supportsMailboxPresent = SdlGpuNative.SDL_WindowSupportsGPUPresentMode(Device, sdlWindow, SDL_GPUPresentMode.Mailbox) != 0;

            // D3D12 sizes its flip-discard swapchain directly from allowedFramesInFlight (clamped to 2..3),
            // whereas Vulkan forces at least 3 swapchain images for Mailbox. Only bump D3D12 to 3 buffers
            // if it will fall back to Mailbox instead of Immediate.
            if (!hasFramesInFlightOverride && preferredDriver == "direct3d12" && !supportsImmediatePresent && supportsMailboxPresent)
                allowedFramesInFlight = 3;

            if (allowedFramesInFlight != 2 && SdlGpuNative.SDL_SetGPUAllowedFramesInFlight(Device, allowedFramesInFlight) == 0)
                throw new InvalidOperationException($"SDL_SetGPUAllowedFramesInFlight failed: {SDL_GetError()}");

            // Claiming the window already selects SDR with vertical sync.
            swapchainFormat = SdlGpuNative.SDL_GetGPUSwapchainTextureFormat(Device, sdlWindow);
            if (swapchainFormat == SDL_GPUTextureFormat.Invalid)
                throw new InvalidOperationException($"SDL_GetGPUSwapchainTextureFormat failed: {SDL_GetError()}");

            MaxTextureSize = 16384;
            pipelineCache = new SdlGpuPipelineCache(Device);

            allocateUnmanagedArenas();
            allocateVertexChunk(default_vertex_chunk_bytes);
            createStaticResources();

            Logger.Log($@"SDL_GPU Initialized
                          SDL_GPU Driver:          {preferredDriver}
                          Shader Format:           {ActiveShaderFormat}
                          Swapchain Format:        {swapchainFormat}
                          Depth/Stencil Format:    {backbufferDepthFormat}
                          Present Immediate:       {supportsImmediatePresent}
                          Present Mailbox:         {supportsMailboxPresent}
                          Allowed Frames InFlight: {allowedFramesInFlight}
                          Debug Mode:              {debugMode}");
        }

        private static IntPtr requireHandle(IntPtr handle, string operation)
            => handle != IntPtr.Zero ? handle : throw new InvalidOperationException($"{operation} failed: {SDL_GetError()}");

        private byte* mapTransferBuffer(IntPtr buffer, byte cycle)
            => (byte*)requireHandle((IntPtr)SdlGpuNative.SDL_MapGPUTransferBuffer(Device, buffer, cycle), nameof(SdlGpuNative.SDL_MapGPUTransferBuffer));

        private IntPtr acquireCommandBuffer()
            => requireHandle(SdlGpuNative.SDL_AcquireGPUCommandBuffer(Device), nameof(SdlGpuNative.SDL_AcquireGPUCommandBuffer));

        private static void submit(IntPtr cmd)
        {
            if (SdlGpuNative.SDL_SubmitGPUCommandBuffer(cmd) == 0)
                throw new InvalidOperationException($"SDL_SubmitGPUCommandBuffer failed: {SDL_GetError()}");
        }

        private static IntPtr submitAndAcquireFence(IntPtr cmd)
            => requireHandle(SdlGpuNative.SDL_SubmitGPUCommandBufferAndAcquireFence(cmd), nameof(SdlGpuNative.SDL_SubmitGPUCommandBufferAndAcquireFence));

        private void reclaimCompletedFences()
        {
            while (inFlightCount > 0)
            {
                IntPtr oldest = inFlightFences[inFlightHead];
                if (oldest != IntPtr.Zero && SdlGpuNative.SDL_QueryGPUFence(Device, oldest) == 0)
                    break;

                if (oldest != IntPtr.Zero)
                {
                    SdlGpuNative.SDL_ReleaseGPUFence(Device, oldest);
                    inFlightFences[inFlightHead] = IntPtr.Zero;
                }

                inFlightHead = (inFlightHead + 1) % max_frames_in_flight;
                inFlightCount--;
            }
        }

        private void trackInFlightFence(IntPtr fence)
        {
            int tail = (inFlightHead + inFlightCount) % max_frames_in_flight;
            inFlightFences[tail] = fence;
            inFlightCount++;
        }

        private void trimIdleTexUploadChunks()
        {
            for (int i = texUploadChunkCount - 1; i >= 0; i--)
            {
                if (texUploadChunks[i].UsedBytes > 0)
                {
                    texUploadChunks[i].IdleFrames = 0;
                    continue;
                }

                texUploadChunks[i].IdleFrames++;

                if (texUploadChunks[i].IdleFrames < tex_upload_chunk_idle_frames)
                    continue;

                if (i == 0 && texUploadChunks[i].Capacity <= default_tex_upload_chunk_bytes)
                    continue;

                SdlGpuNative.SDL_ReleaseGPUTransferBuffer(Device, texUploadChunks[i].TransferBuffer);
                int last = --texUploadChunkCount;
                if (i < last)
                    texUploadChunks[i] = texUploadChunks[last];
                texUploadChunks[last] = default;
            }
        }

        internal IntPtr CreateTextureHandle(SDL_GPUTextureCreateInfo info)
        {
            var texture = requireHandle(SdlGpuNative.SDL_CreateGPUTexture(Device, &info), nameof(SdlGpuNative.SDL_CreateGPUTexture));
            textures.Add(texture);
            return texture;
        }

        internal void ReleaseTexture(IntPtr texture)
        {
            if (Device != IntPtr.Zero && textures.Remove(texture))
                SdlGpuNative.SDL_ReleaseGPUTexture(Device, texture);
        }

        internal void ScheduleTextureRelease(IntPtr texture)
            => ScheduleDisposal(static item => item.Renderer.ReleaseTexture(item.Texture), (Renderer: this, Texture: texture));

        internal IntPtr CreateShaderHandle(SDL_GPUShaderCreateInfo* info, string name)
        {
            var shader = requireHandle(SdlGpuNative.SDL_CreateGPUShader(Device, info), $"SDL_CreateGPUShader ({info->Format}) for '{name}'");
            shaders.Add(shader);
            return shader;
        }

        internal void ReleaseShader(IntPtr shader)
        {
            lock (shaderLock)
            {
                if (shaders.Remove(shader))
                    SdlGpuNative.SDL_ReleaseGPUShader(Device, shader);
            }
        }

        private static SDL_GPUShaderFormat selectActiveShaderFormat(SDL_GPUShaderFormat supported)
        {
            if ((supported & SDL_GPUShaderFormat.Spirv) != 0)
                return SDL_GPUShaderFormat.Spirv;
            if ((supported & SDL_GPUShaderFormat.Dxil) != 0)
                return SDL_GPUShaderFormat.Dxil;
            if ((supported & SDL_GPUShaderFormat.Dxbc) != 0)
                return SDL_GPUShaderFormat.Dxbc;
            if ((supported & SDL_GPUShaderFormat.Msl) != 0)
                return SDL_GPUShaderFormat.Msl;

            throw new NotSupportedException($"SDL_GPU device reported no supported shader formats ({supported}).");
        }

        private static void configureMacOSMoltenVKHint()
        {
            if (!string.IsNullOrEmpty(SDL_GetHint(SDL_HINT_VULKAN_LIBRARY)))
                return;

            const string library = "libMoltenVK.dylib";
            string baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, library),
                Path.GetFullPath(Path.Combine(baseDir, "..", "Frameworks", library)),
                Path.Combine(baseDir, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", library),
            };

            foreach (string path in candidates)
            {
                if (File.Exists(path))
                {
                    SDL_SetHint(SDL_HINT_VULKAN_LIBRARY, path).LogErrorIfFailed();
                    Logger.Log($"Using bundled MoltenVK library: {path}");
                    return;
                }
            }
        }

        public bool SupportsMipmapGeneration(SDL_GPUTextureFormat format)
        {
            if (mipmapFormatSupport.TryGetValue(format, out bool supported))
                return supported;

            const SDL_GPUTextureUsageFlags required = SDL_GPUTextureUsageFlags.Sampler | SDL_GPUTextureUsageFlags.ColorTarget;
            supported = Device != IntPtr.Zero
                        && SdlGpuNative.SDL_GPUTextureSupportsFormat(Device, format, SDL_GPUTextureType.Texture2D, required) != 0;
            mipmapFormatSupport[format] = supported;
            return supported;
        }

        internal SDL_GPUTextureFormat ChooseDepthFormat(RenderBufferFormat format)
        {
            var preferred = format switch
            {
                RenderBufferFormat.D16 => SDL_GPUTextureFormat.D16Unorm,
                RenderBufferFormat.D32 => SDL_GPUTextureFormat.D32Float,
                RenderBufferFormat.D24S8 => SDL_GPUTextureFormat.D24UnormS8Uint,
                RenderBufferFormat.D32S8 => SDL_GPUTextureFormat.D32FloatS8Uint,
                _ => throw new ArgumentOutOfRangeException(nameof(format)),
            };

            if (supported(preferred))
                return preferred;

            var fallback = format switch
            {
                RenderBufferFormat.D16 => SDL_GPUTextureFormat.D32Float,
                RenderBufferFormat.D32 => SDL_GPUTextureFormat.D16Unorm,
                RenderBufferFormat.D24S8 => SDL_GPUTextureFormat.D32FloatS8Uint,
                _ => SDL_GPUTextureFormat.D24UnormS8Uint,
            };

            if (supported(fallback))
                return fallback;

            throw new NotSupportedException($"The device does not support {preferred} or {fallback}.");

            bool supported(SDL_GPUTextureFormat candidate)
                => SdlGpuNative.SDL_GPUTextureSupportsFormat(Device, candidate, SDL_GPUTextureType.Texture2D, SDL_GPUTextureUsageFlags.DepthStencilTarget) != 0;
        }

        private void applySwapchainParameters()
        {
            swapchainParamsDirty = false;

            if (!verticalSync)
            {
                // On Windows, prefer Immediate over Mailbox: SDL3's D3D12 Mailbox uses Present(0, 0)
                // without DXGI_PRESENT_ALLOW_TEARING, which caps DXGI flip-discard to (BufferCount - 1) * refreshRate
                // and prevents FreeSync/VRR in borderless fullscreen. Keep Mailbox preferred on Linux so
                // Wayland stays tear-free.
                if (OperatingSystem.IsWindows())
                {
                    if (supportsImmediatePresent && trySet(SDL_GPUPresentMode.Immediate))
                        return;

                    if (supportsMailboxPresent && trySet(SDL_GPUPresentMode.Mailbox))
                        return;
                }
                else
                {
                    if (supportsMailboxPresent && trySet(SDL_GPUPresentMode.Mailbox))
                        return;

                    if (supportsImmediatePresent && trySet(SDL_GPUPresentMode.Immediate))
                        return;
                }
            }

            if (!trySet(SDL_GPUPresentMode.Vsync))
                throw new InvalidOperationException($"SDL_SetGPUSwapchainParameters failed: {SDL_GetError()}");

            bool trySet(SDL_GPUPresentMode mode)
                => SdlGpuNative.SDL_SetGPUSwapchainParameters(Device, sdlWindow, SDL_GPUSwapchainComposition.Sdr, mode) != 0;
        }

        private void allocateUnmanagedArenas()
        {
            uniformArenaCapacity = initial_uniform_arena_bytes;
            uniformArena = (byte*)NativeMemory.Alloc((nuint)uniformArenaCapacity);

            uniformPushCapacity = 4096;
            uniformPushes = (UniformPushRec*)NativeMemory.Alloc((nuint)(uniformPushCapacity * sizeof(UniformPushRec)));

            extraSamplerCapacity = 256;
            extraSamplers = (SDL_GPUTextureSamplerBinding*)NativeMemory.Alloc((nuint)(extraSamplerCapacity * sizeof(SDL_GPUTextureSamplerBinding)));

            viewportCapacity = 64;
            viewports = (SDL_GPUViewport*)NativeMemory.Alloc((nuint)(viewportCapacity * sizeof(SDL_GPUViewport)));

            passCapacity = 64;
            passes = (RenderPassRec*)NativeMemory.Alloc((nuint)(passCapacity * sizeof(RenderPassRec)));

            drawCmdCapacity = 4096;
            drawCmds = (DrawCmdRec*)NativeMemory.Alloc((nuint)(drawCmdCapacity * sizeof(DrawCmdRec)));
        }

        private int allocateVertexChunk(int capacity)
        {
            if (vertexChunkCount == vertexChunks.Length)
                Array.Resize(ref vertexChunks, vertexChunks.Length * 2);

            var tbInfo = new SDL_GPUTransferBufferCreateInfo
            {
                Usage = SDL_GPUTransferBufferUsage.Upload,
                Size = (uint)capacity,
                Props = 0,
            };

            IntPtr tb = SdlGpuNative.SDL_CreateGPUTransferBuffer(Device, &tbInfo);
            if (tb == IntPtr.Zero)
                throw new InvalidOperationException($"SDL_CreateGPUTransferBuffer(vertex, {capacity}) failed: {SDL_GetError()}");

            var bufInfo = new SDL_GPUBufferCreateInfo
            {
                Usage = SDL_GPUBufferUsageFlags.Vertex,
                Size = (uint)capacity,
                Props = 0,
            };

            IntPtr gpuBuf = SdlGpuNative.SDL_CreateGPUBuffer(Device, &bufInfo);
            if (gpuBuf == IntPtr.Zero)
            {
                string? error = SDL_GetError();
                SdlGpuNative.SDL_ReleaseGPUTransferBuffer(Device, tb);
                throw new InvalidOperationException($"SDL_CreateGPUBuffer(vertex, {capacity}) failed: {error}");
            }

            int idx = vertexChunkCount++;
            vertexChunks[idx] = new VertexChunk
            {
                TransferBuffer = tb,
                GpuBuffer = gpuBuf,
                Capacity = capacity,
                UsedBytes = 0,
                MappedPtr = null,
            };
            return idx;
        }

        private int allocateTexUploadChunk(int capacity)
        {
            if (texUploadChunkCount == texUploadChunks.Length)
                Array.Resize(ref texUploadChunks, texUploadChunks.Length * 2);

            var tbInfo = new SDL_GPUTransferBufferCreateInfo
            {
                Usage = SDL_GPUTransferBufferUsage.Upload,
                Size = (uint)capacity,
                Props = 0,
            };

            IntPtr tb = SdlGpuNative.SDL_CreateGPUTransferBuffer(Device, &tbInfo);
            if (tb == IntPtr.Zero)
                throw new InvalidOperationException($"SDL_CreateGPUTransferBuffer(texture, {capacity}) failed: {SDL_GetError()}");

            int idx = texUploadChunkCount++;
            texUploadChunks[idx] = new TexUploadChunk
            {
                TransferBuffer = tb,
                Capacity = capacity,
                UsedBytes = 0,
                MappedPtr = null,
            };
            return idx;
        }

        private void createStaticResources()
        {
            const uint indexBytes = IRenderer.MAX_QUADS * IRenderer.INDICES_PER_QUAD * sizeof(ushort);
            var bufInfo = new SDL_GPUBufferCreateInfo { Usage = SDL_GPUBufferUsageFlags.Index, Size = indexBytes };
            quadIndexBuffer = requireHandle(SdlGpuNative.SDL_CreateGPUBuffer(Device, &bufInfo), nameof(SdlGpuNative.SDL_CreateGPUBuffer));

            dummyTexture = CreateTextureHandle(new SDL_GPUTextureCreateInfo
            {
                Type = SDL_GPUTextureType.Texture2D,
                Format = SDL_GPUTextureFormat.R8G8B8A8Unorm,
                Usage = SDL_GPUTextureUsageFlags.Sampler,
                Width = 1,
                Height = 1,
                LayerCountOrDepth = 1,
                NumLevels = 1,
            });
            dummySampler = GetCachedSampler(TextureFilteringMode.Nearest, 0, 0);

            const uint pixelOffset = (indexBytes + 511) & ~511u;
            var tbInfo = new SDL_GPUTransferBufferCreateInfo { Usage = SDL_GPUTransferBufferUsage.Upload, Size = pixelOffset + 4 };
            IntPtr tb = requireHandle(SdlGpuNative.SDL_CreateGPUTransferBuffer(Device, &tbInfo), nameof(SdlGpuNative.SDL_CreateGPUTransferBuffer));

            try
            {
                byte* data = mapTransferBuffer(tb, 0);
                ushort* indices = (ushort*)data;
                for (int q = 0, i = 0, v = 0; q < IRenderer.MAX_QUADS; q++, i += 6, v += 4)
                {
                    indices[i] = (ushort)v;
                    indices[i + 1] = (ushort)(v + 1);
                    indices[i + 2] = (ushort)(v + 3);
                    indices[i + 3] = (ushort)(v + 2);
                    indices[i + 4] = (ushort)(v + 3);
                    indices[i + 5] = (ushort)(v + 1);
                }

                *(uint*)(data + pixelOffset) = 0xFFFFFFFFu;
                SdlGpuNative.SDL_UnmapGPUTransferBuffer(Device, tb);

                IntPtr cmd = acquireCommandBuffer();
                IntPtr copy = SdlGpuNative.SDL_BeginGPUCopyPass(cmd);
                var src = new SDL_GPUTransferBufferLocation { TransferBuffer = tb };
                var dst = new SDL_GPUBufferRegion { Buffer = quadIndexBuffer, Size = indexBytes };
                SdlGpuNative.SDL_UploadToGPUBuffer(copy, &src, &dst, 0);
                var pixel = new SDL_GPUTextureTransferInfo { TransferBuffer = tb, Offset = pixelOffset };
                var region = new SDL_GPUTextureRegion { Texture = dummyTexture, W = 1, H = 1, D = 1 };
                SdlGpuNative.SDL_UploadToGPUTexture(copy, &pixel, &region, 0);
                SdlGpuNative.SDL_EndGPUCopyPass(copy);
                submit(cmd);
            }
            finally
            {
                SdlGpuNative.SDL_ReleaseGPUTransferBuffer(Device, tb);
            }
        }

        public IntPtr GetCachedSampler(TextureFilteringMode mode, int minLod, int maxLod)
        {
            var key = (mode, minLod, maxLod);
            if (samplerCache.TryGetValue(key, out IntPtr existing))
                return existing;

            var filter = mode == TextureFilteringMode.Nearest ? SDL_GPUFilter.Nearest : SDL_GPUFilter.Linear;
            var mipMode = mode == TextureFilteringMode.Nearest ? SDL_GPUSamplerMipmapMode.Nearest : SDL_GPUSamplerMipmapMode.Linear;

            var info = new SDL_GPUSamplerCreateInfo
            {
                MinFilter = filter,
                MagFilter = filter,
                MipmapMode = mipMode,
                AddressModeU = SDL_GPUSamplerAddressMode.ClampToEdge,
                AddressModeV = SDL_GPUSamplerAddressMode.ClampToEdge,
                AddressModeW = SDL_GPUSamplerAddressMode.ClampToEdge,
                MipLodBias = 0,
                MaxAnisotropy = 0,
                CompareOp = SDL_GPUCompareOp.Always,
                MinLod = minLod,
                MaxLod = maxLod,
                EnableAnisotropy = 0,
                EnableCompare = 0,
                Props = 0,
            };

            IntPtr sampler = SdlGpuNative.SDL_CreateGPUSampler(Device, &info);
            if (sampler == IntPtr.Zero)
                throw new InvalidOperationException($"SDL_CreateGPUSampler failed: {SDL_GetError()}");

            samplerCache[key] = sampler;
            return sampler;
        }

        protected internal override void BeginFrame(Vector2 windowSize)
        {
            // Flush any uploads left over from an aborted frame before resetting transfer buffers.
            if (Device != IntPtr.Zero && (pendingTexUploadCount > 0 || pendingMipmapCount > 0))
            {
                unmapTransferBuffers();
                submitTextureUploadsAndMipmaps();
            }

            frameWidth = Math.Max(1, (int)windowSize.X);
            frameHeight = Math.Max(1, (int)windowSize.Y);

            uniformArenaOffset = 0;
            uniformPushCount = 0;
            extraSamplerCount = 0;
            viewportCount = 0;
            passCount = 0;
            drawCmdCount = 0;
            pendingTexUploadCount = 0;
            pendingMipmapCount = 0;
            for (int i = 0; i < MAX_UNIFORM_SLOTS; i++)
            {
                lastRecordedVertUbo[i] = (-1, 0);
                lastRecordedFragUbo[i] = (-1, 0);
            }

            boundTex0 = IntPtr.Zero;
            boundSamp0 = IntPtr.Zero;
            Array.Clear(boundTextures);
            Array.Clear(boundSamplers);
            globalUniformBuffer = null;
            Array.Clear(boundUniforms);

            currentShader = null;
            currentFrameBuffer = null;
            currentBlend = BlendingParameters.None;
            currentBlendMask = BlendingMask.All;
            currentDepth = DepthInfo.Default;
            currentStencil = StencilInfo.Default;
            currentScissorEnabled = true;
            pipelineStateDirty = true;
            viewportDirty = true;
            scissorCacheDirty = true;

            for (int i = 0; i < vertexChunkCount; i++)
            {
                vertexChunks[i].UsedBytes = 0;
                vertexChunks[i].MappedPtr = null;
            }

            activeVertexChunk = 0;
            vertexChunks[0].MappedPtr = mapTransferBuffer(vertexChunks[0].TransferBuffer, 1);
            activeVertexPtr = vertexChunks[0].MappedPtr;
            activeVertexOffset = 0;

            for (int i = 0; i < texUploadChunkCount; i++)
            {
                texUploadChunks[i].UsedBytes = 0;
                texUploadChunks[i].MappedPtr = null;
            }
            activeTexUploadChunk = 0;

            base.BeginFrame(new Vector2(frameWidth, frameHeight));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public byte* BeginVertexSlice(int stride, int maxVertices, out int chunkIndex, out int startByteOffset)
        {
            int offset = activeVertexOffset;
            int rem = offset % stride;
            if (rem != 0)
                offset = checked(offset + stride - rem);

            int neededBytes = checked(stride * maxVertices);

            if (neededBytes > vertexChunks[activeVertexChunk].Capacity - offset)
            {
                advanceVertexChunk(neededBytes);
                offset = 0;
            }

            activeVertexOffset = offset;
            chunkIndex = activeVertexChunk;
            startByteOffset = offset;
            return activeVertexPtr + offset;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CommitVertexBytes(int bytes)
        {
            activeVertexOffset += bytes;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void advanceVertexChunk(int neededBytes)
        {
            vertexChunks[activeVertexChunk].UsedBytes = activeVertexOffset;

            int nextIdx = activeVertexChunk + 1;
            while (nextIdx < vertexChunkCount && vertexChunks[nextIdx].Capacity < neededBytes)
                nextIdx++;

            if (nextIdx == vertexChunkCount)
                nextIdx = allocateVertexChunk(Math.Max(default_vertex_chunk_bytes, checked(neededBytes + 256)));

            activeVertexChunk = nextIdx;
            vertexChunks[nextIdx].UsedBytes = 0;
            vertexChunks[nextIdx].MappedPtr = mapTransferBuffer(vertexChunks[nextIdx].TransferBuffer, 1);
            activeVertexPtr = vertexChunks[nextIdx].MappedPtr;
            activeVertexOffset = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetPendingDrawVertexInfo(int vertexLayoutId, int chunkIndex, bool isQuad)
        {
            pendingVertexLayoutId = vertexLayoutId;
            pendingVertexChunkIndex = chunkIndex;
            pendingDrawIsQuad = isQuad;
        }

        public void QueueTextureUpload<TPixel>(IntPtr texture, int mipLevel, int x, int y, int width, int height, ReadOnlySpan<TPixel> data)
            where TPixel : unmanaged
        {
            int pixelSize = Unsafe.SizeOf<TPixel>();
            if (width <= 0 || height <= 0)
                return;

            if (data.Length < width * height)
                throw new ArgumentException("Texture upload has fewer pixels than its destination region.", nameof(data));

            int tightRowBytes = checked(width * pixelSize);
            int alignedRowBytes = tex_upload_row_pitch_alignment % pixelSize == 0
                ? (tightRowBytes + tex_upload_row_pitch_alignment - 1) & ~(tex_upload_row_pitch_alignment - 1)
                : tightRowBytes;
            int pixelsPerRow = alignedRowBytes / pixelSize;
            int totalBytes = checked(alignedRowBytes * height);

            byte* dst = reserveTexUploadSpace(totalBytes, out int chunkIdx, out uint offset);
            fixed (TPixel* srcPtr = data)
            {
                byte* src = (byte*)srcPtr;
                if (alignedRowBytes == tightRowBytes)
                {
                    Buffer.MemoryCopy(src, dst, totalBytes, totalBytes);
                }
                else
                {
                    for (int row = 0; row < height; row++)
                        Buffer.MemoryCopy(src + (long)row * tightRowBytes, dst + (long)row * alignedRowBytes, tightRowBytes, tightRowBytes);
                }
            }

            appendTexUpload(texture, chunkIdx, offset, (uint)pixelsPerRow, (uint)mipLevel, (uint)x, (uint)y, (uint)width, (uint)height);
        }

        public void QueueTextureUploadRaw(IntPtr texture, int mipLevel, int x, int y, int width, int height, int bytesPerPixel, IntPtr srcData, int srcRowStride)
        {
            if (width <= 0 || height <= 0 || bytesPerPixel <= 0 || srcData == IntPtr.Zero)
                return;

            int tightRowBytes = checked(width * bytesPerPixel);
            int alignedRowBytes = tex_upload_row_pitch_alignment % bytesPerPixel == 0
                ? (tightRowBytes + tex_upload_row_pitch_alignment - 1) & ~(tex_upload_row_pitch_alignment - 1)
                : tightRowBytes;
            int pixelsPerRow = alignedRowBytes / bytesPerPixel;
            int totalBytes = checked(alignedRowBytes * height);

            byte* dst = reserveTexUploadSpace(totalBytes, out int chunkIdx, out uint offset);
            byte* src = (byte*)srcData;

            if (srcRowStride == alignedRowBytes && alignedRowBytes == tightRowBytes)
            {
                Buffer.MemoryCopy(src, dst, totalBytes, totalBytes);
            }
            else
            {
                for (int row = 0; row < height; row++)
                    Buffer.MemoryCopy(src + (long)row * srcRowStride, dst + (long)row * alignedRowBytes, tightRowBytes, tightRowBytes);
            }

            appendTexUpload(texture, chunkIdx, offset, (uint)pixelsPerRow, (uint)mipLevel, (uint)x, (uint)y, (uint)width, (uint)height);
        }

        private byte* reserveTexUploadSpace(int bytes, out int chunkIdx, out uint offset)
        {
            if (texUploadChunkCount == 0)
                allocateTexUploadChunk(Math.Max(default_tex_upload_chunk_bytes, bytes + tex_upload_offset_alignment));

            int idx = activeTexUploadChunk;
            if (texUploadChunks[idx].MappedPtr == null)
                texUploadChunks[idx].MappedPtr = mapTransferBuffer(texUploadChunks[idx].TransferBuffer, 1);

            int aligned = (texUploadChunks[idx].UsedBytes + tex_upload_offset_alignment - 1) & ~(tex_upload_offset_alignment - 1);
            if (aligned + bytes > texUploadChunks[idx].Capacity)
            {
                idx++;
                while (idx < texUploadChunkCount && texUploadChunks[idx].Capacity < bytes)
                    idx++;

                if (idx == texUploadChunkCount)
                    idx = allocateTexUploadChunk(Math.Max(default_tex_upload_chunk_bytes, bytes + tex_upload_offset_alignment));

                activeTexUploadChunk = idx;
                texUploadChunks[idx].UsedBytes = 0;
                texUploadChunks[idx].MappedPtr = mapTransferBuffer(texUploadChunks[idx].TransferBuffer, 1);
                aligned = 0;
            }

            texUploadChunks[idx].UsedBytes = aligned + bytes;
            chunkIdx = idx;
            offset = (uint)aligned;
            return texUploadChunks[idx].MappedPtr + aligned;
        }

        private void appendTexUpload(IntPtr texture, int chunkIdx, uint offset, uint pixelsPerRow, uint mip, uint x, uint y, uint w, uint h)
        {
            if (pendingTexUploadCount == pendingTexUploads.Length)
                Array.Resize(ref pendingTexUploads, pendingTexUploads.Length * 2);

            pendingTexUploads[pendingTexUploadCount++] = new PendingTexUpload
            {
                Texture = texture,
                ChunkIndex = chunkIdx,
                Offset = offset,
                PixelsPerRow = pixelsPerRow,
                MipLevel = mip,
                X = x,
                Y = y,
                W = w,
                H = h,
            };
        }

        public void CancelMipmapGeneration(IntPtr texture)
        {
            int index = Array.IndexOf(pendingMipmaps, texture, 0, pendingMipmapCount);
            if (index >= 0)
                pendingMipmaps[index] = pendingMipmaps[--pendingMipmapCount];
        }

        public void QueueMipmapGeneration(IntPtr texture)
        {
            for (int i = 0; i < pendingMipmapCount; i++)
            {
                if (pendingMipmaps[i] == texture)
                    return;
            }

            if (pendingMipmapCount == pendingMipmaps.Length)
                Array.Resize(ref pendingMipmaps, pendingMipmaps.Length * 2);

            pendingMipmaps[pendingMipmapCount++] = texture;
        }

        private void resetPassShadowState()
        {
            passShadowPipeline = IntPtr.Zero;
            passShadowVertexBuf = IntPtr.Zero;
            passShadowIndexBound = false;
            passShadowVpSet = false;
            passShadowScSet = false;
            passShadowStencilRef = -1;
            passShadowSampCount = -1;
            passShadowTex0 = IntPtr.Zero; passShadowSamp0 = IntPtr.Zero;
            passShadowTex1 = IntPtr.Zero; passShadowSamp1 = IntPtr.Zero;
            passShadowTex2 = IntPtr.Zero; passShadowSamp2 = IntPtr.Zero;
            passShadowTex3 = IntPtr.Zero; passShadowSamp3 = IntPtr.Zero;
        }

        private void beginNewPass(SdlGpuFrameBuffer? fb)
        {
            // Reuse empty no-op trailing pass to avoid useless pass records.
            int idx;
            if (passCount > 0 && passes[passCount - 1].DrawCount == 0 && passes[passCount - 1].ClearColor == 0 && passes[passCount - 1].ClearDepthStencil == 0)
            {
                idx = passCount - 1;
            }
            else
            {
                if (passCount == passCapacity)
                {
                    passCapacity *= 2;
                    passes = (RenderPassRec*)NativeMemory.Realloc(passes, (nuint)(passCapacity * sizeof(RenderPassRec)));
                }
                idx = passCount++;
            }

            ref RenderPassRec p = ref passes[idx];
            if (fb == null)
            {
                p = new RenderPassRec
                {
                    ColorTexture = IntPtr.Zero,
                    DepthTexture = IntPtr.Zero,
                    TargetWidth = frameWidth,
                    TargetHeight = frameHeight,
                    ColorFormat = swapchainFormat,
                    DepthFormat = backbufferDepthFormat,
                    IsBackbuffer = 1,
                    HasDepth = 1,
                    ClearColor = 0,
                    ClearDepthStencil = 0,
                    NeedsDepthStore = 0,
                    FirstDrawIndex = drawCmdCount,
                    DrawCount = 0,
                };
            }
            else
            {
                p = new RenderPassRec
                {
                    ColorTexture = fb.ColorTextureHandle,
                    DepthTexture = fb.DepthTextureHandle,
                    TargetWidth = fb.PixelWidth,
                    TargetHeight = fb.PixelHeight,
                    ColorFormat = fb.ColorFormat,
                    DepthFormat = fb.DepthFormat,
                    IsBackbuffer = 0,
                    HasDepth = fb.HasDepthStencil ? (byte)1 : (byte)0,
                    ClearColor = 0,
                    ClearDepthStencil = 0,
                    NeedsDepthStore = 0,
                    FirstDrawIndex = drawCmdCount,
                    DrawCount = 0,
                };
            }

            resetPassShadowState();
            pipelineStateDirty = true;
            viewportDirty = true;
            scissorCacheDirty = true;
        }

        protected override void SetFrameBufferImplementation(IFrameBuffer? frameBuffer)
        {
            currentFrameBuffer = (SdlGpuFrameBuffer?)frameBuffer;
            beginNewPass(currentFrameBuffer);
        }

        protected override void DeleteFrameBufferImplementation(IFrameBuffer frameBuffer)
        {
            ((SdlGpuFrameBuffer)frameBuffer).DeleteResources();
        }

        protected override void ClearImplementation(ClearInfo clearInfo)
        {
            if (passCount == 0)
                beginNewPass(currentFrameBuffer);

            ref RenderPassRec cur = ref passes[passCount - 1];

            if (cur.DrawCount > 0)
            {
                beginNewPass(currentFrameBuffer);
                cur = ref passes[passCount - 1];
            }

            cur.ClearColor = 1;
            cur.ClearDepthStencil = cur.HasDepth;
            cur.ClearColorValue = new SDL_FColor
            {
                r = clearInfo.Colour.R,
                g = clearInfo.Colour.G,
                b = clearInfo.Colour.B,
                a = clearInfo.Colour.A,
            };
            cur.ClearDepthValue = (float)clearInfo.Depth;
            cur.ClearStencilValue = (byte)clearInfo.Stencil;
        }

        protected override void SetShaderImplementation(IShader shader)
        {
            currentShader = (SdlGpuShader)shader;
            pipelineStateDirty = true;
        }

        protected override void SetBlendImplementation(BlendingParameters blendingParameters)
        {
            currentBlend = blendingParameters;
            pipelineStateDirty = true;
        }

        protected override void SetBlendMaskImplementation(BlendingMask blendingMask)
        {
            currentBlendMask = blendingMask;
            pipelineStateDirty = true;
        }

        protected override void SetViewportImplementation(RectangleI viewport)
        {
            currentViewport = viewport;
            viewportDirty = true;
        }

        protected override void SetScissorImplementation(RectangleI scissor)
        {
            currentScissor = scissor;
            scissorCacheDirty = true;
        }

        protected override void SetScissorStateImplementation(bool enabled)
        {
            currentScissorEnabled = enabled;
            scissorCacheDirty = true;
        }

        protected override void SetDepthInfoImplementation(DepthInfo depthInfo)
        {
            currentDepth = depthInfo;
            pipelineStateDirty = true;
        }

        protected override void SetStencilInfoImplementation(StencilInfo stencilInfo)
        {
            currentStencil = stencilInfo;
            pipelineStateDirty = true;
        }

        protected override void SetUniformImplementation<T>(IUniformWithValue<T> uniform) { }

        protected override bool SetTextureImplementation(INativeTexture? texture, int unit)
        {
            if (unit == 0)
            {
                if (texture is SdlGpuTexture gpuTex0)
                {
                    int planes = gpuTex0.PlaneCount;
                    if (planes == 1)
                    {
                        boundTex0 = gpuTex0.NativeHandle;
                        boundSamp0 = gpuTex0.NativeSampler;
                        return true;
                    }

                    for (int p = 0; p < planes && p < MAX_TEXTURE_UNITS; p++)
                    {
                        gpuTex0.GetPlaneBinding(p, out IntPtr h, out IntPtr s);
                        boundTextures[p] = h;
                        boundSamplers[p] = s;
                    }
                    boundTex0 = boundTextures[0];
                    boundSamp0 = boundSamplers[0];
                    return true;
                }

                boundTex0 = IntPtr.Zero;
                boundSamp0 = IntPtr.Zero;
                return true;
            }

            if ((uint)unit >= MAX_TEXTURE_UNITS)
                return false;

            if (texture is SdlGpuTexture gpuTex)
            {
                int planes = gpuTex.PlaneCount;
                if (planes == 1)
                {
                    boundTextures[unit] = gpuTex.NativeHandle;
                    boundSamplers[unit] = gpuTex.NativeSampler;
                }
                else
                {
                    for (int p = 0; p < planes && unit + p < MAX_TEXTURE_UNITS; p++)
                    {
                        gpuTex.GetPlaneBinding(p, out IntPtr h, out IntPtr s);
                        boundTextures[unit + p] = h;
                        boundSamplers[unit + p] = s;
                    }
                }
                return true;
            }

            boundTextures[unit] = IntPtr.Zero;
            boundSamplers[unit] = IntPtr.Zero;
            return true;
        }

        protected override void SetUniformBufferImplementation(string blockName, IUniformBuffer buffer)
        {
            var gpuBuf = (SdlGpuUniformBufferBase)buffer;

            int blockId = SdlGpuUniformBlockRegistry.GetOrAdd(blockName);
            if (blockId == SdlGpuUniformBlockRegistry.GLOBAL_UNIFORMS_ID)
            {
                if (gpuBuf.ByteSize != sizeof(GlobalUniformData))
                    throw new ArgumentException("Invalid global uniform block size.", nameof(buffer));

                globalUniformBuffer = gpuBuf;
                return;
            }

            if (blockId >= boundUniforms.Length)
                Array.Resize(ref boundUniforms, Math.Max(boundUniforms.Length * 2, blockId + 1));

            boundUniforms[blockId] = gpuBuf;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private SdlGpuUniformBufferBase? getUniformBuffer(int blockId)
        {
            if (blockId == SdlGpuUniformBlockRegistry.GLOBAL_UNIFORMS_ID)
                return globalUniformBuffer;

            return (uint)blockId < (uint)boundUniforms.Length ? boundUniforms[blockId] : null;
        }

        public override void DrawVerticesImplementation(PrimitiveTopology topology, int vertexStart, int verticesCount)
        {
            SdlGpuShader? shader = currentShader;
            if (shader == null || verticesCount <= 0)
                return;

            if (passCount == 0)
                beginNewPass(currentFrameBuffer);

            ref RenderPassRec pass = ref passes[passCount - 1];

            int targetW = pass.TargetWidth;
            int targetH = pass.TargetHeight;

            if (scissorCacheDirty || targetW != cachedTargetW || targetH != cachedTargetH)
            {
                cachedTargetW = targetW;
                cachedTargetH = targetH;
                scissorCacheDirty = false;

                if (!currentScissorEnabled)
                {
                    cachedClampedScissor = new SDL_Rect { x = 0, y = 0, w = targetW, h = targetH };
                    cachedScissorCulled = targetW <= 0 || targetH <= 0;
                }
                else
                {
                    int sx = Math.Clamp(currentScissor.X, 0, targetW);
                    int sy = Math.Clamp(currentScissor.Y, 0, targetH);
                    int sx2 = Math.Clamp(currentScissor.Right, 0, targetW);
                    int sy2 = Math.Clamp(currentScissor.Bottom, 0, targetH);
                    int sw = sx2 - sx;
                    int sh = sy2 - sy;
                    cachedScissorCulled = sw <= 0 || sh <= 0;
                    cachedClampedScissor = new SDL_Rect { x = sx, y = sy, w = sw, h = sh };
                }
            }

            if (cachedScissorCulled)
                return;

            SDL_GPUPrimitiveType primType = pendingDrawIsQuad
                ? SDL_GPUPrimitiveType.TriangleList
                : SdlGpuPipelineKey.ToPrimitiveType(topology);

            IntPtr pipeline;
            if (!pipelineStateDirty && pendingVertexLayoutId == lastResolvedVertexLayoutId && primType == lastResolvedPrimType)
            {
                pipeline = resolvedPipeline;
            }
            else
            {
                pipeline = pipelineCache.GetOrCreate(
                    shader,
                    pendingVertexLayoutId,
                    primType,
                    pass.ColorFormat,
                    pass.HasDepth != 0 ? pass.DepthFormat : SDL_GPUTextureFormat.Invalid,
                    in currentBlend,
                    currentBlendMask,
                    in currentDepth,
                    in currentStencil);

                resolvedPipeline = pipeline;
                lastResolvedVertexLayoutId = pendingVertexLayoutId;
                lastResolvedPrimType = primType;
                pipelineStateDirty = false;
            }

            // Snapshot dirty uniforms with zero virtual calls and Head/Tail split for g_GlobalUniforms.
            int firstPush = uniformPushCount;
            uint sharedGlobalOffset = uint.MaxValue;
            uint sharedGlobalSize = 0;
            SdlGpuGlobalSlice sharedGlobalSlice = SdlGpuGlobalSlice.Full;

            var vertUniforms = shader.VertexUniforms;
            for (int i = 0; i < vertUniforms.Length; i++)
            {
                var binding = vertUniforms[i];
                uint slot = binding.Slot;
                SdlGpuUniformBufferBase? buf = getUniformBuffer(binding.BlockId);
                if (buf == null)
                    continue;

                uint ver;
                int srcOffset;
                int srcSize;
                if (binding.GlobalSlice == SdlGpuGlobalSlice.Head)
                {
                    ver = buf.HeadVersion;
                    srcOffset = 0;
                    srcSize = SdlGpuUniformBufferBase.GLOBAL_HEAD_SIZE;
                }
                else if (binding.GlobalSlice == SdlGpuGlobalSlice.Tail)
                {
                    ver = buf.TailVersion;
                    srcOffset = SdlGpuUniformBufferBase.GLOBAL_TAIL_OFFSET;
                    srcSize = SdlGpuUniformBufferBase.GLOBAL_TAIL_SIZE;
                }
                else
                {
                    ver = buf.Version;
                    srcOffset = 0;
                    srcSize = buf.ByteSize;
                }

                // Include the slice in the slot cache key when switching shaders.
                int taggedId = (buf.BufferId << 2) | (int)binding.GlobalSlice;
                ref var prev = ref lastRecordedVertUbo[slot];
                if (prev.BufferId != taggedId || prev.Version != ver)
                {
                    uint arenaOff = snapshotUniformSlice(buf.DataPtr + srcOffset, srcSize);
                    if (binding.BlockId == 0)
                    {
                        sharedGlobalOffset = arenaOff;
                        sharedGlobalSize = (uint)srcSize;
                        sharedGlobalSlice = binding.GlobalSlice;
                    }

                    appendUniformPush(0, (byte)slot, arenaOff, (uint)srcSize);
                    prev = (taggedId, ver);
                }
            }

            var fragUniforms = shader.FragmentUniforms;
            for (int i = 0; i < fragUniforms.Length; i++)
            {
                var binding = fragUniforms[i];
                uint slot = binding.Slot;
                SdlGpuUniformBufferBase? buf = getUniformBuffer(binding.BlockId);
                if (buf == null)
                    continue;

                uint ver;
                int srcOffset;
                int srcSize;
                if (binding.GlobalSlice == SdlGpuGlobalSlice.Tail)
                {
                    ver = buf.TailVersion;
                    srcOffset = SdlGpuUniformBufferBase.GLOBAL_TAIL_OFFSET;
                    srcSize = SdlGpuUniformBufferBase.GLOBAL_TAIL_SIZE;
                }
                else if (binding.GlobalSlice == SdlGpuGlobalSlice.Head)
                {
                    ver = buf.HeadVersion;
                    srcOffset = 0;
                    srcSize = SdlGpuUniformBufferBase.GLOBAL_HEAD_SIZE;
                }
                else
                {
                    ver = buf.Version;
                    srcOffset = 0;
                    srcSize = buf.ByteSize;
                }

                int taggedId = (buf.BufferId << 2) | (int)binding.GlobalSlice;
                ref var prev = ref lastRecordedFragUbo[slot];
                if (prev.BufferId != taggedId || prev.Version != ver)
                {
                    uint arenaOff;
                    uint byteSize = (uint)srcSize;

                    if (binding.BlockId == 0 && sharedGlobalOffset != uint.MaxValue && sharedGlobalSlice == binding.GlobalSlice)
                    {
                        arenaOff = sharedGlobalOffset;
                        byteSize = sharedGlobalSize;
                    }
                    else
                    {
                        arenaOff = snapshotUniformSlice(buf.DataPtr + srcOffset, srcSize);
                    }

                    appendUniformPush(1, (byte)slot, arenaOff, byteSize);
                    prev = (taggedId, ver);
                }
            }

            if (drawCmdCount == drawCmdCapacity)
            {
                drawCmdCapacity *= 2;
                drawCmds = (DrawCmdRec*)NativeMemory.Realloc(drawCmds, (nuint)(drawCmdCapacity * sizeof(DrawCmdRec)));
            }

            ref DrawCmdRec cmd = ref drawCmds[drawCmdCount++];
            DrawDirtyFlags dirty = DrawDirtyFlags.None;

            int pushCount = uniformPushCount - firstPush;
            if (pushCount > 0)
            {
                dirty |= DrawDirtyFlags.Uniforms;
                cmd.FirstUniformPush = firstPush;
                cmd.UniformPushCount = (ushort)pushCount;
            }

            if (pipeline != passShadowPipeline)
            {
                passShadowPipeline = pipeline;
                cmd.Pipeline = pipeline;
                dirty |= DrawDirtyFlags.Pipeline;
            }

            IntPtr vbuf = vertexChunks[pendingVertexChunkIndex].GpuBuffer;
            if (vbuf != passShadowVertexBuf)
            {
                passShadowVertexBuf = vbuf;
                cmd.VertexChunkIndex = checked((ushort)pendingVertexChunkIndex);
                dirty |= DrawDirtyFlags.VertexBuffer;
            }

            if (pendingDrawIsQuad && !passShadowIndexBound)
            {
                passShadowIndexBound = true;
                dirty |= DrawDirtyFlags.IndexBuffer;
            }

            if (viewportDirty)
            {
                viewportDirty = false;
                int vx = Math.Clamp(currentViewport.X, 0, Math.Max(0, targetW - 1));
                int vy = Math.Clamp(currentViewport.Y, 0, Math.Max(0, targetH - 1));
                int vw = Math.Clamp(currentViewport.Width, 1, Math.Max(1, targetW - vx));
                int vh = Math.Clamp(currentViewport.Height, 1, Math.Max(1, targetH - vy));
                if (!passShadowVpSet
                    || vx != passShadowVp.X || vy != passShadowVp.Y
                    || vw != passShadowVp.W || vh != passShadowVp.H)
                {
                    passShadowVp = new SDL_GPUViewport { X = vx, Y = vy, W = vw, H = vh, MinDepth = 0f, MaxDepth = 1f };
                    passShadowVpSet = true;
                    if (viewportCount == viewportCapacity)
                    {
                        viewportCapacity *= 2;
                        viewports = (SDL_GPUViewport*)NativeMemory.Realloc(viewports, (nuint)(viewportCapacity * sizeof(SDL_GPUViewport)));
                    }
                    int vpIdx = viewportCount++;
                    viewports[vpIdx] = passShadowVp;
                    cmd.ViewportIndex = checked((ushort)vpIdx);
                    dirty |= DrawDirtyFlags.Viewport;
                }
            }

            if (!passShadowScSet
                || cachedClampedScissor.x != passShadowSc.x || cachedClampedScissor.y != passShadowSc.y
                || cachedClampedScissor.w != passShadowSc.w || cachedClampedScissor.h != passShadowSc.h)
            {
                passShadowSc = cachedClampedScissor;
                passShadowScSet = true;
                cmd.Scissor = cachedClampedScissor;
                dirty |= DrawDirtyFlags.Scissor;
            }

            byte stencilRef = (byte)currentStencil.TestValue;
            if (stencilRef != passShadowStencilRef)
            {
                passShadowStencilRef = stencilRef;
                cmd.StencilRef = stencilRef;
                dirty |= DrawDirtyFlags.StencilRef;
            }

            cmd.VertexStart = vertexStart;
            cmd.DrawCount = pendingDrawIsQuad ? (verticesCount >> 2) * IRenderer.INDICES_PER_QUAD : verticesCount;
            cmd.IsIndexed = pendingDrawIsQuad ? (byte)1 : (byte)0;

            int sampCount = (int)shader.FragmentSamplerCount;

            if (sampCount == 1)
            {
                IntPtr t0 = boundTex0 != IntPtr.Zero ? boundTex0 : dummyTexture;
                IntPtr s0 = boundSamp0 != IntPtr.Zero ? boundSamp0 : dummySampler;

                if (passShadowSampCount != 1 || t0 != passShadowTex0 || s0 != passShadowSamp0)
                {
                    passShadowSampCount = 1;
                    passShadowTex0 = t0;
                    passShadowSamp0 = s0;
                    cmd.SamplerCount = 1;
                    cmd.Sampler0 = new SDL_GPUTextureSamplerBinding { Texture = t0, Sampler = s0 };
                    dirty |= DrawDirtyFlags.Samplers;
                }
            }
            else if (sampCount > 1)
            {
                IntPtr t0 = boundTex0 != IntPtr.Zero ? boundTex0 : dummyTexture;
                IntPtr s0 = boundSamp0 != IntPtr.Zero ? boundSamp0 : dummySampler;
                IntPtr t1 = boundTextures[1] != IntPtr.Zero ? boundTextures[1] : dummyTexture;
                IntPtr s1 = boundSamplers[1] != IntPtr.Zero ? boundSamplers[1] : dummySampler;
                IntPtr t2 = sampCount > 2 ? (boundTextures[2] != IntPtr.Zero ? boundTextures[2] : dummyTexture) : IntPtr.Zero;
                IntPtr s2 = sampCount > 2 ? (boundSamplers[2] != IntPtr.Zero ? boundSamplers[2] : dummySampler) : IntPtr.Zero;
                IntPtr t3 = sampCount > 3 ? (boundTextures[3] != IntPtr.Zero ? boundTextures[3] : dummyTexture) : IntPtr.Zero;
                IntPtr s3 = sampCount > 3 ? (boundSamplers[3] != IntPtr.Zero ? boundSamplers[3] : dummySampler) : IntPtr.Zero;

                bool sampDirty = passShadowSampCount != sampCount
                                 || t0 != passShadowTex0 || s0 != passShadowSamp0
                                 || t1 != passShadowTex1 || s1 != passShadowSamp1
                                 || (sampCount > 2 && (t2 != passShadowTex2 || s2 != passShadowSamp2))
                                 || (sampCount > 3 && (t3 != passShadowTex3 || s3 != passShadowSamp3));

                if (sampDirty)
                {
                    if (extraSamplerCount + sampCount > extraSamplerCapacity)
                    {
                        extraSamplerCapacity = Math.Max(extraSamplerCapacity * 2, extraSamplerCount + sampCount + 16);
                        extraSamplers = (SDL_GPUTextureSamplerBinding*)NativeMemory.Realloc(extraSamplers, (nuint)(extraSamplerCapacity * sizeof(SDL_GPUTextureSamplerBinding)));
                    }

                    int baseOff = extraSamplerCount;
                    extraSamplers[baseOff + 0] = new SDL_GPUTextureSamplerBinding { Texture = t0, Sampler = s0 };
                    extraSamplers[baseOff + 1] = new SDL_GPUTextureSamplerBinding { Texture = t1, Sampler = s1 };
                    if (sampCount > 2) extraSamplers[baseOff + 2] = new SDL_GPUTextureSamplerBinding { Texture = t2, Sampler = s2 };
                    if (sampCount > 3) extraSamplers[baseOff + 3] = new SDL_GPUTextureSamplerBinding { Texture = t3, Sampler = s3 };
                    extraSamplerCount += sampCount;

                    cmd.SamplerCount = (byte)sampCount;
                    cmd.ExtraSamplerOffset = checked((ushort)baseOff);
                    passShadowSampCount = sampCount;
                    passShadowTex0 = t0; passShadowSamp0 = s0;
                    passShadowTex1 = t1; passShadowSamp1 = s1;
                    passShadowTex2 = t2; passShadowSamp2 = s2;
                    passShadowTex3 = t3; passShadowSamp3 = s3;
                    dirty |= DrawDirtyFlags.Samplers;
                }
            }

            cmd.DirtyFlags = dirty;
            pass.DrawCount++;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private uint snapshotUniformSlice(byte* srcPtr, int size)
        {
            int offset = (uniformArenaOffset + 15) & ~15;

            if (offset + size > uniformArenaCapacity)
                growUniformArena(offset + size);

            Unsafe.CopyBlockUnaligned(uniformArena + offset, srcPtr, (uint)size);
            uniformArenaOffset = offset + size;
            return (uint)offset;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void growUniformArena(int required)
        {
            int newCap = Math.Max(uniformArenaCapacity * 2, required + 4096);
            uniformArena = (byte*)NativeMemory.Realloc(uniformArena, (nuint)newCap);
            uniformArenaCapacity = newCap;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void appendUniformPush(byte isFragment, byte slot, uint arenaOffset, uint byteSize)
        {
            if (uniformPushCount == uniformPushCapacity)
                growUniformPushes();

            uniformPushes[uniformPushCount++] = new UniformPushRec
            {
                IsFragment = isFragment,
                Slot = slot,
                ArenaOffset = arenaOffset,
                ByteSize = byteSize,
            };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void growUniformPushes()
        {
            uniformPushCapacity *= 2;
            uniformPushes = (UniformPushRec*)NativeMemory.Realloc(uniformPushes, (nuint)(uniformPushCapacity * sizeof(UniformPushRec)));
        }

        private void ensureBackbufferDepth(uint w, uint h)
        {
            if (backbufferDepthTexture != IntPtr.Zero && backbufferWidth == w && backbufferHeight == h)
                return;

            var info = new SDL_GPUTextureCreateInfo
            {
                Type = SDL_GPUTextureType.Texture2D,
                Format = backbufferDepthFormat,
                Usage = SDL_GPUTextureUsageFlags.DepthStencilTarget,
                Width = w,
                Height = h,
                LayerCountOrDepth = 1,
                NumLevels = 1,
                SampleCount = SDL_GPUSampleCount.Count1,
                Props = 0,
            };

            IntPtr replacement = CreateTextureHandle(info);
            ReleaseTexture(backbufferDepthTexture);
            backbufferDepthTexture = replacement;
            backbufferWidth = w;
            backbufferHeight = h;
        }

        protected internal override void FinishFrame()
        {
            base.FinishFrame();

            vertexChunks[activeVertexChunk].UsedBytes = activeVertexOffset;
            unmapTransferBuffers();
        }

        private void unmapTransferBuffers()
        {
            for (int i = 0; i < vertexChunkCount; i++)
            {
                if (vertexChunks[i].MappedPtr != null)
                {
                    SdlGpuNative.SDL_UnmapGPUTransferBuffer(Device, vertexChunks[i].TransferBuffer);
                    vertexChunks[i].MappedPtr = null;
                }
            }

            for (int i = 0; i < texUploadChunkCount; i++)
            {
                if (texUploadChunks[i].MappedPtr != null)
                {
                    SdlGpuNative.SDL_UnmapGPUTransferBuffer(Device, texUploadChunks[i].TransferBuffer);
                    texUploadChunks[i].MappedPtr = null;
                }
            }
        }

        protected internal override void SwapBuffers()
        {
            if (TrySwapBuffers())
                return;

            if (Device == IntPtr.Zero || isDisposed)
                return;

            if (inFlightCount >= effectiveFrameLimit)
            {
                int fenceIndex = (inFlightHead + inFlightCount - effectiveFrameLimit) % max_frames_in_flight;
                IntPtr fence = inFlightFences[fenceIndex];
                if (fence != IntPtr.Zero)
                    SdlGpuNative.SDL_WaitForGPUFences(Device, 1, &fence, 1);
            }

            if (!TrySwapBuffers() && (pendingTexUploadCount > 0 || pendingMipmapCount > 0))
                submitTextureUploadsAndMipmaps();
        }

        private bool TrySwapBuffers()
        {
            reclaimCompletedFences();

            if (inFlightCount >= effectiveFrameLimit)
                return false;

            if (swapchainParamsDirty)
            {
                applySwapchainParameters();
                reclaimCompletedFences();
            }

            IntPtr cmd = acquireCommandBuffer();
            IntPtr swapchainTex = IntPtr.Zero;
            uint swapW = 0, swapH = 0;

            if (SdlGpuNative.SDL_AcquireGPUSwapchainTexture(cmd, sdlWindow, &swapchainTex, &swapW, &swapH) == 0)
            {
                Logger.Log($"SDL_AcquireGPUSwapchainTexture failed: {SDL_GetError()}", level: LogLevel.Error);
                SdlGpuNative.SDL_CancelGPUCommandBuffer(cmd);
                if (pendingTexUploadCount > 0 || pendingMipmapCount > 0)
                    submitTextureUploadsAndMipmaps();
                trimIdleTexUploadChunks();
                return true;
            }

            if (swapchainTex == IntPtr.Zero)
            {
                SdlGpuNative.SDL_CancelGPUCommandBuffer(cmd);

                SDL_WindowFlags flags = SDL_GetWindowFlags(sdlWindow);
                int pixelW = 0, pixelH = 0;
                SDL_GetWindowSizeInPixels(sdlWindow, &pixelW, &pixelH);

                if ((flags & (SDL_WindowFlags.SDL_WINDOW_MINIMIZED | SDL_WindowFlags.SDL_WINDOW_HIDDEN)) != 0 || pixelW <= 0 || pixelH <= 0)
                {
                    // Preserve already-dequeued texture uploads and offscreen passes while hidden (including first frame on Windows) or minimized.
                    if (pendingTexUploadCount > 0 || pendingMipmapCount > 0)
                        submitTextureUploadsAndMipmaps();

                    if (hasOffscreenRenderPass())
                    {
                        IntPtr offscreenCmd = acquireCommandBuffer();

                        try
                        {
                            uploadPendingVertices(offscreenCmd);
                            replayRenderPasses(offscreenCmd, IntPtr.Zero, IntPtr.Zero, 0, 0);
                        }
                        finally
                        {
                            trackInFlightFence(submitAndAcquireFence(offscreenCmd));
                        }
                    }

                    trimIdleTexUploadChunks();
                    return true;
                }

                return false;
            }

            try
            {
                if (pendingTexUploadCount > 0 || pendingMipmapCount > 0)
                    submitTextureUploadsAndMipmaps();

                uploadPendingVertices(cmd);

                if (swapW > 0 && swapH > 0)
                {
                    ensureBackbufferDepth(swapW, swapH);
                    replayRenderPasses(cmd, swapchainTex, backbufferDepthTexture, (int)swapW, (int)swapH);
                }
            }
            finally
            {
                // SDL forbids cancelling a command buffer after acquiring its swapchain texture.
                IntPtr fence = submitAndAcquireFence(cmd);
                trackInFlightFence(fence);
            }

            trimIdleTexUploadChunks();
            return true;
        }

        private bool hasOffscreenRenderPass()
        {
            for (int p = 0; p < passCount; p++)
            {
                ref readonly RenderPassRec pass = ref passes[p];
                if (pass.IsBackbuffer == 0 && (pass.DrawCount > 0 || pass.ClearColor != 0 || pass.ClearDepthStencil != 0))
                    return true;
            }

            return false;
        }

        private void uploadPendingVertices(IntPtr cmd)
        {
            if (activeVertexChunk <= 0 && activeVertexOffset <= 0)
                return;

            IntPtr copyPass = SdlGpuNative.SDL_BeginGPUCopyPass(cmd);

            for (int i = 0; i < vertexChunkCount; i++)
            {
                int used = vertexChunks[i].UsedBytes;
                if (used <= 0)
                    continue;

                var src = new SDL_GPUTransferBufferLocation { TransferBuffer = vertexChunks[i].TransferBuffer, Offset = 0 };
                var dst = new SDL_GPUBufferRegion { Buffer = vertexChunks[i].GpuBuffer, Offset = 0, Size = (uint)used };
                SdlGpuNative.SDL_UploadToGPUBuffer(copyPass, &src, &dst, 1);
            }

            SdlGpuNative.SDL_EndGPUCopyPass(copyPass);
        }

        private void submitTextureUploadsAndMipmaps()
        {
            if (pendingTexUploadCount == 0 && pendingMipmapCount == 0)
                return;

            try
            {
                IntPtr uploadCmd = acquireCommandBuffer();
                int mipIndex = 0;

                if (pendingTexUploadCount > 0)
                {
                    IntPtr copyPass = SdlGpuNative.SDL_BeginGPUCopyPass(uploadCmd);

                    for (int i = 0; i < pendingTexUploadCount; i++)
                    {
                        ref readonly PendingTexUpload u = ref pendingTexUploads[i];
                        var src = new SDL_GPUTextureTransferInfo
                        {
                            TransferBuffer = texUploadChunks[u.ChunkIndex].TransferBuffer,
                            Offset = u.Offset,
                            PixelsPerRow = u.PixelsPerRow,
                            RowsPerLayer = u.H,
                        };
                        var dst = new SDL_GPUTextureRegion
                        {
                            Texture = u.Texture,
                            MipLevel = u.MipLevel,
                            Layer = 0,
                            X = u.X,
                            Y = u.Y,
                            Z = 0,
                            W = u.W,
                            H = u.H,
                            D = 1,
                        };
                        SdlGpuNative.SDL_UploadToGPUTexture(copyPass, &src, &dst, 0);
                    }

                    SdlGpuNative.SDL_EndGPUCopyPass(copyPass);
                }

                int firstBatchEnd = Math.Min(pendingMipmapCount, max_mipmaps_per_command_buffer);
                for (; mipIndex < firstBatchEnd; mipIndex++)
                    SdlGpuNative.SDL_GenerateMipmapsForGPUTexture(uploadCmd, pendingMipmaps[mipIndex]);

                submit(uploadCmd);

                while (mipIndex < pendingMipmapCount)
                {
                    IntPtr mipCmd = acquireCommandBuffer();
                    int batchEnd = Math.Min(pendingMipmapCount, mipIndex + max_mipmaps_per_command_buffer);

                    for (; mipIndex < batchEnd; mipIndex++)
                        SdlGpuNative.SDL_GenerateMipmapsForGPUTexture(mipCmd, pendingMipmaps[mipIndex]);

                    submit(mipCmd);
                }
            }
            finally
            {
                pendingTexUploadCount = 0;
                pendingMipmapCount = 0;
            }
        }

        private void replayRenderPasses(IntPtr cmd, IntPtr backbufferColorTex, IntPtr backbufferDepthTex, int bbWidth, int bbHeight)
        {
            if (passCount == 0)
                return;

            bool singleBackbufferPass = passCount == 1 && passes[0].IsBackbuffer != 0;

            if (singleBackbufferPass)
            {
                passes[0].NeedsDepthStore = 0;
            }
            else
            {
                bool backbufferDepthNeededLater = false;
                touchedOffscreenTargets.Clear();

                for (int p = passCount - 1; p >= 0; p--)
                {
                    ref RenderPassRec pass = ref passes[p];
                    if (pass.DrawCount == 0 && pass.ClearColor == 0 && pass.ClearDepthStencil == 0)
                        continue;

                    if (pass.IsBackbuffer != 0)
                    {
                        pass.NeedsDepthStore = backbufferDepthNeededLater ? (byte)1 : (byte)0;
                        backbufferDepthNeededLater = pass.ClearDepthStencil == 0;
                    }
                    else if (pass.HasDepth != 0)
                    {
                        pass.NeedsDepthStore = touchedOffscreenTargets.Contains(pass.DepthTexture) ? (byte)1 : (byte)0;
                        if (pass.ClearDepthStencil == 0)
                            touchedOffscreenTargets.Add(pass.DepthTexture);
                        else
                            touchedOffscreenTargets.Remove(pass.DepthTexture);
                    }
                }

                touchedOffscreenTargets.Clear();
            }

            bool backbufferTouchedThisFrame = false;
            byte* uArena = uniformArena;
            UniformPushRec* uPushes = uniformPushes;
            SDL_GPUTextureSamplerBinding* xSamps = extraSamplers;
            SDL_GPUViewport* vps = viewports;
            DrawCmdRec* cmds = drawCmds;

            for (int p = 0; p < passCount; p++)
            {
                ref RenderPassRec pass = ref passes[p];
                if (pass.DrawCount == 0 && pass.ClearColor == 0 && pass.ClearDepthStencil == 0)
                    continue;

                bool isBackbuffer = pass.IsBackbuffer != 0;
                IntPtr colorTex = isBackbuffer ? backbufferColorTex : pass.ColorTexture;
                if (colorTex == IntPtr.Zero)
                {
                    // A later offscreen draw may reuse uniforms recorded in this skipped pass.
                    for (int i = pass.FirstDrawIndex; i < pass.FirstDrawIndex + pass.DrawCount; i++)
                    {
                        if ((cmds[i].DirtyFlags & DrawDirtyFlags.Uniforms) != 0)
                            pushUniforms(cmd, cmds + i, uPushes, uArena);
                    }

                    continue;
                }

                IntPtr depthTex = isBackbuffer ? backbufferDepthTex : pass.DepthTexture;
                bool hasDepth = pass.HasDepth != 0 && depthTex != IntPtr.Zero;

                bool wasTouched = singleBackbufferPass ? false : (isBackbuffer ? backbufferTouchedThisFrame : touchedOffscreenTargets.Contains(colorTex));

                SDL_GPULoadOp colorLoadOp = pass.ClearColor != 0
                    ? SDL_GPULoadOp.Clear
                    : (!isBackbuffer || wasTouched ? SDL_GPULoadOp.Load : SDL_GPULoadOp.DontCare);

                var colorTarget = new SDL_GPUColorTargetInfo
                {
                    Texture = colorTex,
                    MipLevel = 0,
                    LayerOrDepthPlane = 0,
                    ClearColor = pass.ClearColorValue,
                    LoadOp = colorLoadOp,
                    StoreOp = SDL_GPUStoreOp.Store,
                    ResolveTexture = IntPtr.Zero,
                    Cycle = 0,
                    CycleResolveTexture = 0,
                };

                SDL_GPUDepthStencilTargetInfo depthTarget;
                SDL_GPUDepthStencilTargetInfo* depthTargetPtr = null;

                if (hasDepth)
                {
                    SDL_GPULoadOp depthLoadOp = pass.ClearDepthStencil != 0
                        ? SDL_GPULoadOp.Clear
                        : (wasTouched ? SDL_GPULoadOp.Load : SDL_GPULoadOp.Clear);

                    SDL_GPUStoreOp depthStoreOp = pass.NeedsDepthStore != 0
                        ? SDL_GPUStoreOp.Store
                        : SDL_GPUStoreOp.DontCare;

                    depthTarget = new SDL_GPUDepthStencilTargetInfo
                    {
                        Texture = depthTex,
                        ClearDepth = pass.ClearDepthStencil != 0 ? pass.ClearDepthValue : 1.0f,
                        LoadOp = depthLoadOp,
                        StoreOp = depthStoreOp,
                        StencilLoadOp = depthLoadOp,
                        StencilStoreOp = depthStoreOp,
                        Cycle = 0,
                        ClearStencil = pass.ClearDepthStencil != 0 ? pass.ClearStencilValue : (byte)0,
                        MipLevel = 0,
                        Layer = 0,
                    };
                    depthTargetPtr = &depthTarget;
                }

                if (isBackbuffer)
                    backbufferTouchedThisFrame = true;
                else
                    touchedOffscreenTargets.Add(colorTex);

                IntPtr renderPass = SdlGpuNative.SDL_BeginGPURenderPass(cmd, &colorTarget, 1, depthTargetPtr);
                if (renderPass == IntPtr.Zero)
                    continue;

                int passW = isBackbuffer ? bbWidth : pass.TargetWidth;
                int passH = isBackbuffer ? bbHeight : pass.TargetHeight;
                bool scissorValid = true;
                DrawCmdRec* cur = cmds + pass.FirstDrawIndex;
                DrawCmdRec* end = cur + pass.DrawCount;

                for (; cur < end; cur++)
                {
                    DrawDirtyFlags flags = cur->DirtyFlags;

                    if (flags != DrawDirtyFlags.None)
                    {
                        if ((flags & DrawDirtyFlags.Uniforms) != 0)
                            pushUniforms(cmd, cur, uPushes, uArena);

                        if ((flags & DrawDirtyFlags.Pipeline) != 0)
                            SdlGpuNative.SDL_BindGPUGraphicsPipeline(renderPass, cur->Pipeline);

                        if ((flags & DrawDirtyFlags.VertexBuffer) != 0)
                        {
                            var vb = new SDL_GPUBufferBinding { Buffer = vertexChunks[cur->VertexChunkIndex].GpuBuffer, Offset = 0 };
                            SdlGpuNative.SDL_BindGPUVertexBuffers(renderPass, 0, &vb, 1);
                        }

                        if ((flags & DrawDirtyFlags.IndexBuffer) != 0)
                        {
                            var ib = new SDL_GPUBufferBinding { Buffer = quadIndexBuffer, Offset = 0 };
                            SdlGpuNative.SDL_BindGPUIndexBuffer(renderPass, &ib, SDL_GPUIndexElementSize.Size16Bit);
                        }

                        if ((flags & DrawDirtyFlags.Viewport) != 0)
                        {
                            SDL_GPUViewport* viewport = vps + cur->ViewportIndex;
                            if (viewport->X >= 0 && viewport->Y >= 0
                                && viewport->X + viewport->W <= passW
                                && viewport->Y + viewport->H <= passH)
                            {
                                SdlGpuNative.SDL_SetGPUViewport(renderPass, viewport);
                            }
                            else
                            {
                                SDL_GPUViewport clipped = *viewport;
                                clipped.X = Math.Clamp(clipped.X, 0, Math.Max(0, passW - 1));
                                clipped.Y = Math.Clamp(clipped.Y, 0, Math.Max(0, passH - 1));
                                clipped.W = Math.Clamp(clipped.W, 1, Math.Max(1, passW - clipped.X));
                                clipped.H = Math.Clamp(clipped.H, 1, Math.Max(1, passH - clipped.Y));
                                SdlGpuNative.SDL_SetGPUViewport(renderPass, &clipped);
                            }
                        }

                        if ((flags & DrawDirtyFlags.Scissor) != 0)
                        {
                            SDL_Rect sc = cur->Scissor;
                            if (sc.x >= 0 && sc.y >= 0 && sc.x + sc.w <= passW && sc.y + sc.h <= passH)
                            {
                                scissorValid = sc.w > 0 && sc.h > 0;
                                if (scissorValid)
                                    SdlGpuNative.SDL_SetGPUScissor(renderPass, &sc);
                            }
                            else
                            {
                                int sx = Math.Clamp(sc.x, 0, passW);
                                int sy = Math.Clamp(sc.y, 0, passH);
                                int sx2 = Math.Clamp(sc.x + sc.w, 0, passW);
                                int sy2 = Math.Clamp(sc.y + sc.h, 0, passH);
                                sc.x = sx;
                                sc.y = sy;
                                sc.w = sx2 - sx;
                                sc.h = sy2 - sy;
                                scissorValid = sc.w > 0 && sc.h > 0;
                                if (scissorValid)
                                    SdlGpuNative.SDL_SetGPUScissor(renderPass, &sc);
                            }
                        }

                        if ((flags & DrawDirtyFlags.StencilRef) != 0)
                            SdlGpuNative.SDL_SetGPUStencilReference(renderPass, cur->StencilRef);

                        if ((flags & DrawDirtyFlags.Samplers) != 0)
                        {
                            if (cur->SamplerCount == 1)
                                SdlGpuNative.SDL_BindGPUFragmentSamplers(renderPass, 0, &cur->Sampler0, 1);
                            else
                                SdlGpuNative.SDL_BindGPUFragmentSamplers(renderPass, 0, xSamps + cur->ExtraSamplerOffset, cur->SamplerCount);
                        }
                    }

                    if (!scissorValid)
                        continue;

                    if (cur->IsIndexed != 0)
                        SdlGpuNative.SDL_DrawGPUIndexedPrimitives(renderPass, (uint)cur->DrawCount, 1, 0, cur->VertexStart, 0);
                    else
                        SdlGpuNative.SDL_DrawGPUPrimitives(renderPass, (uint)cur->DrawCount, 1, (uint)cur->VertexStart, 0);
                }

                SdlGpuNative.SDL_EndGPURenderPass(renderPass);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void pushUniforms(IntPtr cmd, DrawCmdRec* draw, UniformPushRec* pushes, byte* arena)
        {
            UniformPushRec* start = pushes + draw->FirstUniformPush;
            UniformPushRec* end = start + draw->UniformPushCount;
            for (var push = start; push < end; push++)
            {
                if (push->IsFragment == 0)
                    SdlGpuNative.SDL_PushGPUVertexUniformData(cmd, push->Slot, arena + push->ArenaOffset, push->ByteSize);
                else
                    SdlGpuNative.SDL_PushGPUFragmentUniformData(cmd, push->Slot, arena + push->ArenaOffset, push->ByteSize);
            }
        }

        protected internal override Image<Rgba32> TakeScreenshot()
        {
            uint w = (uint)Math.Max(1, frameWidth);
            uint h = (uint)Math.Max(1, frameHeight);

            var texInfo = new SDL_GPUTextureCreateInfo
            {
                Type = SDL_GPUTextureType.Texture2D,
                Format = swapchainFormat,
                Usage = SDL_GPUTextureUsageFlags.ColorTarget | SDL_GPUTextureUsageFlags.Sampler,
                Width = w,
                Height = h,
                LayerCountOrDepth = 1,
                NumLevels = 1,
                SampleCount = SDL_GPUSampleCount.Count1,
                Props = 0,
            };
            IntPtr offscreenTex = CreateTextureHandle(texInfo);

            try
            {
                ensureBackbufferDepth(w, h);
                return readTexture(offscreenTex, swapchainFormat, w, h, replayFrame: true);
            }
            finally
            {
                ReleaseTexture(offscreenTex);
            }
        }

        protected internal override Image<Rgba32>? ExtractFrameBufferData(IFrameBuffer frameBuffer)
        {
            var fb = (SdlGpuFrameBuffer)frameBuffer;
            if (fb.ColorTextureHandle == IntPtr.Zero || fb.ColorFormat != SDL_GPUTextureFormat.R8G8B8A8Unorm)
                return null;

            return readTexture(fb.ColorTextureHandle, fb.ColorFormat, (uint)fb.PixelWidth, (uint)fb.PixelHeight, replayFrame: false);
        }

        private Image<Rgba32> readTexture(IntPtr texture, SDL_GPUTextureFormat format, uint w, uint h, bool replayFrame)
        {
            uint byteSize = checked(w * h * 4);
            var tbInfo = new SDL_GPUTransferBufferCreateInfo
            {
                Usage = SDL_GPUTransferBufferUsage.Download,
                Size = byteSize,
                Props = 0,
            };
            IntPtr dlBuf = requireHandle(SdlGpuNative.SDL_CreateGPUTransferBuffer(Device, &tbInfo), nameof(SdlGpuNative.SDL_CreateGPUTransferBuffer));

            try
            {
                IntPtr cmd = acquireCommandBuffer();
                if (replayFrame)
                    replayRenderPasses(cmd, texture, backbufferDepthTexture, (int)w, (int)h);

                IntPtr copyPass = SdlGpuNative.SDL_BeginGPUCopyPass(cmd);
                var src = new SDL_GPUTextureRegion { Texture = texture, MipLevel = 0, Layer = 0, X = 0, Y = 0, Z = 0, W = w, H = h, D = 1 };
                var dst = new SDL_GPUTextureTransferInfo { TransferBuffer = dlBuf, Offset = 0, PixelsPerRow = w, RowsPerLayer = h };
                SdlGpuNative.SDL_DownloadFromGPUTexture(copyPass, &src, &dst);
                SdlGpuNative.SDL_EndGPUCopyPass(copyPass);

                IntPtr fence = requireHandle(SdlGpuNative.SDL_SubmitGPUCommandBufferAndAcquireFence(cmd), nameof(SdlGpuNative.SDL_SubmitGPUCommandBufferAndAcquireFence));
                try
                {
                    if (SdlGpuNative.SDL_WaitForGPUFences(Device, 1, &fence, 1) == 0)
                        throw new InvalidOperationException($"SDL_WaitForGPUFences failed: {SDL_GetError()}");
                }
                finally
                {
                    SdlGpuNative.SDL_ReleaseGPUFence(Device, fence);
                }

                byte* mapped = mapTransferBuffer(dlBuf, 0);
                try
                {
                    var span = new ReadOnlySpan<byte>(mapped, (int)byteSize);
                    if (format is SDL_GPUTextureFormat.B8G8R8A8Unorm or SDL_GPUTextureFormat.B8G8R8A8UnormSrgb)
                    {
                        using var bgra = Image.LoadPixelData<Bgra32>(span, (int)w, (int)h);
                        return bgra.CloneAs<Rgba32>();
                    }

                    return Image.LoadPixelData<Rgba32>(span, (int)w, (int)h);
                }
                finally
                {
                    SdlGpuNative.SDL_UnmapGPUTransferBuffer(Device, dlBuf);
                }
            }
            finally
            {
                SdlGpuNative.SDL_ReleaseGPUTransferBuffer(Device, dlBuf);
            }
        }

        public override IFrameBuffer CreateFrameBuffer(TexturePixelFormat textureFormat = TexturePixelFormat.R8G8B8A8Float, RenderBufferFormat[]? renderBufferFormats = null, TextureFilteringMode filteringMode = TextureFilteringMode.Linear)
            => new SdlGpuFrameBuffer(this, textureFormat, renderBufferFormats, filteringMode);

        protected override IShaderPart CreateShaderPart(IShaderStore store, string name, byte[]? rawData, ShaderPartType partType)
            => new SdlGpuShaderPart(store, name, rawData, partType);

        protected override IShader CreateShader(string name, IShaderPart[] parts, ShaderCompilationStore compilationStore)
        {
            lock (shaderLock)
            {
                ObjectDisposedException.ThrowIf(isDisposed, this);
                return new SdlGpuShader(this, name, parts, compilationStore);
            }
        }

        protected override IVertexBatch<TVertex> CreateLinearBatch<TVertex>(int size, int maxBuffers, PrimitiveTopology topology)
            => new SdlGpuVertexBatch<TVertex>(this, size, topology, isQuad: false);

        protected override IVertexBatch<TVertex> CreateQuadBatch<TVertex>(int size, int maxBuffers)
            => new SdlGpuVertexBatch<TVertex>(this, size * IRenderer.VERTICES_PER_QUAD, PrimitiveTopology.Triangles, isQuad: true);

        protected override void DrawTexturedQuadsImplementation(ReadOnlySpan<TexturedQuad2D> quads, Primitives.RectangleF texRect, Primitives.RectangleF coordRect)
        {
            FlushCurrentBatch(null);

            const int tile_quads = 32;
            int stride = Unsafe.SizeOf<TexturedVertex2D>();
            int maxQuadsPerDraw = Math.Min(IRenderer.MAX_QUADS, default_vertex_chunk_bytes / (stride * IRenderer.VERTICES_PER_QUAD));
            var texRectVec = new Vector4(texRect.Left, texRect.Top, texRect.Right, texRect.Bottom);

            // Stage vertices into a small L1-resident tile and bulk-copy sequentially into mapped write-combining transfer memory.
            int initQuads = Math.Min(quads.Length, tile_quads);
            TexturedVertex2D* tile = stackalloc TexturedVertex2D[initQuads * IRenderer.VERTICES_PER_QUAD];

            var template = new TexturedVertex2D(this)
            {
                TextureRect = texRectVec,
                BlendRange = Vector2.Zero,
            };
            var blUv = new Vector2(coordRect.Left, coordRect.Bottom);
            var brUv = new Vector2(coordRect.Right, coordRect.Bottom);
            var trUv = new Vector2(coordRect.Right, coordRect.Top);
            var tlUv = new Vector2(coordRect.Left, coordRect.Top);

            for (int i = 0; i < initQuads; i++)
            {
                TexturedVertex2D* tv = tile + i * IRenderer.VERTICES_PER_QUAD;
                tv[0] = template;
                tv[0].TexturePosition = blUv;
                tv[1] = template;
                tv[1].TexturePosition = brUv;
                tv[2] = template;
                tv[2].TexturePosition = trUv;
                tv[3] = template;
                tv[3].TexturePosition = tlUv;
            }

            int offset = 0;

            while (offset < quads.Length)
            {
                int chunkQuads = Math.Min(quads.Length - offset, maxQuadsPerDraw);
                int vertexCount = chunkQuads * IRenderer.VERTICES_PER_QUAD;

                TexturedVertex2D* dst = (TexturedVertex2D*)BeginVertexSlice(stride, vertexCount, out int chunkIndex, out int startByteOffset);
                ref TexturedQuad2D src = ref MemoryMarshal.GetReference(quads.Slice(offset, chunkQuads));

                int qIdx = 0;
                while (qIdx < chunkQuads)
                {
                    int batch = Math.Min(tile_quads, chunkQuads - qIdx);
                    TexturedVertex2D* tv = tile;

                    for (int i = 0; i < batch; i++)
                    {
                        ref readonly TexturedQuad2D q = ref Unsafe.Add(ref src, qIdx + i);
                        Color4 colour = q.Colour;

                        tv[0].Position = q.BottomLeft;
                        tv[0].Colour = colour;

                        tv[1].Position = q.BottomRight;
                        tv[1].Colour = colour;

                        tv[2].Position = q.TopRight;
                        tv[2].Colour = colour;

                        tv[3].Position = q.TopLeft;
                        tv[3].Colour = colour;

                        tv += IRenderer.VERTICES_PER_QUAD;
                    }

                    long copyBytes = (long)batch * IRenderer.VERTICES_PER_QUAD * stride;
                    Buffer.MemoryCopy(tile, dst, copyBytes, copyBytes);
                    dst += batch * IRenderer.VERTICES_PER_QUAD;
                    qIdx += batch;
                }

                CommitVertexBytes(vertexCount * stride);
                SetPendingDrawVertexInfo(SdlGpuVertexUtils<TexturedVertex2D>.LAYOUT_ID, chunkIndex, isQuad: true);
                DrawVertices(PrimitiveTopology.Triangles, startByteOffset / stride, vertexCount);

                offset += chunkQuads;
            }
        }

        protected override IUniformBuffer<TData> CreateUniformBuffer<TData>()
            => new SdlGpuUniformBuffer<TData>(this);

        protected override IShaderStorageBufferObject<TData> CreateShaderStorageBufferObject<TData>(int uboSize, int ssboSize)
            => new SdlGpuShaderStorageBufferObject<TData>(this, uboSize);

        protected override INativeTexture CreateNativeTexture(int width, int height, bool manualMipmaps = false, TextureFilteringMode filteringMode = TextureFilteringMode.Linear, Color4? initialisationColour = null)
            => new SdlGpuTexture(this, width, height, TexturePixelFormat.R8G8B8A8Float, manualMipmaps, filteringMode, initialisationColour);

        protected override INativeTexture CreateNativeVideoTexture(int width, int height)
            => new SdlGpuVideoTexture(this, width, height);

        public void Dispose()
        {
            lock (shaderLock)
                dispose();
        }

        private void dispose()
        {
            if (isDisposed)
                return;

            isDisposed = true;

            if (Device != IntPtr.Zero)
            {
                unmapTransferBuffers();
                SdlGpuNative.SDL_WaitForGPUIdle(Device);

                for (int i = 0; i < max_frames_in_flight; i++)
                {
                    if (inFlightFences[i] != IntPtr.Zero)
                    {
                        SdlGpuNative.SDL_ReleaseGPUFence(Device, inFlightFences[i]);
                        inFlightFences[i] = IntPtr.Zero;
                    }
                }
                inFlightHead = 0;
                inFlightCount = 0;

                pipelineCache?.Dispose();

                foreach (IntPtr sampler in samplerCache.Values)
                    SdlGpuNative.SDL_ReleaseGPUSampler(Device, sampler);
                samplerCache.Clear();

                foreach (IntPtr texture in textures)
                    SdlGpuNative.SDL_ReleaseGPUTexture(Device, texture);
                textures.Clear();

                foreach (IntPtr shader in shaders)
                    SdlGpuNative.SDL_ReleaseGPUShader(Device, shader);
                shaders.Clear();

                if (quadIndexBuffer != IntPtr.Zero)
                {
                    SdlGpuNative.SDL_ReleaseGPUBuffer(Device, quadIndexBuffer);
                    quadIndexBuffer = IntPtr.Zero;
                }

                for (int i = 0; i < vertexChunkCount; i++)
                {
                    if (vertexChunks[i].TransferBuffer != IntPtr.Zero)
                        SdlGpuNative.SDL_ReleaseGPUTransferBuffer(Device, vertexChunks[i].TransferBuffer);
                    if (vertexChunks[i].GpuBuffer != IntPtr.Zero)
                        SdlGpuNative.SDL_ReleaseGPUBuffer(Device, vertexChunks[i].GpuBuffer);
                }
                vertexChunkCount = 0;

                for (int i = 0; i < texUploadChunkCount; i++)
                {
                    if (texUploadChunks[i].TransferBuffer != IntPtr.Zero)
                        SdlGpuNative.SDL_ReleaseGPUTransferBuffer(Device, texUploadChunks[i].TransferBuffer);
                }
                texUploadChunkCount = 0;
                pendingTexUploadCount = 0;
                pendingMipmapCount = 0;

                if (windowClaimed && sdlWindow != null)
                {
                    SdlGpuNative.SDL_ReleaseWindowFromGPUDevice(Device, sdlWindow);
                    windowClaimed = false;
                }
                sdlWindow = null;

                IntPtr dev = Device;
                Device = IntPtr.Zero;
                SdlGpuNative.SDL_DestroyGPUDevice(dev);
            }

            compiler?.Dispose();
            if (usesShaderCross)
                SdlShaderCross.Release();

            NativeMemory.Free(uniformArena);
            NativeMemory.Free(uniformPushes);
            NativeMemory.Free(extraSamplers);
            NativeMemory.Free(viewports);
            NativeMemory.Free(passes);
            NativeMemory.Free(drawCmds);
            FinishDisposals();
        }
    }
}
