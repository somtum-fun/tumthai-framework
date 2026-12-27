// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Shaders;

namespace osu.Framework.Graphics.SdlGpu
{
    internal enum SdlGpuGlobalSlice : byte
    {
        Full = 0,
        Head = 1,
        Tail = 2,
    }

    internal readonly struct SdlGpuUniformSlotBinding
    {
        public readonly int BlockId;
        public readonly uint Slot;
        public readonly SdlGpuGlobalSlice GlobalSlice;

        public SdlGpuUniformSlotBinding(int blockId, uint slot, SdlGpuGlobalSlice globalSlice = SdlGpuGlobalSlice.Full)
        {
            BlockId = blockId;
            Slot = slot;
            GlobalSlice = globalSlice;
        }
    }

    internal sealed class SdlGpuShaderPart : IShaderPart
    {
        private static readonly Regex include_pattern = new Regex(@"^\s*#\s*include\s+[""<](.*)["">]", RegexOptions.Compiled);
        private static readonly Regex set_pattern = new Regex(@"\bset\s*=\s*(-?\d+)", RegexOptions.Compiled);
        private static readonly Regex texture_decl_pattern = new Regex(@"^\s*layout\s*\(([^\)]*)\)\s*uniform\s+((?:(?:lowp|mediump|highp)\s+)?)texture2D\s+(\w+)\s*;", RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex sampler_decl_pattern = new Regex(@"^\s*layout\s*\(([^\)]*)\)\s*uniform\s+(?:(?:lowp|mediump|highp)\s+)?sampler\s+(\w+)\s*;", RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex sampler_parameters_pattern = new Regex(@"\btexture2D\s+(\w+)\s*,\s*(?:(?:lowp|mediump|highp)\s+)?sampler\s+\w+\b", RegexOptions.Compiled);
        private static readonly Regex sampler_constructor_pattern = new Regex(@"\bsampler2D\s*\(\s*(\w+)\s*,\s*\w+\s*\)", RegexOptions.Compiled);
        private static readonly Regex ubo_block_pattern = new Regex(@"layout\s*\(([^\)]*)\)\s*uniform\s+(\w+)\s*\{([^\}]*)\}\s*(\w*)\s*;", RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex block_comment_pattern = new Regex(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex line_comment_pattern = new Regex(@"//[^\n]*", RegexOptions.Compiled);
        private static readonly Regex main_func_pattern = new Regex(@"void\s+main\s*\(([^\)]*)\)", RegexOptions.Compiled);
        private static readonly Regex stage_output_decl_pattern = new Regex(@"(^|[;{}\r\n][ \t]*)layout\s*\(([^\)]*)\)\s*((?:(?:flat|smooth|noperspective|centroid|sample)\s+)*)out\s+([^;]+;)", RegexOptions.Compiled);
        private static readonly Regex location_pattern = new Regex(@"\blocation\s*=\s*(\d+)\b", RegexOptions.Compiled);

        private static readonly string[] global_head_members =
        {
            "g_BackbufferDraw",
            "g_IsDepthRangeZeroToOne",
            "g_IsClipSpaceYInverted",
            "g_IsUvOriginTopLeft",
            "g_ProjMatrix",
            "g_ToMaskingSpace",
        };

        private static readonly string[] global_tail_members =
        {
            "g_IsMasking",
            "g_CornerRadius",
            "g_CornerExponent",
            "g_MaskingRect",
            "g_BorderThickness",
            "g_BorderColour",
            "g_MaskingBlendRange",
            "g_AlphaExponent",
            "g_EdgeOffset",
            "g_DiscardInner",
            "g_InnerCornerRadius",
            "g_WrapModeS",
            "g_WrapModeT",
        };

        private const string global_head_block_body = @"
    bool g_BackbufferDraw;
    bool g_IsDepthRangeZeroToOne;
    bool g_IsClipSpaceYInverted;
    bool g_IsUvOriginTopLeft;
    mat4 g_ProjMatrix;
    mat3 g_ToMaskingSpace;
";

        private const string global_tail_block_body = @"
    bool g_IsMasking;
    highp float g_CornerRadius;
    highp float g_CornerExponent;
    highp vec4 g_MaskingRect;
    highp float g_BorderThickness;
    lowp mat4 g_BorderColour;
    mediump float g_MaskingBlendRange;
    lowp float g_AlphaExponent;
    highp vec2 g_EdgeOffset;
    bool g_DiscardInner;
    highp float g_InnerCornerRadius;
    int g_WrapModeS;
    int g_WrapModeT;
";

        public readonly string Name;
        public readonly ShaderPartType Type;
        public readonly string ProcessedSource;
        public readonly uint SamplerCount;
        public readonly SdlGpuUniformSlotBinding[] UniformBindings;

        public SdlGpuShaderPart(IShaderStore store, string name, byte[]? rawData, ShaderPartType partType)
        {
            Name = name;
            Type = partType;

            string header = string.Empty;
            string body = "#define OSU_GRAPHICS_NO_SSBO\n" + loadFile(store, rawData, true, partType, ref header);

            if (partType == ShaderPartType.Fragment)
            {
                body = body.Replace("{{ fragment_output_layout }}", string.Empty)
                           .Replace("{{ fragment_output_assignment }}", string.Empty);
            }

            // Ignore commented declarations before assigning sampler and uniform slots.
            body = line_comment_pattern.Replace(block_comment_pattern.Replace(body, " "), string.Empty);

            int samplerSet = partType == ShaderPartType.Vertex ? 0 : 2;
            int uniformSet = partType == ShaderPartType.Vertex ? 1 : 3;

            // Collect separate sampler declarations keyed by original set.
            var samplersBySet = new Dictionary<int, string>();

            foreach (Match m in sampler_decl_pattern.Matches(body))
            {
                var setMatch = set_pattern.Match(m.Groups[1].Value);
                if (setMatch.Success)
                {
                    int origSet = int.Parse(setMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                    samplersBySet[origSet] = m.Groups[2].Value;
                }
            }

            // Collect texture2D declarations sorted by original set to preserve osu! texture unit ordering.
            var texDecls = new List<(int OrigSet, string TexName, string? SampName)>();

            foreach (Match m in texture_decl_pattern.Matches(body))
            {
                var setMatch = set_pattern.Match(m.Groups[1].Value);
                int origSet = setMatch.Success ? int.Parse(setMatch.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
                string texName = m.Groups[3].Value;
                samplersBySet.TryGetValue(origSet, out string? sampName);
                texDecls.Add((origSet, texName, sampName));
            }

            texDecls.Sort((a, b) => a.OrigSet.CompareTo(b.OrigSet));

            var texToSlot = new Dictionary<string, uint>(StringComparer.Ordinal);
            for (int i = 0; i < texDecls.Count; i++)
                texToSlot[texDecls[i].TexName] = (uint)i;

            SamplerCount = (uint)texDecls.Count;
            if (SamplerCount > SdlGpuRenderer.MAX_TEXTURE_UNITS || (partType == ShaderPartType.Vertex && SamplerCount != 0))
                throw new NotSupportedException($"Shader '{name}' requires {SamplerCount} unsupported {partType} sampler bindings.");

            // Replace texture2D declarations with combined sampler2D in SDL_GPU's required set/binding.
            body = texture_decl_pattern.Replace(body, m =>
            {
                string prec = m.Groups[2].Value;
                string texName = m.Groups[3].Value;
                uint slot = texToSlot[texName];
                return $"layout(set = {samplerSet}, binding = {slot}) uniform {prec}sampler2D {texName};";
            });

            // Combine texture and sampler parameters in helper functions as well as globals.
            body = sampler_decl_pattern.Replace(body, string.Empty);
            body = sampler_parameters_pattern.Replace(body, "sampler2D $1");
            body = sampler_constructor_pattern.Replace(body, "$1");

            foreach (var decl in texDecls)
            {
                if (!string.IsNullOrEmpty(decl.SampName))
                    body = Regex.Replace(body, $@"\b{decl.TexName}\s*,\s*{decl.SampName}\b", decl.TexName);
            }

            // Rewrite all uniform blocks to SDL_GPU's uniform set (1 for VS, 3 for FS) with consecutive bindings starting at 0.
            // Omit unused globals and keep the 128-byte head and 144-byte tail independently addressable.
            string nonUboCode = ubo_block_pattern.Replace(body, string.Empty);

            var uboList = new List<SdlGpuUniformSlotBinding>();
            uint nextUboSlot = 0;

            body = ubo_block_pattern.Replace(body, m =>
            {
                string blockName = m.Groups[2].Value;
                string blockBody = m.Groups[3].Value;
                string instanceName = m.Groups[4].Value;

                if (blockName == "g_GlobalUniforms" && string.IsNullOrEmpty(instanceName))
                {
                    bool usesHead = anyIdentifierUsed(nonUboCode, global_head_members);
                    bool usesTail = anyIdentifierUsed(nonUboCode, global_tail_members);

                    if (!usesHead && !usesTail)
                        return string.Empty;

                    uint slot = nextUboSlot++;
                    SdlGpuGlobalSlice slice;
                    string emittedBody;

                    if (usesHead && !usesTail)
                    {
                        slice = SdlGpuGlobalSlice.Head;
                        emittedBody = global_head_block_body;
                    }
                    else if (!usesHead && usesTail)
                    {
                        slice = SdlGpuGlobalSlice.Tail;
                        emittedBody = global_tail_block_body;
                    }
                    else
                    {
                        slice = SdlGpuGlobalSlice.Full;
                        emittedBody = blockBody;
                    }

                    uboList.Add(new SdlGpuUniformSlotBinding(SdlGpuUniformBlockRegistry.GLOBAL_UNIFORMS_ID, slot, slice));
                    return $"layout(std140, set = {uniformSet}, binding = {slot}) uniform {blockName} {{{emittedBody}}};";
                }

                uint otherSlot = nextUboSlot++;
                int blockId = SdlGpuUniformBlockRegistry.GetOrAdd(blockName);
                uboList.Add(new SdlGpuUniformSlotBinding(blockId, otherSlot, SdlGpuGlobalSlice.Full));
                string instSuffix = string.IsNullOrEmpty(instanceName) ? string.Empty : $" {instanceName}";
                return $"layout(std140, set = {uniformSet}, binding = {otherSlot}) uniform {blockName} {{{blockBody}}}{instSuffix};";
            });

            if (uboList.Count > SdlGpuRenderer.MAX_UNIFORM_SLOTS)
                throw new NotSupportedException($"Shader '{name}' exceeds the SDL_GPU limit of {SdlGpuRenderer.MAX_UNIFORM_SLOTS} uniform buffers per stage.");

            UniformBindings = uboList.ToArray();
            ProcessedSource = header + '\n' + body;
        }

        internal static string SpecializeVertexOutputs(string vertexSource, IReadOnlySet<uint> activeFragmentInputLocations)
        {
            return stage_output_decl_pattern.Replace(vertexSource, match =>
            {
                var locationMatch = location_pattern.Match(match.Groups[2].Value);
                if (!locationMatch.Success)
                    return match.Value;

                uint location = uint.Parse(locationMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                if (activeFragmentInputLocations.Contains(location))
                    return match.Value;

                // Demote unused stage output into a plain global variable so assignments in main()
                // remain valid GLSL and shaderc dead-code-eliminates them before DXC signature packing.
                return match.Groups[1].Value + match.Groups[4].Value;
            });
        }

        private static bool anyIdentifierUsed(string code, string[] identifiers)
        {
            for (int i = 0; i < identifiers.Length; i++)
            {
                if (Regex.IsMatch(code, $@"\b{identifiers[i]}\b"))
                    return true;
            }

            return false;
        }

        private static string loadFile(IShaderStore store, byte[]? bytes, bool mainFile, ShaderPartType partType, ref string header)
        {
            if (bytes == null)
                return string.Empty;

            var builder = new StringBuilder();

            if (mainFile)
            {
                builder.AppendLine(loadFile(store, store.GetRawData("Internal/sh_Compatibility.h"), false, partType, ref header));
                builder.AppendLine(loadFile(store, store.GetRawData("Internal/sh_GlobalUniforms.h"), false, partType, ref header));
            }

            using var ms = new MemoryStream(bytes);
            using var sr = new StreamReader(ms);

            while (sr.Peek() != -1)
            {
                string? line = sr.ReadLine();

                if (string.IsNullOrEmpty(line))
                {
                    builder.AppendLine(line);
                    continue;
                }

                if (line.StartsWith("#version", StringComparison.Ordinal))
                {
                    header = line + '\n' + header;
                    continue;
                }

                if (line.StartsWith("#extension", StringComparison.Ordinal))
                {
                    header += line + '\n';
                    continue;
                }

                Match includeMatch = include_pattern.Match(line);

                if (includeMatch.Success)
                {
                    string includeName = includeMatch.Groups[1].Value.Trim();
                    builder.AppendLine(loadFile(store, store.GetRawData(includeName), false, partType, ref header));
                }
                else
                {
                    builder.AppendLine(line);
                }
            }

            string output = builder.ToString();

            if (!mainFile)
                return output;

            string outputCode = loadFile(store, store.GetRawData($"Internal/sh_{partType}_Output.h"), false, partType, ref header);

            if (!string.IsNullOrEmpty(outputCode))
            {
                const string real_main_name = "__internal_real_main";

                outputCode = outputCode.Replace("{{ real_main }}", real_main_name);
                output = main_func_pattern.Replace(output, $"void {real_main_name}()") + outputCode + '\n';
            }

            return output;
        }

        public void Dispose()
        {
        }
    }
}
