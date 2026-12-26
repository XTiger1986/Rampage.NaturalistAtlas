using Rampage.NaturalistAtlas.Model.Dto.External;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Rampage.NaturalistAtlas.Collection
{
    /// <summary>一次按 ID 排序的增量扫描可跨多个运行周期，水位只在确认扫尽后推进。</summary>
    internal sealed class InatIncrementScan
    {
        private const int SAFETY_MINUTES = 5;
        private const int FIRST_LOOKBACK_HOURS = 2;

        internal DateTime Since { get; }
        internal DateTime StartedAt { get; }
        internal long LastId { get; private set; }
        internal DateTime? MaxUpdated { get; private set; }

        internal InatIncrementScan(JsonObject progress, DateTime? watermark, DateTime now)
        {
            DateTime? since = InatMapper.ParseUtcDateTime((string?)progress["IncSince"]);
            DateTime? started = InatMapper.ParseUtcDateTime((string?)progress["IncStartedAt"]);
            DateTime? previousMax = InatMapper.ParseUtcDateTime((string?)progress["IncMaxUpdated"]);
            Since = since ?? watermark ?? now.AddHours(-FIRST_LOOKBACK_HOURS);
            StartedAt = now;
            // 旧版没有完整的扫描时间与最大更新时间，沿用 since 从头安全回放一次。
            if (since.HasValue && started.HasValue && previousMax.HasValue && (long?)progress["IncLastId"] > 0)
            {
                LastId = (long)progress["IncLastId"]!;
                StartedAt = started.Value;
                MaxUpdated = previousMax;
            }
        }

        internal List<InatObservationDto> ReadPage(InatObservationsResponse? response, int limit)
        {
            List<InatObservationDto> rows = CollectionWindow.ValidateInat(response, LastId, limit);
            foreach (InatObservationDto row in rows)
            {
                DateTime updated = InatMapper.ParseUtcDateTime(row.UpdatedAt)
                    ?? throw new InvalidDataException("iNaturalist 缺少有效 updated_at，保留原断点");
                if (!MaxUpdated.HasValue || updated > MaxUpdated)
                {
                    MaxUpdated = updated;
                }
                LastId = row.Id!.Value;
            }
            return rows;
        }

        internal DateTime? Save(JsonObject progress, DateTime? watermark, bool swept)
        {
            if (!swept)
            {
                progress["IncSince"] = Since.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                progress["IncStartedAt"] = StartedAt.ToString("O", CultureInfo.InvariantCulture);
                progress["IncLastId"] = LastId;
                progress["IncMaxUpdated"] = MaxUpdated?.ToString("O", CultureInfo.InvariantCulture);
                return null;
            }

            progress.Remove("IncSince");
            progress.Remove("IncStartedAt");
            progress.Remove("IncLastId");
            progress.Remove("IncMaxUpdated");
            if (MaxUpdated == null)
            {
                return null;
            }
            // 已扫过的小 ID 在后续轮次仍可能被更新，下一次必须覆盖本次扫描起点。
            DateTime bound = MaxUpdated.Value < StartedAt ? MaxUpdated.Value : StartedAt;
            DateTime candidate = bound.AddMinutes(-SAFETY_MINUTES);
            // 整批记录可能都落在上次的安全回看区间。完整再扫一遍且没有更新后，
            // 以本次扫描起点回退，防止密集批次永久重放，同时覆盖本轮扫描期间的更新。
            if (candidate <= watermark && MaxUpdated <= StartedAt.AddMinutes(-SAFETY_MINUTES))
            {
                candidate = StartedAt.AddMinutes(-SAFETY_MINUTES);
            }
            return !watermark.HasValue || candidate > watermark ? candidate : null;
        }
    }
}
