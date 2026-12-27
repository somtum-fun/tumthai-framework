// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using osu.Framework.Graphics.Rendering;
using static SDL.SDL3;

namespace osu.Framework.Graphics.SdlGpu
{
    internal readonly struct SdlGpuPipelineKey : IEquatable<SdlGpuPipelineKey>
    {
        public readonly ulong Part0;
        public readonly ulong Part1;

        public SdlGpuPipelineKey(
            int shaderId,
            int vertexLayoutId,
            SDL_GPUPrimitiveType primitiveType,
            SDL_GPUTextureFormat colorFormat,
            SDL_GPUTextureFormat depthFormat,
            in BlendingParameters blend,
            BlendingMask blendMask,
            in DepthInfo depth,
            in StencilInfo stencil)
        {
            Part0 = ((ulong)(uint)shaderId)
                    | ((ulong)(ushort)vertexLayoutId << 32)
                    | ((ulong)(byte)primitiveType << 48)
                    | ((ulong)(byte)colorFormat << 51)
                    | ((ulong)(byte)depthFormat << 57);

            bool hasDepth = depthFormat != SDL_GPUTextureFormat.Invalid;
            bool blendEnabled = !blend.IsDisabled && blend.Source != BlendingType.Inherit;

            uint srcC = blendEnabled ? (uint)ToBlendFactor(blend.Source) : (uint)SDL_GPUBlendFactor.One;
            uint dstC = blendEnabled ? (uint)ToBlendFactor(blend.Destination) : (uint)SDL_GPUBlendFactor.Zero;
            uint opC = blendEnabled ? (uint)ToBlendOp(blend.RGBEquation) : (uint)SDL_GPUBlendOp.Add;
            uint srcA = blendEnabled ? (uint)ToAlphaBlendFactor(blend.SourceAlpha) : (uint)SDL_GPUBlendFactor.One;
            uint dstA = blendEnabled ? (uint)ToAlphaBlendFactor(blend.DestinationAlpha) : (uint)SDL_GPUBlendFactor.Zero;
            uint opA = blendEnabled ? (uint)ToBlendOp(blend.AlphaEquation) : (uint)SDL_GPUBlendOp.Add;

            bool depthTest = hasDepth && depth.DepthTest;
            bool depthWrite = hasDepth && depth.WriteDepth;
            uint depthCompare = depthTest ? (uint)ToCompareOp(depth.Function) : (uint)SDL_GPUCompareOp.Always;

            bool stencilTest = HasStencil(depthFormat) && stencil.StencilTest;
            uint stencilCompare = stencilTest ? (uint)ToCompareOp(stencil.TestFunction) : (uint)SDL_GPUCompareOp.Always;
            uint stencilFail = stencilTest ? (uint)ToStencilOp(stencil.StencilTestFailOperation) : (uint)SDL_GPUStencilOp.Keep;
            uint stencilPass = stencilTest ? (uint)ToStencilOp(stencil.TestPassedOperation) : (uint)SDL_GPUStencilOp.Keep;
            uint stencilDepthFail = stencilTest ? (uint)ToStencilOp(stencil.DepthTestFailOperation) : (uint)SDL_GPUStencilOp.Keep;
            uint stencilMask = stencilTest ? (uint)(byte)stencil.Mask : 0u;

            Part1 = (blendEnabled ? 1UL : 0UL)
                    | ((ulong)(blendMask & BlendingMask.All) << 1)
                    | ((ulong)(srcC & 0xF) << 5)
                    | ((ulong)(dstC & 0xF) << 9)
                    | ((ulong)(opC & 0x7) << 13)
                    | ((ulong)(srcA & 0xF) << 16)
                    | ((ulong)(dstA & 0xF) << 20)
                    | ((ulong)(opA & 0x7) << 24)
                    | ((depthTest ? 1UL : 0UL) << 27)
                    | ((depthWrite ? 1UL : 0UL) << 28)
                    | ((ulong)(depthCompare & 0xF) << 29)
                    | ((stencilTest ? 1UL : 0UL) << 33)
                    | ((ulong)(stencilCompare & 0xF) << 34)
                    | ((ulong)(stencilFail & 0xF) << 38)
                    | ((ulong)(stencilPass & 0xF) << 42)
                    | ((ulong)(stencilDepthFail & 0xF) << 46)
                    | ((ulong)(stencilMask & 0xFF) << 50);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(SdlGpuPipelineKey other) => Part0 == other.Part0 && Part1 == other.Part1;

        public override bool Equals(object? obj) => obj is SdlGpuPipelineKey other && Equals(other);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override int GetHashCode()
        {
            ulong h = Part0 ^ (Part1 * 0x9E3779B97F4A7C15UL);
            return (int)(h ^ (h >> 32));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasStencil(SDL_GPUTextureFormat format)
            => format is SDL_GPUTextureFormat.D24UnormS8Uint or SDL_GPUTextureFormat.D32FloatS8Uint;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SDL_GPUBlendFactor ToBlendFactor(BlendingType type) => type switch
        {
            BlendingType.Zero => SDL_GPUBlendFactor.Zero,
            BlendingType.One => SDL_GPUBlendFactor.One,
            BlendingType.SrcColor => SDL_GPUBlendFactor.SrcColor,
            BlendingType.OneMinusSrcColor => SDL_GPUBlendFactor.OneMinusSrcColor,
            BlendingType.DstColor => SDL_GPUBlendFactor.DstColor,
            BlendingType.OneMinusDstColor => SDL_GPUBlendFactor.OneMinusDstColor,
            BlendingType.SrcAlpha => SDL_GPUBlendFactor.SrcAlpha,
            BlendingType.OneMinusSrcAlpha => SDL_GPUBlendFactor.OneMinusSrcAlpha,
            BlendingType.DstAlpha => SDL_GPUBlendFactor.DstAlpha,
            BlendingType.OneMinusDstAlpha => SDL_GPUBlendFactor.OneMinusDstAlpha,
            BlendingType.ConstantColor or BlendingType.ConstantAlpha => SDL_GPUBlendFactor.ConstantColor,
            BlendingType.OneMinusConstantColor or BlendingType.OneMinusConstantAlpha => SDL_GPUBlendFactor.OneMinusConstantColor,
            BlendingType.SrcAlphaSaturate => SDL_GPUBlendFactor.SrcAlphaSaturate,
            _ => SDL_GPUBlendFactor.One,
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SDL_GPUBlendFactor ToAlphaBlendFactor(BlendingType type) => type switch
        {
            // Direct3D 12 rejects color blend factors (SRC_COLOR/INV_SRC_COLOR/DEST_COLOR/INV_DEST_COLOR) in alpha blend slots.
            BlendingType.SrcColor => SDL_GPUBlendFactor.SrcAlpha,
            BlendingType.OneMinusSrcColor => SDL_GPUBlendFactor.OneMinusSrcAlpha,
            BlendingType.DstColor => SDL_GPUBlendFactor.DstAlpha,
            BlendingType.OneMinusDstColor => SDL_GPUBlendFactor.OneMinusDstAlpha,
            _ => ToBlendFactor(type),
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SDL_GPUBlendOp ToBlendOp(BlendingEquation eq) => eq switch
        {
            BlendingEquation.Subtract => SDL_GPUBlendOp.Subtract,
            BlendingEquation.ReverseSubtract => SDL_GPUBlendOp.ReverseSubtract,
            BlendingEquation.Min => SDL_GPUBlendOp.Min,
            BlendingEquation.Max => SDL_GPUBlendOp.Max,
            _ => SDL_GPUBlendOp.Add,
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SDL_GPUCompareOp ToCompareOp(BufferTestFunction fn) => fn switch
        {
            BufferTestFunction.Never => SDL_GPUCompareOp.Never,
            BufferTestFunction.LessThan => SDL_GPUCompareOp.Less,
            BufferTestFunction.Equal => SDL_GPUCompareOp.Equal,
            BufferTestFunction.LessThanOrEqual => SDL_GPUCompareOp.LessOrEqual,
            BufferTestFunction.GreaterThan => SDL_GPUCompareOp.Greater,
            BufferTestFunction.NotEqual => SDL_GPUCompareOp.NotEqual,
            BufferTestFunction.GreaterThanOrEqual => SDL_GPUCompareOp.GreaterOrEqual,
            _ => SDL_GPUCompareOp.Always,
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SDL_GPUStencilOp ToStencilOp(StencilOperation op) => op switch
        {
            StencilOperation.Zero => SDL_GPUStencilOp.Zero,
            StencilOperation.Replace => SDL_GPUStencilOp.Replace,
            StencilOperation.Increase => SDL_GPUStencilOp.IncrementAndClamp,
            StencilOperation.Decrease => SDL_GPUStencilOp.DecrementAndClamp,
            StencilOperation.Invert => SDL_GPUStencilOp.Invert,
            StencilOperation.IncreaseWrap => SDL_GPUStencilOp.IncrementAndWrap,
            StencilOperation.DecreaseWrap => SDL_GPUStencilOp.DecrementAndWrap,
            _ => SDL_GPUStencilOp.Keep,
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SDL_GPUPrimitiveType ToPrimitiveType(PrimitiveTopology topology) => topology switch
        {
            PrimitiveTopology.Points => SDL_GPUPrimitiveType.PointList,
            PrimitiveTopology.Lines => SDL_GPUPrimitiveType.LineList,
            PrimitiveTopology.LineStrip => SDL_GPUPrimitiveType.LineStrip,
            PrimitiveTopology.TriangleStrip => SDL_GPUPrimitiveType.TriangleStrip,
            _ => SDL_GPUPrimitiveType.TriangleList,
        };
    }

    internal sealed unsafe class SdlGpuPipelineCache
    {
        private readonly IntPtr device;
        private readonly Dictionary<SdlGpuPipelineKey, IntPtr> cache = new Dictionary<SdlGpuPipelineKey, IntPtr>(128);

        private SdlGpuPipelineKey lastKey;
        private IntPtr lastPipeline;

        public SdlGpuPipelineCache(IntPtr device)
        {
            this.device = device;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IntPtr GetOrCreate(
            SdlGpuShader shader,
            int vertexLayoutId,
            SDL_GPUPrimitiveType primitiveType,
            SDL_GPUTextureFormat colorFormat,
            SDL_GPUTextureFormat depthFormat,
            in BlendingParameters blend,
            BlendingMask blendMask,
            in DepthInfo depth,
            in StencilInfo stencil)
        {
            var key = new SdlGpuPipelineKey(shader.ShaderId, vertexLayoutId, primitiveType, colorFormat, depthFormat, in blend, blendMask, in depth, in stencil);

            if (lastPipeline != IntPtr.Zero && key.Equals(lastKey))
                return lastPipeline;

            if (!cache.TryGetValue(key, out IntPtr pipeline))
            {
                pipeline = createPipeline(shader, vertexLayoutId, primitiveType, colorFormat, depthFormat, in blend, blendMask, in depth, in stencil);
                cache[key] = pipeline;
            }

            lastKey = key;
            lastPipeline = pipeline;
            return pipeline;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private IntPtr createPipeline(
            SdlGpuShader shader,
            int vertexLayoutId,
            SDL_GPUPrimitiveType primitiveType,
            SDL_GPUTextureFormat colorFormat,
            SDL_GPUTextureFormat depthFormat,
            in BlendingParameters blend,
            BlendingMask blendMask,
            in DepthInfo depth,
            in StencilInfo stencil)
        {
            var layout = SdlGpuVertexLayoutRegistry.Get(vertexLayoutId);
            bool hasDepth = depthFormat != SDL_GPUTextureFormat.Invalid;
            bool blendEnabled = !blend.IsDisabled && blend.Source != BlendingType.Inherit;

            var vertexBufferDesc = new SDL_GPUVertexBufferDescription
            {
                Slot = 0,
                Pitch = (uint)layout.Stride,
                InputRate = SDL_GPUVertexInputRate.Vertex,
                InstanceStepRate = 0,
            };

            var colorTargetDesc = new SDL_GPUColorTargetDescription
            {
                Format = colorFormat,
                BlendState = new SDL_GPUColorTargetBlendState
                {
                    SrcColorBlendFactor = blendEnabled ? SdlGpuPipelineKey.ToBlendFactor(blend.Source) : SDL_GPUBlendFactor.One,
                    DstColorBlendFactor = blendEnabled ? SdlGpuPipelineKey.ToBlendFactor(blend.Destination) : SDL_GPUBlendFactor.Zero,
                    ColorBlendOp = blendEnabled ? SdlGpuPipelineKey.ToBlendOp(blend.RGBEquation) : SDL_GPUBlendOp.Add,
                    SrcAlphaBlendFactor = blendEnabled ? SdlGpuPipelineKey.ToAlphaBlendFactor(blend.SourceAlpha) : SDL_GPUBlendFactor.One,
                    DstAlphaBlendFactor = blendEnabled ? SdlGpuPipelineKey.ToAlphaBlendFactor(blend.DestinationAlpha) : SDL_GPUBlendFactor.Zero,
                    AlphaBlendOp = blendEnabled ? SdlGpuPipelineKey.ToBlendOp(blend.AlphaEquation) : SDL_GPUBlendOp.Add,
                    ColorWriteMask = (byte)blendMask,
                    EnableBlend = blendEnabled ? (byte)1 : (byte)0,
                    EnableColorWriteMask = 1,
                },
            };

            bool stencilEnabled = SdlGpuPipelineKey.HasStencil(depthFormat) && stencil.StencilTest;
            var stencilOp = new SDL_GPUStencilOpState
            {
                FailOp = stencilEnabled ? SdlGpuPipelineKey.ToStencilOp(stencil.StencilTestFailOperation) : SDL_GPUStencilOp.Keep,
                PassOp = stencilEnabled ? SdlGpuPipelineKey.ToStencilOp(stencil.TestPassedOperation) : SDL_GPUStencilOp.Keep,
                DepthFailOp = stencilEnabled ? SdlGpuPipelineKey.ToStencilOp(stencil.DepthTestFailOperation) : SDL_GPUStencilOp.Keep,
                CompareOp = stencilEnabled ? SdlGpuPipelineKey.ToCompareOp(stencil.TestFunction) : SDL_GPUCompareOp.Always,
            };

            fixed (SDL_GPUVertexAttribute* attrsPtr = layout.Attributes)
            {
                var info = new SDL_GPUGraphicsPipelineCreateInfo
                {
                    VertexShader = shader.VertexShader,
                    FragmentShader = shader.FragmentShader,
                    VertexInputState = new SDL_GPUVertexInputState
                    {
                        VertexBufferDescriptions = &vertexBufferDesc,
                        NumVertexBuffers = 1,
                        VertexAttributes = attrsPtr,
                        NumVertexAttributes = (uint)layout.Attributes.Length,
                    },
                    PrimitiveType = primitiveType,
                    RasterizerState = new SDL_GPURasterizerState
                    {
                        FillMode = SDL_GPUFillMode.Fill,
                        CullMode = SDL_GPUCullMode.None,
                        FrontFace = SDL_GPUFrontFace.CounterClockwise,
                        EnableDepthBias = 0,
                        EnableDepthClip = 1,
                    },
                    MultisampleState = new SDL_GPUMultisampleState
                    {
                        SampleCount = SDL_GPUSampleCount.Count1,
                    },
                    DepthStencilState = new SDL_GPUDepthStencilState
                    {
                        CompareOp = hasDepth && depth.DepthTest ? SdlGpuPipelineKey.ToCompareOp(depth.Function) : SDL_GPUCompareOp.Always,
                        FrontStencilState = stencilOp,
                        BackStencilState = stencilOp,
                        CompareMask = stencilEnabled ? (byte)stencil.Mask : (byte)0xFF,
                        WriteMask = stencilEnabled ? (byte)stencil.Mask : (byte)0xFF,
                        EnableDepthTest = hasDepth && depth.DepthTest ? (byte)1 : (byte)0,
                        EnableDepthWrite = hasDepth && depth.WriteDepth ? (byte)1 : (byte)0,
                        EnableStencilTest = stencilEnabled ? (byte)1 : (byte)0,
                    },
                    TargetInfo = new SDL_GPUGraphicsPipelineTargetInfo
                    {
                        ColorTargetDescriptions = &colorTargetDesc,
                        NumColorTargets = 1,
                        DepthStencilFormat = hasDepth ? depthFormat : SDL_GPUTextureFormat.Invalid,
                        HasDepthStencilTarget = hasDepth ? (byte)1 : (byte)0,
                    },
                    Props = 0,
                };

                IntPtr pipeline = SdlGpuNative.SDL_CreateGPUGraphicsPipeline(device, &info);
                if (pipeline == IntPtr.Zero)
                    throw new InvalidOperationException($"SDL_CreateGPUGraphicsPipeline failed for shader '{shader.Name}': {SDL_GetError()}");

                return pipeline;
            }
        }

        public void Dispose()
        {
            foreach (IntPtr pipeline in cache.Values)
                SdlGpuNative.SDL_ReleaseGPUGraphicsPipeline(device, pipeline);
            cache.Clear();
            lastPipeline = IntPtr.Zero;
        }
    }
}
