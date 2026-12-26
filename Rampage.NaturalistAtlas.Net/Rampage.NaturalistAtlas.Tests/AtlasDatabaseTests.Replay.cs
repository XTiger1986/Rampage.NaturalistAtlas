using System.Diagnostics;
using System.Text.Json;
using Rampage.DependencyInjection;
using Rampage.NaturalistAtlas.DAL;
using Rampage.NaturalistAtlas.Model.Enums;
using Rampage.NaturalistAtlas.Model.Po;

namespace Rampage.NaturalistAtlas.Tests
{
    public partial class AtlasDatabaseTests
    {
        // WAL is cluster-wide. Collect metrics only in a fresh test-atlas-db.ps1 cluster
        // with -Filter 'FullyQualifiedName~ReplayObservationBatch' and NATURALIST_ATLAS_REPLAY_METRICS=1.
        [AtlasDatabaseFact]
        public void ReplayObservationBatch()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var dao = new ObservationDao();
            const int size = 1000;
            var observed = new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc);
            var metrics = new List<object>();
            bool measure = Environment.GetEnvironmentVariable("NATURALIST_ATLAS_REPLAY_METRICS") == "1";

            long WalPosition() => measure ? dao.DatabaseClient.ExecuteScalar<long>(
                "SELECT pg_wal_lsn_diff(pg_current_wal_insert_lsn(), '0/0'::pg_lsn)::bigint") : 0;

            List<Observation> Batch(int round, int count) => Enumerable.Range(0, count).Select(i =>
            {
                var row = Sample($"replay-{round}-{i:D4}");
                row.SourceUserId = $"replay-user-{round}";
                row.CityId = 985000 + round;
                row.CreateTime = row.UpdateTime = observed;
                row.SourceUpdatedAt = observed.AddHours(-1);
                return row;
            }).ToList();

            if (measure)
            {
                Assert.Equal(200, dao.SaveBatch(Batch(0, 200)).Insert);
            }
            for (int round = 1; round <= (measure ? 5 : 1); round++)
            {
                var rows = Batch(round, size);
                void Replay(string phase, int insert, int update, int unchanged)
                {
                    long start = WalPosition();
                    var watch = Stopwatch.StartNew();
                    var result = dao.SaveBatch(rows);
                    watch.Stop();
                    long walBytes = WalPosition() - start;
                    metrics.Add(new { round, phase, elapsedMs = Math.Round(watch.Elapsed.TotalMilliseconds, 3),
                        walBytes, result.Insert, result.Update, result.Unchanged });
                    Assert.Equal((insert, update, unchanged), (result.Insert, result.Update, result.Unchanged));
                }

                Replay("first", size, 0, 0);
                foreach (var row in rows)
                {
                    row.Id += "-new";
                    row.CreateTime = row.UpdateTime = observed.AddDays(1);
                }
                Replay("repeat", 0, 0, size);
                Assert.Equal(size, dao.DatabaseClient.ExecuteScalar<int>(
                    "SELECT count(*)::integer FROM observation WHERE city_id = @CityId AND update_time = create_time",
                    new { rows[0].CityId }));
                rows[^1].PositionalAccuracy = 42;
                Replay("one-change", 0, 1, size - 1);
                Assert.Equal(42, dao.DatabaseClient.ExecuteScalar<int>(
                    "SELECT positional_accuracy FROM observation WHERE id = @Id AND update_time > create_time",
                    new { Id = rows[^1].SourceObservationId }));

                string hidden = rows[0].SourceObservationId;
                string withdrawn = rows[1].SourceObservationId;
                Assert.True(dao.UpdateModerationStatus(hidden, ObservationStatus.Hidden));
                Assert.Equal(1, dao.WithdrawSourceObservations(rows[1].Source, new() { withdrawn }, "private"));
                Replay("protected", 0, 0, size);
                Assert.Null(dao.GetPublicDetail(hidden));
                Assert.Null(dao.GetPublicDetail(withdrawn));
                Assert.Equal(1, dao.DatabaseClient.ExecuteScalar<int>(
                    "SELECT status FROM observation WHERE id = @Id", new { Id = hidden }));
                Assert.Equal(2, dao.DatabaseClient.ExecuteScalar<int>(
                    "SELECT geoprivacy FROM observation WHERE id = @Id AND status = 2 AND withdrawal_reason = 'private'",
                    new { Id = withdrawn }));
            }

            if (measure)
            {
                string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
                Assert.True(File.Exists(Path.Combine(root, "scripts", "test-atlas-db.ps1")));
                string folder = Directory.CreateDirectory(Path.Combine(root, "artifacts")).FullName;
                File.WriteAllText(Path.Combine(folder, "observation-replay-optimized.json"),
                    JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true }));
            }
        }

        [AtlasDatabaseFact]
        public void MixedObservationConflictsPreserveModeration()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var dao = new ObservationDao();
            var hidden = Sample("mix-hidden");
            var existing = Sample("mix-existing");
            var withdrawn = Sample("mix-withdrawn");
            existing.PositionalAccuracy = 99;
            Assert.Equal(3, dao.SaveBatch(new() { hidden, existing, withdrawn }).Insert);
            Assert.True(dao.UpdateModerationStatus(hidden.Id, ObservationStatus.Hidden));
            Assert.Equal(1, dao.UpdateSourceDeleted(withdrawn.Source, new() { withdrawn.Id }));

            hidden.SourceUserId = "changed";
            withdrawn.UserLogin = "replacement";
            existing.PositionalAccuracy = null;
            existing.Status = ObservationStatus.Hidden;
            var mixed = new List<Observation> { hidden, existing, withdrawn, Sample("mix-new") };
            var result = dao.SaveBatch(mixed);
            Assert.Equal((1, 2, 1), (result.Insert, result.Update, result.Unchanged));
            Assert.Equal(4, dao.SaveBatch(mixed).Unchanged);
            Assert.Equal(1, dao.DatabaseClient.ExecuteScalar<int>(
                "SELECT status FROM observation WHERE id = @Id AND source_user_id = 'changed'", new { hidden.Id }));
            Assert.Equal(2, dao.DatabaseClient.ExecuteScalar<int>(
                "SELECT status FROM observation WHERE id = @Id AND user_login = 'fixture'", new { withdrawn.Id }));
            Assert.Equal(1, dao.DatabaseClient.ExecuteScalar<int>(
                "SELECT count(*)::integer FROM observation WHERE id = @Id AND status = 0 AND positional_accuracy IS NULL",
                new { existing.Id }));
        }
    }
}
