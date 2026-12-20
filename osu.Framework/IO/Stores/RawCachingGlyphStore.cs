// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.
// Optimisation concept credited to Morasooma (https://github.com/morasooma/mosu) / GooGuTeam.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using osu.Framework.Development;
using osu.Framework.Extensions;
using osu.Framework.Extensions.ObjectExtensions;
using osu.Framework.Graphics.Textures;
using osu.Framework.Platform;
using SharpFNT;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.PixelFormats;

namespace osu.Framework.IO.Stores
{
    /// <summary>
    /// A glyph store which caches font sprite sheets as raw pixels to disk on first use.
    /// </summary>
    /// <remarks>
    /// This results in memory efficient lookups with good performance on solid state backed devices.
    /// Consider <see cref="TimedExpiryGlyphStore"/> if disk IO is limited and memory usage is not an issue.
    /// </remarks>
    public class RawCachingGlyphStore : GlyphStore
    {
        /// <summary>
        /// A storage backing to be used for storing decompressed glyph sheets.
        /// </summary>
        internal Storage? CacheStorage { get; set; }

        private readonly Dictionary<string, Stream> pageStreamHandles = new Dictionary<string, Stream>();

        private readonly Dictionary<int, PageInfo> pageLookup = new Dictionary<int, PageInfo>();

        private bool isDisposed;

        internal RawFontPageMemoryCache PageMemoryCache { get; set; } = RawFontPageMemoryCache.Shared;

        public RawCachingGlyphStore(ResourceStore<byte[]> store, string? assetName = null, IResourceStore<TextureUpload>? textureLoader = null)
            : base(store, assetName, textureLoader)
        {
        }

        protected override TextureUpload LoadCharacter(Character character)
        {
            if (CacheStorage == null)
                throw new InvalidOperationException($"{nameof(CacheStorage)} should be set before requesting characters.");

            // Use simple global locking for the time being.
            // If necessary, a per-lookup-key (page number) locking mechanism could be implemented similar to TextureStore.
            lock (pageLookup)
            {
                ObjectDisposedException.ThrowIf(isDisposed, this);

                if (!pageLookup.TryGetValue(character.Page, out var pageInfo))
                    pageInfo = createCachedPageInfo(character.Page);

                return createTextureUpload(character, pageInfo);
            }
        }

        /// <summary>
        /// Pre-loads raw alpha font sheets referenced by <paramref name="characters"/> into <see cref="PageMemoryCache"/>
        /// on a background thread without allocating GPU textures or atlas slots.
        /// </summary>
        internal int WarmupPagesForCharacters(ReadOnlySpan<char> characters, int remainingBudgetBytes, HashSet<string> warmedPageKeys, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (ThreadSafety.IsUpdateThread || CacheStorage == null || remainingBudgetBytes <= 0 || characters.IsEmpty)
                return 0;

            var font = Font;
            if (font == null)
                return 0;

            long declaredMaxPageBytes = (long)font.Common.ScaleWidth * font.Common.ScaleHeight;
            if (declaredMaxPageBytes <= 0 || declaredMaxPageBytes > remainingBudgetBytes)
                return 0;

            var neededPages = new HashSet<int>();

            foreach (char ch in characters)
            {
                if (font.Characters.TryGetValue(ch, out var glyph))
                    neededPages.Add(glyph.Page);
            }

            if (neededPages.Count == 0)
                return 0;

            int warmedBytes = 0;

            lock (pageLookup)
            {
                ObjectDisposedException.ThrowIf(isDisposed, this);

                foreach (int pageIndex in neededPages)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (declaredMaxPageBytes > remainingBudgetBytes - warmedBytes)
                        break;

                    if (!pageLookup.TryGetValue(pageIndex, out var pageInfo))
                        pageInfo = createCachedPageInfo(pageIndex);

                    int pageBytes = checked(pageInfo.Size.Width * pageInfo.Size.Height);
                    if (!PageMemoryCache.AcceptsSize(pageBytes) || pageBytes > remainingBudgetBytes - warmedBytes || warmedPageKeys.Contains(pageInfo.Filename))
                        continue;

                    if (!PageMemoryCache.TryGet(pageInfo.Filename, out _))
                    {
                        using var stream = CacheStorage.GetStream(pageInfo.Filename);
                        byte[] data = new byte[pageBytes];
                        stream.ReadExactly(data);
                        cancellationToken.ThrowIfCancellationRequested();
                        PageMemoryCache.GetOrStore(pageInfo.Filename, data);
                    }

                    warmedPageKeys.Add(pageInfo.Filename);
                    warmedBytes += pageBytes;
                }
            }

            return warmedBytes;
        }

