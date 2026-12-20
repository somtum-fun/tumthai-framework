// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.
// Optimisation concept credited to Morasooma (https://github.com/morasooma/mosu) / GooGuTeam.

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace osu.Framework.IO.Stores
{
    /// <summary>
    /// Thread-safe, byte-bounded LRU memory cache for decompressed alpha-channel font pages used by <see cref="RawCachingGlyphStore"/>.
    /// Eliminates repeated per-glyph synchronous file seek/read syscalls when multiple glyphs share the same font sheet.
    /// </summary>
    internal sealed class RawFontPageMemoryCache
    {
        internal static readonly RawFontPageMemoryCache Shared = new RawFontPageMemoryCache(
            totalBudgetBytes: RuntimeInfo.IsMobile ? 8 * 1024 * 1024 : 24 * 1024 * 1024,
            maxPageBytes: 4 * 1024 * 1024);

        private readonly int totalBudgetBytes;
        private readonly int maxPageBytes;
        private readonly object cacheLock = new object();
        private readonly Dictionary<string, LinkedListNode<Entry>> lookup = new Dictionary<string, LinkedListNode<Entry>>();
        private readonly LinkedList<Entry> lruOrder = new LinkedList<Entry>();
        private int totalBytes;

        internal RawFontPageMemoryCache(int totalBudgetBytes, int maxPageBytes = 4 * 1024 * 1024)
        {
            this.totalBudgetBytes = totalBudgetBytes;
            this.maxPageBytes = maxPageBytes <= 0 ? totalBudgetBytes : maxPageBytes;
        }

        internal int TotalBytes
        {
            get
            {
                lock (cacheLock)
                    return totalBytes;
            }
        }

        internal bool AcceptsSize(int byteCount) => byteCount > 0 && byteCount <= maxPageBytes && byteCount <= totalBudgetBytes;

        internal bool TryGet(string pageKey, [NotNullWhen(true)] out byte[]? alphaData)
        {
            lock (cacheLock)
            {
                if (!lookup.TryGetValue(pageKey, out var node))
                {
                    alphaData = null;
                    return false;
                }

                lruOrder.Remove(node);
                lruOrder.AddFirst(node);
                alphaData = node.Value.AlphaData;
                return true;
            }
        }

        internal byte[] GetOrStore(string pageKey, byte[] alphaData)
        {
            if (!AcceptsSize(alphaData.Length))
                return alphaData;

            lock (cacheLock)
            {
                if (lookup.TryGetValue(pageKey, out var existing))
                {
                    lruOrder.Remove(existing);
                    lruOrder.AddFirst(existing);
                    return existing.Value.AlphaData;
                }

                while (totalBytes + alphaData.Length > totalBudgetBytes && lruOrder.Last != null)
                {
                    var evicted = lruOrder.Last;
                    lruOrder.RemoveLast();
                    lookup.Remove(evicted.Value.PageKey);
                    totalBytes -= evicted.Value.AlphaData.Length;
                }

                var added = lruOrder.AddFirst(new Entry(pageKey, alphaData));
                lookup.Add(pageKey, added);
                totalBytes += alphaData.Length;
                return alphaData;
            }
        }

        private readonly record struct Entry(string PageKey, byte[] AlphaData);
    }
}
