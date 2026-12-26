using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Rampage.DependencyInjection;
using Rampage.NaturalistAtlas.BLL;
using Rampage.NaturalistAtlas.Collection;
using Rampage.NaturalistAtlas.DAL;
using Rampage.NaturalistAtlas.Model.Dto;
using Rampage.NaturalistAtlas.Model.Enums;

namespace Rampage.NaturalistAtlas.Tests
{
    // Standalone HTTP fixture. No DNS, external network, collector config or API token.
    internal sealed class ScriptedSource : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        internal string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        internal List<string> Requests { get; } = new();

        internal ScriptedSource() => listener.Start();

        internal async Task Reply(params (int Status, string Body)[] pages)
        {
            foreach (var page in pages)
            {
                using var connection = await listener.AcceptTcpClientAsync(deadline.Token);
                using var stream = connection.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                Requests.Add(await reader.ReadLineAsync(deadline.Token) ?? "");
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(deadline.Token))) { }
                var body = Encoding.UTF8.GetBytes(page.Body);
                string header = $"HTTP/1.1 {page.Status} Fixture\r\nContent-Length: {body.Length}\r\nContent-Type: application/json\r\nRetry-After: 1\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header), deadline.Token);
                await stream.WriteAsync(body, deadline.Token);
            }
        }

        internal async Task StallBodyUntilRetry()
        {
            using var stalled = await listener.AcceptTcpClientAsync(deadline.Token);
            using var stream = stalled.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(deadline.Token))) { }
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 20\r\n\r\n"), deadline.Token);
            // Keep the connection open with no body. Only a bounded body read permits a retry.
            await Reply((200, """{"ok":true}"""));
        }

        public void Dispose()
        {
            deadline.Cancel();
            listener.Stop();
            deadline.Dispose();
        }
    }

    public partial class AtlasDatabaseTests
    {
        [Fact]
        public async Task RetryAfterUsesAnotherRequestAndReportsTheWait()
        {
            using var source = new ScriptedSource();
            var replies = source.Reply((429, "{}"), (200, """{"total_results":0,"results":[]}"""));
            var api = new InatApiClient(source.Url, 1000);
            var page = await api.FetchObservationsAsync(new Dictionary<string, object?>());
            await replies;
            Assert.Empty(page!.Results!);
            Assert.Equal(2, api.RequestCount);
            Assert.Equal(1, api.RequestFailCount);
            Assert.True(api.RateWaitMs >= 950);
        }

        private sealed class ProbeClient : SourceApiClient
        {
            public ProbeClient(string url) : base("body-timeout-fixture", url, "test", 10, 5) { }
            public Task<JsonObject?> Read() => GetJsonAsync<JsonObject>("/test");
        }

        [Fact]
        public async Task TimeoutIncludesResponseBodyAndReleasesTheConnectionForRetry()
        {
            using var source = new ScriptedSource();
            var replies = source.StallBodyUntilRetry();
            var api = new ProbeClient(source.Url);
            var result = await api.Read().WaitAsync(TimeSpan.FromSeconds(18));
            await replies;
            Assert.True((bool?)result!["ok"]);
            Assert.Equal((2, 1), (api.RequestCount, api.RequestFailCount));
        }

        public class LocalSettings : DispatchProxy
        {
            public GeneralSetting Value = new GeneralSetting();
            protected override object? Invoke(MethodInfo? method, object?[]? args) =>
                method!.Name == nameof(ISettingService.GetSettingFromCache) ? Value : throw new NotSupportedException(method.Name);
        }

        // The collector needs no web request or process-wide cache. Leave the global
        // locator untouched so parallel tests keep their own scoped services.
        private sealed class LocalCollector : AtlasCollectionService
        {
            protected override void AutoInject()
            {
                var services = ServiceProvider!;
                CityDao = services.GetRequiredService<ICityDao>();
                SyncLogDao = services.GetRequiredService<ISyncLogDao>();
                SyncCursorDao = services.GetRequiredService<ISyncCursorDao>();
                ObservationDao = services.GetRequiredService<IObservationDao>();
                TaxonDao = services.GetRequiredService<ITaxonDao>();
                SettingService = services.GetRequiredService<ISettingService>();
            }
        }

        [AtlasDatabaseFact]
        public async Task ThirdPageFailurePreservesCommittedCountsAndCanResume()
        {
            using var source = new ScriptedSource();
            var settings = DispatchProxy.Create<ISettingService, LocalSettings>();
            ((LocalSettings)settings).Value = new GeneralSetting { InatApiBaseUrl = source.Url, InatRateLimitPerMinute = 1000 };
            using var provider = Database(services => services
                .AddScoped<ICityDao, CityDao>()
                .AddScoped<ISyncCursorDao, SyncCursorDao>()
                .AddScoped<ISyncLogDao, SyncLogDao>()
                .AddScoped<IObservationDao, ObservationDao>()
                .AddScoped<ITaxonDao, TaxonDao>()
                .AddSingleton(settings));
            using var scope = RampageScope.Begin(provider);
            using var connection = new NpgsqlConnection(AtlasDatabaseFactAttribute.Connection);
            connection.Open();
            using var seed = new NpgsqlCommand("""
                INSERT INTO city(name, slug, country_id, sw_lng, sw_lat, ne_lng, ne_lat, status)
                VALUES ('replay', 'test-resume', 1, 0, 0, 1, 1, 1) RETURNING id
                """, connection);
            int city = Convert.ToInt32(seed.ExecuteScalar());
            using var setup = new NpgsqlCommand("""
                INSERT INTO sync_cursor(source,city_id,task,config) VALUES (1,@city,'increment','{"BatchSize":2}')
                """, connection);
            setup.Parameters.AddWithValue("city", city);
            setup.ExecuteNonQuery();

            static object Row(long id, string user = "replay") => new
            {
                id, observed_on = "2026-05-03", updated_at = "2026-05-05T12:00:00Z", quality_grade = "research",
                latitude = 0.1, longitude = 0.5, taxon = new { id = 725498711, name = "Fixture taxon", rank = "species" },
                photos = new[] { new { url = "https://example.invalid/square.jpg", license_code = "cc-by" } },
                user = new { id = 1122, login = user }
            };
            static string Page(params object[] rows) => JsonSerializer.Serialize(new { total_results = rows.Length, results = rows });
            var replies = source.Reply(
                (200, Page(Row(9270001), Row(9270002))),
                (200, Page(Row(9270003), new { id = 9270004, updated_at = "2026-05-06T00:00:00Z" })),
                (400, "intentional page three failure"),
                (200, Page(Row(9270005))));

            var service = new LocalCollector();
            await service.RunIncrementAsync(AtlasSource.INaturalist, city);
            using var logs = new SyncLogDao();
            using var cursors = new SyncCursorDao();
            using var logId = new NpgsqlCommand("SELECT id FROM sync_log WHERE city_id=@city ORDER BY start_time DESC LIMIT 1", connection);
            logId.Parameters.AddWithValue("city", city);
            var log = logs.SelectById((string)logId.ExecuteScalar()!);
            Assert.NotNull(log);
            Assert.True(log.Status == SyncLogStatus.CircuitSkipped, log.Message);
            Assert.Equal(3, log.RequestCount);
            Assert.Equal(1, log.RequestFailCount);
            Assert.Equal(4, log.ReturnedCount);
            Assert.Equal(2, log.PageCount);
            Assert.Equal(3, log.InsertCount);
            Assert.Equal(1, log.FilteredCount);
            Assert.Equal(0, log.FailCount);
            var cursor = cursors.GetByTask(AtlasSource.INaturalist, city, SyncTaskCodes.Increment)!;
            Assert.Equal(9270004, (long?)JsonNode.Parse(cursor.Progress)!["IncLastId"]);
            Assert.Null(cursor.Watermark);
            using var count = new NpgsqlCommand("SELECT COUNT(*) FROM observation WHERE city_id=@city AND source=1", connection);
            count.Parameters.AddWithValue("city", city);
            Assert.Equal(3L, count.ExecuteScalar());
            await service.RunIncrementAsync(AtlasSource.INaturalist, city);
            await replies;
            Assert.Contains("id_above=9270004", source.Requests[^1]);
            Assert.Equal(4L, count.ExecuteScalar());
            cursor = cursors.GetByTask(AtlasSource.INaturalist, city, SyncTaskCodes.Increment)!;
            Assert.NotNull(cursor.Watermark);
            Assert.DoesNotContain("IncLastId", cursor.Progress);

            // A write failure rolls back the whole page. Neither the rejected
            // page nor a successfully replayed page produces false updates.
            var secondRun = source.Reply(
                (200, Page(Row(9270001), Row(9270002))),
                (200, Page(Row(9270006), Row(9270007, new string('x', 4096)))));
            await service.RunIncrementAsync(AtlasSource.INaturalist, city);
            await secondRun;
            log = logs.SelectById((string)logId.ExecuteScalar()!);
            Assert.NotNull(log);
            Assert.True(log.Status == SyncLogStatus.Failed, log.Message);
            Assert.Equal((2, 0, 1), (log.RequestCount, log.RequestFailCount, log.PageCount));
            Assert.Equal((2, 0, 0, 2), (log.UnchangedCount, log.InsertCount, log.UpdateCount, log.FailCount));
            Assert.Equal(4L, count.ExecuteScalar());
            var failed = cursors.GetByTask(AtlasSource.INaturalist, city, SyncTaskCodes.Increment)!;
            Assert.Equal(9270002, (long?)JsonNode.Parse(failed.Progress)!["IncLastId"]);
            Assert.Equal(cursor.Watermark, failed.Watermark);
        }
    }
}
