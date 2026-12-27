// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using VertexComponentType = osuTK.Graphics.ES30.VertexAttribPointerType;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using osu.Framework.Graphics.Rendering.Vertices;

namespace osu.Framework.Graphics.SdlGpu
{
    internal sealed class SdlGpuVertexLayout
    {
        public readonly int Stride;
        public readonly SDL_GPUVertexAttribute[] Attributes;

        public SdlGpuVertexLayout(int stride, SDL_GPUVertexAttribute[] attributes)
        {
            Stride = stride;
            Attributes = attributes;
        }
    }

    internal static class SdlGpuVertexLayoutRegistry
    {
        private static int nextId;
        private static SdlGpuVertexLayout?[] layouts = new SdlGpuVertexLayout?[32];
        private static readonly Lock registryLock = new Lock();

        public static int Register(int stride, SDL_GPUVertexAttribute[] attributes)
        {
            lock (registryLock)
            {
                int id = checked((ushort)nextId++);

                if (id >= layouts.Length)
                    Array.Resize(ref layouts, layouts.Length * 2);

                layouts[id] = new SdlGpuVertexLayout(stride, attributes);
                return id;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SdlGpuVertexLayout Get(int id) => layouts[id]!;
    }

    internal static class SdlGpuVertexUtils<T>
        where T : unmanaged, IVertex
    {
        public static readonly int LAYOUT_ID;

        static SdlGpuVertexUtils()
        {
            var attributes = new List<SDL_GPUVertexAttribute>();
            uint location = 0;
            addAttributesRecursive(typeof(T), 0, attributes, ref location);

            LAYOUT_ID = SdlGpuVertexLayoutRegistry.Register(Unsafe.SizeOf<T>(), attributes.ToArray());
        }

        private static void addAttributesRecursive(Type type, int currentOffset, List<SDL_GPUVertexAttribute> attributes, ref uint location)
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                int fieldOffset = currentOffset + Marshal.OffsetOf(type, field.Name).ToInt32();

                if (typeof(IVertex).IsAssignableFrom(field.FieldType))
                {
                    addAttributesRecursive(field.FieldType, fieldOffset, attributes, ref location);
                }
                else if (field.IsDefined(typeof(VertexMemberAttribute), true))
                {
                    var attrib = field.GetCustomAttribute<VertexMemberAttribute>();
                    Debug.Assert(attrib != null);

                    attributes.Add(new SDL_GPUVertexAttribute
                    {
                        Location = location++,
                        BufferSlot = 0,
                        Format = toVertexElementFormat(attrib.Type, attrib.Count, attrib.Normalized),
                        Offset = (uint)fieldOffset,
                    });
                }
            }
        }

        private static SDL_GPUVertexElementFormat toVertexElementFormat(VertexComponentType type, int count, bool normalized)
        {
            return (type, count, normalized) switch
            {
                (VertexComponentType.Float, 1, _) => SDL_GPUVertexElementFormat.Float,
                (VertexComponentType.Float, 2, _) => SDL_GPUVertexElementFormat.Float2,
                (VertexComponentType.Float, 3, _) => SDL_GPUVertexElementFormat.Float3,
                (VertexComponentType.Float, 4, _) => SDL_GPUVertexElementFormat.Float4,
                (VertexComponentType.Int, 1, _) => SDL_GPUVertexElementFormat.Int,
                (VertexComponentType.Int, 2, _) => SDL_GPUVertexElementFormat.Int2,
                (VertexComponentType.Int, 3, _) => SDL_GPUVertexElementFormat.Int3,
                (VertexComponentType.Int, 4, _) => SDL_GPUVertexElementFormat.Int4,
                (VertexComponentType.UnsignedInt, 1, _) => SDL_GPUVertexElementFormat.Uint,
                (VertexComponentType.UnsignedInt, 2, _) => SDL_GPUVertexElementFormat.Uint2,
                (VertexComponentType.UnsignedInt, 3, _) => SDL_GPUVertexElementFormat.Uint3,
                (VertexComponentType.UnsignedInt, 4, _) => SDL_GPUVertexElementFormat.Uint4,
                (VertexComponentType.Byte, 2, false) => SDL_GPUVertexElementFormat.Byte2,
                (VertexComponentType.Byte, 4, false) => SDL_GPUVertexElementFormat.Byte4,
                (VertexComponentType.Byte, 2, true) => SDL_GPUVertexElementFormat.Byte2Norm,
                (VertexComponentType.Byte, 4, true) => SDL_GPUVertexElementFormat.Byte4Norm,
                (VertexComponentType.UnsignedByte, 2, false) => SDL_GPUVertexElementFormat.Ubyte2,
                (VertexComponentType.UnsignedByte, 4, false) => SDL_GPUVertexElementFormat.Ubyte4,
                (VertexComponentType.UnsignedByte, 2, true) => SDL_GPUVertexElementFormat.Ubyte2Norm,
                (VertexComponentType.UnsignedByte, 4, true) => SDL_GPUVertexElementFormat.Ubyte4Norm,
                (VertexComponentType.Short, 2, false) => SDL_GPUVertexElementFormat.Short2,
                (VertexComponentType.Short, 4, false) => SDL_GPUVertexElementFormat.Short4,
                (VertexComponentType.Short, 2, true) => SDL_GPUVertexElementFormat.Short2Norm,
                (VertexComponentType.Short, 4, true) => SDL_GPUVertexElementFormat.Short4Norm,
                (VertexComponentType.UnsignedShort, 2, false) => SDL_GPUVertexElementFormat.Ushort2,
                (VertexComponentType.UnsignedShort, 4, false) => SDL_GPUVertexElementFormat.Ushort4,
                (VertexComponentType.UnsignedShort, 2, true) => SDL_GPUVertexElementFormat.Ushort2Norm,
                (VertexComponentType.UnsignedShort, 4, true) => SDL_GPUVertexElementFormat.Ushort4Norm,
                (VertexComponentType.HalfFloat, 2, _) => SDL_GPUVertexElementFormat.Half2,
                (VertexComponentType.HalfFloat, 4, _) => SDL_GPUVertexElementFormat.Half4,
                _ => throw new ArgumentOutOfRangeException(nameof(type), $"Unsupported vertex member format: {type} x {count} (normalized={normalized})"),
            };
        }
    }
}
