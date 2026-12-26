using Rampage.Hierarchy;
using Rampage.NaturalistAtlas.Model.Enums;
using Rampage.NaturalistAtlas.Model.Po;
using System;

namespace Rampage.NaturalistAtlas.DAL
{
    /// <summary>
    /// 采集水位 Dao / Sync cursor Dao
    /// </summary>
    public interface ISyncCursorDao : ISuperDao<SyncCursor>
    {
        /// <summary>仅查询看板健康度字段，避免加载全部任务的 JSON 配置和采集断点。</summary>
        List<SyncCursor> GetHealthRows();

        /// <summary>按配置顺序批量排除已完成回补，尚无游标的新城市也必须返回。</summary>
        List<int> GetPendingBackfillCityIds(AtlasSource source, List<int> cityIds, DateOnly today);

        /// <summary>
        /// 按 源+城市+任务 定位水位行 / Locate the cursor row by source + city + task
        /// </summary>
        /// <param name="source">数据源 / Data source</param>
        /// <param name="cityId">城市Id（全局任务约定 0）/ City id (0 by convention for global tasks)</param>
        /// <param name="task">任务类型（SyncTaskCodes）/ Task type (SyncTaskCodes)</param>
        /// <returns>水位行，不存在返回 null / The cursor row, or null when missing</returns>
        SyncCursor? GetByTask(AtlasSource source, int cityId, string task);

        /// <summary>管理员提交时检查表单版本，换窗时原子清除该任务的进度。</summary>
        bool UpdateConfig(int id, int version, string config, bool resetProgress, DateTime now);

        /// <summary>在已提交一页观察后保存断点，不改变上次完成状态或增量水位。</summary>
        bool UpdateCheckpoint(SyncCursor snapshot, string progress, DateTime now);

        /// <summary>仅当前配置版本及断点仍匹配时才提交。失败时保留原断点和水位。</summary>
        bool UpdateRun(SyncCursor snapshot, CursorRunStatus status, string message, DateTime now,
            string? progress = null, DateTime? watermark = null);
    }
}
