using Rampage.NaturalistAtlas.BLL;
using Rampage.NaturalistAtlas.Collection;
using Rampage.NaturalistAtlas.Model.Dto;
using Rampage.NaturalistAtlas.Model.Dto.External;
using Rampage.NaturalistAtlas.Model.Enums;
using Rampage.NaturalistAtlas.Model.Po;
using System.Text.Json.Nodes;

namespace Rampage.NaturalistAtlas.Tests
{
    public class CollectionProgressTests
    {
        private static readonly DateOnly TODAY = new DateOnly(2026, 12, 27);
        private static readonly DateTime START = new DateTime(2026, 12, 27, 8, 0, 0, DateTimeKind.Utc);

        [Theory]
        [InlineData("2026-03-01", "2026-03-01", "2026-03-01,2026-03-01")]
        [InlineData("2026-03-01", "2026-03-30", "2026-03-01,2026-03-30")]
        [InlineData("2026-03-01", "2026-03-31", "2026-03-01,2026-03-30|2026-03-31,2026-03-31")]
        [InlineData("2026-03-01", "2026-04-03", "2026-03-01,2026-03-30|2026-03-31,2026-04-03")]
        [InlineData("2024-01-31", "2024-03-03", "2024-01-31,2024-02-29|2024-03-01,2024-03-03")]
        public void InclusiveBackfillPartitionsWithoutOverlaps(string from, string to, string expected)
        {
            JsonObject config = new JsonObject { ["FromDate"] = from, ["ToDate"] = to };
            JsonObject progress = new JsonObject();
            foreach (string range in expected.Split('|'))
            {
                Assert.False(CollectionWindow.IsBackfillDone(config, progress, TODAY));
                CollectionWindow window = CollectionWindow.Resolve(config, progress, TODAY, false);
                Assert.Equal(range, window.EventDate);
                window.Advance(progress);
            }
            Assert.True(CollectionWindow.IsBackfillDone(config, progress, TODAY.AddDays(5)));
        }

