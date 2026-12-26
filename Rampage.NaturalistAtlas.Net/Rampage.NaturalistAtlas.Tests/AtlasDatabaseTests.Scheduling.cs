using Rampage.DependencyInjection;
using Rampage.NaturalistAtlas.Collection;
using Rampage.NaturalistAtlas.DAL;
using Rampage.NaturalistAtlas.Model.Enums;

namespace Rampage.NaturalistAtlas.Tests
{
    public partial class AtlasDatabaseTests
    {
        [AtlasDatabaseFact]
        public void BulkBackfillProbeSkipsCompletedCitiesAndIncludesNewAndReopenedWindowsInOrder()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var cursors = new SyncCursorDao();
            var today = new DateOnly(2026, 5, 1);
            const int start = 900100;
            var cities = Enumerable.Range(start, 100).ToList();
            cursors.DatabaseClient.Execute(
                """
                INSERT INTO sync_cursor (source, city_id, task, progress)
                SELECT src, city, 'backfill', '{"BfDone":true}'::jsonb
                FROM generate_series(1, 2) src CROSS JOIN generate_series(900100, 900199) city
                """);

            // 旧路径每轮每个来源、城市至少查游标、查城市、清一次日志。现在只需每源一次候选查询。
            foreach (var source in new[] { AtlasSource.INaturalist, AtlasSource.Gbif })
            {
                Assert.Empty(cursors.GetPendingBackfillCityIds(source, cities, today));
            }
            cursors.DatabaseClient.Execute(
                """
                UPDATE sync_cursor SET progress = '{"BfNextDate":"2026-04-29"}'::jsonb,
                    config = '{"ToDate":"2026-04-28"}'::jsonb
                WHERE city_id = 900102 AND source = 1 AND task = 'backfill'
                """);
            var old = cursors.GetByTask(AtlasSource.INaturalist, start, SyncTaskCodes.Backfill)!;
            Assert.True(cursors.UpdateConfig(old.Id, old.ConfigVersion, "{}", true, DateTime.UtcNow));
            var requested = new List<int> { 900200, start + 2, start, 900201 };
            Assert.Equal(new[] { 900200, start, 900201 }, cursors.GetPendingBackfillCityIds(AtlasSource.INaturalist, requested, today));
            Assert.Equal(new[] { 900200, 900201 }, cursors.GetPendingBackfillCityIds(AtlasSource.Gbif, requested, today));
        }

        [AtlasDatabaseFact]
        public void PeriodicCleanupLeavesQueuedAndRunningJobsAlone()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var logs = new SyncLogDao();
            SourceRunCoordinator queue = new();
            using var active = queue.Track("active");
            logs.DatabaseClient.Execute(
                """
                INSERT INTO sync_log(id, source, city_id, task, status, start_time)
                VALUES ('abandoned', 1, 900100, 'backfill', 0, '2020-01-01'),
                       ('active', 2, 900101, 'increment', 0, '2020-01-01'),
                       ('success', 1, 900101, 'backfill', 1, '2020-01-01'),
                       ('recent', 1, 900102, 'increment', 0, '2022-01-01')
                """);
            DateTime cutoff = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            Assert.Equal(1, logs.UpdateStaleRunningFailed(cutoff, queue.ActiveIds));
            Assert.Equal(0, logs.UpdateStaleRunningFailed(cutoff, queue.ActiveIds));
            Assert.Equal(1, logs.DatabaseClient.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM sync_log WHERE id = 'abandoned' AND status = 2 AND end_time IS NOT NULL"));
            active.Dispose();
            Assert.Equal(1, logs.UpdateStaleRunningFailed(cutoff, queue.ActiveIds));
        }
    }
}
