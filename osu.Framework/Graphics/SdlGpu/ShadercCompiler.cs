// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Runtime.InteropServices;
using System.Text;

namespace osu.Framework.Graphics.SdlGpu
{
    internal sealed unsafe class ShadercCompiler : IDisposable
    {
        private const int shaderc_vertex_shader = 0;
        private const int shaderc_fragment_shader = 1;
        private const int shaderc_optimization_level_performance = 2;
        private const int shaderc_compilation_status_success = 0;

        private static readonly delegate* unmanaged[Cdecl]<IntPtr, byte*, nuint, int, byte*, byte*, IntPtr, IntPtr> compileIntoSpv;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> resultRelease;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, int> resultGetCompilationStatus;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, nuint> resultGetLength;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, byte*> resultGetBytes;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, byte*> resultGetErrorMessage;

        private static readonly delegate* unmanaged[Cdecl]<IntPtr> compilerInitialize;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr> optionsInitialize;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, int, void> optionsSetOptimizationLevel;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> compilerRelease;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> optionsRelease;

        private IntPtr compiler;
        private IntPtr options;

        static ShadercCompiler()
        {
            IntPtr libraryHandle = SdlGpuNative.LoadLibrary("shaderc_shared");
            compilerInitialize = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(libraryHandle, "shaderc_compiler_initialize");
            optionsInitialize = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(libraryHandle, "shaderc_compile_options_initialize");
            optionsSetOptimizationLevel = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)NativeLibrary.GetExport(libraryHandle, "shaderc_compile_options_set_optimization_level");
            compileIntoSpv = (delegate* unmanaged[Cdecl]<IntPtr, byte*, nuint, int, byte*, byte*, IntPtr, IntPtr>)NativeLibrary.GetExport(libraryHandle, "shaderc_compile_into_spv");
            resultRelease = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(libraryHandle, "shaderc_result_release");
            resultGetCompilationStatus = (delegate* unmanaged[Cdecl]<IntPtr, int>)NativeLibrary.GetExport(libraryHandle, "shaderc_result_get_compilation_status");
            resultGetLength = (delegate* unmanaged[Cdecl]<IntPtr, nuint>)NativeLibrary.GetExport(libraryHandle, "shaderc_result_get_length");
            resultGetBytes = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)NativeLibrary.GetExport(libraryHandle, "shaderc_result_get_bytes");
            resultGetErrorMessage = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)NativeLibrary.GetExport(libraryHandle, "shaderc_result_get_error_message");

            compilerRelease = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(libraryHandle, "shaderc_compiler_release");
            optionsRelease = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(libraryHandle, "shaderc_compile_options_release");
        }

        public ShadercCompiler()
        {
            compiler = compilerInitialize();
            options = optionsInitialize();
            if (compiler == IntPtr.Zero || options == IntPtr.Zero)
            {
                Dispose();
                throw new InvalidOperationException("Could not initialise shaderc.");
            }

            optionsSetOptimizationLevel(options, shaderc_optimization_level_performance);
        }

        public void Dispose()
        {
            if (options != IntPtr.Zero)
                optionsRelease(options);
            if (compiler != IntPtr.Zero)
                compilerRelease(compiler);

            options = compiler = IntPtr.Zero;
        }

        public byte[] CompileGlslToSpirv(string glslSource, SDL_GPUShaderStage stage, string fileName)
        {
            byte[] sourceBytes = Encoding.UTF8.GetBytes(glslSource);
            byte[] fileNameBytes = Encoding.UTF8.GetBytes(fileName + '\0');

            int kind = stage == SDL_GPUShaderStage.Vertex ? shaderc_vertex_shader : shaderc_fragment_shader;

            fixed (byte* srcPtr = sourceBytes)
            fixed (byte* filePtr = fileNameBytes)
            fixed (byte* entryPtr = "main\0"u8)
            {
                IntPtr result = compileIntoSpv(compiler, srcPtr, (nuint)sourceBytes.Length, kind, filePtr, entryPtr, options);

                if (result == IntPtr.Zero)
                    throw new InvalidOperationException($"shaderc_compile_into_spv returned null for {fileName}.");

                try
                {
                    int status = resultGetCompilationStatus(result);

                    if (status != shaderc_compilation_status_success)
                    {
                        byte* errPtr = resultGetErrorMessage(result);
                        string err = errPtr != null ? Marshal.PtrToStringUTF8((IntPtr)errPtr) ?? "unknown error" : "unknown error";
                        throw new InvalidOperationException($"GLSL->SPIR-V compilation failed for {fileName} (status {status}):\n{err}\n--- SOURCE ---\n{glslSource}");
                    }

                    nuint length = resultGetLength(result);
                    byte* bytesPtr = resultGetBytes(result);

                    if (bytesPtr == null || length == 0 || length % 4 != 0)
                        throw new InvalidOperationException($"shaderc returned invalid SPIR-V for {fileName}.");

                    return new ReadOnlySpan<byte>(bytesPtr, checked((int)length)).ToArray();
                }
                finally
                {
                    resultRelease(result);
                }
            }
        }
    }
}
