// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

#nullable disable

using NUnit.Framework;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Rendering.Dummy;
using osu.Framework.IO.Stores;
using osu.Framework.Testing;
using osu.Framework.Text;

namespace osu.Framework.Tests.IO
{
    [TestFixture]
    public class FontStoreTest
    {
        private ResourceStore<byte[]> fontResourceStore;
        private TemporaryNativeStorage storage;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            storage = new TemporaryNativeStorage("fontstore-test");
            fontResourceStore = new NamespacedResourceStore<byte[]>(new DllResourceStore(typeof(Drawable).Assembly), "Resources.Fonts.Roboto");
        }

        [Test]
        public void TestNestedScaleAdjust()
        {
            using (var fontStore = new FontStore(new DummyRenderer(), new RawCachingGlyphStore(fontResourceStore, "Roboto-Regular") { CacheStorage = storage }, scaleAdjust: 100))
            using (var nestedFontStore = new FontStore(new DummyRenderer(), new RawCachingGlyphStore(fontResourceStore, "Roboto-Bold") { CacheStorage = storage }, 10))
            {
                fontStore.AddStore(nestedFontStore);

                var normalGlyph = (TexturedCharacterGlyph)fontStore.Get("Roboto-Regular", 'a');
                Assert.That(normalGlyph, Is.Not.Null);

                var boldGlyph = (TexturedCharacterGlyph)fontStore.Get("Roboto-Bold", 'a');
                Assert.That(boldGlyph, Is.Not.Null);

                Assert.That(normalGlyph.Scale, Is.EqualTo(1f / 100));
                Assert.That(boldGlyph.Scale, Is.EqualTo(1f / 10));
            }
        }

        [Test]
        public void TestNoCrashOnMissingResources()
        {
            using (var glyphStore = new RawCachingGlyphStore(fontResourceStore, "DoesntExist"))
            {
                glyphStore.CacheStorage = storage;

                using (var fontStore = new FontStore(new DummyRenderer(), glyphStore, 100))
                {
                    Assert.That(glyphStore.Get('a'), Is.Null);

                    Assert.That(fontStore.Get("DoesntExist", 'a'), Is.Null);
                    Assert.That(fontStore.Get("OtherAttempt", 'a'), Is.Null);
                }
            }
        }

        [Test]
        public void TestRawFontPageMemoryCacheLruEviction()
        {
            var cache = new RawFontPageMemoryCache(totalBudgetBytes: 10, maxPageBytes: 6);

            Assert.That(cache.AcceptsSize(7), Is.False);
            Assert.That(cache.AcceptsSize(6), Is.True);

            byte[] pageA = { 1, 2, 3, 4 };
            byte[] pageB = { 5, 6, 7, 8 };
            byte[] pageC = { 9, 10, 11, 12 };

            cache.GetOrStore("a", pageA);
            cache.GetOrStore("b", pageB);
            Assert.That(cache.TotalBytes, Is.EqualTo(8));

            // Touch "a" so "b" becomes least-recently-used.
            Assert.That(cache.TryGet("a", out var hitA), Is.True);
            Assert.That(hitA, Is.SameAs(pageA));

            // Inserting "c" (4 bytes) exceeds 10-byte budget and must evict "b", keeping "a".
            cache.GetOrStore("c", pageC);
            Assert.That(cache.TotalBytes, Is.EqualTo(8));
            Assert.That(cache.TryGet("a", out _), Is.True);
            Assert.That(cache.TryGet("b", out _), Is.False);
            Assert.That(cache.TryGet("c", out _), Is.True);
        }

        [Test]
        public void TestWarmupGlyphPagesPopulatesMemoryCache()
        {
            var dedicatedCache = new RawFontPageMemoryCache(totalBudgetBytes: 8 * 1024 * 1024);
            var rawRegular = new RawCachingGlyphStore(fontResourceStore, "Roboto-Regular")
            {
                CacheStorage = storage,
                PageMemoryCache = dedicatedCache,
            };
            var rawBold = new RawCachingGlyphStore(fontResourceStore, "Roboto-Bold")
            {
                CacheStorage = storage,
                PageMemoryCache = dedicatedCache,
            };

            using (var fontStore = new FontStore(new DummyRenderer(), rawRegular, scaleAdjust: 100))
            using (var nestedFontStore = new FontStore(new DummyRenderer(), rawBold, scaleAdjust: 100))
            {
                fontStore.AddStore(nestedFontStore);

                int warmedBytes = fontStore.WarmupGlyphPages(new[] { "Roboto-Regular", "Roboto-Bold" }, "0123456789ABCDEFabcdef%", 4 * 1024 * 1024);

                Assert.That(warmedBytes, Is.GreaterThan(0));
                Assert.That(dedicatedCache.TotalBytes, Is.EqualTo(warmedBytes));

                // Subsequent glyph lookups should resolve cleanly from the warmed pages.
                Assert.That(fontStore.Get("Roboto-Regular", '0'), Is.Not.Null);
                Assert.That(fontStore.Get("Roboto-Bold", 'A'), Is.Not.Null);
            }
        }

        [OneTimeTearDown]
        public void TearDown()
        {
            storage.Dispose();
        }
    }
}
