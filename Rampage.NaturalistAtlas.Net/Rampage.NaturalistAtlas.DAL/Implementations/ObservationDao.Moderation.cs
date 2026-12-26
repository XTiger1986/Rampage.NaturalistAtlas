using Rampage.NaturalistAtlas.Model.Dto;
using Rampage.NaturalistAtlas.Model.Enums;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Rampage.NaturalistAtlas.DAL
{
    public partial class ObservationDao
    {
        private const string BATCH_PROJECTION = """
            id AS BatchId, source AS Source, source_user_id AS SourceUserId, user_login AS UserLogin,
            scope_city_id AS ScopeCityId, city_count AS CityCount,
            cardinality(observation_ids) AS ObservationCount, applied_time AS AppliedTime
            """;

        private const string BATCH_INSERT = """
            WITH expired AS (
                DELETE FROM observation_hide_batch WHERE applied_time IS NULL
                    AND preview_time < timezone('utc', now()) - interval '10 minutes'
            )
            INSERT INTO observation_hide_batch
                (id, admin_id, source, source_user_id, user_login, scope_city_id, city_count, observation_ids, preview_time)
            """;

        // 按作者仅展示样例，显式勾选则回显全部选中观察。
        private const string PREVIEW_RESULT = $"""
            RETURNING {BATCH_PROJECTION},
                (SELECT string_agg(o.source_observation_id || ' · ' || to_char(o.observed_on, 'YYYY-MM-DD'),
                                   '，' ORDER BY o.id)
                 FROM observation o WHERE o.id = ANY(CASE WHEN observation_hide_batch.source_user_id IS NULL
                     THEN observation_hide_batch.observation_ids ELSE observation_hide_batch.observation_ids[1:3] END)
                ) AS SampleObservations
            """;

        /// <inheritdoc/>
        public bool UpdateModerationStatus(string observationId, ObservationStatus status)
        {
            // 只允许 0 ↔ 1，不能由过期请求将已下线的数据恢复为公开状态。
            return DatabaseClient.Execute(
                """
                UPDATE observation SET status = @Status, hide_batch_id = NULL, update_time = timezone('utc', now())
                WHERE id = @ObservationId AND status IN (0, 1) AND @Status IN (0, 1) AND status <> @Status
                    AND geoprivacy IN (0, 1) AND withdrawal_reason IS NULL
                """, new { ObservationId = observationId, Status = (short)status }) == 1;
        }

        /// <inheritdoc/>
        public AuthorHideBatchDto? PreviewAuthorHide(string observationId, int adminId, bool cityOnly = false)
        {
            // 以列表中具体的一条观察定位账号。昵称只展示，不能作为匹配条件。
            return DatabaseClient.SelectOne<AuthorHideBatchDto>(
                $"""
                {BATCH_INSERT}
                SELECT @BatchId, @AdminId, anchor.source, anchor.source_user_id, anchor.user_login,
                    CASE WHEN @CityOnly THEN anchor.city_id END,
                    count(DISTINCT o.city_id)::int, array_agg(o.id ORDER BY o.id), timezone('utc', now())
                FROM observation anchor
                JOIN observation o ON o.source = anchor.source AND o.source_user_id = anchor.source_user_id
                WHERE anchor.id = @ObservationId AND anchor.status = 0 AND anchor.geoprivacy IN (0, 1)
                    AND anchor.withdrawal_reason IS NULL AND btrim(anchor.source_user_id) <> ''
                    AND (NOT @CityOnly OR o.city_id = anchor.city_id)
                    AND o.status = 0 AND o.geoprivacy IN (0, 1) AND o.withdrawal_reason IS NULL
                GROUP BY anchor.id
                {PREVIEW_RESULT}
                """, new { ObservationId = observationId, AdminId = adminId, CityOnly = cityOnly, BatchId = Guid.NewGuid().ToString("N") });
        }

        /// <inheritdoc/>
        public AuthorHideBatchDto? PreviewSelectedHide(string[] observationIds, int adminId)
        {
            if (!ValidSelection(observationIds)) return null;
            // 分组计数须等于请求长度，混合来源、重复、缺失或已下线时不产生部分预览。
            return DatabaseClient.SelectOne<AuthorHideBatchDto>(
                $"""
                {BATCH_INSERT}
                SELECT @BatchId, @AdminId, o.source, NULL, '', NULL,
                    count(DISTINCT o.city_id)::int, array_agg(o.id ORDER BY o.id), timezone('utc', now())
                FROM observation o
                WHERE o.id = ANY(@Ids) AND o.status = 0 AND o.geoprivacy IN (0, 1) AND o.withdrawal_reason IS NULL
                GROUP BY o.source HAVING count(*) = cardinality(@Ids)
                {PREVIEW_RESULT}
                """, new { Ids = observationIds, AdminId = adminId, BatchId = Guid.NewGuid().ToString("N") });
        }

        private static bool ValidSelection(string[] ids) => ids is { Length: > 0 and <= 100 }
            && ids.All(id => !string.IsNullOrWhiteSpace(id) && id.Length <= 100);

        /// <inheritdoc/>
        public int ApplyAuthorHide(string batchId, string sourceUserId, int adminId)
            => ApplyHide(batchId, sourceUserId, null, adminId);

        /// <inheritdoc/>
        public int ApplySelectedHide(string batchId, string[] observationIds, int adminId)
            => ValidSelection(observationIds) ? ApplyHide(batchId, null, observationIds, adminId) : 0;

        private int ApplyHide(string batchId, string? sourceUserId, string[]? ids, int adminId)
        {
            // 按作者与按勾选是互斥的两种预览。输入只作绑定值，范围以已存快照为准。
            string confirmation = ids == null
                ? "source_user_id = @SourceUserId"
                : "source_user_id IS NULL AND observation_ids = ARRAY(SELECT unnest(@Ids)::varchar ORDER BY 1)";
            string membership = ids == null
                ? "o.source_user_id = p.source_user_id AND (p.scope_city_id IS NULL OR o.city_id = p.scope_city_id)"
                : "o.id = ANY(p.observation_ids)";
            // 锁住本人未过期的预览及候选行，按精确成员比较，数量相同但成员替换也须重做预览。
            // 最终更新仍只取快照成员，预览之后才入库的记录不会被误伤。
            return DatabaseClient.Execute(
                $"""
                WITH preview AS (
                    SELECT * FROM observation_hide_batch
                    WHERE id = @BatchId AND admin_id = @AdminId AND {confirmation}
                        AND applied_time IS NULL AND preview_time >= timezone('utc', now()) - interval '10 minutes'
                    FOR UPDATE
                ), candidates AS (
                    SELECT o.id, o.city_id FROM observation o
                    JOIN preview p ON p.source = o.source AND {membership}
                    WHERE o.status = 0 AND o.geoprivacy IN (0, 1) AND o.withdrawal_reason IS NULL
                    ORDER BY o.id FOR UPDATE OF o
                ), claimed AS (
                    UPDATE observation_hide_batch b SET applied_time = timezone('utc', now())
                    FROM preview p WHERE b.id = p.id
                        AND p.observation_ids = (SELECT array_agg(id ORDER BY id) FROM candidates)
                        AND p.city_count = (SELECT count(DISTINCT city_id) FROM candidates)
                    RETURNING b.id, b.observation_ids
                )
                UPDATE observation o SET status = 1, hide_batch_id = c.id, update_time = timezone('utc', now())
                FROM claimed c WHERE o.id = ANY(c.observation_ids) AND o.status = 0
                """, new { BatchId = batchId, SourceUserId = sourceUserId, Ids = ids, AdminId = adminId });
        }

        /// <inheritdoc/>
        public List<AuthorHideBatchDto> GetActiveAuthorHides(int adminId)
        {
            return DatabaseClient.SelectList<AuthorHideBatchDto>(
                $"""
                SELECT {BATCH_PROJECTION} FROM observation_hide_batch
                WHERE admin_id = @AdminId AND applied_time IS NOT NULL AND undone_time IS NULL
                ORDER BY applied_time DESC
                """, new { AdminId = adminId });
        }

        /// <inheritdoc/>
        public int UndoAuthorHide(string batchId, int adminId)
        {
            // -1 表示无权或已撤销；0 表示批次有效但成员已被后续操作接管。
            return DatabaseClient.ExecuteScalar<int>(
                """
                WITH batch AS (
                    SELECT id FROM observation_hide_batch
                    WHERE id = @BatchId AND admin_id = @AdminId AND applied_time IS NOT NULL AND undone_time IS NULL
                    FOR UPDATE
                ), restored AS (
                    UPDATE observation o SET status = 0, hide_batch_id = NULL, update_time = timezone('utc', now())
                    FROM batch b WHERE o.hide_batch_id = b.id AND o.status = 1
                        AND o.geoprivacy IN (0, 1) AND o.withdrawal_reason IS NULL
                    RETURNING o.id
                ), closed AS (
                    UPDATE observation_hide_batch b
                    SET undone_time = timezone('utc', now()), restored_count = (SELECT count(*) FROM restored)
                    FROM batch x WHERE b.id = x.id RETURNING b.restored_count
                )
                SELECT coalesce((SELECT restored_count FROM closed), -1)
                """, new { BatchId = batchId, AdminId = adminId });
        }
    }
}
