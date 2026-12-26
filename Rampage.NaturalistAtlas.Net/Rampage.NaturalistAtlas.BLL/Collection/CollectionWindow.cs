using Rampage.NaturalistAtlas.Model.Dto.External;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Rampage.NaturalistAtlas.Collection
{
    /// <summary>回补及 GBIF 增量共用含首尾日期窗。只有完整匹配切片边界的分页断点可以复用。</summary>
    internal sealed record CollectionWindow(
        DateOnly Start, DateOnly End, DateOnly Through, int Days, bool Increment, long LastId, int Offset)
    {
        private string Prefix => Increment ? "Inc" : "Bf";
        private string OffsetKey => Increment ? "IncOffset" : "BfLastOffset";
        public string EventDate => FormattableString.Invariant($"{Start:yyyy-MM-dd},{End:yyyy-MM-dd}");

        internal static DateOnly? ReadDate(JsonObject node, string key)
        {
            return node[key] == null ? null : DateOnly.ParseExact(node[key]!.ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        internal static bool IsBackfillDone(JsonObject config, JsonObject progress, DateOnly today)
        {
            DateOnly to = ReadDate(config, "ToDate") ?? ReadDate(progress, "BfWindowEnd") ?? today;
            return (bool?)progress["BfDone"] == true || ReadDate(progress, "BfNextDate") > to;
        }

        internal static CollectionWindow Resolve(JsonObject config, JsonObject progress, DateOnly today, bool increment)
        {
            string prefix = increment ? "Inc" : "Bf";
            DateOnly? anchored = ReadDate(progress, prefix + "WindowEnd");
            DateOnly through = increment ? anchored ?? today : ReadDate(config, "ToDate") ?? anchored ?? today;
            DateOnly? next = ReadDate(progress, prefix + "NextDate");
            int? savedDays = (int?)progress[prefix + "SliceDays"];
            int days = savedDays ?? (increment ? (int?)config["WindowDays"] ?? 45 : (int?)config["SliceDays"] ?? 30);
            if (days < 1)
            {
                throw new InvalidOperationException("采集窗口天数必须大于 0");
            }

            // 旧版 GBIF 增量按截止日减 WindowDays 起扫，实际多一天。已有偏移按原区间续完。
            bool legacyIncrement = increment && anchored.HasValue && !next.HasValue && (int?)progress["IncOffset"] > 0;
            if (legacyIncrement)
            {
                days++;
            }
            DateOnly start = next ?? (increment ? through.AddDays(1 - days)
                : ReadDate(config, "FromDate") ?? through.AddMonths(-24));
            if (start > through)
            {
                throw new InvalidOperationException("采集窗口起始日不能晚于截止日");
            }
            DateOnly end = start.AddDays(Math.Min(days - 1, through.DayNumber - start.DayNumber));
            bool samePage = legacyIncrement || (next.HasValue && ReadDate(progress, prefix + "SliceEnd") == end);
            // 旧回补仅记了 id/offset，未保存旧片终点。改变边界后只重读该片，避免漏采。
            long id = samePage && !increment ? (long?)progress["BfLastId"] ?? 0 : 0;
            int offset = samePage ? (int?)progress[increment ? "IncOffset" : "BfLastOffset"] ?? 0 : 0;
            return new CollectionWindow(start, end, through, days, increment, id, offset);
        }

        internal void Save(JsonObject progress, long lastId = 0, int offset = 0)
        {
            progress[Prefix + "WindowEnd"] = Through.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            progress[Prefix + "NextDate"] = Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            progress[Prefix + "SliceEnd"] = End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            progress[Prefix + "SliceDays"] = Days;
            if (!Increment)
            {
                progress.Remove("BfLastId");
                if (lastId > 0)
                {
                    progress["BfLastId"] = lastId;
                }
            }
            progress.Remove(OffsetKey);
            if (offset > 0)
            {
                progress[OffsetKey] = offset;
            }
        }

        /// <summary>当前片已扫尽。返回 true 表示整个窗口完成。</summary>
        internal bool Advance(JsonObject progress)
        {
            Save(progress);
            progress.Remove(Prefix + "SliceEnd");
            if (End < Through)
            {
                progress[Prefix + "NextDate"] = End.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                return false;
            }
            progress.Remove(Prefix + "NextDate");
            progress.Remove(Prefix + "SliceDays");
            if (Increment)
            {
                progress.Remove("IncWindowEnd");
            }
            else
            {
                progress["BfDone"] = true;
            }
            return true;
        }

        internal CollectionWindow Halve()
        {
            int length = End.DayNumber - Start.DayNumber + 1;
            if (length == 1)
            {
                throw new InvalidOperationException($"GBIF {Start:yyyy-MM-dd} 单日超过 {GbifApiClient.MAX_QUERY_RECORDS} 条，采集阻塞，请按更小地理范围拆分");
            }
            int days = length / 2;
            return this with { End = Start.AddDays(days - 1), Days = days, LastId = 0, Offset = 0 };
        }

        /// <summary>检查页结构，空页必须有可确认的终点，防止异常 200 推进水位。</summary>
        internal static List<GbifOccurrenceDto> ValidateGbif(GbifSearchResponse? response, int offset, int limit)
        {
            if (response?.Results == null || response.Count is not long count || response.EndOfRecords is not bool end
                || response.Results.Count > limit || response.Results.Any(r => r?.Key is null or <= 0)
                || count < offset + response.Results.Count || end != (count == offset + response.Results.Count)
                || (!end && response.Results.Count < limit))
            {
                throw new InvalidDataException("GBIF 分页响应缺失或数量不符，保留原断点");
            }
            return response.Results;
        }

        internal static List<InatObservationDto> ValidateInat(InatObservationsResponse? response, long lastId, int limit)
        {
            if (response?.Results == null || response.TotalResults is not long count
                || response.Results.Count != Math.Min(count, limit))
            {
                throw new InvalidDataException("iNaturalist 分页响应缺失或数量不符，保留原断点");
            }
            foreach (InatObservationDto row in response.Results)
            {
                if (row?.Id is not long id || id <= lastId)
                {
                    throw new InvalidDataException("iNaturalist 分页 ID 缺失或未递增，保留原断点");
                }
                lastId = id;
            }
            return response.Results;
        }
    }
}
