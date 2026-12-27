// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SDL;

namespace osu.Framework.Graphics.SdlGpu
{
    internal enum SDL_GPUPrimitiveType : int
    {
        TriangleList = 0,
        TriangleStrip = 1,
        LineList = 2,
        LineStrip = 3,
        PointList = 4,
    }

    internal enum SDL_GPULoadOp : int
    {
        Load = 0,
        Clear = 1,
        DontCare = 2,
    }

    internal enum SDL_GPUStoreOp : int
    {
        Store = 0,
        DontCare = 1,
    }

    internal enum SDL_GPUIndexElementSize : int
    {
        Size16Bit = 0,
    }

    internal enum SDL_GPUTextureFormat : int
    {
        Invalid = 0,
        R8Unorm = 2,
        R8G8B8A8Unorm = 4,
        B8G8R8A8Unorm = 12,
        R16Float = 27,
        B8G8R8A8UnormSrgb = 53,
        D16Unorm = 58,
        D32Float = 60,
        D24UnormS8Uint = 61,
        D32FloatS8Uint = 62,
    }

    internal enum SDL_GPUTextureType : int
    {
        Texture2D = 0,
    }

    internal enum SDL_GPUSampleCount : int
    {
        Count1 = 0,
    }

    internal enum SDL_GPUTransferBufferUsage : int
    {
        Upload = 0,
        Download = 1,
    }

    internal enum SDL_GPUShaderStage : int
    {
        Vertex = 0,
        Fragment = 1,
    }

    internal enum SDL_GPUVertexElementFormat : int
    {
        Int = 1,
        Int2 = 2,
        Int3 = 3,
        Int4 = 4,
        Uint = 5,
        Uint2 = 6,
        Uint3 = 7,
        Uint4 = 8,
        Float = 9,
        Float2 = 10,
        Float3 = 11,
        Float4 = 12,
        Byte2 = 13,
        Byte4 = 14,
        Ubyte2 = 15,
        Ubyte4 = 16,
        Byte2Norm = 17,
        Byte4Norm = 18,
        Ubyte2Norm = 19,
        Ubyte4Norm = 20,
        Short2 = 21,
        Short4 = 22,
        Ushort2 = 23,
        Ushort4 = 24,
        Short2Norm = 25,
        Short4Norm = 26,
        Ushort2Norm = 27,
        Ushort4Norm = 28,
        Half2 = 29,
        Half4 = 30,
    }

    internal enum SDL_GPUVertexInputRate : int
    {
        Vertex = 0,
    }

    internal enum SDL_GPUFillMode : int
    {
        Fill = 0,
    }

    internal enum SDL_GPUCullMode : int
    {
        None = 0,
    }

    internal enum SDL_GPUFrontFace : int
    {
        CounterClockwise = 0,
    }

    internal enum SDL_GPUCompareOp : int
    {
        Never = 1,
        Less = 2,
        Equal = 3,
        LessOrEqual = 4,
        Greater = 5,
        NotEqual = 6,
        GreaterOrEqual = 7,
        Always = 8,
    }

    internal enum SDL_GPUStencilOp : int
    {
        Keep = 1,
        Zero = 2,
        Replace = 3,
        IncrementAndClamp = 4,
        DecrementAndClamp = 5,
        Invert = 6,
        IncrementAndWrap = 7,
        DecrementAndWrap = 8,
    }

    internal enum SDL_GPUBlendOp : int
    {
        Add = 1,
        Subtract = 2,
        ReverseSubtract = 3,
        Min = 4,
        Max = 5,
    }

    internal enum SDL_GPUBlendFactor : int
    {
        Zero = 1,
        One = 2,
        SrcColor = 3,
        OneMinusSrcColor = 4,
        DstColor = 5,
        OneMinusDstColor = 6,
        SrcAlpha = 7,
        OneMinusSrcAlpha = 8,
        DstAlpha = 9,
        OneMinusDstAlpha = 10,
        ConstantColor = 11,
        OneMinusConstantColor = 12,
        SrcAlphaSaturate = 13,
    }

    internal enum SDL_GPUFilter : int
    {
        Nearest = 0,
        Linear = 1,
    }

    internal enum SDL_GPUSamplerMipmapMode : int
    {
        Nearest = 0,
        Linear = 1,
    }

    internal enum SDL_GPUSamplerAddressMode : int
    {
        ClampToEdge = 2,
    }

    internal enum SDL_GPUPresentMode : int
    {
        Vsync = 0,
        Immediate = 1,
        Mailbox = 2,
    }

    internal enum SDL_GPUSwapchainComposition : int
    {
        Sdr = 0,
    }

    [Flags]
    internal enum SDL_GPUTextureUsageFlags : uint
    {
        Sampler = 1u << 0,
        ColorTarget = 1u << 1,
        DepthStencilTarget = 1u << 2,
    }

