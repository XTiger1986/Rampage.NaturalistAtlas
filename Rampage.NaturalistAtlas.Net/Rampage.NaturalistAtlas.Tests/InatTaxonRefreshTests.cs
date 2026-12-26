using Rampage.Enums;
using Rampage.NaturalistAtlas.Collection;
using Rampage.NaturalistAtlas.Model.Dto.External;
using Rampage.NaturalistAtlas.Model.Enums;
using Rampage.NaturalistAtlas.Model.Po;
using System.Text.Json;

namespace Rampage.NaturalistAtlas.Tests
{
    public class InatTaxonRefreshTests
    {
        private static readonly DateTime NOW = new DateTime(2026, 12, 27, 3, 0, 0, DateTimeKind.Utc);

        private static Taxon Existing()
        {
            return new Taxon
            {
                Id = "local",
                Source = AtlasSource.INaturalist,
                SourceTaxonId = "85",
                ScientificName = "Previous name",
                CommonNameCn = "保留中文名",
                CommonNameEn = "Previous name in English",
                Rank = TaxonRank.Species,
                IconicTaxon = IconicTaxon.Birds,
                Ancestry = "48460-1-3",
                Threatened = true,
                Status = CommonStatus.Enabled,
                CreateTime = NOW.AddYears(-2),
                UpdateTime = NOW.AddDays(-1)
            };
        }

        [Fact]
        public void RequestUsesEnglishAndExplicitTopLevelFields()
        {
            var query = InatApiClient.BuildTaxonQuery();
            Assert.Equal("en", query["locale"]);
            Assert.Equal("id,name,rank,iconic_taxon_id,ancestry,preferred_common_name,is_active,threatened", query["fields"]);
        }

        [Theory]
        [InlineData("null")]
        [InlineData("{}")]
        [InlineData("""{"results":[]}""")]
        [InlineData("""{"results":[null]}""")]
        [InlineData("""{"results":[{"id":85}]}""")]
        [InlineData("""{"results":[{"id":85,"name":"A","rank":"species","is_active":true},{"id":85}]}""")]
        [InlineData("""{"results":[{"id":85,"name":"A","rank":"species","is_active":true}],"total_results":2}""")]
        [InlineData("""{"results":[{"id":86,"name":"A","rank":"species","is_active":true}]}""")]
        [InlineData("""{"results":[{"id":85,"name":" ","rank":"species","is_active":true}]}""")]
        [InlineData("""{"results":[{"id":85,"name":"A","is_active":true}]}""")]
        [InlineData("""{"results":[{"id":85,"name":"A","rank":"bogus","is_active":true}]}""")]
        [InlineData("""{"results":[{"id":85,"name":"A","rank":"species"}]}""")]
        public void InvalidResponsesAreSkippedWithoutTouchingExistingRow(string json)
        {
            var existing = Existing();
            string before = JsonSerializer.Serialize(existing);
            var response = JsonSerializer.Deserialize<InatTaxaResponse>(json);
            Assert.Null(InatMapper.MapTaxonRefresh(response, existing, NOW, out string? reason));
            Assert.False(string.IsNullOrWhiteSpace(reason));
            Assert.Equal(before, JsonSerializer.Serialize(existing));
        }

        [Theory]
        [InlineData("subfamily")]
        [InlineData("subgenus")]
        [InlineData("superfamily")]
        [InlineData("tribe")]
        public void VerifiedIntermediateRankCanRefreshNameWithoutInventingARank(string rank)
        {
            var existing = Existing();
            existing.ScientificName = "";
            existing.Rank = TaxonRank.Unknown;
            var response = new InatTaxaResponse { TotalResults = 1, Results = new()
            {
                new InatTaxonDto { Id = 85, Name = "Verified", Rank = rank, IsActive = true }
            }};
            var row = Assert.IsType<Taxon>(InatMapper.MapTaxonRefresh(response, existing, NOW, out _));
            Assert.Equal("Verified", row.ScientificName);
            Assert.Equal(TaxonRank.Unknown, row.Rank);
        }

        [Fact]
        public void MissingOptionalFieldsKeepCurrentInformationAndExplicitInactiveIsHonored()
        {
            var existing = Existing();
            var response = JsonSerializer.Deserialize<InatTaxaResponse>(
                """{"results":[{"id":85,"name":"Updated name","rank":"species","is_active":false}]}""");
            var row = Assert.IsType<Taxon>(InatMapper.MapTaxonRefresh(response, existing, NOW, out string? reason));
            Assert.Null(reason);
            Assert.Equal(existing.Id, row.Id);
            Assert.Equal(existing.SourceTaxonId, row.SourceTaxonId);
            Assert.Equal(existing.CommonNameCn, row.CommonNameCn);
            Assert.Equal(existing.CommonNameEn, row.CommonNameEn);
            Assert.Equal(existing.IconicTaxon, row.IconicTaxon);
            Assert.Equal(existing.Ancestry, row.Ancestry);
            Assert.True(row.Threatened);
            Assert.Equal(existing.CreateTime, row.CreateTime);
            Assert.Equal(NOW, row.UpdateTime);
            Assert.Equal("Updated name", row.ScientificName);
            Assert.Equal(CommonStatus.Disabled, row.Status);
        }

        [Fact]
        public void ValidDetailsRefreshOnlySourceFields()
        {
            var existing = Existing();
            var response = JsonSerializer.Deserialize<InatTaxaResponse>(
                """
                {"total_results":1,"results":[{"id":85,"name":"Updated name","rank":"genus",
                  "iconic_taxon_id":40151,"ancestry":"48460/1/40151","preferred_common_name":"New name",
                  "is_active":true,"threatened":false}]}
                """);
            var row = Assert.IsType<Taxon>(InatMapper.MapTaxonRefresh(response, existing, NOW, out _));
            Assert.Equal(existing.CommonNameCn, row.CommonNameCn);
            Assert.Equal("New name", row.CommonNameEn);
            Assert.Equal(TaxonRank.Genus, row.Rank);
            Assert.Equal(IconicTaxon.Mammals, row.IconicTaxon);
            Assert.Equal("48460-1-40151", row.Ancestry);
            Assert.False(row.Threatened);
            Assert.Equal(CommonStatus.Enabled, row.Status);
            existing.Source = AtlasSource.Gbif;
            Assert.Null(InatMapper.MapTaxonRefresh(response, existing, NOW, out _));
        }
    }
}
