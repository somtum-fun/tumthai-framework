// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using osu.Framework.Graphics.Rendering;

namespace osu.Framework.Graphics.SdlGpu
{
    internal static class SdlGpuUniformBlockRegistry
    {
        public const int GLOBAL_UNIFORMS_ID = 0;

        private static readonly Lock registryLock = new Lock();
        private static readonly Dictionary<string, int> nameToId = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["g_GlobalUniforms"] = GLOBAL_UNIFORMS_ID,
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int GetOrAdd(string name)
        {
            if (ReferenceEquals(name, "g_GlobalUniforms") || name == "g_GlobalUniforms")
                return GLOBAL_UNIFORMS_ID;

            lock (registryLock)
            {
                if (!nameToId.TryGetValue(name, out int id))
                {
                    id = nameToId.Count;
                    nameToId[name] = id;
                }

                return id;
            }
        }
    }

    /// <summary>
    /// Base class with direct unmanaged pointer &amp; metadata fields so <see cref="SdlGpuRenderer"/>
    /// reads uniform state with zero virtual dispatch overhead.
    /// </summary>
    internal abstract unsafe class SdlGpuUniformBufferBase : IUniformBuffer
    {
        public const int GLOBAL_HEAD_SIZE = 128;
        public const int GLOBAL_TAIL_OFFSET = 128;
        public const int GLOBAL_TAIL_SIZE = 144;

        private static int nextId;
        public readonly int BufferId = Interlocked.Increment(ref nextId);
        public uint Version = 1;
        public uint HeadVersion = 1;
        public uint TailVersion = 1;
        public readonly int ByteSize;
        public byte* DataPtr;

        private readonly SdlGpuRenderer renderer;
        private int disposed;

        protected SdlGpuUniformBufferBase(SdlGpuRenderer renderer, int byteSize)
        {
            this.renderer = renderer;
            if (byteSize <= 0 || byteSize > 32768)
                throw new ArgumentOutOfRangeException(nameof(byteSize), "SDL_GPU uniform buffers must fit in 32 KiB.");

            ByteSize = byteSize;
            DataPtr = (byte*)NativeMemory.AllocZeroed((nuint)byteSize);
        }

        ~SdlGpuUniformBufferBase() => Dispose();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;

            // The draw thread may still be copying this buffer into the current frame.
            renderer.ScheduleDisposal(static buffer => buffer.free(), this);
            GC.SuppressFinalize(this);
        }

        private void free()
        {
            NativeMemory.Free(DataPtr);
            DataPtr = null;
        }
    }

    internal sealed unsafe class SdlGpuUniformBuffer<TData> : SdlGpuUniformBufferBase, IUniformBuffer<TData>
        where TData : unmanaged, IEquatable<TData>
    {
        private static readonly bool is_global_uniform_data = typeof(TData) == typeof(GlobalUniformData);

        public SdlGpuUniformBuffer(SdlGpuRenderer renderer)
            : base(renderer, Unsafe.SizeOf<TData>())
        {
        }

        public TData Data
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => *(TData*)DataPtr;
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set
            {
                if (is_global_uniform_data)
                {
                    byte* newPtr = (byte*)Unsafe.AsPointer(ref value);
                    bool headChanged = !new ReadOnlySpan<byte>(DataPtr, GLOBAL_HEAD_SIZE)
                        .SequenceEqual(new ReadOnlySpan<byte>(newPtr, GLOBAL_HEAD_SIZE));
                    bool tailChanged = !new ReadOnlySpan<byte>(DataPtr + GLOBAL_TAIL_OFFSET, GLOBAL_TAIL_SIZE)
                        .SequenceEqual(new ReadOnlySpan<byte>(newPtr + GLOBAL_TAIL_OFFSET, GLOBAL_TAIL_SIZE));

                    if (!headChanged && !tailChanged)
                        return;

                    if (headChanged)
                    {
                        Unsafe.CopyBlockUnaligned(DataPtr, newPtr, GLOBAL_HEAD_SIZE);
                        HeadVersion++;
                    }

                    if (tailChanged)
                    {
                        Unsafe.CopyBlockUnaligned(DataPtr + GLOBAL_TAIL_OFFSET, newPtr + GLOBAL_TAIL_OFFSET, GLOBAL_TAIL_SIZE);
                        TailVersion++;
                    }

                    Version++;
                    return;
                }

                var curSpan = new ReadOnlySpan<byte>(DataPtr, Unsafe.SizeOf<TData>());
                var newSpan = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1));
                if (curSpan.SequenceEqual(newSpan))
                    return;

                *(TData*)DataPtr = value;
                Version++;
            }
        }
    }

    internal sealed unsafe class SdlGpuShaderStorageBufferObject<TData> : SdlGpuUniformBufferBase, IShaderStorageBufferObject<TData>
        where TData : unmanaged, IEquatable<TData>
    {
        public int Size { get; }

        public SdlGpuShaderStorageBufferObject(SdlGpuRenderer renderer, int uboSize)
            : base(renderer, checked(uboSize * Unsafe.SizeOf<TData>()))
        {
            Size = uboSize;
        }

        public TData this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => new ReadOnlySpan<TData>(DataPtr, Size)[index];
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set
            {
                ref TData slot = ref new Span<TData>(DataPtr, Size)[index];
                if (slot.Equals(value))
                    return;

                slot = value;
                Version++;
            }
        }
    }
}
