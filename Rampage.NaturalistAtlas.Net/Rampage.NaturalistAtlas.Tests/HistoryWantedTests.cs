using Rampage.NaturalistAtlas.BLL;
using Rampage.NaturalistAtlas.Collection;
using Rampage.NaturalistAtlas.Model.Dto.External;
using Rampage.NaturalistAtlas.Model.Dto.Public;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rampage.NaturalistAtlas.Tests
{
    public class HistoryWantedTests
    {
        [Fact]
        public void HistogramKeepsRealCoverageAcrossYearsAndRejectsMalformedData()
        {
            var data = JsonNode.Parse("""{"month":{"2018-01-01":0,"2020-03-01":2,"2021-03-01":3,"2022-08-01":4}}""");
            var result = AtlasCollectionService.MapHistogram(data, 1, "t");
            Assert.Equal("2020-03", result.From);
            Assert.Equal("2022-08", result.To);
            Assert.Equal(new[] { 5, 4 }, result.Rows.Select(row => row.RecordCount));
            Assert.Empty(AtlasCollectionService.MapHistogram(JsonNode.Parse("""{"month":{}}"""), 1, "t").Rows);
            Assert.Throws<InvalidDataException>(() => AtlasCollectionService.MapHistogram(new JsonObject(), 1, "t"));
            Assert.Throws<InvalidDataException>(() => AtlasCollectionService.MapHistogram(
                JsonNode.Parse("""{"month":{"2026-13":1}}"""), 1, "t"));
        }

        [Fact]
        public void RequestedHistoryReportsActualScopeWhenResearchOnlyOrUncached()
        {
            List<EmergenceRowDto> rows = new()
            {
                new() { Idx = 1, RecordCount = 7, ResearchCount = 2,
                    CoverageFrom = "2023-01", CoverageTo = "2026-01", ResearchFrom = "2025-01", ResearchTo = "2025-01" }
            };
            var research = AtlasSpeciesService.BuildEmergence(true, rows, true);
            Assert.Equal("researchOnly", research.FallbackReason);
            Assert.Equal("local", research.DataSource);
            Assert.Equal("2025-01", research.CoverageFrom);
            Assert.Equal("2025-01", research.CoverageTo);
            Assert.Equal(2, research.SampleSize);
            var local = AtlasSpeciesService.BuildEmergence(true, rows, false);
            Assert.Equal("noHistory", local.FallbackReason);
            Assert.Equal("2023-01", local.CoverageFrom);
            var history = AtlasSpeciesService.BuildEmergence(true, rows, false, true);
            Assert.Equal("inatHistogram", history.DataSource);
            Assert.Null(history.FallbackReason);
            Assert.Null(AtlasSpeciesService.BuildEmergence(false, new(), true).CoverageFrom);
        }

        [Fact]
        public void BrokenGroupOrContradictoryEmptyPageCannotPublish()
        {
            JsonObject progress = new();
            var scan = WantedCityScan.Open(progress, 1, 2, 5);
            var group = scan.Next()!;
            Assert.Throws<InvalidDataException>(() => scan.Append(group, new InatWantedResponse()));
            Assert.Throws<InvalidDataException>(() => scan.Append(group, new() { Results = new(), TotalResults = 1 }));
            Assert.Throws<InvalidDataException>(() => scan.Append(group, new() { Results = new() { new() } }));
            Assert.Null(scan.FinishOrPause(progress));
            Assert.Equal(1, group.NextPage);
        }

        [Fact]
        public void LastGroupNeedingAnotherPageResumesAfterBudgetEnds()
        {
            JsonObject progress = new();
            var scan = WantedCityScan.Open(progress, 1, 2, 500);
            foreach (var group in scan.Groups.SkipLast(1))
            {
                scan.Append(group, new() { Results = new(), TotalResults = 0 });
            }
            scan.Append(scan.Next()!, new() { Results = new() { new() { Id = 1, Name = "A" } }, TotalResults = 2 });
            Assert.Null(scan.FinishOrPause(progress));
            var resumed = WantedCityScan.Open(JsonNode.Parse(progress.ToJsonString())!.AsObject(), 1, 2, 500);
            Assert.Equal(2, resumed.Next()!.NextPage);
            resumed.Append(resumed.Next()!, new() { Results = new() { new() { Id = 2, Name = "B" } }, TotalResults = 2 });
            var rows = resumed.FinishOrPause(progress);
            Assert.Equal(new[] { "1", "2" }, rows!.Select(row => row.SourceTaxonId));
            Assert.Empty(progress);
        }

        [Fact]
        public void CapacityIsSharedAcrossGroupsAndDuplicateTaxaAppearOnce()
        {
            JsonObject progress = new();
            var scan = WantedCityScan.Open(progress, 1, 2, 3);
            scan.Append(scan.Next()!, new()
            {
                Results = new() { new() { Id = 1, Name = "A" }, new() { Id = 2, Name = "B" }, new() { Id = 3, Name = "C" } },
                TotalResults = 4
            });
            scan.Append(scan.Next()!, new()
            {
                Results = new() { new() { Id = 1, Name = "A" }, new() { Id = 4, Name = "D" } }, TotalResults = 2
            });
            while (scan.Next() is WantedCityScan.Group group)
            {
                Assert.Equal(1, group.NextPage);
                scan.Append(group, new() { Results = new(), TotalResults = 0 });
            }
            Assert.Equal(new[] { "1", "4", "2" }, scan.FinishOrPause(progress)!.Select(row => row.SourceTaxonId));
        }

        [Theory]
        [InlineData("{}", false)]
        [InlineData("{\"license_code\":null}", true)]
        [InlineData("{\"license_code\":\"unsupported\"}", false)]
        public void MissingPhotoLicenseDoesNotImplyConfirmedReservedRights(string json, bool known)
        {
            var photo = JsonSerializer.Deserialize<InatTaxonPhotoDto>(json);
            var row = AtlasCollectionService.MapWanted(new() { Id = 1, Name = "A", DefaultPhoto = photo }, 1);
            Assert.Equal(known, row!.PhotoLicenseKnown);
        }
    }
}
