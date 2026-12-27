// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Shaders;

namespace osu.Framework.Graphics.SdlGpu
{
    internal sealed unsafe class SdlGpuShader : IShader
    {
        private static int nextShaderId;

        public readonly int ShaderId;
        public readonly string Name;
        public readonly IntPtr VertexShader;
        public readonly IntPtr FragmentShader;
        public readonly uint FragmentSamplerCount;
        public readonly SdlGpuUniformSlotBinding[] VertexUniforms;
        public readonly SdlGpuUniformSlotBinding[] FragmentUniforms;

        private readonly SdlGpuRenderer renderer;
        private int isDisposed;

        public bool IsLoaded => isDisposed == 0;
        public bool IsBound { get; private set; }

        public SdlGpuShader(SdlGpuRenderer renderer, string name, IShaderPart[] parts, ShaderCompilationStore compilationStore)
        {
            this.renderer = renderer;
            Name = name;
            ShaderId = Interlocked.Increment(ref nextShaderId);

            SdlGpuShaderPart? vertexPart = null;
            SdlGpuShaderPart? fragmentPart = null;

            foreach (SdlGpuShaderPart part in parts)
            {
                if (part.Type == ShaderPartType.Vertex)
                    vertexPart = part;
                else if (part.Type == ShaderPartType.Fragment)
                    fragmentPart = part;
            }

            if (vertexPart == null || fragmentPart == null)
                throw new InvalidOperationException($"Shader '{name}' must contain both vertex and fragment stages.");

            VertexUniforms = vertexPart.UniformBindings;
            FragmentUniforms = fragmentPart.UniformBindings;
            FragmentSamplerCount = fragmentPart.SamplerCount;

            SDL_GPUShaderFormat targetFormat = renderer.ActiveShaderFormat;

            byte[] vertCode;
            byte[] fragCode;

            if (targetFormat is SDL_GPUShaderFormat.Dxil or SDL_GPUShaderFormat.Dxbc)
            {
                // D3D12 validates VS output and PS input signatures by packed register index.
                // Compile/inspect the fragment stage first, then demote unused vertex outputs so
                // DXC packs identical registers for both stages.
                (fragCode, var activeFragmentInputs) = compileOrLoadFragmentWithInputs(fragmentPart, compilationStore, targetFormat);
                string specializedVertSource = SdlGpuShaderPart.SpecializeVertexOutputs(vertexPart.ProcessedSource, activeFragmentInputs);
                vertCode = compileOrLoad(specializedVertSource, vertexPart.Name, SDL_GPUShaderStage.Vertex, compilationStore, targetFormat, "vs");
            }
            else
            {
                vertCode = compileOrLoad(vertexPart.ProcessedSource, vertexPart.Name, SDL_GPUShaderStage.Vertex, compilationStore, targetFormat, "vs");
                fragCode = compileOrLoad(fragmentPart.ProcessedSource, fragmentPart.Name, SDL_GPUShaderStage.Fragment, compilationStore, targetFormat, "fs");
            }

            VertexShader = createGpuShader(vertCode, targetFormat, SDL_GPUShaderStage.Vertex, vertexPart.SamplerCount, (uint)VertexUniforms.Length, $"{name}.vs");
            try
            {
                FragmentShader = createGpuShader(fragCode, targetFormat, SDL_GPUShaderStage.Fragment, FragmentSamplerCount, (uint)FragmentUniforms.Length, $"{name}.fs");
            }
            catch
            {
                renderer.ReleaseShader(VertexShader);
                throw;
            }
        }

        private (byte[] Code, HashSet<uint> ActiveInputs) compileOrLoadFragmentWithInputs(SdlGpuShaderPart fragmentPart, ShaderCompilationStore store, SDL_GPUShaderFormat format)
        {
            string codeKey = ShaderCompilationStore.ComputeKey(fragmentPart.ProcessedSource, $"{format}_fs");
            string inputsKey = ShaderCompilationStore.ComputeKey(fragmentPart.ProcessedSource, $"{format}_fs_inputs");

            if (store.TryGetCachedBinary(codeKey, out byte[]? cachedCode)
                && store.TryGetCachedBinary(inputsKey, out byte[]? cachedInputs)
                && tryDecodeLocations(cachedInputs, out HashSet<uint>? activeInputs))
            {
                return (cachedCode, activeInputs);
            }

            byte[] spirv = renderer.Compiler.CompileGlslToSpirv(fragmentPart.ProcessedSource, SDL_GPUShaderStage.Fragment, fragmentPart.Name);
            HashSet<uint> inputs = SdlGpuSpirvInspector.GetActiveInputLocations(spirv);
            byte[] payload = transpileFromSpirv(spirv, format, SDL_GPUShaderStage.Fragment, fragmentPart.Name);

            store.SaveCachedBinary(codeKey, payload);
            store.SaveCachedBinary(inputsKey, encodeLocations(inputs));
            return (payload, inputs);
        }