    [Flags]
    internal enum SDL_GPUBufferUsageFlags : uint
    {
        Vertex = 1u << 0,
        Index = 1u << 1,
    }

    [Flags]
    internal enum SDL_GPUShaderFormat : uint
    {
        Spirv = 1u << 1,
        Dxbc = 1u << 2,
        Dxil = 1u << 3,
        Msl = 1u << 4,
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUViewport
    {
        public float X;
        public float Y;
        public float W;
        public float H;
        public float MinDepth;
        public float MaxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUTextureTransferInfo
    {
        public IntPtr TransferBuffer;
        public uint Offset;
        public uint PixelsPerRow;
        public uint RowsPerLayer;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUTransferBufferLocation
    {
        public IntPtr TransferBuffer;
        public uint Offset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUTextureRegion
    {
        public IntPtr Texture;
        public uint MipLevel;
        public uint Layer;
        public uint X;
        public uint Y;
        public uint Z;
        public uint W;
        public uint H;
        public uint D;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUBufferRegion
    {
        public IntPtr Buffer;
        public uint Offset;
        public uint Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUSamplerCreateInfo
    {
        public SDL_GPUFilter MinFilter;
        public SDL_GPUFilter MagFilter;
        public SDL_GPUSamplerMipmapMode MipmapMode;
        public SDL_GPUSamplerAddressMode AddressModeU;
        public SDL_GPUSamplerAddressMode AddressModeV;
        public SDL_GPUSamplerAddressMode AddressModeW;
        public float MipLodBias;
        public float MaxAnisotropy;
        public SDL_GPUCompareOp CompareOp;
        public float MinLod;
        public float MaxLod;
        public byte EnableAnisotropy;
        public byte EnableCompare;
        public byte Padding1;
        public byte Padding2;
        public uint Props;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUVertexBufferDescription
    {
        public uint Slot;
        public uint Pitch;
        public SDL_GPUVertexInputRate InputRate;
        public uint InstanceStepRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUVertexAttribute
    {
        public uint Location;
        public uint BufferSlot;
        public SDL_GPUVertexElementFormat Format;
        public uint Offset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct SDL_GPUVertexInputState
    {
        public SDL_GPUVertexBufferDescription* VertexBufferDescriptions;
        public uint NumVertexBuffers;
        public SDL_GPUVertexAttribute* VertexAttributes;
        public uint NumVertexAttributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUStencilOpState
    {
        public SDL_GPUStencilOp FailOp;
        public SDL_GPUStencilOp PassOp;
        public SDL_GPUStencilOp DepthFailOp;
        public SDL_GPUCompareOp CompareOp;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUColorTargetBlendState
    {
        public SDL_GPUBlendFactor SrcColorBlendFactor;
        public SDL_GPUBlendFactor DstColorBlendFactor;
        public SDL_GPUBlendOp ColorBlendOp;
        public SDL_GPUBlendFactor SrcAlphaBlendFactor;
        public SDL_GPUBlendFactor DstAlphaBlendFactor;
        public SDL_GPUBlendOp AlphaBlendOp;
        public byte ColorWriteMask;
        public byte EnableBlend;
        public byte EnableColorWriteMask;
        public byte Padding1;
        public byte Padding2;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct SDL_GPUShaderCreateInfo
    {
        public nuint CodeSize;
        public byte* Code;
        public byte* Entrypoint;
        public SDL_GPUShaderFormat Format;
        public SDL_GPUShaderStage Stage;
        public uint NumSamplers;
        public uint NumStorageTextures;
        public uint NumStorageBuffers;
        public uint NumUniformBuffers;
        public uint Props;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUTextureCreateInfo
    {
        public SDL_GPUTextureType Type;
        public SDL_GPUTextureFormat Format;
        public SDL_GPUTextureUsageFlags Usage;
        public uint Width;
        public uint Height;
        public uint LayerCountOrDepth;
        public uint NumLevels;
        public SDL_GPUSampleCount SampleCount;
        public uint Props;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUBufferCreateInfo
    {
        public SDL_GPUBufferUsageFlags Usage;
        public uint Size;
        public uint Props;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUTransferBufferCreateInfo
    {
        public SDL_GPUTransferBufferUsage Usage;
        public uint Size;
        public uint Props;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPURasterizerState
    {
        public SDL_GPUFillMode FillMode;
        public SDL_GPUCullMode CullMode;
        public SDL_GPUFrontFace FrontFace;
        public float DepthBiasConstantFactor;
        public float DepthBiasClamp;
        public float DepthBiasSlopeFactor;
        public byte EnableDepthBias;
        public byte EnableDepthClip;
        public byte Padding1;
        public byte Padding2;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUMultisampleState
    {
        public SDL_GPUSampleCount SampleCount;
        public uint SampleMask;
        public byte EnableMask;
        public byte EnableAlphaToCoverage;
        public byte Padding2;
        public byte Padding3;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUDepthStencilState
    {
        public SDL_GPUCompareOp CompareOp;
        public SDL_GPUStencilOpState BackStencilState;
        public SDL_GPUStencilOpState FrontStencilState;
        public byte CompareMask;
        public byte WriteMask;
        public byte EnableDepthTest;
        public byte EnableDepthWrite;
        public byte EnableStencilTest;
        public byte Padding1;
        public byte Padding2;
        public byte Padding3;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUColorTargetDescription
    {
        public SDL_GPUTextureFormat Format;
        public SDL_GPUColorTargetBlendState BlendState;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct SDL_GPUGraphicsPipelineTargetInfo
    {
        public SDL_GPUColorTargetDescription* ColorTargetDescriptions;
        public uint NumColorTargets;
        public SDL_GPUTextureFormat DepthStencilFormat;
        public byte HasDepthStencilTarget;
        public byte Padding1;
        public byte Padding2;
        public byte Padding3;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUGraphicsPipelineCreateInfo
    {
        public IntPtr VertexShader;
        public IntPtr FragmentShader;
        public SDL_GPUVertexInputState VertexInputState;
        public SDL_GPUPrimitiveType PrimitiveType;
        public SDL_GPURasterizerState RasterizerState;
        public SDL_GPUMultisampleState MultisampleState;
        public SDL_GPUDepthStencilState DepthStencilState;
        public SDL_GPUGraphicsPipelineTargetInfo TargetInfo;
        public uint Props;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUColorTargetInfo
    {
        public IntPtr Texture;
        public uint MipLevel;
        public uint LayerOrDepthPlane;
        public SDL_FColor ClearColor;
        public SDL_GPULoadOp LoadOp;
        public SDL_GPUStoreOp StoreOp;
        public IntPtr ResolveTexture;
        public uint ResolveMipLevel;
        public uint ResolveLayer;
        public byte Cycle;
        public byte CycleResolveTexture;
        public byte Padding1;
        public byte Padding2;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUDepthStencilTargetInfo
    {
        public IntPtr Texture;
        public float ClearDepth;
        public SDL_GPULoadOp LoadOp;
        public SDL_GPUStoreOp StoreOp;
        public SDL_GPULoadOp StencilLoadOp;
        public SDL_GPUStoreOp StencilStoreOp;
        public byte Cycle;
        public byte ClearStencil;
        public byte MipLevel;
        public byte Layer;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUBufferBinding
    {
        public IntPtr Buffer;
        public uint Offset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SDL_GPUTextureSamplerBinding
    {
        public IntPtr Texture;
        public IntPtr Sampler;
    }

    internal static unsafe partial class SdlGpuNative
    {
        private const string lib_name = "SDL3";

        internal static IntPtr LoadLibrary(string name)
        {
            // Include the directory containing the DLL when resolving shadercross's dependencies.
            const DllImportSearchPath search = DllImportSearchPath.SafeDirectories | DllImportSearchPath.UseDllDirectoryForDependencies;
            if (NativeLibrary.TryLoad(name, typeof(SdlGpuNative).Assembly, search, out var handle))
                return handle;

            if (OperatingSystem.IsMacOS())
                return NativeLibrary.Load(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Frameworks", $"lib{name}.dylib")));

            throw new DllNotFoundException($"Could not load {name} or one of its dependencies.");
        }

        [LibraryImport(lib_name, StringMarshalling = StringMarshalling.Utf8)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr SDL_CreateGPUDevice(SDL_GPUShaderFormat format_flags, byte debug_mode, string name);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_DestroyGPUDevice(IntPtr device);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial SDL_GPUShaderFormat SDL_GetGPUShaderFormats(IntPtr device);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr SDL_CreateGPUGraphicsPipeline(IntPtr device, SDL_GPUGraphicsPipelineCreateInfo* createinfo);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr SDL_CreateGPUSampler(IntPtr device, SDL_GPUSamplerCreateInfo* createinfo);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr SDL_CreateGPUShader(IntPtr device, SDL_GPUShaderCreateInfo* createinfo);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr SDL_CreateGPUTexture(IntPtr device, SDL_GPUTextureCreateInfo* createinfo);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr SDL_CreateGPUBuffer(IntPtr device, SDL_GPUBufferCreateInfo* createinfo);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr SDL_CreateGPUTransferBuffer(IntPtr device, SDL_GPUTransferBufferCreateInfo* createinfo);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_ReleaseGPUTexture(IntPtr device, IntPtr texture);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_ReleaseGPUSampler(IntPtr device, IntPtr sampler);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_ReleaseGPUBuffer(IntPtr device, IntPtr buffer);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_ReleaseGPUTransferBuffer(IntPtr device, IntPtr transfer_buffer);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_ReleaseGPUShader(IntPtr device, IntPtr shader);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_ReleaseGPUGraphicsPipeline(IntPtr device, IntPtr graphics_pipeline);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr SDL_AcquireGPUCommandBuffer(IntPtr device);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_PushGPUVertexUniformData(IntPtr command_buffer, uint slot_index, void* data, uint length);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_PushGPUFragmentUniformData(IntPtr command_buffer, uint slot_index, void* data, uint length);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr SDL_BeginGPURenderPass(IntPtr command_buffer, SDL_GPUColorTargetInfo* color_target_infos, uint num_color_targets, SDL_GPUDepthStencilTargetInfo* depth_stencil_target_info);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_BindGPUGraphicsPipeline(IntPtr render_pass, IntPtr graphics_pipeline);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_SetGPUViewport(IntPtr render_pass, SDL_GPUViewport* viewport);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_SetGPUScissor(IntPtr render_pass, SDL_Rect* scissor);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_SetGPUStencilReference(IntPtr render_pass, byte reference);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_BindGPUVertexBuffers(IntPtr render_pass, uint first_slot, SDL_GPUBufferBinding* bindings, uint num_bindings);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_BindGPUIndexBuffer(IntPtr render_pass, SDL_GPUBufferBinding* binding, SDL_GPUIndexElementSize index_element_size);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_BindGPUFragmentSamplers(IntPtr render_pass, uint first_slot, SDL_GPUTextureSamplerBinding* texture_sampler_bindings, uint num_bindings);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_DrawGPUIndexedPrimitives(IntPtr render_pass, uint num_indices, uint num_instances, uint first_index, int vertex_offset, uint first_instance);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_DrawGPUPrimitives(IntPtr render_pass, uint num_vertices, uint num_instances, uint first_vertex, uint first_instance);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_EndGPURenderPass(IntPtr render_pass);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void* SDL_MapGPUTransferBuffer(IntPtr device, IntPtr transfer_buffer, byte cycle);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_UnmapGPUTransferBuffer(IntPtr device, IntPtr transfer_buffer);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr SDL_BeginGPUCopyPass(IntPtr command_buffer);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_UploadToGPUTexture(IntPtr copy_pass, SDL_GPUTextureTransferInfo* source, SDL_GPUTextureRegion* destination, byte cycle);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_UploadToGPUBuffer(IntPtr copy_pass, SDL_GPUTransferBufferLocation* source, SDL_GPUBufferRegion* destination, byte cycle);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_DownloadFromGPUTexture(IntPtr copy_pass, SDL_GPUTextureRegion* source, SDL_GPUTextureTransferInfo* destination);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_EndGPUCopyPass(IntPtr copy_pass);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_GenerateMipmapsForGPUTexture(IntPtr command_buffer, IntPtr texture);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte SDL_WindowSupportsGPUPresentMode(IntPtr device, SDL_Window* window, SDL_GPUPresentMode present_mode);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte SDL_ClaimWindowForGPUDevice(IntPtr device, SDL_Window* window);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_ReleaseWindowFromGPUDevice(IntPtr device, SDL_Window* window);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte SDL_SetGPUSwapchainParameters(IntPtr device, SDL_Window* window, SDL_GPUSwapchainComposition swapchain_composition, SDL_GPUPresentMode present_mode);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte SDL_SetGPUAllowedFramesInFlight(IntPtr device, uint allowed_frames_in_flight);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial SDL_GPUTextureFormat SDL_GetGPUSwapchainTextureFormat(IntPtr device, SDL_Window* window);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte SDL_AcquireGPUSwapchainTexture(IntPtr command_buffer, SDL_Window* window, IntPtr* swapchain_texture, uint* swapchain_texture_width, uint* swapchain_texture_height);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte SDL_WaitAndAcquireGPUSwapchainTexture(IntPtr command_buffer, SDL_Window* window, IntPtr* swapchain_texture, uint* swapchain_texture_width, uint* swapchain_texture_height);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte SDL_CancelGPUCommandBuffer(IntPtr command_buffer);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte SDL_SubmitGPUCommandBuffer(IntPtr command_buffer);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial IntPtr SDL_SubmitGPUCommandBufferAndAcquireFence(IntPtr command_buffer);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte SDL_WaitForGPUIdle(IntPtr device);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte SDL_QueryGPUFence(IntPtr device, IntPtr fence);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte SDL_WaitForGPUFences(IntPtr device, byte wait_all, IntPtr* fences, uint num_fences);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_ReleaseGPUFence(IntPtr device, IntPtr fence);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial byte SDL_GPUTextureSupportsFormat(IntPtr device, SDL_GPUTextureFormat format, SDL_GPUTextureType type, SDL_GPUTextureUsageFlags usage);

        [LibraryImport(lib_name)]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        public static partial void SDL_free(void* mem);
    }
}
