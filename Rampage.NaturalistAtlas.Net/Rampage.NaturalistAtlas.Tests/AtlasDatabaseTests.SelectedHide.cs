using Rampage.DependencyInjection;
using Rampage.NaturalistAtlas.DAL;
using Rampage.NaturalistAtlas.Model.Dto;
using Rampage.NaturalistAtlas.Model.Enums;

namespace Rampage.NaturalistAtlas.Tests
{
    public partial class AtlasDatabaseTests
    {
        [AtlasDatabaseFact]
        public void SelectedHide_RequiresExactIdsAndOwner_AndRestoresOnlySurvivingMembers()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var dao = new ObservationDao();
            string key = Guid.NewGuid().ToString("N");
            var rows = Enumerable.Range(0, 6).Select(i => Sample(key + i)).ToList();
            rows.ForEach(row => row.SourceUserId = null);
            rows[1].CityId++;
            rows[5].Source = AtlasSource.Gbif;
            dao.SaveBatch(rows);
            string[] ids = rows.Take(4).Select(r => r.Id).ToArray();
            Assert.Null(dao.PreviewSelectedHide(Array.Empty<string>(), 301));
            Assert.Null(dao.PreviewSelectedHide(new[] { ids[0], ids[0] }, 301));
            Assert.Null(dao.PreviewSelectedHide(new[] { ids[0], rows[5].Id }, 301));
            Assert.Null(dao.PreviewSelectedHide(new[] { ids[0], "not-found" }, 301));
            var preview = Assert.IsType<AuthorHideBatchDto>(dao.PreviewSelectedHide(ids, 301));
            Assert.Null(preview.SourceUserId);
            Assert.Equal(2, preview.CityCount);
            Assert.Equal(4, preview.ObservationCount);
            Assert.All(ids, id => Assert.Contains(id, preview.SampleObservations));
            Assert.DoesNotContain(rows[4].Id, preview.SampleObservations);
            Assert.Equal(0, dao.ApplyAuthorHide(preview.BatchId, rows[0].UserLogin!, 301));
            Assert.Equal(0, dao.ApplySelectedHide(preview.BatchId, ids, 302));
            Assert.Equal(0, dao.ApplySelectedHide(preview.BatchId, ids.Skip(1).Append(rows[4].Id).ToArray(), 301));
            Assert.Equal(4, dao.ApplySelectedHide(preview.BatchId, ids.Reverse().ToArray(), 301));
            Assert.Equal(0, dao.ApplySelectedHide(preview.BatchId, ids, 301));
            Assert.All(ids, id => Assert.Null(dao.GetPublicDetail(id)));
            Assert.NotNull(dao.GetPublicDetail(rows[4].Id));
            Assert.Null(dao.PreviewSelectedHide(ids, 301));
            Assert.True(dao.UpdateModerationStatus(ids[1], ObservationStatus.Normal));
            Assert.True(dao.UpdateModerationStatus(ids[1], ObservationStatus.Hidden));
            Assert.Equal(1, dao.WithdrawSourceObservations(rows[2].Source, new() { ids[2] }, "private"));
            Assert.Equal(-1, dao.UndoAuthorHide(preview.BatchId, 302));
            Assert.Equal(2, dao.UndoAuthorHide(preview.BatchId, 301));
            Assert.Null(dao.GetPublicDetail(ids[1]));
            Assert.Null(dao.GetPublicDetail(ids[2]));
            Assert.NotNull(dao.GetPublicDetail(ids[0]));
            Assert.NotNull(dao.GetPublicDetail(ids[3]));
        }

        [AtlasDatabaseFact]
        public void SelectedHide_ExpiredOrChangedPreviewsCannotApply_AndCityScopeStaysLocal()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var dao = new ObservationDao();
            string account = Guid.NewGuid().ToString("N");
            var rows = Enumerable.Range(0, 3).Select(i => Sample(account + i)).ToList();
            rows.ForEach(row => row.SourceUserId = account);
            rows[2].CityId++;
            dao.SaveBatch(rows);
            string[] ids = rows.Take(2).Select(r => r.Id).ToArray();
            var expired = Assert.IsType<AuthorHideBatchDto>(dao.PreviewSelectedHide(ids, 303));
            dao.DatabaseClient.Execute(
                "UPDATE observation_hide_batch SET preview_time = preview_time - interval '11 minutes' WHERE id = @BatchId",
                new { expired.BatchId });
            Assert.Equal(0, dao.ApplySelectedHide(expired.BatchId, ids, 303));
            var pending = Assert.IsType<AuthorHideBatchDto>(dao.PreviewSelectedHide(ids, 303));
            Assert.True(dao.UpdateModerationStatus(ids[1], ObservationStatus.Hidden));
            Assert.Equal(0, dao.ApplySelectedHide(pending.BatchId, ids, 303));
            Assert.NotNull(dao.GetPublicDetail(ids[0]));
            Assert.True(dao.UpdateModerationStatus(ids[1], ObservationStatus.Normal));
            var city = Assert.IsType<AuthorHideBatchDto>(dao.PreviewAuthorHide(ids[0], 303, cityOnly: true));
            Assert.Equal(rows[0].CityId, city.ScopeCityId);
            Assert.Equal(2, city.ObservationCount);
            Assert.Equal(0, dao.ApplySelectedHide(city.BatchId, ids, 303));
            Assert.Equal(2, dao.ApplyAuthorHide(city.BatchId, account, 303));
            Assert.NotNull(dao.GetPublicDetail(rows[2].Id));
            Assert.Equal(2, dao.UndoAuthorHide(city.BatchId, 303));
        }
    }
}
