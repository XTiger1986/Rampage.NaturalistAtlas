using Rampage.DependencyInjection;
using Rampage.NaturalistAtlas.BLL;
using Rampage.NaturalistAtlas.DAL;
using Rampage.NaturalistAtlas.Model.Dto.Public;

namespace Rampage.NaturalistAtlas.Tests
{
    public partial class AtlasDatabaseTests
    {
        [AtlasDatabaseFact]
        public void LegacyPrivateObservationIsNeverAPublicCoverOrAnAggregate()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var dao = new ObservationDao();
            const int city = 987653;
            const string taxon = "cover-fixture";
            dao.DatabaseClient.Execute("""
                INSERT INTO taxon(id,source,source_taxon_id,rank,scientific_name,iconic_taxon,status)
                VALUES ('cover-fixture',1,'9010091',7,'Cover fixture',1,1)
                """);
            var record = Sample("cover-normal");
            var legacy = Sample("cover-private");
            record.CityId = legacy.CityId = city;
            record.TaxonId = legacy.TaxonId = taxon;
            record.UserLogin = "public-author";
            legacy.UserLogin = "private-author";
            legacy.ObservedOn = record.ObservedOn.AddMonths(1);
            legacy.Geoprivacy = Model.Enums.GeoPrivacy.Private;
            dao.SaveBatch(new() { record, legacy });
            var query = new AtlasObservationQuery { CityId = city };
            Assert.Null(dao.GetPublicDetail(legacy.Id));
            Assert.Equal(1, dao.GetPublicCount(query));
            var rank = Assert.Single(dao.GetSpeciesRankPageList(query, null, "record", 0, 10));
            Assert.Equal(1, rank.RecordCount);
            Assert.Equal("public-author", rank.PhotoUserLogin);
            Assert.Single(dao.GetMonthEmergenceList(city, taxon));
            Assert.Single(dao.GetTenDayEmergenceList(city, taxon, record.ObservedOn));
            Assert.Empty(dao.GetRisingStarsList(city, record.ObservedOn, 2, 10));
            Assert.Equal("public-author", Assert.Single(dao.GetRisingStarsList(city, record.ObservedOn, 1, 10)).PhotoUserLogin);
        }

        [AtlasDatabaseFact]
        public void ExactLimitIsNotTruncatedAndZoomFindsTheOldOutlier()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var dao = new ObservationDao();
            const int city = 987652;
            var q = new AtlasObservationQuery { CityId = city };
            string prefix = Guid.NewGuid().ToString("N");
            int first = 1;
            foreach (int count in new[] { 7999, 8000, 8001 })
            {
                dao.DatabaseClient.Execute("""
                    INSERT INTO observation(id,source,source_observation_id,city_id,taxon_id,iconic_taxon,
                        quality_grade,observed_on,lng,lat,photo_medium_url)
                    SELECT @Prefix || n,1,@Prefix || n,@City,'sample',1,1,
                        CASE WHEN n=1 THEN DATE '2025-01-01' ELSE DATE '2026-01-01' END,
                        CASE WHEN n=1 THEN 21 ELSE 23 END,11,CASE WHEN n=1 THEN '' ELSE 'photo' END
                    FROM generate_series(@First,@Last) n
                    """, new { Prefix = prefix, City = city, First = first, Last = count });
                first = count + 1;
                var data = AtlasObservationService.LoadPoints(dao, q, 8000);
                Assert.Equal(count, data.Total);
                Assert.Equal(count > 8000, data.Truncated);
                if (count > 8000)
                {
                    Assert.DoesNotContain(data.Points, p => p.Id == prefix + "1");
                }
            }
            q.Bbox = "20,10,22,12";
            Assert.Equal(prefix + "1", Assert.Single(AtlasObservationService.LoadPoints(dao, q, 8000).Points).Id);
            Assert.Equal(prefix + "1", Assert.Single(dao.GetPublicCardPageList(q, 0, 30)).Id);
            string all = q.ToCacheKey();
            q.PhotoOnly = true;
            Assert.NotEqual(all, q.ToCacheKey());
            Assert.Empty(AtlasObservationService.LoadPoints(dao, q, 8000).Points);
            Assert.Empty(dao.GetPublicCardPageList(q, 0, 30));
            Assert.Equal(0, dao.GetPublicCount(q));
        }
    }
}
