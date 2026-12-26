using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Rampage.Data.Client;
using Rampage.DatabaseLibrary.PostgreSQL;
using Rampage.DependencyInjection;
using Rampage.NaturalistAtlas.DAL;
using Rampage.NaturalistAtlas.Model.Enums;
using Rampage.NaturalistAtlas.Model.Po;

namespace Rampage.NaturalistAtlas.Tests
{
    public sealed class AtlasDatabaseFactAttribute : FactAttribute
    {
        internal static string? Connection => Environment.GetEnvironmentVariable("NATURALIST_ATLAS_TEST_DATABASE");

        public AtlasDatabaseFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Connection))
            {
                Skip = "Run scripts/test-atlas-db.ps1 to provision a private PostgreSQL instance.";
            }
        }
    }

    [Collection("Atlas database")]
    public partial class AtlasDatabaseTests
    {
        private static ServiceProvider Database(Action<IServiceCollection>? configure = null)
        {
            var cs = new NpgsqlConnectionStringBuilder(AtlasDatabaseFactAttribute.Connection!);
            Assert.Equal("127.0.0.1", cs.Host);
            Assert.Equal("atlas_regression", cs.Database);
            var services = new ServiceCollection();
            configure?.Invoke(services);
            return services.AddScoped<DatabaseClient>(_ => new PgSqlClient(cs.ConnectionString)
                {
                    DataAccessor = new Rampage.Dapper.DapperDataAccessor()
                })
                .BuildServiceProvider();
        }

        private static Observation Sample(string key)
        {
            return new Observation
            {
                Id = key,
                SourceObservationId = key,
                Source = AtlasSource.INaturalist,
                CityId = 987654,
                TaxonId = "fixture",
                UserLogin = "fixture",
                SourceUserId = "345",
                PhotoSquareUrl = "square",
                PhotoMediumUrl = "medium",
                PhotoLargeUrl = "large",
                QualityGrade = QualityGrade.Research,
                ObservedOn = new DateOnly(2026, 1, 1),
                Lng = 12,
                Lat = 30,
                CreateTime = DateTime.UtcNow,
                UpdateTime = DateTime.UtcNow
            };
        }

        [AtlasDatabaseFact]
        public void WithdrawalChangesGenerationAndIsNotReversedByIngest()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var dao = new ObservationDao();
            var sample = Sample(Guid.NewGuid().ToString("N"));
            var rows = new List<Observation> { sample };
            Assert.Equal(1, dao.SaveBatch(rows).Insert);
            Assert.NotNull(dao.GetPublicDetail(sample.Id));
            long generation = dao.GetVisibilityGeneration();
            dao.UpdateObscuredLocation(sample.Id, 12.1m, 29.9m);
            Assert.Equal(12.1, dao.GetPublicDetail(sample.Id)!.Lng);
            Assert.True(dao.GetVisibilityGeneration() > generation);
            generation = dao.GetVisibilityGeneration();
            dao.UpdateObscuredLocation(sample.Id, 12.2m, 29.8m);
            Assert.True(dao.GetVisibilityGeneration() > generation);
            generation = dao.GetVisibilityGeneration();
            dao.UpdateObscuredLocation(sample.Id, 12.2m, 29.8m);
            Assert.Equal(generation, dao.GetVisibilityGeneration());
            Assert.Equal(1, dao.WithdrawSourceObservations(sample.Source, new() { sample.Id }, "private"));
            Assert.True(dao.GetVisibilityGeneration() > generation);
            Assert.Null(dao.GetPublicDetail(sample.Id));
            dao.SaveBatch(rows);
            Assert.Null(dao.GetPublicDetail(sample.Id));
        }

        [AtlasDatabaseFact]
        public void RunningCollectorCannotOverwriteANewWindow()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var dao = new SyncCursorDao();
            string task = Guid.NewGuid().ToString("N");
            using var conn = new NpgsqlConnection(AtlasDatabaseFactAttribute.Connection);
            conn.Open();
            using var command = new NpgsqlCommand(
                "INSERT INTO sync_cursor(source,city_id,task,progress) VALUES (1,42,@task,'{\"BfLastId\":13}')", conn);
            command.Parameters.AddWithValue("task", task);
            command.ExecuteNonQuery();
            var old = dao.GetByTask(AtlasSource.INaturalist, 42, task)!;
            Assert.True(dao.UpdateConfig(old.Id, old.ConfigVersion, "{\"FromDate\":\"2026-04-01\"}", true, DateTime.UtcNow));
            Assert.False(dao.UpdateCheckpoint(old, "{\"BfLastId\":20}", DateTime.UtcNow));
            Assert.False(dao.UpdateRun(old, CursorRunStatus.Success, "obsolete", DateTime.UtcNow, "{\"BfDone\":true}"));
            var current = dao.GetByTask(AtlasSource.INaturalist, 42, task)!;
            Assert.Contains("2026-04-01", current.Config);
            Assert.Equal("{}", current.Progress);
            Assert.True(dao.UpdateRun(current, CursorRunStatus.Success, "new", DateTime.UtcNow, "{\"BfLastId\":14}"));
            Assert.False(dao.UpdateRun(current, CursorRunStatus.Success, "stale", DateTime.UtcNow, "{}"));
        }
    }
}
