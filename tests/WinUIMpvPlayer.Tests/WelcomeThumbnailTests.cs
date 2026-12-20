using System.Collections.Concurrent;
using System.Text;
using WinUIMpvPlayer.Core;
using Xunit;

namespace WinUIMpvPlayer.Tests;

public sealed class WelcomeThumbnailTests
{
    [Fact]
    public void DecodeKeepsHeroAndHoverSizesSeparateAndLoadsTheNextFile()
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll")))
            return;

        using var first = new TestClip(65);
        using var second = new TestClip(150);
        using var service = new SeekbarThumbnailService();
        using var frames = new BlockingCollection<ThumbnailFrame>();
        service.ThumbnailReady += frames.Add;

        var hero = Decode(first.Path, hero: true);
        Assert.Equal((1600, 900), (hero.Width, hero.Height));
        Assert.Equal(1600 * 900 * 4, hero.BgraPixels.Length);

        var hover = Decode(first.Path, hero: false);
        Assert.Equal((240, 135), (hover.Width, hover.Height));
        Assert.Same(hero, service.RequestThumbnail(first.Path, 0, hero: true));
        Assert.Same(hover, service.RequestThumbnail(first.Path, 0));

        var next = Decode(second.Path, hero: false);
        Assert.Equal((240, 135), (next.Width, next.Height));
        Assert.NotEqual(hover.BgraPixels[(67 * 240 + 120) * 4], next.BgraPixels[(67 * 240 + 120) * 4]);

        ThumbnailFrame Decode(string path, bool hero)
        {
            Assert.Null(service.RequestThumbnail(path, 0, hero));
            Assert.True(frames.TryTake(out var frame, TimeSpan.FromSeconds(10)), "Thumbnail decode timed out.");
            Assert.Equal(path, frame!.MediaPath);
            return frame;
        }
    }

    private sealed class TestClip : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"fluentmpv-thumb-{Guid.NewGuid():N}.y4m");

        public TestClip(byte luminance)
        {
            const int width = 32, height = 18;
            using var clip = File.Create(Path);
            clip.Write(Encoding.ASCII.GetBytes("YUV4MPEG2 W32 H18 F24:1 Ip A1:1 C420jpeg\n"));
            var pixels = new byte[width * height * 3 / 2];
            Array.Fill(pixels, (byte)128);
            Array.Fill(pixels, luminance, 0, width * height);
            for (int i = 0; i < 72; i++)
            {
                clip.Write("FRAME\n"u8);
                clip.Write(pixels);
            }
        }

        public void Dispose() => File.Delete(Path);
    }
}