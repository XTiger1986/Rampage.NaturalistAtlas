using Rampage.DependencyInjection;
using Rampage.NaturalistAtlas.BLL;
using Rampage.NaturalistAtlas.Collection;
using Rampage.NaturalistAtlas.DAL;
using Rampage.NaturalistAtlas.Model.Dto.External;
using Rampage.NaturalistAtlas.Model.Enums;
using System.Text.Json.Nodes;

namespace Rampage.NaturalistAtlas.Tests
{
    public partial class AtlasDatabaseTests
    {
        [AtlasDatabaseFact]
        public void HistogramSeparatesSameNumberAcrossSourcesAndDelaysEmptyResults()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var observations = new ObservationDao();
            using var history = new EmergenceHistoryDao();
            using var stats = new EmergenceStatDao();
            const int city = 887701;
            string id = Guid.NewGuid().ToString("N");
            string gbif = id + "-gbif";
            string sourceId = Rampage.Utilities.SnowflakeTool.NextIdString();
            var args = new { City = city, Id = id, Gbif = gbif, SourceId = sourceId };
            history.DatabaseClient.Execute(
                @"INSERT INTO taxon (id, source, source_taxon_id, rank, scientific_name, iconic_taxon)
                    VALUES (@Id, 1, @SourceId, 7, 'one', 1), (@Gbif, 2, @SourceId, 7, 'two', 2)", args);
            var a = Sample(id);
            a.CityId = city;
            a.TaxonId = id;
            var b = Sample(gbif);
            b.CityId = city;
            b.TaxonId = gbif;
            b.Source = AtlasSource.Gbif;
            var c = Sample(id + "-other");
            c.CityId = city;
            c.TaxonId = id;
            c.ObservedOn = new DateOnly(2024, 1, 1);
            c.QualityGrade = QualityGrade.NeedsId;
            observations.SaveBatch(new() { a, b, c });
            history.DatabaseClient.Execute(
                @"INSERT INTO emergence_history (id, city_id, taxon_id, month, record_count)
                    VALUES (@Gbif, @City, @Gbif, 1, 100)", args);
            Assert.Equal(new[] { id }, history.GetDueTaxaIdsList(city, 90));
            Assert.Empty(history.GetMonthSeriesList(city, gbif));
            Assert.Throws<InvalidOperationException>(() => history.SaveMonths(city, gbif, new(), sourceId, null, null));
            var data = AtlasCollectionService.MapHistogram(JsonNode.Parse("""{"month":{"2020-01-01":7}}"""), city, id);
            history.SaveMonths(city, id, data.Rows, sourceId, data.From, data.To);
            var month = Assert.Single(history.GetMonthSeriesList(city, id));
            Assert.Equal(7, month.RecordCount);
            Assert.Equal("2020-01", month.CoverageFrom);
            var rows = observations.GetMonthEmergenceList(city, id);
            var research = AtlasSpeciesService.BuildEmergence(true, rows, true);
            Assert.Equal("researchOnly", research.FallbackReason);
            Assert.Equal("2026-01", research.CoverageFrom);
            Assert.Equal("2024-01", Assert.Single(rows).CoverageFrom);
            Assert.Equal("2024-01", Assert.Single(observations.GetTenDayEmergenceList(city, id, c.ObservedOn)).CoverageFrom);
            history.DatabaseClient.Execute(
                @"INSERT INTO emergence_stat (id, city_id, taxon_id, stat_year, ten_day, record_count, research_count)
                    VALUES (@Id, @City, @Id, 2026, 5, 2, 1)", args);
            Assert.Equal("2026-02", Assert.Single(stats.GetTenDaySeriesList(city, id, 2025)).ResearchFrom);
            history.SaveMonths(city, id, new(), sourceId, null, null);
            Assert.Empty(history.GetDueTaxaIdsList(city, 90));
            Assert.Empty(history.GetMonthSeriesList(city, id));
            Assert.Equal(2, history.DatabaseClient.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM emergence_history WHERE city_id = @City", args));
            history.DatabaseClient.Execute(
                "UPDATE emergence_history_refresh SET retry_after = CURRENT_TIMESTAMP - interval '2 days' WHERE city_id = @City", args);
            Assert.Equal(new[] { id }, history.GetDueTaxaIdsList(city, 90));
        }

        [AtlasDatabaseFact]
        public void WantedLicenseAndCreditRoundTripAndPartialScanKeepsSnapshot()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var wanted = new CityWantedTaxonDao();
            const int city = 887702;
            var row = AtlasCollectionService.MapWanted(new InatTaxonDto
            {
                Id = 5, Name = "S", DefaultPhoto = new()
                {
                    Url = "https://example.invalid/square.jpg", LicenseCode = "cc-by", Attribution = "Author A"
                }
            }, city)!;
            Assert.Equal(1, wanted.SaveAll(city, new() { row }));
            JsonObject progress = new();
            var scan = WantedCityScan.Open(progress, city, 1, 500);
            scan.Append(scan.Next()!, new() { Results = new(), TotalResults = 0 });
            Assert.Null(scan.FinishOrPause(progress));
            Assert.Throws<InvalidDataException>(() => scan.Append(scan.Next()!, null));
            var snapshot = Assert.Single(wanted.GetPublicList(city, Array.Empty<short>(), 500));
            Assert.Equal((short)AtlasLicense.CcBy, snapshot.PhotoLicense);
            Assert.Equal("Author A", snapshot.PhotoAttribution);
            wanted.DatabaseClient.Execute(
                "UPDATE city_wanted_taxon SET photo_license = 0, photo_license_known = FALSE WHERE city_id = @City",
                new { City = city });
            Assert.Null(Assert.Single(wanted.GetPublicList(city, Array.Empty<short>(), 500)).PhotoLicense);
        }
    }
}
