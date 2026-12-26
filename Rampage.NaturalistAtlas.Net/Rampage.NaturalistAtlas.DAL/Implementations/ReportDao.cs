using Rampage.Hierarchy;
using Rampage.NaturalistAtlas.Model.Po;
using System;

namespace Rampage.NaturalistAtlas.DAL
{
    public class ReportDao : SuperDao<Report>, IReportDao
    {
        /// <inheritdoc/>
        public bool HandlePending(string reportId, bool hide, string remark, int adminId)
        {
            // 先锁定仍待处理的工单，再修改观察。并发结单的后到者没有 pending 行，
            // 因此无法留下与最终决定不一致的隐藏。认可举报会接管已有的批次隐藏。
            return DatabaseClient.Execute(
                """
                WITH pending AS (
                    SELECT id, observation_id FROM report WHERE id = @ReportId AND status = 0 FOR UPDATE
                ), hidden AS (
                    UPDATE observation o
                    SET status = 1, hide_batch_id = NULL, update_time = timezone('utc', now())
                    FROM pending p
                    WHERE @Hide AND o.id = p.observation_id AND o.status IN (0, 1)
                        AND o.geoprivacy IN (0, 1) AND o.withdrawal_reason IS NULL
                    RETURNING o.id
                )
                UPDATE report r SET status = CASE WHEN @Hide THEN 1 ELSE 2 END,
                    handle_admin_id = @AdminId, handle_time = timezone('utc', now()),
                    handle_remark = @Remark, update_time = timezone('utc', now())
                FROM pending p
                WHERE r.id = p.id AND r.status = 0 AND (NOT @Hide OR EXISTS (SELECT 1 FROM hidden))
                """, new { ReportId = reportId, Hide = hide, AdminId = adminId, Remark = remark }) == 1;
        }
    }
}
