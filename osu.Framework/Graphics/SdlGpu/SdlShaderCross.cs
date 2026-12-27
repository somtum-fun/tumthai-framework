// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Runtime.InteropServices;
using System.Threading;
using static SDL.SDL3;

namespace osu.Framework.Graphics.SdlGpu
{
    internal static unsafe class SdlShaderCross
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SDL_ShaderCross_SPIRV_Info
        {
            public byte* Bytecode;
            public nuint BytecodeSize;
            public byte* Entrypoint;
            public SDL_GPUShaderStage ShaderStage;
            public uint Props;
        }

        private static readonly Lock initLock = new Lock();
        private static int users;
        private static readonly delegate* unmanaged[Cdecl]<byte> init;
        private static readonly delegate* unmanaged[Cdecl]<void> quit;
        private static readonly delegate* unmanaged[Cdecl]<SDL_GPUShaderFormat> getFormats;

        private static readonly delegate* unmanaged[Cdecl]<SDL_ShaderCross_SPIRV_Info*, nuint*, void*> compileDxilFromSpirvFn;
        private static readonly delegate* unmanaged[Cdecl]<SDL_ShaderCross_SPIRV_Info*, nuint*, void*> compileDxbcFromSpirvFn;
        private static readonly delegate* unmanaged[Cdecl]<SDL_ShaderCross_SPIRV_Info*, byte*> transpileMslFromSpirvFn;

        static SdlShaderCross()
        {
            IntPtr handle = SdlGpuNative.LoadLibrary("SDL3_shadercross");
            init = (delegate* unmanaged[Cdecl]<byte>)NativeLibrary.GetExport(handle, "SDL_ShaderCross_Init");
            quit = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(handle, "SDL_ShaderCross_Quit");
            getFormats = (delegate* unmanaged[Cdecl]<SDL_GPUShaderFormat>)NativeLibrary.GetExport(handle, "SDL_ShaderCross_GetSPIRVShaderFormats");
            compileDxilFromSpirvFn = (delegate* unmanaged[Cdecl]<SDL_ShaderCross_SPIRV_Info*, nuint*, void*>)NativeLibrary.GetExport(handle, "SDL_ShaderCross_CompileDXILFromSPIRV");
            compileDxbcFromSpirvFn = (delegate* unmanaged[Cdecl]<SDL_ShaderCross_SPIRV_Info*, nuint*, void*>)NativeLibrary.GetExport(handle, "SDL_ShaderCross_CompileDXBCFromSPIRV");
            transpileMslFromSpirvFn = (delegate* unmanaged[Cdecl]<SDL_ShaderCross_SPIRV_Info*, byte*>)NativeLibrary.GetExport(handle, "SDL_ShaderCross_TranspileMSLFromSPIRV");
        }

        public static SDL_GPUShaderFormat Acquire()
        {
            lock (initLock)
            {
                if (users == 0 && init() == 0)
                    throw new InvalidOperationException($"SDL_ShaderCross_Init failed: {SDL_GetError()}");

                users++;
                return getFormats();
            }
        }

        public static void Release()
        {
            lock (initLock)
            {
                if (--users == 0)
                    quit();
            }
        }

        public static byte[] CompileDxilFromSpirv(byte[] spirv, SDL_GPUShaderStage stage, string debugName)
        {
            return compileBinary(compileDxilFromSpirvFn, "DXIL", spirv, stage, debugName);
        }

        public static byte[] CompileDxbcFromSpirv(byte[] spirv, SDL_GPUShaderStage stage, string debugName)
        {
            return compileBinary(compileDxbcFromSpirvFn, "DXBC", spirv, stage, debugName);
        }

        private static byte[] compileBinary(
            delegate* unmanaged[Cdecl]<SDL_ShaderCross_SPIRV_Info*, nuint*, void*> fn,
            string formatName,
            byte[] spirv,
            SDL_GPUShaderStage stage,
            string debugName)
        {
            fixed (byte* spirvPtr = spirv)
            fixed (byte* entryPtr = "main\0"u8)
            {
                var info = new SDL_ShaderCross_SPIRV_Info
                {
                    Bytecode = spirvPtr,
                    BytecodeSize = (nuint)spirv.Length,
                    Entrypoint = entryPtr,
                    ShaderStage = stage,
                    Props = 0,
                };

                nuint size = 0;
                void* result = fn(&info, &size);
                try
                {
                    if (result == null || size == 0)
                        throw new InvalidOperationException($"SPIR-V to {formatName} compilation failed for '{debugName}': {SDL_GetError()}");

                    return new ReadOnlySpan<byte>(result, checked((int)size)).ToArray();
                }
                finally
                {
                    SdlGpuNative.SDL_free(result);
                }
            }
        }

        public static byte[] TranspileMslFromSpirv(byte[] spirv, SDL_GPUShaderStage stage, string debugName)
        {
            fixed (byte* spirvPtr = spirv)
            fixed (byte* entryPtr = "main\0"u8)
            {
                var info = new SDL_ShaderCross_SPIRV_Info
                {
                    Bytecode = spirvPtr,
                    BytecodeSize = (nuint)spirv.Length,
                    Entrypoint = entryPtr,
                    ShaderStage = stage,
                    Props = 0,
                };

                byte* mslPtr = transpileMslFromSpirvFn(&info);
                if (mslPtr == null)
                    throw new InvalidOperationException($"SPIR-V->MSL transpilation failed for '{debugName}': {SDL_GetError()}");

                try
                {
                    int len = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(mslPtr).Length;
                    // Include trailing NUL terminator, matching SDL_shadercross's own SDL_CreateGPUShader call.
                    return new ReadOnlySpan<byte>(mslPtr, len + 1).ToArray();
                }
                finally
                {
                    SdlGpuNative.SDL_free(mslPtr);
                }
            }
        }
    }
}
