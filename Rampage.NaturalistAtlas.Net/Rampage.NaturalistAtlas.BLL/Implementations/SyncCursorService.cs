using Rampage.Data;
using Rampage.Data.Query;
using Rampage.DependencyInjection;
using Rampage.Model;
using Rampage.NaturalistAtlas.DAL;
using Rampage.NaturalistAtlas.Model.Dto;
using Rampage.NaturalistAtlas.Model.Enums;
using Rampage.NaturalistAtlas.Model.Filter;
using Rampage.NaturalistAtlas.Model.Po;
using Rampage.Web;
using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rampage.NaturalistAtlas.BLL
{
    /// <summary>
    /// 采集任务管理服务实现（管理后台） / Sync cursor admin service implementation
    /// </summary>
    public class SyncCursorService : SuperService<SyncCursor, ISyncCursorDao>, ISyncCursorService
    {
        [Auto]
        protected ISyncCursorDao SyncCursorDao = default!;

        [Auto]
        protected ICityDao CityDao = default!;


        /// <inheritdoc/>
        public (List<SyncCursor>, Dictionary<int, string>) GetSyncCursorPageList(SyncCursorAdminFilter filter, PagerInfo pager)
        {
            FilterWrapper<SyncCursor> wrapper = new(filter);
            wrapper.OrderBy(m => m.Source);
            wrapper.OrderBy(m => m.CityId);
            wrapper.OrderBy(m => m.Task);

            List<SyncCursor> list = SyncCursorDao.SelectPage(pager, wrapper);
            Dictionary<int, string> cityNameDict = BuildCityNameDict(list.ConvertAll(c => c.CityId));
            return (list, cityNameDict);
        }

        /// <inheritdoc/>
        public SyncTaskConfigEditDto? GetSyncCursorEdit(int id)
        {
            if (id <= 0)
            {
                return null;
            }
            SyncCursor? po = SyncCursorDao.SelectById(id);
            if (po == null)
            {
                return null;
            }
            City? city = CityDao.SelectById(po.CityId);

            JsonObject configNode = ParseConfig(po.Config);
            JsonObject progress = ParseConfig(po.Progress);
            // 展示续跑页码与候选数量，避免在后台渲染几百行原始物种和图片字段。
            if (progress["WantedDraft"]?["Groups"] is JsonArray groups)
            {
                foreach (JsonObject group in groups.OfType<JsonObject>())
                {
                    if (group["Rows"] is JsonArray rows)
                    {
                        group["CandidateCount"] = rows.Count;
                        group.Remove("Rows");
                    }
                }
            }
            return new SyncTaskConfigEditDto
            {
                Id = po.Id,
                Source = po.Source,
                CityId = po.CityId,
                CityName = city?.Name,
                Task = po.Task,
                Watermark = po.Watermark,
                LastRunStatus = po.LastRunStatus,
                LastRunTime = po.LastRunTime,
                LastRunMessage = po.LastRunMessage,
                ConfigJson = po.Config,
                ConfigVersion = po.ConfigVersion,
                ProgressJson = progress.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                RequestBudget = ReadInt(configNode, "RequestBudget"),
                BatchSize = ReadInt(configNode, "BatchSize"),
                FromDate = ReadDateTime(configNode, "FromDate"),
                ToDate = ReadDateTime(configNode, "ToDate"),
                SampleSize = ReadInt(configNode, "SampleSize")
            };
        }

        /// <inheritdoc/>
        public R SaveSyncCursorConfig(SyncTaskConfigInput input)
        {
            if (input == null || input.Id <= 0)
            {
                return R.Failure("参数无效");
            }
            SyncCursor? origin = SyncCursorDao.SelectById(input.Id);
            if (origin == null)
            {
                return R.Failure("指定的采集任务不存在");
            }
            const string conflict = "任务配置已被其他操作更新，请刷新后重新核对";
            if (origin.ConfigVersion != input.ConfigVersion)
            {
                return R.Failure(conflict);
            }
            JsonObject config = ParseConfig(origin.Config);
            string original = config.ToJsonString();
            string? error = MergeConfig(origin, config, input, DateOnly.FromDateTime(UtcNow), out bool resetProgress);
            if (error != null)
            {
                return R.Failure(error);
            }
            string merged = config.ToJsonString();
            if (original == merged)
            {
                return R.Success();
            }
            return SyncCursorDao.UpdateConfig(origin.Id, input.ConfigVersion, merged, resetProgress, UtcNow)
                ? R.Success() : R.Failure(conflict);
        }

        /// <summary>仅合并相应任务的操作员参数，单边编辑也要检查与保留值组合后的日期窗。</summary>
        internal static string? MergeConfig(SyncCursor origin, JsonObject config, SyncTaskConfigInput input, DateOnly today, out bool resetProgress)
        {
            resetProgress = false;
            bool backfill = origin.Task == SyncTaskCodes.Backfill;
            if (input.BatchSize.HasValue)
            {
                int max = origin.Task switch
                {
                    SyncTaskCodes.WantedSync => 500,
                    SyncTaskCodes.Increment or SyncTaskCodes.Backfill => origin.Source == AtlasSource.Gbif ? 300 : 200,
                    _ => 0
                };
                if (max == 0 || input.BatchSize < 1 || input.BatchSize > max)
                {
                    return "批量大小不适用于该任务或超出允许范围";
                }
                config["BatchSize"] = input.BatchSize.Value;
            }
            if (input.SampleSize.HasValue)
            {
                if (origin.Task != SyncTaskCodes.DeletionCheck || input.SampleSize is < 1 or > 1000)
                {
                    return "抽样数不适用于该任务或超出允许范围";
                }
                config["SampleSize"] = input.SampleSize.Value;
            }
            if (input.RequestBudget.HasValue)
            {
                if (origin.Task != SyncTaskCodes.Histogram || input.RequestBudget is < 1 or > 1000)
                {
                    return "请求预算不适用于该任务或超出允许范围";
                }
                config["RequestBudget"] = input.RequestBudget.Value;
            }
            if (!backfill)
            {
                return input.FromDate.HasValue || input.ToDate.HasValue ? "仅回补任务支持日期窗口" : null;
            }

            foreach ((string key, DateTime? date) in new[] { ("FromDate", input.FromDate), ("ToDate", input.ToDate) })
            {
                if (!date.HasValue)
                {
                    continue;
                }
                string formatted = date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                resetProgress |= config[key]?.ToString() != formatted;
                config[key] = formatted;
            }
            DateOnly to = Collection.CollectionWindow.ReadDate(config, "ToDate") ?? today;
            DateOnly? from = Collection.CollectionWindow.ReadDate(config, "FromDate");
            if (from > to || (!from.HasValue && to.Year <= 2))
            {
                return "回补窗口起始日不能晚于截止日，请核对已保存的日期及本次修改";
            }
            return null;
        }

        /// <summary>
        /// 解析 config JSONB 为可写节点；空/非法时给空对象（保存时重建）
        /// Parse the config JSONB into a mutable node; empty or invalid yields an empty object
        /// </summary>
        private JsonObject ParseConfig(string? config)
        {
            if (!string.IsNullOrWhiteSpace(config))
            {
                try
                {
                    if (JsonNode.Parse(config) is JsonObject node)
                    {
                        return node;
                    }
                }
                catch (JsonException)
                {
                    // 非法 JSON 视为空配置
                }
            }
            return new JsonObject();
        }

        private int? ReadInt(JsonObject node, string key)
        {
            return node.TryGetPropertyValue(key, out JsonNode? value) && value != null
                ? (int?)value
                : null;
        }

        private DateTime? ReadDateTime(JsonObject node, string key)
        {
            if (node.TryGetPropertyValue(key, out JsonNode? value) && value != null
                && DateTime.TryParse(value.ToString(), out DateTime parsed))
            {
                return parsed;
            }
            return null;
        }

        private Dictionary<int, string> BuildCityNameDict(List<int> cityIdList)
        {
            Dictionary<int, string> dict = new Dictionary<int, string>();
            List<int> distinctIdList = cityIdList.Distinct().ToList();
            if (distinctIdList.Count == 0)
            {
                return dict;
            }
            foreach (City city in CityDao.SelectByIds(distinctIdList))
            {
                dict[city.Id] = city.Name ?? city.Id.ToString();
            }
            return dict;
        }

    }
}