        private byte[] compileOrLoad(string processedSource, string debugName, SDL_GPUShaderStage stage, ShaderCompilationStore store, SDL_GPUShaderFormat format, string stageTag)
        {
            string key = ShaderCompilationStore.ComputeKey(processedSource, $"{format}_{stageTag}");

            if (store.TryGetCachedBinary(key, out byte[]? cached))
                return cached;

            byte[] spirv = renderer.Compiler.CompileGlslToSpirv(processedSource, stage, debugName);
            byte[] payload = transpileFromSpirv(spirv, format, stage, debugName);

            store.SaveCachedBinary(key, payload);
            return payload;
        }

        private static byte[] transpileFromSpirv(byte[] spirv, SDL_GPUShaderFormat format, SDL_GPUShaderStage stage, string debugName) => format switch
        {
            SDL_GPUShaderFormat.Spirv => spirv,
            SDL_GPUShaderFormat.Dxil => SdlShaderCross.CompileDxilFromSpirv(spirv, stage, debugName),
            SDL_GPUShaderFormat.Dxbc => SdlShaderCross.CompileDxbcFromSpirv(spirv, stage, debugName),
            SDL_GPUShaderFormat.Msl => SdlShaderCross.TranspileMslFromSpirv(spirv, stage, debugName),
            _ => throw new NotSupportedException($"Unsupported SDL_GPU shader format: {format}"),
        };