        [Fact]
        public void ResumeFreezesDefaultDatesAndDiscardsUnboundLegacyOffset()
        {
            JsonObject config = new JsonObject();
            JsonObject progress = new JsonObject { ["BfNextDate"] = "2026-12-20", ["BfLastOffset"] = 300 };
            CollectionWindow first = CollectionWindow.Resolve(config, progress, TODAY, false);
            Assert.Equal(0, first.Offset);
            first.Save(progress, lastId: 101);
            CollectionWindow resumed = CollectionWindow.Resolve(config, progress, TODAY.AddDays(12), false);
            Assert.Equal("2026-12-20,2026-12-27", resumed.EventDate);
            Assert.Equal(101L, resumed.LastId);
            resumed.Save(progress, offset: 300);
            Assert.Equal(300, CollectionWindow.Resolve(config, progress, TODAY.AddDays(13), false).Offset);
            Assert.True(resumed.Advance(progress));
            Assert.False(progress.ContainsKey("BfLastOffset"));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void OversizeSliceShrinksFromActualLengthAndStopsAtOneDay(bool increment)
        {
            JsonObject config = new JsonObject { ["WindowDays"] = 3, ["FromDate"] = "2026-12-25" };
            JsonObject progress = new JsonObject();
            CollectionWindow first = CollectionWindow.Resolve(config, progress, TODAY, increment);
            CollectionWindow smaller = first.Halve();
            smaller.Save(progress);
            CollectionWindow resumed = CollectionWindow.Resolve(config, progress, TODAY.AddDays(1), increment);
            Assert.Equal("2026-12-25,2026-12-25", resumed.EventDate);
            Assert.Throws<InvalidOperationException>(() => resumed.Halve());
            Assert.False(resumed.Advance(progress));
            Assert.Equal("2026-12-26,2026-12-26", CollectionWindow.Resolve(config, progress, TODAY, increment).EventDate);
        }

        [Fact]
        public void CompletedRollingWindowReanchorsOnNextRunAndLegacyOffsetKeepsOriginalWidth()
        {
            JsonObject config = new JsonObject { ["WindowDays"] = 2 };
            JsonObject progress = new JsonObject { ["IncWindowEnd"] = "2026-12-20", ["IncOffset"] = 300 };
            CollectionWindow old = CollectionWindow.Resolve(config, progress, TODAY, true);
            Assert.Equal("2026-12-18,2026-12-20", old.EventDate);
            Assert.Equal(300, old.Offset);
            Assert.True(old.Advance(progress));
            Assert.Empty(progress);
            Assert.Equal("2026-12-26,2026-12-27", CollectionWindow.Resolve(config, progress, TODAY, true).EventDate);
        }

        [Fact]
        public void IncompletePagesCannotAdvanceCheckpoints()
        {
            Assert.Throws<InvalidDataException>(() => CollectionWindow.ValidateInat(new InatObservationsResponse(), 0, 200));
            Assert.Throws<InvalidDataException>(() => CollectionWindow.ValidateInat(new InatObservationsResponse
            {
                TotalResults = 2, Results = new() { new() { Id = 1 } }
            }, 0, 200));
            Assert.Throws<InvalidDataException>(() => CollectionWindow.ValidateInat(new InatObservationsResponse
            {
                TotalResults = 1, Results = new() { new() { Id = 1 } }
            }, 1, 200));
            Assert.Throws<InvalidDataException>(() => CollectionWindow.ValidateGbif(new GbifSearchResponse(), 0, 300));
            Assert.Throws<InvalidDataException>(() => CollectionWindow.ValidateGbif(new GbifSearchResponse
            {
                Count = 301, Results = new(), EndOfRecords = true
            }, 300, 300));
            Assert.Empty(CollectionWindow.ValidateGbif(new GbifSearchResponse
            {
                Count = 0, Results = new(), EndOfRecords = true
            }, 0, 300));
        }

        [Theory]
        [InlineData(9999)]
        [InlineData(10000)]
        [InlineData(10001)]
        public void InatCarriesHighestTimestampThroughEmptyAndShortResumePages(int count)
        {
            DateTime watermark = START.AddDays(-1);
            JsonObject progress = new JsonObject();
            InatIncrementScan scan = new InatIncrementScan(progress, watermark, START);
            int fetched = 0;
            while (true)
            {
                int remaining = count - fetched;
                List<InatObservationDto> rows = Enumerable.Range(fetched + 1, Math.Min(remaining, 200))
                    .Select(id => new InatObservationDto
                    {
                        Id = id,
                        UpdatedAt = (id == 1 ? START.AddMinutes(-10) : START.AddHours(-2)).ToString("O")
                    }).ToList();
                scan.ReadPage(new InatObservationsResponse { Results = rows, TotalResults = remaining }, 200);
                fetched += rows.Count;
                if (rows.Count < 200)
                {
                    break;
                }
                if (fetched == 10000)
                {
                    Assert.Null(scan.Save(progress, watermark, false));
                    string saved = progress.ToJsonString();
                    scan = new InatIncrementScan(JsonNode.Parse(saved)!.AsObject(), watermark, START.AddHours(1));
                    Assert.Equal(10000L, scan.LastId);
                    Assert.Equal(START, scan.StartedAt);
                    Assert.Equal(watermark, scan.Since);
                    Assert.Throws<InvalidDataException>(() => scan.ReadPage(null, 200));
                    Assert.Equal(saved, progress.ToJsonString());
                    scan = new InatIncrementScan(progress, watermark, START.AddHours(2));
                }
            }
            Assert.Equal(count, fetched);
            Assert.Equal(START.AddMinutes(-15), scan.Save(progress, watermark, true));
            Assert.Empty(progress);
        }

        [Fact]
        public void UnchangedRecordsInsidePreviousSafetyOverlapDoNotRepeatForever()
        {
            JsonObject progress = new JsonObject();
            DateTime watermark = START.AddMinutes(-65);
            InatIncrementScan scan = new InatIncrementScan(progress, watermark, START);
            scan.ReadPage(new InatObservationsResponse
            {
                Results = new() { new() { Id = 1, UpdatedAt = START.AddHours(-1).ToString("O") } }, TotalResults = 1
            }, 200);
            Assert.Equal(START.AddMinutes(-5), scan.Save(progress, watermark, true));
        }

        [Fact]
        public void ResumeCannotSkipOldIdsUpdatedSinceOriginalScanStarted()
        {
            JsonObject progress = new JsonObject { ["IncSince"] = START.AddHours(-1).ToString("O"), ["IncLastId"] = 500L };
            InatIncrementScan scan = new InatIncrementScan(progress, null, START);
            Assert.Equal(0, scan.LastId);
            Assert.Equal(START.AddHours(-1), scan.Since);
            scan.ReadPage(new InatObservationsResponse
            {
                Results = new() { new() { Id = 1, UpdatedAt = START.ToString("O") } }, TotalResults = 1
            }, 1);
            scan.Save(progress, null, false);
            InatIncrementScan resumed = new InatIncrementScan(progress, null, START.AddHours(1));
            resumed.ReadPage(new InatObservationsResponse
            {
                Results = new() { new() { Id = 2, UpdatedAt = START.AddHours(1).ToString("O") } }, TotalResults = 1
            }, 200);
            Assert.Equal(START.AddMinutes(-5), resumed.Save(progress, null, true));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SingleDateIsValidatedAgainstRetainedDate(bool editStart)
        {
            JsonObject config = new JsonObject { ["FromDate"] = "2026-01-01", ["ToDate"] = "2026-01-20" };
            SyncTaskConfigInput input = editStart ? new() { FromDate = new DateTime(2026, 1, 21) }
                : new() { ToDate = new DateTime(2025, 12, 31) };
            SyncCursor cursor = new SyncCursor { Task = SyncTaskCodes.Backfill };
            Assert.NotNull(SyncCursorService.MergeConfig(cursor, config, input, TODAY, out _));
        }

        [Fact]
        public void SettingsKeepUnknownKeysAndOnlyDateChangesResetProgress()
        {
            JsonObject config = new JsonObject { ["FromDate"] = "2026-01-01", ["Custom"] = 23 };
            SyncCursor cursor = new SyncCursor { Task = SyncTaskCodes.Backfill, Source = AtlasSource.Gbif };
            SyncTaskConfigInput input = new() { FromDate = new DateTime(2026, 1, 1), BatchSize = 300 };
            Assert.Null(SyncCursorService.MergeConfig(cursor, config, input, TODAY, out bool reset));
            Assert.False(reset);
            Assert.Equal(23, (int)config["Custom"]!);
            input.ToDate = new DateTime(2026, 1, 10);
            Assert.Null(SyncCursorService.MergeConfig(cursor, config, input, TODAY, out reset));
            Assert.True(reset);
            cursor.Task = SyncTaskCodes.Histogram;
            Assert.NotNull(SyncCursorService.MergeConfig(cursor, config, input, TODAY, out _));
        }
    }
}
