using Rampage.NaturalistAtlas.Collection;
using Rampage.NaturalistAtlas.Model.Enums;

namespace Rampage.NaturalistAtlas.Tests
{
    public class CollectorSchedulingTests
    {
        [Fact]
        public async Task SlowSourceDoesNotBlockOtherSourceOrAllowSameSourceOverlap()
        {
            SourceRunCoordinator queue = new();
            using var slow = await queue.EnterAsync(AtlasSource.INaturalist, SyncTaskCodes.Backfill);
            var blocked = queue.EnterAsync(AtlasSource.INaturalist, SyncTaskCodes.Increment);
            Assert.False(blocked.IsCompleted);
            using var independent = await queue.EnterAsync(AtlasSource.Gbif, SyncTaskCodes.Increment)
                .WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(blocked.IsCompleted);
            slow.Dispose();
            using var next = await blocked.WaitAsync(TimeSpan.FromSeconds(2));
        }

        [Fact]
        public async Task IncrementIsFirstAtNextBoundaryAndOtherWorkKeepsFifoOrder()
        {
            SourceRunCoordinator queue = new();
            const AtlasSource source = AtlasSource.Gbif;
            using var first = await queue.EnterAsync(source, SyncTaskCodes.TaxonRefresh);
            var background = queue.EnterAsync(source, SyncTaskCodes.Backfill);
            var later = queue.EnterAsync(source, SyncTaskCodes.DeletionCheck);
            var increment = queue.EnterAsync(source, SyncTaskCodes.Increment);
            Assert.False(increment.IsCompleted);
            first.Dispose();
            using var high = await increment.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(background.IsCompleted);
            Assert.False(later.IsCompleted);
            high.Dispose();
            using var pending = await background.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(later.IsCompleted);
            pending.Dispose();
            using var tail = await later.WaitAsync(TimeSpan.FromSeconds(2));
        }

        [Fact]
        public async Task SimulatedTimeoutReleasesAdmissionAndRunTracking()
        {
            SourceRunCoordinator queue = new();
            await Assert.ThrowsAsync<TimeoutException>(async () =>
            {
                using var active = queue.Track("failed-run");
                using var admission = await queue.EnterAsync(AtlasSource.Gbif, SyncTaskCodes.Increment);
                Assert.Contains("failed-run", queue.ActiveIds);
                throw new TimeoutException();
            });
            Assert.Empty(queue.ActiveIds);
            using var retry = await queue.EnterAsync(AtlasSource.Gbif, SyncTaskCodes.Backfill)
                .WaitAsync(TimeSpan.FromSeconds(2));
        }
    }
}
