using Rampage.Hierarchy;
using Rampage.NaturalistAtlas.Model.Enums;
using Rampage.NaturalistAtlas.Model.Po;
using System;
using System.Collections.Generic;

namespace Rampage.NaturalistAtlas.DAL
{
    /// <summary>
    /// 采集水位 Dao 实现 / Sync cursor Dao implementation
    /// </summary>
    public class SyncCursorDao : SuperDao<SyncCursor>, ISyncCursorDao
    {
        /// <inheritdoc/>
        public List<int> GetPendingBackfillCityIds(AtlasSource source, List<int> cityIds, DateOnly today)
        {
            if (cityIds.Count == 0)
            {
                return new List<int>();
            }
            // BfNextDate 和窗口终点均为 yyyy-MM-dd。与 CollectionWindow.IsBackfillDone 保持一致。
            return DatabaseClient.SelectList<SyncCursor>(
                """
                SELECT requested.city_id AS CityId
                FROM unnest(CAST(@Ids AS int[])) WITH ORDINALITY AS requested(city_id, position)
                WHERE NOT EXISTS (
                    SELECT 1 FROM sync_cursor c
                    WHERE c.source = @Source AND c.task = @Task AND c.city_id = requested.city_id
                      AND (c.progress ->> 'BfDone' = 'true'
                        OR c.progress ->> 'BfNextDate' > COALESCE(c.config ->> 'ToDate', c.progress ->> 'BfWindowEnd', @Today))
                )
                ORDER BY requested.position
                """, new
                {
                    Ids = cityIds.ToArray(), Source = (short)source, Task = SyncTaskCodes.Backfill,
                    Today = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                }).ConvertAll(c => c.CityId);
        }

        public List<SyncCursor> GetHealthRows()
        {
            return DatabaseClient.SelectList<SyncCursor>(
                """
                SELECT source AS Source, city_id AS CityId, task AS Task, last_run_status AS LastRunStatus,
                    last_run_time AS LastRunTime, last_run_message AS LastRunMessage
                FROM sync_cursor
                """);
        }

        /// <inheritdoc/>
        public SyncCursor? GetByTask(AtlasSource source, int cityId, string task)
        {
            List<SyncCursor> rows = DatabaseClient.SelectList<SyncCursor>(
                @"SELECT id AS Id, source AS Source, city_id AS CityId, task AS Task, watermark AS Watermark,
                    config AS Config, config_version AS ConfigVersion, progress AS Progress,
                    last_run_status AS LastRunStatus, last_run_time AS LastRunTime,
                    last_run_message AS LastRunMessage, create_time AS CreateTime, update_time AS UpdateTime
                FROM sync_cursor WHERE source = @Source AND city_id = @CityId AND task = @Task",
                new { Source = (short)source, CityId = cityId, Task = task });
            return rows.Count > 0 ? rows[0] : null;
        }

        /// <inheritdoc/>
        public bool UpdateConfig(int id, int version, string config, bool resetProgress, DateTime now)
        {
            return DatabaseClient.Execute(
                @"UPDATE sync_cursor
                    SET config = CAST(@Config AS jsonb), config_version = config_version + 1,
                        progress = CASE WHEN @Reset THEN '{}'::jsonb ELSE progress END,
                        update_time = @Now
                  WHERE id = @Id AND config_version = @Version",
                new { Id = id, Version = version, Config = config, Reset = resetProgress, Now = now }) == 1;
        }

        /// <inheritdoc/>
        public bool UpdateCheckpoint(SyncCursor snapshot, string progress, DateTime now)
        {
            return DatabaseClient.Execute(
                @"UPDATE sync_cursor SET progress = CAST(@Progress AS jsonb), update_time = @Now
                  WHERE id = @Id AND config_version = @Version AND progress = CAST(@Original AS jsonb)
                    AND watermark IS NOT DISTINCT FROM CAST(@OldWatermark AS timestamp)",
                new
                {
                    snapshot.Id, Version = snapshot.ConfigVersion, Original = snapshot.Progress,
                    OldWatermark = snapshot.Watermark, Progress = progress, Now = now
                }) == 1;
        }

        /// <inheritdoc/>
        public bool UpdateRun(SyncCursor snapshot, CursorRunStatus status, string message, DateTime now,
            string? progress = null, DateTime? watermark = null)
        {
            return DatabaseClient.Execute(
                @"UPDATE sync_cursor
                    SET progress = COALESCE(CAST(@Progress AS jsonb), progress),
                        watermark = COALESCE(CAST(@Watermark AS timestamp), watermark),
                        last_run_status = @Status, last_run_message = @Message, last_run_time = @Now, update_time = @Now
                  WHERE id = @Id AND config_version = @Version AND progress = CAST(@Original AS jsonb)
                    AND watermark IS NOT DISTINCT FROM CAST(@OldWatermark AS timestamp)",
                new
                {
                    snapshot.Id, Version = snapshot.ConfigVersion, Original = snapshot.Progress,
                    OldWatermark = snapshot.Watermark, Progress = progress, Watermark = watermark,
                    Status = (short)status, Message = message, Now = now
                }) == 1;
        }
    }
}
