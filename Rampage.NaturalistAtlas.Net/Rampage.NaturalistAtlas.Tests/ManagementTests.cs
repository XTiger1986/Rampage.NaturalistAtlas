using Rampage.DependencyInjection;
using Rampage.NaturalistAtlas.BLL;
using Rampage.NaturalistAtlas.DAL;
using Rampage.NaturalistAtlas.Model.Dto;
using Rampage.NaturalistAtlas.Model.Enums;
using System.Text.Json;

namespace Rampage.NaturalistAtlas.Tests
{
    public class ManagementTests
    {
        private static readonly AdminCityOptionDto[] Cities =
        {
            new() { Id = 1, Enabled = true },
            new() { Id = 2, Enabled = false },
            new() { Id = 3, Enabled = true }
        };

        [Theory]
        [InlineData(2026, 12, 31, 2026, 1)]
        [InlineData(2026, 1, 28, 2025, 2)]
        [InlineData(2024, 2, 29, 2023, 3)]
        public void Dashboard_StartsAtTheFirstOfTwelveCalendarMonths(int year, int month, int day,
            int expectedYear, int expectedMonth)
        {
            Assert.Equal(new DateOnly(expectedYear, expectedMonth, 1),
                DashboardService.FirstDashboardMonth(new DateTime(year, month, day)));
        }

        [Fact]
        public void PartialSettings_PreserveUnknownFieldsAndCustomV1Address()
        {
            var current = JsonSerializer.Deserialize<GeneralSetting>(
                """{"FutureConfig":{"Active":true},"InatV1ApiBaseUrl":"https://custom.example/v1"}""")!;
            var posted = new GeneralSetting { DefaultCityId = 3, CollectionCityIds = " 3,1,1 ", HiddenObservationCacheTtlSeconds = 45 };
            Assert.Null(GeneralSettingEdit.Apply(current, posted,
                new[] { "defaultCityId", "CollectionCityIds", "HiddenObservationCacheTtlSeconds" }, Cities));
            Assert.Equal(3, current.DefaultCityId);
            Assert.Equal("3,1", current.CollectionCityIds);
            Assert.Equal(45, current.HiddenObservationCacheTtlSeconds);
            Assert.Equal("https://custom.example/v1", current.InatV1ApiBaseUrl);
            var json = JsonSerializer.SerializeToElement(current);
            Assert.True(json.GetProperty("FutureConfig").GetProperty("Active").GetBoolean());
            posted.CollectionCityIds = null;
            Assert.Null(GeneralSettingEdit.Apply(current, posted, new[] { "CollectionCityIds" }, Cities));
            Assert.Equal("", current.CollectionCityIds);
        }

        [Theory]
        [InlineData(2, "1")]
        [InlineData(4, "1")]
        [InlineData(1, "2,999")]
        [InlineData(3, "bogus")]
        public void InvalidCitySelection_IsRejectedWithoutChangingCurrentSettings(int defaultId, string collectionIds)
        {
            var current = new GeneralSetting();
            var posted = new GeneralSetting { DefaultCityId = defaultId, CollectionCityIds = collectionIds };
            Assert.NotNull(GeneralSettingEdit.Apply(current, posted, new[] { "DefaultCityId", "CollectionCityIds" }, Cities));
            Assert.Equal(1, current.DefaultCityId);
            Assert.Equal("1", current.CollectionCityIds);
        }

        [Fact]
        public void ExistingProvince_CannotBeClearedByAnOmittedField()
        {
            Assert.True(CityService.RequiresProvinceConfirmation(7, new CityInput()));
            Assert.False(CityService.RequiresProvinceConfirmation(7, new CityInput { ClearProvince = true }));
            Assert.False(CityService.RequiresProvinceConfirmation(7, new CityInput { ProvinceId = 8 }));
            Assert.False(CityService.RequiresProvinceConfirmation(null, new CityInput()));
        }
    }

    public partial class AtlasDatabaseTests
    {
        [AtlasDatabaseFact]
        public void AdminCityChoices_AreNotTruncatedAtFiveHundred()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var cities = new CityDao();
            string tag = Guid.NewGuid().ToString("N");
            cities.DatabaseClient.Execute(
                """
                INSERT INTO city (name, slug, country_id, sw_lng, sw_lat, ne_lng, ne_lat, status)
                SELECT @Tag || i, @Tag || i, 1, 0, 0, 1, 1, i % 2 FROM generate_series(1, 501) i
                """, new { Tag = tag });
            var options = cities.GetAdminCityOptions().Where(c => c.DisplayName.StartsWith(tag)).ToList();
            Assert.Equal(501, options.Count);
            Assert.Equal(251, options.Count(c => c.Enabled));
        }

        [AtlasDatabaseFact]
        public void DashboardHealth_ReturnsSourceAndGlobalCityWithoutLoadingProgress()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var cursors = new SyncCursorDao();
            string task = Guid.NewGuid().ToString("N");
            cursors.DatabaseClient.Execute(
                """
                INSERT INTO sync_cursor(source, city_id, task, last_run_status, progress)
                VALUES (2, 0, @Task, 2, '{"Draft":"do-not-load"}')
                """, new { Task = task });
            var row = Assert.Single(cursors.GetHealthRows(), c => c.Task == task);
            Assert.Equal(AtlasSource.Gbif, row.Source);
            Assert.Equal(0, row.CityId);
            Assert.Equal(CursorRunStatus.Failed, row.LastRunStatus);
            Assert.DoesNotContain("do-not-load", row.Progress ?? "");
        }
    }
}
