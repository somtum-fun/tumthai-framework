// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.SdlGpu;
using osu.Framework.Graphics.Shaders;
using osu.Framework.IO.Stores;

namespace osu.Framework.Tests.Shaders
{
    [TestFixture]
    public class TestSdlGpuShaderStageLinkage
    {
        private static readonly (string Vertex, string Fragment)[] framework_shader_pairs =
        {
            (VertexShaderDescriptor.TEXTURE_2, FragmentShaderDescriptor.TEXTURE),
            (VertexShaderDescriptor.TEXTURE_2, FragmentShaderDescriptor.BLUR),
            (VertexShaderDescriptor.TEXTURE_2, FragmentShaderDescriptor.GRAYSCALE),
            (VertexShaderDescriptor.TEXTURE_2, FragmentShaderDescriptor.VIDEO),
            (VertexShaderDescriptor.TEXTURE_2, "FastCircle"),
            (VertexShaderDescriptor.TEXTURE_2, "CircularBlob"),
            (VertexShaderDescriptor.TEXTURE_2, "CircularProgress"),
            (VertexShaderDescriptor.TEXTURE_2, "HueSelectorBackground"),
            (VertexShaderDescriptor.TEXTURE_2, "SaturationSelectorBackground"),
            (VertexShaderDescriptor.TEXTURE_2, "Path"),
            (VertexShaderDescriptor.TEXTURE_2, "TextureChannels"),
            (VertexShaderDescriptor.TEXTURE_3, FragmentShaderDescriptor.TEXTURE),
            ("PathPrepass", "PathPrepass"),
        };

        [Test]
        public void TestSpecializedVertexOutputsMatchFragmentInputsForAllFrameworkPairs()
        {
            var store = new ShaderResourceStoreAdapter(new NamespacedResourceStore<byte[]>(new DllResourceStore(typeof(Game).Assembly), @"Resources/Shaders"));
            using var compiler = new ShadercCompiler();

            foreach (var (vertexName, fragmentName) in framework_shader_pairs)
            {
                var vertexPart = new SdlGpuShaderPart(store, vertexName, store.GetRawData($"sh_{vertexName}.vs"), ShaderPartType.Vertex);
                var fragmentPart = new SdlGpuShaderPart(store, fragmentName, store.GetRawData($"sh_{fragmentName}.fs"), ShaderPartType.Fragment);

                byte[] fragSpirv = compiler.CompileGlslToSpirv(fragmentPart.ProcessedSource, SDL_GPUShaderStage.Fragment, $"{fragmentName}.fs");
                var fragInputs = SdlGpuSpirvInspector.ReadStageInterface(fragSpirv, SdlGpuSpirvInspector.STORAGE_CLASS_INPUT);

                string specializedVertSource = SdlGpuShaderPart.SpecializeVertexOutputs(vertexPart.ProcessedSource, new HashSet<uint>(fragInputs.Keys));
                byte[] vertSpirv = compiler.CompileGlslToSpirv(specializedVertSource, SDL_GPUShaderStage.Vertex, $"{vertexName}.vs");
                var vertOutputs = SdlGpuSpirvInspector.ReadStageInterface(vertSpirv, SdlGpuSpirvInspector.STORAGE_CLASS_OUTPUT);

                Assert.That(vertOutputs.Keys.OrderBy(k => k), Is.EqualTo(fragInputs.Keys.OrderBy(k => k)),
                    $"Stage location set mismatch for '{vertexName}/{fragmentName}'.");

                foreach (var (location, fragType) in fragInputs)
                {
                    Assert.That(vertOutputs[location], Is.EqualTo(fragType),
                        $"Stage type mismatch at location {location} for '{vertexName}/{fragmentName}'.");
                }
            }
        }

        [Test]
        public void TestBlurAndGrayscaleDropUnusedTexture2DOutputs()
        {
            var store = new ShaderResourceStoreAdapter(new NamespacedResourceStore<byte[]>(new DllResourceStore(typeof(Game).Assembly), @"Resources/Shaders"));
            using var compiler = new ShadercCompiler();

            var vertexPart = new SdlGpuShaderPart(store, VertexShaderDescriptor.TEXTURE_2, store.GetRawData("sh_Texture2D.vs"), ShaderPartType.Vertex);
            byte[] unspecializedVertSpirv = compiler.CompileGlslToSpirv(vertexPart.ProcessedSource, SDL_GPUShaderStage.Vertex, "Texture2D.vs");
            var unspecializedOutputs = SdlGpuSpirvInspector.ReadStageInterface(unspecializedVertSpirv, SdlGpuSpirvInspector.STORAGE_CLASS_OUTPUT);
            Assert.That(unspecializedOutputs.Keys.OrderBy(k => k), Is.EqualTo(new uint[] { 0, 1, 2, 3, 4 }));

            foreach (string fragmentName in new[] { FragmentShaderDescriptor.BLUR, FragmentShaderDescriptor.GRAYSCALE })
            {
                var fragmentPart = new SdlGpuShaderPart(store, fragmentName, store.GetRawData($"sh_{fragmentName}.fs"), ShaderPartType.Fragment);
                byte[] fragSpirv = compiler.CompileGlslToSpirv(fragmentPart.ProcessedSource, SDL_GPUShaderStage.Fragment, $"{fragmentName}.fs");
                var fragInputs = SdlGpuSpirvInspector.ReadStageInterface(fragSpirv, SdlGpuSpirvInspector.STORAGE_CLASS_INPUT);

                Assert.That(fragInputs.Keys.OrderBy(k => k), Is.EqualTo(new uint[] { 2 }));

                string specialized = SdlGpuShaderPart.SpecializeVertexOutputs(vertexPart.ProcessedSource, new HashSet<uint>(fragInputs.Keys));
                byte[] vertSpirv = compiler.CompileGlslToSpirv(specialized, SDL_GPUShaderStage.Vertex, $"Texture2D_{fragmentName}.vs");
                var vertOutputs = SdlGpuSpirvInspector.ReadStageInterface(vertSpirv, SdlGpuSpirvInspector.STORAGE_CLASS_OUTPUT);

                Assert.That(vertOutputs.Keys.OrderBy(k => k), Is.EqualTo(new uint[] { 2 }));
                Assert.That(vertOutputs[2], Is.EqualTo(fragInputs[2]));
            }
        }

        [Test]
        public void TestAlphaBlendFactorAvoidsColorFactors()
        {
            Assert.That(SdlGpuPipelineKey.ToAlphaBlendFactor(BlendingType.SrcColor), Is.EqualTo(SDL_GPUBlendFactor.SrcAlpha));
            Assert.That(SdlGpuPipelineKey.ToAlphaBlendFactor(BlendingType.OneMinusSrcColor), Is.EqualTo(SDL_GPUBlendFactor.OneMinusSrcAlpha));
            Assert.That(SdlGpuPipelineKey.ToAlphaBlendFactor(BlendingType.DstColor), Is.EqualTo(SDL_GPUBlendFactor.DstAlpha));
            Assert.That(SdlGpuPipelineKey.ToAlphaBlendFactor(BlendingType.OneMinusDstColor), Is.EqualTo(SDL_GPUBlendFactor.OneMinusDstAlpha));
        }

        private sealed class ShaderResourceStoreAdapter : IShaderStore
        {
            private readonly IResourceStore<byte[]> inner;

            public ShaderResourceStoreAdapter(IResourceStore<byte[]> inner)
            {
                this.inner = inner;
            }

            public byte[]? GetRawData(string fileName) => inner.Get(fileName);
        }
    }
}