        private PageInfo createCachedPageInfo(int page)
        {
            Debug.Assert(CacheStorage != null);

            string filename = GetFilenameForPage(page);

            using (var stream = Store.GetStream(filename))
            {
                // The md5 of the original (compressed png) content.
                string streamMd5 = stream.ComputeMD5Hash();

                // The md5 of the access filename, including font name and page number.
                string filenameMd5 = filename.ComputeMD5Hash();

                string accessFilename = $"{filenameMd5}#{streamMd5}";

                // Finding an existing file validates that the file both exists on disk, and was generated for the correct font.
                // It doesn't guarantee that the generated cache file is in a good state.
                string? existing = CacheStorage.GetFiles(string.Empty, $"{accessFilename}*").FirstOrDefault();

                if (existing != null)
                {
                    // Filename format is "filenameHashMD5#contentHashMD5#width#height"
                    string[] split = existing.Split('#');

                    if (split.Length == 4
                        && int.TryParse(split[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int width)
                        && int.TryParse(split[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int height))
                    {
                        // Sanity check that the length of the file is expected, based on the width and height.
                        // If we ever see corrupt files in the wild, this should be changed to a full md5 check. Hopefully it will never happen.
                        using (var testStream = CacheStorage.GetStream(existing))
                        {
                            if (testStream.Length == width * height)
                            {
                                return pageLookup[page] = new PageInfo
                                {
                                    Size = new Size(width, height),
                                    Filename = existing
                                };
                            }
                        }
                    }
                }

                using (var convert = GetPageImage(page))
                using (var buffer = SixLabors.ImageSharp.Configuration.Default.MemoryAllocator.Allocate<byte>(convert.Width * convert.Height))
                {
                    var output = buffer.Memory.Span;
                    var source = convert.Data;

                    for (int i = 0; i < output.Length; i++)
                        output[i] = source[i].A;

                    // ensure any stale cached versions are deleted.
                    foreach (string f in CacheStorage.GetFiles(string.Empty, $"{filenameMd5}*"))
                        CacheStorage.Delete(f);

                    accessFilename += FormattableString.Invariant($"#{convert.Width}#{convert.Height}");

                    using (var outStream = CacheStorage.CreateFileSafely(accessFilename))
                        outStream.Write(buffer.Memory.Span);

                    return pageLookup[page] = new PageInfo
                    {
                        Size = new Size(convert.Width, convert.Height),
                        Filename = accessFilename
                    };
                }
            }
        }

        private TextureUpload createTextureUpload(Character character, PageInfo page)
        {
            Debug.Assert(CacheStorage != null);

            int pageWidth = page.Size.Width;
            int pageByteCount = checked(pageWidth * page.Size.Height);

            byte[]? rentedRegion = null;
            int sourceYOffset = character.Y;

            if (!PageMemoryCache.TryGet(page.Filename, out byte[]? alphaSource))
            {
                if (PageMemoryCache.AcceptsSize(pageByteCount))
                {
                    using var stream = CacheStorage.GetStream(page.Filename);
                    byte[] fullPage = new byte[pageByteCount];
                    stream.ReadExactly(fullPage);
                    alphaSource = PageMemoryCache.GetOrStore(page.Filename, fullPage);
                }
                else
                {
                    if (!pageStreamHandles.TryGetValue(page.Filename, out var source))
                        source = pageStreamHandles[page.Filename] = CacheStorage.GetStream(page.Filename);

                    int clampedHeight = Math.Max(0, Math.Min(character.Height, page.Size.Height - character.Y));
                    int characterByteRegion = checked(pageWidth * clampedHeight);
                    alphaSource = rentedRegion = ArrayPool<byte>.Shared.Rent(characterByteRegion);

                    if (characterByteRegion > 0)
                    {
                        source.Seek((long)pageWidth * character.Y, SeekOrigin.Begin);
                        source.ReadExactly(rentedRegion.AsSpan(0, characterByteRegion));
                    }

                    sourceYOffset = 0;
                }
            }

            try
            {
                var image = new Image<Rgba32>(SixLabors.ImageSharp.Configuration.Default, character.Width, character.Height);

                try
                {
                    // the spritesheet may have unused pixels trimmed
                    int readableHeight = Math.Min(character.Height, page.Size.Height - character.Y);
                    int readableWidth = Math.Min(character.Width, pageWidth - character.X);

                    for (int y = 0; y < character.Height; y++)
                    {
                        var pixelRowMemory = image.DangerousGetPixelRowMemory(y);
                        var span = pixelRowMemory.Span;
                        int readOffset = (y + sourceYOffset) * pageWidth + character.X;

                        for (int x = 0; x < character.Width; x++)
                        {
                            span[x] = new Rgba32(255, 255, 255, x < readableWidth && y < readableHeight ? alphaSource[readOffset + x] : (byte)0);
                        }
                    }

                    return new TextureUpload(image);
                }
                catch
                {
                    image.Dispose();
                    throw;
                }
            }
            finally
            {
                if (rentedRegion != null)
                    ArrayPool<byte>.Shared.Return(rentedRegion);
            }
        }

        protected override void Dispose(bool disposing)
        {
            lock (pageLookup)
            {
                if (isDisposed)
                    return;

                isDisposed = true;
                base.Dispose(disposing);

                if (pageStreamHandles.IsNotNull())
                {
                    foreach (var h in pageStreamHandles)
                        h.Value.Dispose();

                    pageStreamHandles.Clear();
                }
            }
        }

        private record PageInfo
        {
            public string Filename { get; set; } = string.Empty;
            public Size Size { get; set; }
        }
    }
}
