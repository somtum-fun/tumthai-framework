// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using osu.Framework.Graphics.OpenGL.Buffers;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Rendering.Vertices;
using osu.Framework.Statistics;

namespace osu.Framework.Graphics.OpenGL.Batches
{
    internal abstract class GLVertexBatch<T> : IVertexBatch<T>
        where T : unmanaged, IEquatable<T>, IVertex
    {
        private const int vertex_buffer_count = 3;

        private readonly List<GLVertexBuffer<T>>[] vertexBuffers = new List<GLVertexBuffer<T>>[FrameworkEnvironment.VertexBufferCount ?? vertex_buffer_count];

        private ulong cachedFrameIndex = ulong.MaxValue;
        private List<GLVertexBuffer<T>>? cachedFrameBuffers;

        private List<GLVertexBuffer<T>> currentVertexBuffers
        {
            get
            {
                ulong frameIndex = renderer.FrameIndex;
                if (frameIndex != cachedFrameIndex)
                {
                    cachedFrameIndex = frameIndex;
                    cachedFrameBuffers = vertexBuffers[frameIndex % (ulong)vertexBuffers.Length];
                }

                return cachedFrameBuffers!;
            }
        }

        /// <summary>
        /// The number of primitives/vertices configured for each VertexBuffer.
        /// </summary>
        public int Size { get; }

        private int changeBeginIndex = -1;
        private int changeEndIndex = -1;

        private int currentBufferIndex;
        private int currentVertexIndex;
        private int currentDrawIndex;

        private readonly GLRenderer renderer;

        protected GLVertexBatch(GLRenderer renderer, int bufferSize, int maxBuffers)
        {
            Size = bufferSize;
            this.renderer = renderer;

            AddAction = Add;

            for (int i = 0; i < vertexBuffers.Length; i++)
                vertexBuffers[i] = new List<GLVertexBuffer<T>>();
        }

        #region Disposal

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected void Dispose(bool disposing)
        {
            if (disposing)
            {
                for (int i = 0; i < vertexBuffers.Length; i++)
                {
                    foreach (GLVertexBuffer<T> vbo in vertexBuffers[i])
                        vbo.Dispose();
                }
            }
        }

        #endregion

        void IVertexBatch.ResetCounters()
        {
            changeBeginIndex = -1;
            currentBufferIndex = 0;
            currentVertexIndex = 0;
            currentDrawIndex = 0;
        }

        protected abstract GLVertexBuffer<T> CreateVertexBuffer(GLRenderer renderer);

        /// <summary>
        /// Adds a vertex to this <see cref="GLVertexBatch{T}"/>.
        /// </summary>
        /// <param name="v">The vertex to add.</param>
        public void Add(T v)
        {
            if (!ReferenceEquals(renderer.ActiveBatch, this))
                renderer.SetActiveBatch(this);

            var buffers = currentVertexBuffers;

            if (currentBufferIndex < buffers.Count && currentVertexIndex >= buffers[currentBufferIndex].Size)
            {
                Draw();
                FrameStatistics.Increment(StatisticsCounterType.VBufOverflow);

                currentBufferIndex++;
                currentVertexIndex = 0;
                currentDrawIndex = 0;
            }

            // currentBufferIndex may change after Draw() above, so this cannot be in an else-condition
            while (currentBufferIndex >= buffers.Count)
                buffers.Add(CreateVertexBuffer(renderer));

            var buffer = buffers[currentBufferIndex];

            if (buffer.SetVertex(currentVertexIndex, v))
            {
                if (changeBeginIndex == -1)
                    changeBeginIndex = currentVertexIndex;

                changeEndIndex = currentVertexIndex + 1;
            }

            ++currentVertexIndex;
        }

        /// <summary>
        /// Adds a vertex to this <see cref="GLVertexBatch{T}"/>.
        /// This is a cached delegate of <see cref="Add"/> that should be used in memory-critical locations such as <see cref="DrawNode"/>s.
        /// </summary>
        public Action<T> AddAction { get; private set; }

        public int Draw()
        {
            int countToDraw = currentVertexIndex - currentDrawIndex;
            int drawStartIndex = currentDrawIndex;
            currentDrawIndex = currentVertexIndex;

            if (countToDraw == 0)
                return 0;

            GLVertexBuffer<T> vertexBuffer = currentVertexBuffers[currentBufferIndex];
            if (changeBeginIndex >= 0)
                vertexBuffer.UpdateRange(changeBeginIndex, changeEndIndex);

            vertexBuffer.DrawRange(drawStartIndex, currentVertexIndex);
            changeBeginIndex = -1;

            return countToDraw;
        }
    }
}
