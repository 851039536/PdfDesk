using PdfDesk.Rendering;
using Xunit;

namespace PdfDesk.Integration.Tests;

public sealed class RenderSchedulerTests
{
    private static readonly TileKey FirstTile = new(0, 1024, 0, 0, 0);

    [Fact]
    public void SupersededRequestReportsTileDroppedAndSkipsCache()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            var cache = new TileCache(8 * 1024 * 1024);
            using var scheduler = new RenderScheduler(path, cache, workerCount: 1);
            using var dropped = new ManualResetEventSlim(false);
            using var ready = new ManualResetEventSlim(false);
            scheduler.TileDropped += key =>
            {
                if (key == FirstTile)
                {
                    dropped.Set();
                }
            };
            scheduler.TileReady += _ => ready.Set();

            // 过期 generation 的请求必须回报，否则调用方的 pending 标记会永久占位。
            var stale = new TileRequest(FirstTile, 0, RenderPriority.VisibleTile, scheduler.Generation - 1);
            scheduler.Enqueue(stale);

            Assert.True(dropped.Wait(TimeSpan.FromSeconds(10)), "superseded request did not report TileDropped");
            Assert.False(ready.IsSet, "superseded request must not be rendered");
            Assert.Equal(0, cache.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CurrentRequestRendersIntoCacheBeforeReportingReady()
    {
        string path = PdfFixtureFactory.WriteTempFile();
        try
        {
            var cache = new TileCache(8 * 1024 * 1024);
            using var scheduler = new RenderScheduler(path, cache, workerCount: 1);
            using var ready = new ManualResetEventSlim(false);
            scheduler.TileReady += key =>
            {
                if (key == FirstTile)
                {
                    ready.Set();
                }
            };

            scheduler.Enqueue(new TileRequest(FirstTile, 0, RenderPriority.VisibleTile, scheduler.Generation));

            Assert.True(ready.Wait(TimeSpan.FromSeconds(10)), "tile was never rendered");
            Assert.True(cache.Contains(FirstTile));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