        private static byte[] encodeLocations(HashSet<uint> locations)
        {
            byte[] bytes = new byte[4 + locations.Count * 4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, locations.Count);

            int offset = 4;
            foreach (uint loc in locations)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), loc);
                offset += 4;
            }

            return bytes;
        }

        private static bool tryDecodeLocations(byte[] bytes, out HashSet<uint> locations)
        {
            locations = null!;

            if (bytes.Length < 4)
                return false;

            int count = BinaryPrimitives.ReadInt32LittleEndian(bytes);
            if (count < 0 || bytes.Length != 4 + count * 4)
                return false;

            var set = new HashSet<uint>(count);
            for (int i = 0; i < count; i++)
                set.Add(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4 + i * 4)));

            locations = set;
            return true;
        }

        private IntPtr createGpuShader(byte[] code, SDL_GPUShaderFormat format, SDL_GPUShaderStage stage, uint numSamplers, uint numUniformBuffers, string debugName)
        {
            // SPIRV-Cross renames GLSL "main" to "main0" in MSL because "main" is reserved in Metal.
            ReadOnlySpan<byte> entrySpan = format == SDL_GPUShaderFormat.Msl ? "main0\0"u8 : "main\0"u8;

            fixed (byte* codePtr = code)
            fixed (byte* entryPtr = entrySpan)
            {
                var info = new SDL_GPUShaderCreateInfo
                {
                    CodeSize = (nuint)code.Length,
                    Code = codePtr,
                    Entrypoint = entryPtr,
                    Format = format,
                    Stage = stage,
                    NumSamplers = numSamplers,
                    NumStorageTextures = 0,
                    NumStorageBuffers = 0,
                    NumUniformBuffers = numUniformBuffers,
                    Props = 0,
                };

                return renderer.CreateShaderHandle(&info, debugName);
            }
        }

        public void Bind()
        {
            if (IsBound)
                return;

            renderer.BindShader(this);
            IsBound = true;
        }

        public void Unbind()
        {
            if (!IsBound)
                return;

            renderer.UnbindShader(this);
            IsBound = false;
        }

        public void BindUniformBlock(string blockName, IUniformBuffer buffer)
        {
            renderer.BindUniformBuffer(blockName, buffer);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref isDisposed, 1) != 0)
                return;

            renderer.ScheduleDisposal(static shader =>
            {
                shader.renderer.ReleaseShader(shader.VertexShader);
                shader.renderer.ReleaseShader(shader.FragmentShader);
            }, this);
        }
    }

    internal readonly record struct SdlGpuSpirvInterfaceType(string ScalarType, uint Components, uint Columns);

    internal static class SdlGpuSpirvInspector
    {
        private const uint spirv_magic = 0x07230203u;
        private const uint op_entry_point = 15u;
        private const uint op_type_bool = 20u;
        private const uint op_type_int = 21u;
        private const uint op_type_float = 22u;
        private const uint op_type_vector = 23u;
        private const uint op_type_matrix = 24u;
        private const uint op_type_pointer = 32u;
        private const uint op_variable = 59u;
        private const uint op_decorate = 71u;

        internal const uint STORAGE_CLASS_INPUT = 1u;
        internal const uint STORAGE_CLASS_OUTPUT = 3u;

        private const uint decoration_builtin = 11u;
        private const uint decoration_location = 30u;

        public static HashSet<uint> GetActiveInputLocations(ReadOnlySpan<byte> spirvBytes)
        {
            var iface = ReadStageInterface(spirvBytes, STORAGE_CLASS_INPUT);
            return new HashSet<uint>(iface.Keys);
        }

        public static Dictionary<uint, SdlGpuSpirvInterfaceType> ReadStageInterface(ReadOnlySpan<byte> spirvBytes, uint targetStorageClass)
        {
            if (spirvBytes.Length < 20 || spirvBytes.Length % 4 != 0)
                throw new InvalidOperationException("Invalid SPIR-V bytecode length.");

            int wordCount = spirvBytes.Length / 4;
            uint[] words = new uint[wordCount];
            for (int i = 0; i < wordCount; i++)
                words[i] = BinaryPrimitives.ReadUInt32LittleEndian(spirvBytes.Slice(i * 4, 4));

            if (words[0] != spirv_magic)
                throw new InvalidOperationException($"Invalid SPIR-V magic number: 0x{words[0]:X8}.");

            var entryInterfaceIds = new HashSet<uint>();
            var builtInIds = new HashSet<uint>();
            var locationById = new Dictionary<uint, uint>();
            var varStorageClass = new Dictionary<uint, uint>();
            var varPointerTypeId = new Dictionary<uint, uint>();

            var scalarTypes = new Dictionary<uint, string>();
            var vectorTypes = new Dictionary<uint, (uint ComponentTypeId, uint Count)>();
            var matrixTypes = new Dictionary<uint, (uint ColumnTypeId, uint Columns)>();
            var pointerTypes = new Dictionary<uint, uint>();

            int idx = 5;
            while (idx < wordCount)
            {
                uint header = words[idx];
                uint opcode = header & 0xFFFFu;
                int count = (int)(header >> 16);

                if (count <= 0 || idx + count > wordCount)
                    throw new InvalidOperationException("Truncated SPIR-V instruction stream.");

                switch (opcode)
                {
                    case op_entry_point when count >= 4:
                    {
                        int wIdx = idx + 3;
                        int end = idx + count;
                        while (wIdx < end)
                        {
                            uint w = words[wIdx++];
                            if ((w & 0xFFu) == 0 || (w & 0xFF00u) == 0 || (w & 0xFF0000u) == 0 || (w & 0xFF000000u) == 0)
                                break;
                        }

                        for (; wIdx < end; wIdx++)
                            entryInterfaceIds.Add(words[wIdx]);
                        break;
                    }

                    case op_decorate when count >= 3:
                    {
                        uint targetId = words[idx + 1];
                        uint decoration = words[idx + 2];

                        if (decoration == decoration_builtin)
                            builtInIds.Add(targetId);
                        else if (decoration == decoration_location && count >= 4)
                            locationById[targetId] = words[idx + 3];
                        break;
                    }

                    case op_type_bool when count >= 2:
                        scalarTypes[words[idx + 1]] = "bool";
                        break;

                    case op_type_int when count >= 4:
                        scalarTypes[words[idx + 1]] = words[idx + 3] != 0 ? $"i{words[idx + 2]}" : $"u{words[idx + 2]}";
                        break;

                    case op_type_float when count >= 3:
                        scalarTypes[words[idx + 1]] = $"f{words[idx + 2]}";
                        break;

                    case op_type_vector when count >= 4:
                        vectorTypes[words[idx + 1]] = (words[idx + 2], words[idx + 3]);
                        break;

                    case op_type_matrix when count >= 4:
                        matrixTypes[words[idx + 1]] = (words[idx + 2], words[idx + 3]);
                        break;

                    case op_type_pointer when count >= 4:
                        pointerTypes[words[idx + 1]] = words[idx + 3];
                        break;

                    case op_variable when count >= 4:
                        varPointerTypeId[words[idx + 2]] = words[idx + 1];
                        varStorageClass[words[idx + 2]] = words[idx + 3];
                        break;
                }

                idx += count;
            }

            var result = new Dictionary<uint, SdlGpuSpirvInterfaceType>();

            foreach (uint varId in entryInterfaceIds)
            {
                if (builtInIds.Contains(varId))
                    continue;

                if (!varStorageClass.TryGetValue(varId, out uint storageClass) || storageClass != targetStorageClass)
                    continue;

                if (!locationById.TryGetValue(varId, out uint location))
                    continue;

                result[location] = resolveType(varPointerTypeId[varId], pointerTypes, matrixTypes, vectorTypes, scalarTypes);
            }

            return result;
        }

        private static SdlGpuSpirvInterfaceType resolveType(
            uint pointerTypeId,
            Dictionary<uint, uint> pointerTypes,
            Dictionary<uint, (uint ColumnTypeId, uint Columns)> matrixTypes,
            Dictionary<uint, (uint ComponentTypeId, uint Count)> vectorTypes,
            Dictionary<uint, string> scalarTypes)
        {
            if (!pointerTypes.TryGetValue(pointerTypeId, out uint typeId))
                return new SdlGpuSpirvInterfaceType("unknown", 0, 0);

            uint columns = 1;
            if (matrixTypes.TryGetValue(typeId, out var mat))
            {
                columns = mat.Columns;
                typeId = mat.ColumnTypeId;
            }

            uint components = 1;
            if (vectorTypes.TryGetValue(typeId, out var vec))
            {
                components = vec.Count;
                typeId = vec.ComponentTypeId;
            }

            string scalar = scalarTypes.TryGetValue(typeId, out string? name) ? name : $"type#{typeId}";
            return new SdlGpuSpirvInterfaceType(scalar, components, columns);
        }
    }
}
