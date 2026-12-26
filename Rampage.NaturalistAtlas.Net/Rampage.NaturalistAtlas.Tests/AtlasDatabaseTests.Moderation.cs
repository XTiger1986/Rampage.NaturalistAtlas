using Rampage.DependencyInjection;
using Rampage.NaturalistAtlas.DAL;
using Rampage.NaturalistAtlas.Model.Dto;
using Rampage.NaturalistAtlas.Model.Enums;

namespace Rampage.NaturalistAtlas.Tests
{
    public partial class AtlasDatabaseTests
    {
        [Fact]
        public void OmittedDecision_IsDistinctFromExplicitRejection()
        {
            Assert.Null(new HandleReportInput().Hide);
            Assert.Null(new ObservationStatusInput().Status);
            Assert.False(new HandleReportInput { Hide = false }.Hide);
        }

        [AtlasDatabaseFact]
        public void AuthorBatch_UsesExactIdentity_UndoPreservesLaterDecisions()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var dao = new ObservationDao();
            using var reports = new ReportDao();
            string account = Guid.NewGuid().ToString("N");
            var rows = Enumerable.Range(0, 8).Select(i => Sample(account + i)).ToList();
            rows.ForEach(row => row.SourceUserId = account);
            rows[1].CityId++;
            rows[4].Source = AtlasSource.Gbif;
            rows[5].SourceUserId = account + "other";
            rows[6].SourceUserId = null;
            rows[7].Status = ObservationStatus.Hidden;
            dao.SaveBatch(rows);
            Assert.Null(dao.PreviewAuthorHide(rows[6].Id, 101));
            var preview = Assert.IsType<AuthorHideBatchDto>(dao.PreviewAuthorHide(rows[0].Id, 101));
            Assert.Equal(4, preview.ObservationCount);
            Assert.Equal(2, preview.CityCount);
            Assert.Equal(AtlasSource.INaturalist, preview.Source);
            Assert.Equal(account, preview.SourceUserId);
            Assert.Contains(rows[0].SourceObservationId, preview.SampleObservations);
            Assert.DoesNotContain(rows[3].SourceObservationId, preview.SampleObservations);
            Assert.Equal(0, dao.ApplyAuthorHide(preview.BatchId, account, 102));
            Assert.Equal(0, dao.ApplyAuthorHide(preview.BatchId, "wrong", 101));
            Assert.Equal(4, dao.ApplyAuthorHide(preview.BatchId, account, 101));
            Assert.Equal(0, dao.ApplyAuthorHide(preview.BatchId, account, 101));
            Assert.Equal(-1, dao.UndoAuthorHide(preview.BatchId, 102));
            Assert.Contains(dao.GetActiveAuthorHides(101), b => b.BatchId == preview.BatchId);
            int Status(int i) => dao.DatabaseClient.ExecuteScalar<int>(
                "SELECT status FROM observation WHERE id = @Id", new { rows[i].Id });
            Assert.Equal(0, Status(4));
            Assert.Equal(0, Status(5));
            Assert.Equal(0, Status(6));

            Assert.True(dao.UpdateModerationStatus(rows[1].Id, ObservationStatus.Normal));
            Assert.True(dao.UpdateModerationStatus(rows[1].Id, ObservationStatus.Hidden));
            AddTicket(reports, rows[2].Id);
            Assert.True(reports.HandlePending(rows[2].Id, true, new string('证', 500), 102));
            Assert.Equal(1, dao.WithdrawSourceObservations(rows[3].Source, new() { rows[3].Id }, "private"));
            Assert.False(dao.UpdateModerationStatus(rows[3].Id, ObservationStatus.Normal));
            Assert.Equal(1, dao.UndoAuthorHide(preview.BatchId, 101));
            Assert.Equal(-1, dao.UndoAuthorHide(preview.BatchId, 101));
            Assert.Equal(0, Status(0));
            Assert.Equal(1, Status(7));
            Assert.Equal(1, Status(1));
            Assert.Equal(1, Status(2));
            Assert.Equal(2, Status(3));
        }

        [AtlasDatabaseFact]
        public void ChangedMembership_WithSameCount_RequiresNewPreview()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var dao = new ObservationDao();
            string account = Guid.NewGuid().ToString("N");
            var rows = Enumerable.Range(0, 3).Select(i => Sample(account + i)).ToList();
            rows.ForEach(row => row.SourceUserId = account);
            rows[2].Status = ObservationStatus.Hidden;
            dao.SaveBatch(rows);
            var preview = Assert.IsType<AuthorHideBatchDto>(dao.PreviewAuthorHide(rows[0].Id, 101));
            Assert.True(dao.UpdateModerationStatus(rows[1].Id, ObservationStatus.Hidden));
            Assert.True(dao.UpdateModerationStatus(rows[2].Id, ObservationStatus.Normal));
            Assert.Equal(0, dao.ApplyAuthorHide(preview.BatchId, account, 101));
            Assert.NotNull(dao.GetPublicDetail(rows[0].Id));
            Assert.NotNull(dao.GetPublicDetail(rows[2].Id));
            Assert.Equal(-1, dao.UndoAuthorHide(preview.BatchId, 101));
        }

        [AtlasDatabaseFact]
        public async Task SimultaneousReportDecisions_OnlyWinnerChangesObservation()
        {
            using var provider = Database();
            using var setup = RampageScope.Begin(provider);
            using var dao = new ObservationDao();
            using var reports = new ReportDao();
            string id = Guid.NewGuid().ToString("N");
            dao.SaveBatch(new() { Sample(id) });
            AddTicket(reports, id);
            using var start = new Barrier(2);
            Task<bool> Decide(bool hide) => Task.Run(() =>
            {
                using var scope = RampageScope.Begin(provider);
                using var concurrent = new ReportDao();
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(10)));
                return concurrent.HandlePending(id, hide, string.Empty, hide ? 101 : 102);
            });

            bool[] results = await Task.WhenAll(Decide(true), Decide(false));
            Assert.NotEqual(results[0], results[1]);
            Assert.Equal(results[0] ? 1 : 0, dao.DatabaseClient.ExecuteScalar<int>(
                "SELECT status FROM observation WHERE id = @Id", new { Id = id }));
            Assert.Equal(results[0] ? 1 : 2, dao.DatabaseClient.ExecuteScalar<int>(
                "SELECT status FROM report WHERE id = @Id", new { Id = id }));
            Assert.Equal(results[0] ? 101 : 102, dao.DatabaseClient.ExecuteScalar<int>(
                "SELECT handle_admin_id FROM report WHERE id = @Id", new { Id = id }));
        }

        [AtlasDatabaseFact]
        public void SourceWithdrawal_PreventsHidingAndClosing_ButAllowsExplicitRejection()
        {
            using var provider = Database();
            using var scope = RampageScope.Begin(provider);
            using var dao = new ObservationDao();
            using var reports = new ReportDao();
            string id = Guid.NewGuid().ToString("N");
            var withdrawn = Sample(id);
            withdrawn.Status = ObservationStatus.SourceDeleted;
            dao.SaveBatch(new() { withdrawn });
            AddTicket(reports, id);
            Assert.False(reports.HandlePending(id, true, string.Empty, 101));
            Assert.True(reports.HandlePending(id, false, string.Empty, 102));
            Assert.Null(dao.GetPublicDetail(id));
        }

        private static void AddTicket(ReportDao dao, string id)
        {
            dao.DatabaseClient.Execute("INSERT INTO report (id, observation_id, reason) VALUES (@Id, @Id, 1)",
                new { Id = id });
        }
    }
}
