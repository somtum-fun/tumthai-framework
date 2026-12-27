// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Runtime.CompilerServices;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Rendering.Vertices;

namespace osu.Framework.Graphics.SdlGpu
{
    /// <summary>
    /// Zero-copy vertex batch that caches a direct write pointer into <see cref="SdlGpuRenderer"/>'s
    /// frame vertex stream, eliminating intermediate CPU arrays, per-batch GPU buffers, and per-vertex indirection.
    /// </summary>
    internal sealed unsafe class SdlGpuVertexBatch<TVertex> : IVertexBatch<TVertex>
        where TVertex : unmanaged, IEquatable<TVertex>, IVertex
    {
        private readonly SdlGpuRenderer renderer;
        private readonly int maxVertices;
        private readonly PrimitiveTopology topology;
        private readonly bool isQuad;

        private TVertex* writePtr;
        private int currentStartByteOffset;
        private int currentChunkIndex;
        private int currentVertexCount;

        public Action<TVertex> AddAction { get; }
        public int Size => maxVertices;

        public SdlGpuVertexBatch(SdlGpuRenderer renderer, int vertexCapacity, PrimitiveTopology topology, bool isQuad)
        {
            this.renderer = renderer;
            maxVertices = vertexCapacity;
            this.topology = topology;
            this.isQuad = isQuad;
            AddAction = Add;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(TVertex vertex)
        {
            if (currentVertexCount == 0)
                beginSlice();

            *writePtr++ = vertex;
            if (++currentVertexCount == maxVertices)
                Draw();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void beginSlice()
        {
            renderer.SetActiveBatch(this);
            writePtr = (TVertex*)renderer.BeginVertexSlice(Unsafe.SizeOf<TVertex>(), maxVertices, out currentChunkIndex, out currentStartByteOffset);
        }

        public int Draw()
        {
            int count = currentVertexCount;
            if (count == 0)
                return 0;

            currentVertexCount = 0;

            int stride = Unsafe.SizeOf<TVertex>();
            renderer.CommitVertexBytes(count * stride);

            int vertexStart = currentStartByteOffset / stride;
            renderer.SetPendingDrawVertexInfo(SdlGpuVertexUtils<TVertex>.LAYOUT_ID, currentChunkIndex, isQuad);
            renderer.DrawVertices(topology, vertexStart, count);

            return isQuad ? (count >> 2) * IRenderer.INDICES_PER_QUAD : count;
        }

        public void ResetCounters()
        {
            currentVertexCount = 0;
        }

        public void Dispose()
        {
        }
    }
}
