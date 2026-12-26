using Rampage.AppLog;
using Rampage.Data.Query;
using Rampage.DependencyInjection;
using Rampage.Enums;
using Rampage.NaturalistAtlas.BLL;
using Rampage.NaturalistAtlas.DAL;
using Rampage.NaturalistAtlas.Model.Dto;
using Rampage.NaturalistAtlas.Model.Dto.External;
using Rampage.NaturalistAtlas.Model.Enums;
using Rampage.NaturalistAtlas.Model.Po;
using Rampage.Utilities;
using Rampage.Web;
using System;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rampage.NaturalistAtlas.Collection
{
    /// <summary>
    /// 采集执行服务实现：编排"拉取 → 映射 → 入库 → 水位/日志"全程；SQL 全部收口在 DAL。
    /// 单源失败/熔断只影响该源（异常在 runner 内消化为 sync_log 状态）
    /// Collection execution: orchestrates fetch → map → upsert → watermark/log end to end; SQL stays in the DAL.
    /// A failing or circuit-broken source affects itself only (the runner folds exceptions into sync_log status)
    /// </summary>
    public class AtlasCollectionService : SuperService<SyncLog, ISyncLogDao>, IAtlasCollectionService
    {
        /// <summary>iNat 单周期页数上限（预算封顶 50×200 条/周期）/ iNat page cap per cycle (budget: 50×200 rows)</summary>
        private const int MAX_PAGES_PER_RUN = 50;

        /// <summary>iNat 对账单批 id 数 / iNat deletion-check ids per batch call</summary>
        private const int INAT_ID_BATCH_SIZE = 100;

        /// <summary>分类刷新每批条数 / Taxon refresh batch size</summary>
        private const int TAXON_REFRESH_BATCH_SIZE = 100;

        /// <summary>集邮缺口单轮请求预算（每城至少 13 请求，翻页时更多；城市多时靠 CityIndex 轮转续跑）/ Collection-gap request budget per run (≥13 per city with paging; rotation continues larger sets)</summary>
        private const int WANTED_REQUEST_BUDGET = 91;

        [Auto]
        protected ISyncLogDao SyncLogDao = default!;

        [Auto]
        protected ISyncCursorDao SyncCursorDao = default!;

        [Auto]
        protected IObservationDao ObservationDao = default!;

        [Auto]
        protected ITaxonDao TaxonDao = default!;

        [Auto]
        protected ICityDao CityDao = default!;

        [Auto]
        protected ICityWantedTaxonDao CityWantedTaxonDao = default!;

        [Auto]
        protected IEmergenceHistoryDao EmergenceHistoryDao = default!;

        [Auto]
        protected ISettingService SettingService = default!;

        /// <summary>
        /// 同源任务串行锁：增量与回补作业并发运行时，同源两个事务可能对同一分类"先查后插"撞唯一键，
        /// 按源串行化执行体消除竞态（不同源仍可并行）
        /// Per-source task locks: concurrent increment/backfill jobs can race on taxon
        /// find-or-insert (unique-key violation); serializing per source removes the race while
        /// keeping different sources parallel
        /// </summary>
        private static readonly SourceRunCoordinator RUNS = new SourceRunCoordinator();

        /// <summary>
        /// 双通道进度输出：控制台紧凑单行（运行可观测），文件日志完整上下文（排障）
        /// Dual-channel progress output: compact console line for live visibility, full context in the file log
        /// </summary>
        private void LogInfo(string message)
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {message}");
            RampageLogger.Info(message);
        }

        /// <summary>任务运行上下文（runner 组装）/ Task-run context (assembled by the runner)</summary>
        private class TaskRunContext
        {
            public GeneralSetting Setting = default!;
            public City? City;
            public SyncCursor Cursor = default!;
            public JsonObject Config = new JsonObject();
            public JsonObject Progress = new JsonObject();
            public TaskRunResult Result = default!;
        }

        /// <summary>任务运行结果（成功路径回填日志与水位）/ Task-run result (feeds the log and watermark on success)</summary>
        private class TaskRunResult
        {
            public SourceApiClient? Api;
            public int RequestCount => Api?.RequestCount ?? 0;
            public int RequestFailCount => Api?.RequestFailCount ?? 0;
            public long RateWaitMs => Api?.RateWaitMs ?? 0;
            public long LockWaitMs;
            public int ReturnedCount;
            public int DuplicateCount;
            public int FilteredCount;
            public int UnchangedCount;
            public int PageCount;
            public long PageElapsedMs;
            public int InsertCount;
            public int UpdateCount;
            public int FailCount;
            public DateTime? NewWatermark;
            public string Message = string.Empty;
        }

        /// <summary>观察与所属分类的映射对（入库编排的基本单位）/ An observation paired with its taxon (the unit of ingest orchestration)</summary>
        private class IngestPair
        {
            public Observation Observation = default!;
            public Taxon Taxon = default!;
        }

        #region 对外入口

        /// <inheritdoc/>
        public async Task RunIncrementAsync(AtlasSource source, int cityId)
        {
            await RunTaskAsync(source, cityId, SyncTaskCodes.Increment, ctx =>
                source == AtlasSource.INaturalist ? RunInatIncrementAsync(ctx) : RunGbifWindowAsync(ctx, true));
        }

        /// <inheritdoc/>
        public async Task RunBackfillSliceAsync(AtlasSource source, int cityId)
        {
            await RunTaskAsync(source, cityId, SyncTaskCodes.Backfill, ctx =>
                source == AtlasSource.INaturalist ? RunInatBackfillSliceAsync(ctx) : RunGbifWindowAsync(ctx, false),
                silentWhen: ctx => CollectionWindow.IsBackfillDone(ctx.Config, ctx.Progress, DateOnly.FromDateTime(UtcNow)));
        }

        /// <inheritdoc/>
        public async Task RunDeletionCheckAsync(AtlasSource source, int cityId)
        {
            await RunTaskAsync(source, cityId, SyncTaskCodes.DeletionCheck, ctx =>
                source == AtlasSource.INaturalist ? RunInatDeletionCheckAsync(ctx) : RunGbifDeletionCheckAsync(ctx));
        }

        /// <inheritdoc/>
        public async Task RunTaxonRefreshAsync(AtlasSource source)
        {
            await RunTaskAsync(source, 0, SyncTaskCodes.TaxonRefresh, ctx =>
                source == AtlasSource.INaturalist ? RunInatTaxonRefreshAsync(ctx) : RunGbifTaxonRefreshAsync(ctx));
        }

        /// <inheritdoc/>
        public async Task RunWantedSyncAsync()
        {
            await RunTaskAsync(AtlasSource.INaturalist, 0, SyncTaskCodes.WantedSync, RunWantedSyncBodyAsync);
        }

        /// <inheritdoc/>
        public async Task RunHistogramAsync(int cityId)
        {
            await RunTaskAsync(AtlasSource.INaturalist, cityId, SyncTaskCodes.Histogram, RunHistogramBodyAsync);
        }

        /// <inheritdoc/>
        public List<int> GetCollectionCityIdsList()
        {
            return ParseCollectionCities(SettingService.GetSettingFromCache<GeneralSetting>()).ConvertAll(c => c.Id);
        }

        /// <inheritdoc/>
        public List<int> GetPendingBackfillCityIds(AtlasSource source, List<int> cityIds)
        {
            return SyncCursorDao.GetPendingBackfillCityIds(source, cityIds, DateOnly.FromDateTime(UtcNow));
        }

        /// <inheritdoc/>
        public int UpdateInterruptedRuns()
        {
            return SyncLogDao.UpdateStaleRunningFailed(UtcNow.AddHours(-1), RUNS.ActiveIds);
        }

        #endregion

        #region 任务执行体

        /// <summary>按 ID 翻页，跨轮保存同一次扫描的起点和最大更新时间。</summary>
        private async Task<TaskRunResult> RunInatIncrementAsync(TaskRunContext ctx)
        {
            TaskRunResult result = ctx.Result;
            InatApiClient api = new InatApiClient(ctx.Setting.InatApiBaseUrl, ctx.Setting.InatRateLimitPerMinute);
            result.Api = api;
            DateTime now = UtcNow;
            InatIncrementScan scan = new InatIncrementScan(ctx.Progress, ctx.Cursor.Watermark, now);
            int batchSize = Math.Clamp(ReadConfigInt(ctx.Config, "BatchSize", 200), 1, 200);
            bool swept = false;
            for (int page = 1; page <= MAX_PAGES_PER_RUN; page++)
            {
                Dictionary<string, object?> query = BuildInatBaseQuery(ctx.City!, batchSize);
                query["updated_since"] = scan.Since.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                if (scan.LastId > 0)
                {
                    query["id_above"] = scan.LastId;
                }
                long pageStart = Stopwatch.GetTimestamp();
                InatObservationsResponse? response = await api.FetchObservationsAsync(query);
                List<InatObservationDto> rows = scan.ReadPage(response, batchSize);
                IngestInatBatch(rows, ctx.Cursor.CityId, now, result);
                scan.Save(ctx.Progress, ctx.Cursor.Watermark, false);
                CommitPage(ctx, pageStart);
                LogInfo($"[iNat增量] 城市{ctx.Cursor.CityId} 第{page}页 取{rows.Count}条 累计新增{result.InsertCount} 更新{result.UpdateCount} 失败{result.FailCount} id>{scan.LastId}");
                if (rows.Count < batchSize)
                {
                    swept = true;
                    break;
                }
            }
            result.NewWatermark = scan.Save(ctx.Progress, ctx.Cursor.Watermark, swept);
            string state = swept ? "扫描完成" : $"已存断点(id>{scan.LastId})";
            result.Message = $"{state} 新增{result.InsertCount} 更新{result.UpdateCount} 失败{result.FailCount} 请求{result.RequestCount}";
            return result;
        }

        /// <summary>iNat 回补日窗，页预算耗尽时将日期边界与最后 ID 一同保存。</summary>
        private async Task<TaskRunResult> RunInatBackfillSliceAsync(TaskRunContext ctx)
        {
            TaskRunResult result = ctx.Result;
            DateTime now = UtcNow;
            CollectionWindow window = CollectionWindow.Resolve(ctx.Config, ctx.Progress, DateOnly.FromDateTime(now), false);
            InatApiClient api = new InatApiClient(ctx.Setting.InatApiBaseUrl, ctx.Setting.InatRateLimitPerMinute);
            result.Api = api;
            int batchSize = Math.Clamp(ReadConfigInt(ctx.Config, "BatchSize", 200), 1, 200);
            long lastId = window.LastId;
            bool swept = false;
            for (int page = 1; page <= MAX_PAGES_PER_RUN; page++)
            {
                Dictionary<string, object?> query = BuildInatBaseQuery(ctx.City!, batchSize);
                query["d1"] = window.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                query["d2"] = window.End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (lastId > 0)
                {
                    query["id_above"] = lastId;
                }
                long pageStart = Stopwatch.GetTimestamp();
                InatObservationsResponse? response = await api.FetchObservationsAsync(query);
                List<InatObservationDto> rows = CollectionWindow.ValidateInat(response, lastId, batchSize);
                IngestInatBatch(rows, ctx.Cursor.CityId, now, result);
                if (rows.Count > 0)
                {
                    lastId = rows[^1].Id!.Value;
                }
                window.Save(ctx.Progress, lastId);
                CommitPage(ctx, pageStart);
                LogInfo($"[iNat回补] 城市{ctx.Cursor.CityId} 切片{window.EventDate} 第{page}页 取{rows.Count}条 累计新增{result.InsertCount} 更新{result.UpdateCount} id>{lastId}");
                if (rows.Count < batchSize)
                {
                    swept = true;
                    break;
                }
            }
            if (swept)
            {
                window.Advance(ctx.Progress);
            }
            else
            {
                window.Save(ctx.Progress, lastId);
            }
            result.Message = $"切片{window.EventDate} {(swept ? "完成" : "续采中")} 新增{result.InsertCount} 更新{result.UpdateCount} 失败{result.FailCount}";
            return result;
        }

        /// <summary>GBIF 回补和滚动增量共享分页、截断检查及超限拆窗。回补每轮仅处理一个切片。</summary>
        private async Task<TaskRunResult> RunGbifWindowAsync(TaskRunContext ctx, bool increment)
        {
            TaskRunResult result = ctx.Result;
            GbifApiClient api = new GbifApiClient(ctx.Setting.GbifApiBaseUrl, ctx.Setting.GbifRateLimitPerMinute);
            result.Api = api;
            int maxPages = increment ? Math.Max(1, ReadConfigInt(ctx.Config, "MaxPagesPerRun", 20)) : MAX_PAGES_PER_RUN;
            int pageSize = Math.Clamp(ReadConfigInt(ctx.Config, "BatchSize", GbifApiClient.MAX_PAGE_SIZE), 1, GbifApiClient.MAX_PAGE_SIZE);
            DateTime now = UtcNow;
            DateOnly today = DateOnly.FromDateTime(now);
            CollectionWindow window = CollectionWindow.Resolve(ctx.Config, ctx.Progress, today, increment);
            int offset = window.Offset;
            string state = "续采中";
            for (int page = 1; page <= maxPages; page++)
            {
                int limit = (int)Math.Min(pageSize, GbifApiClient.MAX_QUERY_RECORDS - offset);
                if (limit < 1)
                {
                    throw new InvalidOperationException($"GBIF {window.EventDate} 断点偏移 {offset} 超出查询上限");
                }
                long pageStart = Stopwatch.GetTimestamp();
                GbifSearchResponse? response = await api.SearchOccurrencesAsync(BuildGbifQuery(ctx.City!, window.EventDate, limit, offset));
                List<GbifOccurrenceDto> rows = CollectionWindow.ValidateGbif(response, offset, limit);
                if (response!.Count > GbifApiClient.MAX_QUERY_RECORDS)
                {
                    window = window.Halve();
                    offset = 0;
                    window.Save(ctx.Progress);
                    state = $"单窗超限，缩至{window.Days}天";
                    LogInfo($"[GBIF] 城市{ctx.Cursor.CityId} {state}");
                    continue;
                }
                IngestGbifBatch(rows, ctx.Cursor.CityId, now, result);
                offset += rows.Count;
                state = $"续采中(已拉{offset})";
                LogInfo($"[GBIF] 城市{ctx.Cursor.CityId} 切片{window.EventDate} 第{page}页 取{rows.Count}条 累计新增{result.InsertCount} 更新{result.UpdateCount} 偏移{offset}/{response.Count}");
                if (response.EndOfRecords == true)
                {
                    bool done = window.Advance(ctx.Progress);
                    CommitPage(ctx, pageStart);
                    state = done ? "窗口完成" : "切片完成";
                    if (done || !increment || page == maxPages)
                    {
                        break;
                    }
                    window = CollectionWindow.Resolve(ctx.Config, ctx.Progress, today, true);
                    offset = window.Offset;
                }
                else
                {
                    window.Save(ctx.Progress, offset: offset);
                    CommitPage(ctx, pageStart);
                }
            }
            // GBIF 无更新时间水位，增量成功时间仅用于诊断。
            result.NewWatermark = increment ? now : null;
            result.Message = $"切片{window.EventDate} {state} 新增{result.InsertCount} 更新{result.UpdateCount} 失败{result.FailCount} 请求{result.RequestCount}";
            return result;
        }

        /// <summary>iNat 删除对账：批量 id 查询，逐条确认缺席后下线 / Verify absence before withdrawal</summary>
        private async Task<TaskRunResult> RunInatDeletionCheckAsync(TaskRunContext ctx)
        {
            TaskRunResult result = ctx.Result;
            InatApiClient api = new InatApiClient(ctx.Setting.InatApiBaseUrl, ctx.Setting.InatRateLimitPerMinute);
            result.Api = api;
            int sampleSize = ReadConfigInt(ctx.Config, "SampleSize", 50);
            List<string> sampleIds = ObservationDao.GetRandomSampleIdsList(AtlasSource.INaturalist, ctx.Cursor.CityId, sampleSize);
            if (sampleIds.Count == 0)
            {
                result.Message = "无样本 / no sample";
                return result;
            }

            int deletedCount = 0;
            for (int start = 0; start < sampleIds.Count; start += INAT_ID_BATCH_SIZE)
            {
                List<string> batch = sampleIds.Skip(start).Take(INAT_ID_BATCH_SIZE).ToList();
                List<string> missing = await SourceReview.ConfirmMissingAsync(batch,
                    api.FetchObservationsByIdsAsync, ReconcilePrivacy);
                if (missing.Count > 0)
                {
                    deletedCount += ObservationDao.UpdateSourceDeleted(AtlasSource.INaturalist, missing);
                    result.UpdateCount = deletedCount;
                }
            }
            result.Message = $"抽样{sampleIds.Count} 确认源站删除{deletedCount}";
            return result;
        }

        /// <summary>GBIF 删除对账：逐条 occurrence 查询，404 即下线 / GBIF deletion check: per-key lookups; 404 goes offline</summary>
        private async Task<TaskRunResult> RunGbifDeletionCheckAsync(TaskRunContext ctx)
        {
            TaskRunResult result = ctx.Result;
            GbifApiClient api = new GbifApiClient(ctx.Setting.GbifApiBaseUrl, ctx.Setting.GbifRateLimitPerMinute);
            result.Api = api;
            int sampleSize = ReadConfigInt(ctx.Config, "SampleSize", 50);
            List<string> sampleIds = ObservationDao.GetRandomSampleIdsList(AtlasSource.Gbif, ctx.Cursor.CityId, sampleSize);
            if (sampleIds.Count == 0)
            {
                result.Message = "无样本 / no sample";
                return result;
            }

            List<string> missing = new List<string>();
            foreach (string id in sampleIds)
            {
                if (!long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long key))
                {
                    continue;
                }
                GbifOccurrenceDto? occurrence = await api.FetchOccurrenceAsync(key);
                if (SourceReview.IsGbifDeleted(key, occurrence))
                {
                    missing.Add(id);
                }
            }
            int deletedCount = missing.Count > 0 ? ObservationDao.UpdateSourceDeleted(AtlasSource.Gbif, missing) : 0;
            result.UpdateCount = deletedCount;
            result.Message = $"抽样{sampleIds.Count} 确认源站删除{deletedCount}";
            return result;
        }

        /// <summary>
        /// 集邮缺口：对配置城市中有 iNat place 的城市，按 13 个 iconic 祖先分类逐一调 v1 wanted 端点
        /// （周边已记录、本市未记录），全量重写 city_wanted_taxon。断点 progress.CityIndex 轮转城市；
        /// 请求预算耗尽暂存当前城市各类群的数据及页码。确认结果完整后再发布。
        /// Collection gaps: for configured cities with an iNat place, call the v1 wanted endpoint per iconic
        /// ancestor (recorded nearby, absent locally) and fully rewrite city_wanted_taxon. progress.CityIndex
        /// rotates cities. The draft is resumed at the next run and published only once complete.
        /// </summary>
        private async Task<TaskRunResult> RunWantedSyncBodyAsync(TaskRunContext ctx)
        {
            TaskRunResult result = ctx.Result;
            // v1 客户端（wanted 端点仅 v1 提供）
            InatApiClient api = new InatApiClient(ctx.Setting.InatV1ApiBaseUrl, ctx.Setting.InatRateLimitPerMinute);
            result.Api = api;
            List<City> cities = ParseCollectionCities(ctx.Setting);
            List<City> wantedCities = cities.FindAll(c => c.InatPlaceId.HasValue && c.Status == CommonStatus.Enabled);
            if (wantedCities.Count == 0)
            {
                result.Message = "无带 iNat place 的采集城市 / no collection city with an iNat place";
                return result;
            }

            int capacity = Math.Clamp(ReadConfigInt(ctx.Config, "BatchSize", 500), 1, 500);
            int? pausedCityId = (int?)ctx.Progress["WantedDraft"]?["CityId"];
            int cityIndex = wantedCities.FindIndex(c => c.Id == pausedCityId);
            if (cityIndex < 0)
            {
                cityIndex = Math.Max(0, ReadConfigInt(ctx.Progress, "CityIndex", 0)) % wantedCities.Count;
            }
            int processed = 0;
            while (processed < wantedCities.Count && api.RequestCount < WANTED_REQUEST_BUDGET)
            {
                City city = wantedCities[cityIndex];
                WantedCityScan scan = WantedCityScan.Open(ctx.Progress, city.Id, city.InatPlaceId!.Value, capacity);
                while (api.RequestCount < WANTED_REQUEST_BUDGET && scan.Next() is WantedCityScan.Group group)
                {
                    InatWantedResponse? response = await api.FetchWantedTaxaAsync(
                        group.AncestorId.ToString(CultureInfo.InvariantCulture), scan.PlaceId, group.NextPage);
                    scan.Append(group, response);
                }
                List<CityWantedTaxon>? rows = scan.FinishOrPause(ctx.Progress);
                if (rows == null)
                {
                    result.Message = $"预算用尽，城市 {city.Name} 已暂存进度，继续沿用旧快照。";
                    break;
                }
                result.UpdateCount += CityWantedTaxonDao.SaveAll(city.Id, rows);
                processed++;
                LogInfo($"[集邮缺口] {city.Name} 写入{rows.Count} 条 请求{api.RequestCount}");
                cityIndex = (cityIndex + 1) % wantedCities.Count;
                ctx.Progress["CityIndex"] = cityIndex;
            }
            result.Message += $"刷新{processed}/{wantedCities.Count}城 共{result.UpdateCount}条 请求{result.RequestCount}";
            return result;
        }

        /// <summary>
        /// 全历史物候直方图（每日 03:30 渐进填充 emergence_history，兑现产品文档"全历史统计口径"）：
        /// 对该城市有观察的分类按缓存新旧逐个调 v1 histogram（一次请求得到该分类在该地点的全部年份逐月计数，
        /// 映射层跨年聚合成 12 个月桶）。单轮预算受限，从未拉过的最优先、其后最旧优先，多轮渐进覆盖全量；
        /// 无 iNat place 的城市跳过（histogram 仅支持 place 定位）
        /// Full-history phenology histogram (daily at 03:30, progressively filling emergence_history
        /// to honor the product doc's "all-time" caliber): walks the city's taxa ordered by cache
        /// freshness, one v1 histogram request per taxon (yielding every year's monthly counts at the
        /// place, folded into 12 month buckets by the mapper). Budget-capped per run — never-fetched
        /// first, then stalest first, covering the full set over multiple rounds; cities without an
        /// iNat place are skipped (the histogram only locates by place)
        /// </summary>
        private async Task<TaskRunResult> RunHistogramBodyAsync(TaskRunContext ctx)
        {
            TaskRunResult result = ctx.Result;
            if (ctx.City == null || !ctx.City.InatPlaceId.HasValue)
            {
                result.Message = "城市无 iNat place，跳过 / no iNat place, skipped";
                return result;
            }

            InatApiClient api = new InatApiClient(ctx.Setting.InatV1ApiBaseUrl, ctx.Setting.InatRateLimitPerMinute);
            result.Api = api;
            int budget = ReadConfigInt(ctx.Config, "RequestBudget", 90);
            List<string> dueTaxaIds = EmergenceHistoryDao.GetDueTaxaIdsList(ctx.Cursor.CityId, budget);
            if (dueTaxaIds.Count == 0)
            {
                result.Message = "无待刷新分类 / nothing due";
                return result;
            }

            // 本站 taxon id → 源站 id（histogram 用源站 id 定位）；缺失的分类跳过
            List<Taxon> taxa = TaxonDao.SelectByIds(dueTaxaIds);
            Dictionary<string, Taxon> taxonDict = taxa.ToDictionary(t => t.Id);

            int updated = 0;
            int skipped = 0;
            foreach (string taxonId in dueTaxaIds)
            {
                if (!taxonDict.TryGetValue(taxonId, out Taxon? taxon) || taxon.Source != AtlasSource.INaturalist
                    || !long.TryParse(taxon.SourceTaxonId, NumberStyles.None, CultureInfo.InvariantCulture, out long sourceId) || sourceId <= 0)
                {
                    skipped++;
                    continue;
                }
                InatHistogramResponse? response = await api.FetchObservationHistogramAsync(taxon.SourceTaxonId, ctx.City.InatPlaceId.Value);
                var (rows, from, to) = MapHistogram(response?.Results, ctx.Cursor.CityId, taxonId);
                EmergenceHistoryDao.SaveMonths(ctx.Cursor.CityId, taxonId, rows, taxon.SourceTaxonId, from, to);
                if (rows.Count > 0)
                {
                    updated++;
                    result.UpdateCount = updated;
                }
                else
                {
                    skipped++;
                }
            }
            result.UpdateCount = updated;
            result.Message = $"直方图刷新{updated}个分类（跳过{skipped}） 请求{result.RequestCount}";
            return result;
        }

        /// <summary>按有记录的年月确定覆盖期。结构异常不能当作空结果覆盖历史。</summary>
        internal static (List<EmergenceHistory> Rows, string? From, string? To) MapHistogram(JsonNode? results, int cityId, string taxonId)
        {
            IEnumerable<JsonObject> groups = results switch
            {
                JsonObject root when root["month"] is JsonObject months => new[] { months },
                JsonArray array => array.Select(item => item as JsonObject ?? throw new InvalidDataException("物候直方图分组无效")),
                _ => throw new InvalidDataException("物候直方图缺少月份分组")
            };
            long[] monthCounts = new long[13];
            string? from = null;
            string? to = null;
            foreach (JsonObject group in groups)
            {
                foreach (var item in group)
                {
                    string monthKey = item.Key.Length == 7 ? item.Key + "-01" : item.Key;
                    if (!DateOnly.TryParseExact(monthKey, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
                        || item.Value is not JsonValue value || !value.TryGetValue<long>(out long count) || count < 0)
                    {
                        throw new InvalidDataException("物候直方图的日期或数量无效");
                    }
                    if (count == 0)
                    {
                        continue;
                    }
                    string month = monthKey[..7];
                    if (from == null || string.CompareOrdinal(month, from) < 0)
                    {
                        from = month;
                    }
                    if (to == null || string.CompareOrdinal(month, to) > 0)
                    {
                        to = month;
                    }
                    monthCounts[date.Month] = checked(monthCounts[date.Month] + count);
                }
            }
            List<EmergenceHistory> rows = new();
            for (int month = 1; month <= 12; month++)
            {
                if (monthCounts[month] > 0)
                {
                    rows.Add(new EmergenceHistory
                    {
                        Id = SnowflakeTool.NextIdString(),
                        CityId = cityId,
                        TaxonId = taxonId,
                        Month = (short)month,
                        RecordCount = checked((int)monthCounts[month])
                    });
                }
            }
            return (rows, from, to);
        }

        /// <summary>wanted 条目 → 快照行（阶元/类群经 InatMapper 映射；中图由方图 URL 尺寸位替换；中文名留空，未入库分类无本站译名）</summary>
        internal static CityWantedTaxon? MapWanted(InatTaxonDto dto, int cityId)
        {
            if (dto.Id is null or <= 0 || string.IsNullOrWhiteSpace(dto.Name))
            {
                return null;
            }
            Taxon mapped = InatMapper.MapTaxon(dto, DateTime.UtcNow);
            AtlasLicense license = InatMapper.MapLicense(dto.DefaultPhoto?.LicenseCode);
            string square = dto.DefaultPhoto?.Url ?? string.Empty;
            // v1 default_photo.url 为 square 尺寸，中图靠 URL 尺寸位替换（/square.→/medium.）
            string medium = square.Contains("/square.", StringComparison.Ordinal)
                ? square.Replace("/square.", "/medium.", StringComparison.Ordinal)
                : string.Empty;
            return new CityWantedTaxon
            {
                Id = SnowflakeTool.NextId().ToString(CultureInfo.InvariantCulture),
                CityId = cityId,
                Source = (short)AtlasSource.INaturalist,
                SourceTaxonId = dto.Id.Value.ToString(CultureInfo.InvariantCulture),
                Rank = (short)mapped.Rank,
                ScientificName = dto.Name,
                CommonNameCn = string.Empty,
                CommonNameEn = dto.PreferredCommonName ?? string.Empty,
                IconicTaxon = (short)mapped.IconicTaxon,
                NearbyCount = (int)Math.Min(dto.ObservationsCount ?? 0, int.MaxValue),
                PhotoSquareUrl = square,
                PhotoMediumUrl = medium,
                PhotoLicense = (short)license,
                PhotoLicenseKnown = dto.DefaultPhoto?.LicenseProvided == true
                    && (dto.DefaultPhoto.LicenseCode == null || license != AtlasLicense.AllRightsReserved),
                PhotoAttribution = dto.DefaultPhoto?.Attribution
            };
        }

        /// <summary>解析采集城市（GeneralSetting.CollectionCityIds → City 行，跳过不存在的 id）</summary>
        private List<City> ParseCollectionCities(GeneralSetting setting)
        {
            List<City> cities = new List<City>();
            string raw = setting.CollectionCityIds ?? string.Empty;
            foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, out int id) && id > 0)
                {
                    City? city = CityDao.SelectById(id);
                    if (city != null && !cities.Exists(c => c.Id == id))
                    {
                        cities.Add(city);
                    }
                }
            }
            if (cities.Count == 0)
            {
                City? fallback = CityDao.SelectById(setting.DefaultCityId);
                if (fallback != null)
                {
                    cities.Add(fallback);
                }
            }
            return cities;
        }

        /// <summary>iNat 分类刷新：最久未刷优先逐个刷新 / iNat taxon refresh: least-recently-refreshed first</summary>
        private async Task<TaskRunResult> RunInatTaxonRefreshAsync(TaskRunContext ctx)
        {
            TaskRunResult result = ctx.Result;
            InatApiClient api = new InatApiClient(ctx.Setting.InatApiBaseUrl, ctx.Setting.InatRateLimitPerMinute);
            result.Api = api;
            List<Taxon> batch = TaxonDao.GetRefreshBatchList(AtlasSource.INaturalist, TAXON_REFRESH_BATCH_SIZE);
            if (batch.Count == 0)
            {
                result.Message = "无待刷新分类 / nothing to refresh";
                return result;
            }

            DateTime now = UtcNow;
            List<Taxon> refreshed = new List<Taxon>();
            foreach (Taxon existing in batch)
            {
                if (!long.TryParse(existing.SourceTaxonId, NumberStyles.None, CultureInfo.InvariantCulture, out long sourceId) || sourceId <= 0)
                {
                    result.FilteredCount++;
                    LogInfo($"[iNat分类刷新] 跳过本地分类 {existing.Id}，源站编号无效");
                    continue;
                }
                InatTaxaResponse? response = await api.FetchTaxaAsync(existing.SourceTaxonId);
                Taxon? row = InatMapper.MapTaxonRefresh(response, existing, now, out string? rejection);
                if (row == null)
                {
                    result.FilteredCount++;
                    LogInfo($"[iNat分类刷新] 跳过源站分类 {existing.SourceTaxonId}，{rejection}");
                    continue;
                }
                refreshed.Add(row);
                if (refreshed.Count % 25 == 0)
                {
                    LogInfo($"[iNat分类刷新] 已刷新{refreshed.Count}/{batch.Count} 请求{result.RequestCount}");
                }
            }
            if (refreshed.Count == 0)
            {
                throw new InvalidDataException($"iNat 分类刷新全部校验失败，异常跳过 {result.FilteredCount} 条，未覆盖原档案");
            }
            TaxonDao.SaveBatch(refreshed);
            result.UpdateCount = refreshed.Count;
            result.Message = $"刷新{refreshed.Count}/{batch.Count}条分类 异常跳过{result.FilteredCount} 请求{result.RequestCount}";
            return result;
        }

        /// <summary>GBIF 分类刷新：species 档案 + IUCN 受威胁判定 / GBIF taxon refresh: species profiles with the IUCN threatened verdict</summary>
        private async Task<TaskRunResult> RunGbifTaxonRefreshAsync(TaskRunContext ctx)
        {
            TaskRunResult result = ctx.Result;
            GbifApiClient api = new GbifApiClient(ctx.Setting.GbifApiBaseUrl, ctx.Setting.GbifRateLimitPerMinute);
            result.Api = api;
            List<Taxon> batch = TaxonDao.GetRefreshBatchList(AtlasSource.Gbif, TAXON_REFRESH_BATCH_SIZE);
            if (batch.Count == 0)
            {
                result.Message = "无待刷新分类 / nothing to refresh";
                return result;
            }

            DateTime now = UtcNow;
            List<Taxon> refreshed = new List<Taxon>();
            foreach (Taxon existing in batch)
            {
                if (!int.TryParse(existing.SourceTaxonId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int taxonKey))
                {
                    continue;
                }
                GbifSpeciesDto? dto = await api.FetchSpeciesAsync(taxonKey);
                if (dto == null)
                {
                    continue;
                }
                refreshed.Add(GbifMapper.MapTaxonRefresh(dto, existing, now));
                if (refreshed.Count % 25 == 0)
                {
                    LogInfo($"[GBIF分类刷新] 已刷新{refreshed.Count}/{batch.Count} 请求{result.RequestCount}");
                }
            }
            if (refreshed.Count > 0)
            {
                TaxonDao.SaveBatch(refreshed);
                result.UpdateCount = refreshed.Count;
            }
            result.Message = $"刷新{refreshed.Count}/{batch.Count}条分类 请求{result.RequestCount}";
            return result;
        }

        #endregion

        #region 入库编排

        /// <summary>iNat 批映射+入库（分页粒度，控制内存）/ Map and ingest an iNat page (page-grained to bound memory)</summary>
        private void ReconcilePrivacy(InatObservationDto row)
        {
            if (row.Id == null)
            {
                return;
            }
            string id = row.Id.Value.ToString(CultureInfo.InvariantCulture);
            if (SourceReview.IsPrivate(row))
            {
                ObservationDao.WithdrawSourceObservations(AtlasSource.INaturalist, new List<string> { id }, "private");
                return;
            }
            if (InatMapper.MergeGeoprivacy(row.Geoprivacy, row.TaxonGeoprivacy) == GeoPrivacy.Obscured)
            {
                var (lng, lat) = InatMapper.ResolveCoordinates(row);
                if (lng is >= -180 and <= 180 && lat is >= -90 and <= 90)
                {
                    ObservationDao.UpdateObscuredLocation(id, Math.Round((decimal)lng.Value, 6), Math.Round((decimal)lat.Value, 6));
                }
                else
                {
                    ObservationDao.WithdrawSourceObservations(AtlasSource.INaturalist, new List<string> { id }, "obscured-no-position");
                }
            }
        }

        private void IngestInatBatch(List<InatObservationDto> rows, int cityId, DateTime now, TaskRunResult result)
        {
            result.ReturnedCount += rows.Count;
            List<IngestPair> pairs = new List<IngestPair>();
            foreach (InatObservationDto row in rows)
            {
                Observation? observation = InatMapper.MapObservation(row, cityId, now);
                if (observation == null || row.Taxon == null)
                {
                    ReconcilePrivacy(row);
                    result.FilteredCount++;
                    continue;
                }
                pairs.Add(new IngestPair { Observation = observation, Taxon = InatMapper.MapTaxon(row.Taxon, now) });
            }
            UpsertCountDto count = IngestPairs(pairs, result);
            result.InsertCount += count.Insert;
            result.UpdateCount += count.Update;
            result.UnchangedCount += count.Unchanged;
        }

        /// <summary>GBIF 转发与不符合口径的数据归入过滤，写入失败和未变化单独计数。</summary>
        private void IngestGbifBatch(List<GbifOccurrenceDto> rows, int cityId, DateTime now, TaskRunResult result)
        {
            result.ReturnedCount += rows.Count;
            List<IngestPair> pairs = new List<IngestPair>();
            Dictionary<string, int> rejectDict = new Dictionary<string, int>();
            int inatRepublishCount = 0;
            foreach (GbifOccurrenceDto row in rows)
            {
                if (GbifMapper.IsInatRepublish(row.DatasetKey))
                {
                    result.FilteredCount++;
                    inatRepublishCount++;
                    continue;
                }
                if (!GbifMapper.TryMapObservation(row, cityId, now, out Observation? observation, out string? rejectReason))
                {
                    result.FilteredCount++;
                    rejectDict[rejectReason!] = rejectDict.TryGetValue(rejectReason!, out int rejected) ? rejected + 1 : 1;
                    continue;
                }
                pairs.Add(new IngestPair { Observation = observation!, Taxon = GbifMapper.MapTaxon(row, now) });
            }
            UpsertCountDto count = IngestPairs(pairs, result);
            result.InsertCount += count.Insert;
            result.UpdateCount += count.Update;
            result.UnchangedCount += count.Unchanged;
            // 口径剔除不是入库故障：把构成写进日志（含静默跳过的 iNat 转发数），避免只有"失败N"无从判断
            // Baseline rejections are not ingest faults: log what they consist of (plus the silently skipped iNat republishes)
            if (rejectDict.Count > 0 || inatRepublishCount > 0 || count.Unchanged > 0)
            {
                LogInfo($"[GBIF] 城市{cityId} 本页{rows.Count}条：入库{count.Insert + count.Update} 跳过iNat转发{inatRepublishCount} 口径剔除{rejectDict.Values.Sum()}（{string.Join("，", rejectDict.Select(kv => kv.Key + "×" + kv.Value))}） 无变化{count.Unchanged}");
            }
        }

        /// <summary>
        /// 批量幂等入库：分类 find-or-create（缺失赋雪花）→ 回填观察 taxon_id/iconic → 双表事务 upsert。
        /// 批内按源站ID去重
        /// Batch idempotent ingest: taxon find-or-create (snowflake for the missing) → observation taxon_id/iconic
        /// backfill → two-table transactional upsert. Deduped by source id in-batch
        /// </summary>
        private UpsertCountDto IngestPairs(List<IngestPair> pairs, TaskRunResult result)
        {
            UpsertCountDto total = new UpsertCountDto();
            if (pairs.Count == 0)
            {
                return total;
            }
            AtlasSource source = pairs[0].Observation.Source;

            Dictionary<string, Observation> observationDict = new Dictionary<string, Observation>(StringComparer.Ordinal);
            Dictionary<string, Taxon> taxonDict = new Dictionary<string, Taxon>(StringComparer.Ordinal);
            Dictionary<string, string> observationTaxonKeys = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (IngestPair pair in pairs)
            {
                string observationKey = pair.Observation.SourceObservationId;
                if (!observationDict.ContainsKey(observationKey))
                {
                    observationDict.Add(observationKey, pair.Observation);
                    if (!string.IsNullOrEmpty(pair.Taxon.SourceTaxonId))
                    {
                        observationTaxonKeys[observationKey] = pair.Taxon.SourceTaxonId;
                        if (!taxonDict.ContainsKey(pair.Taxon.SourceTaxonId))
                        {
                            taxonDict.Add(pair.Taxon.SourceTaxonId, pair.Taxon);
                        }
                    }
                }
            }

            result.DuplicateCount += pairs.Count - observationDict.Count;
            List<Taxon> newTaxa = new List<Taxon>();
            if (taxonDict.Count > 0)
            {
                List<Taxon> existing = TaxonDao.GetBySourceIdsList(source, taxonDict.Keys.ToList());
                foreach (Taxon row in existing)
                {
                    taxonDict[row.SourceTaxonId] = row;
                }
                foreach (Taxon taxon in taxonDict.Values)
                {
                    if (string.IsNullOrEmpty(taxon.Id))
                    {
                        taxon.Id = SnowflakeTool.NextId().ToString(CultureInfo.InvariantCulture);
                        newTaxa.Add(taxon);
                    }
                }
            }

            List<Observation> ready = new List<Observation>();
            foreach (KeyValuePair<string, Observation> kv in observationDict)
            {
                if (observationTaxonKeys.TryGetValue(kv.Key, out string? taxonKey) && taxonDict.TryGetValue(taxonKey, out Taxon? taxon) && !string.IsNullOrEmpty(taxon.Id))
                {
                    kv.Value.TaxonId = taxon.Id;
                    kv.Value.IconicTaxon = taxon.IconicTaxon;
                    kv.Value.Id = SnowflakeTool.NextId().ToString(CultureInfo.InvariantCulture);
                    ready.Add(kv.Value);
                }
            }

            result.FilteredCount += observationDict.Count - ready.Count;
            BeginTransaction(TaxonDao);
            try
            {
                if (newTaxa.Count > 0)
                {
                    TaxonDao.SaveBatch(newTaxa);
                }
                if (ready.Count > 0)
                {
                    UpsertCountDto count = ObservationDao.SaveBatch(ready);
                    total.Insert += count.Insert;
                    total.Update += count.Update;
                    total.Unchanged += count.Unchanged;
                }
                CommitTransaction();
            }
            catch
            {
                result.FailCount += ready.Count;
                RollbackTransaction();
                throw;
            }
            return total;
        }

        #endregion

        #region runner 与工具

        // 先提交业务行，再按启动时的配置版本和上一个断点推进。中间中断至多重放一页。
        private void CommitPage(TaskRunContext ctx, long pageStart)
        {
            ctx.Result.PageCount++;
            string progress = ctx.Progress.ToJsonString();
            if (!SyncCursorDao.UpdateCheckpoint(ctx.Cursor, progress, UtcNow))
            {
                throw new InvalidOperationException("配置或断点已改变，停止旧任务");
            }
            ctx.Cursor.Progress = progress;
            ctx.Result.PageElapsedMs += (long)Stopwatch.GetElapsedTime(pageStart).TotalMilliseconds;
        }

        /// <summary>
        /// 任务执行骨架：水位行 get-or-create → sync_log 生命周期 → 熔断/失败路径收尾。
        /// 所有异常在内部消化（单源故障不影响另一源），作业层无须再捕获。
        /// silentWhen 为真时跳过运行日志（完成态任务空转防灌表）。超时清理由独立任务执行。
        /// Task skeleton: cursor get-or-create → sync_log lifecycle → circuit/failure finishing.
        /// Every exception is absorbed here (one failing source never blocks the other); jobs need no
        /// try/catch. A truthy silentWhen skips the run log (idle done-state tasks would otherwise
        /// flood the table). Stale logs are finalized by a separate periodic job.
        /// </summary>
        private async Task RunTaskAsync(AtlasSource source, int cityId, string task, Func<TaskRunContext, Task<TaskRunResult>> body, Func<TaskRunContext, bool>? silentWhen = null)
        {
            DateTime now = UtcNow;
            SyncCursor? cursor = null;
            TaskRunResult result = new TaskRunResult();
            SyncLog log = new SyncLog
            {
                Id = SnowflakeTool.NextId().ToString(CultureInfo.InvariantCulture),
                Source = source,
                CityId = cityId,
                Task = task,
                Status = SyncLogStatus.Running,
                StartTime = now,
                RequestCount = 0,
                InsertCount = 0,
                UpdateCount = 0,
                FailCount = 0,
                Message = string.Empty,
                CreateTime = now,
                UpdateTime = now
            };

            try
            {
                GeneralSetting setting = SettingService.GetSettingFromCache<GeneralSetting>();
                cursor = SyncCursorDao.GetByTask(source, cityId, task);
                if (cursor == null)
                {
                    cursor = new SyncCursor
                    {
                        Source = source,
                        CityId = cityId,
                        Task = task,
                        Watermark = null,
                        Config = "{}",
                        LastRunStatus = CursorRunStatus.NotRun,
                        LastRunTime = default,
                        LastRunMessage = string.Empty,
                        CreateTime = now,
                        UpdateTime = now
                    };
                    SyncCursorDao.Insert(cursor);
                }

                TaskRunContext ctx = new TaskRunContext
                {
                    Result = result,
                    Setting = setting,
                    City = cityId > 0 ? CityDao.SelectById(cityId) : null,
                    Cursor = cursor,
                    Config = ParseConfig(cursor.Config),
                    Progress = ParseConfig(cursor.Progress)
                };
                if (cityId > 0 && ctx.City == null)
                {
                    throw new InvalidOperationException($"城市 {cityId} 不存在 / city {cityId} missing");
                }

                if (silentWhen != null && silentWhen(ctx))
                {
                    // 静默路径：任务处于完成态（如回补已到窗尾），不写运行日志、不执行体——否则
                    // 调度器每 10 分钟一轮的空转也会各插一条日志，把 sync_log 灌成噪音海
                    // Silent path: the task is in a done state (e.g. backfill window finished) — no run
                    // log and no body, or the 10-minute scheduler would insert a noise row per cycle
                    LogInfo($"[空转跳过] {source} {task} 城市{cityId}：任务已完成，无日志写入");
                    return;
                }

                using var active = RUNS.Track(log.Id);
                SyncLogDao.Insert(log);

                LogInfo($"[开始] {source} {task} 城市{cityId}" + (ctx.Cursor.Watermark.HasValue ? $" 水位{ctx.Cursor.Watermark.Value:MM-dd HH:mm}" : string.Empty));

                // 同源串行化：执行体含"先查后插"入库编排，防止增量/回补并发时撞唯一键
                long lockStart = Stopwatch.GetTimestamp();
                using (await RUNS.EnterAsync(source, task))
                {
                    ctx.Result.LockWaitMs = (long)Stopwatch.GetElapsedTime(lockStart).TotalMilliseconds;
                    result = await body(ctx);
                }

                bool current = SyncCursorDao.UpdateRun(cursor, CursorRunStatus.Success, Truncate(result.Message, 500),
                    UtcNow, ctx.Progress.ToJsonString(), result.NewWatermark);
                if (!current)
                {
                    result.Message = $"配置版本 {cursor.ConfigVersion} 或断点已被替代，本轮未回写进度。{result.Message}";
                }
                double seconds = (UtcNow - now).TotalSeconds;
                LogInfo($"[完成] {source} {task} 城市{cityId}：{result.Message}，耗时{seconds:F0}s");

                FinishLog(log, result, current ? SyncLogStatus.Success : SyncLogStatus.Superseded, result.Message);
            }
            catch (SourceUnavailableException ex)
            {
                // 熔断也记完整异常（内层网络/超时详情进日志，便于排查）
                // Circuit breaks log the full exception too (inner network/timeout details land in the log)
                RampageLogger.Error(ex);
                LogInfo($"[熔断跳过] {source} {task} 城市{cityId}：{ex.Message}");
                FinishFailure(log, result, cursor, SyncLogStatus.CircuitSkipped, CursorRunStatus.CircuitSkipped, ex.Message);
            }
            catch (Exception ex)
            {
                RampageLogger.Error(ex);
                LogInfo($"[失败] {source} {task} 城市{cityId}：{ex.Message}");
                FinishFailure(log, result, cursor, SyncLogStatus.Failed, CursorRunStatus.Failed, ex.Message);
            }
        }

        /// <summary>失败/熔断收尾：日志与水位行置对应状态（收尾自身异常不再上抛）/ Failure/skip finishing: mark the log and cursor (finishing errors are swallowed)</summary>
        private void FinishFailure(SyncLog log, TaskRunResult result, SyncCursor? cursor, SyncLogStatus logStatus, CursorRunStatus cursorStatus, string message)
        {
            try
            {
                if (cursor != null && !SyncCursorDao.UpdateRun(cursor, cursorStatus, Truncate(message, 500), UtcNow))
                {
                    logStatus = SyncLogStatus.Superseded;
                    message = $"配置版本 {cursor.ConfigVersion} 或断点已被替代，本轮未回写状态。{message}";
                }
                FinishLog(log, result, logStatus, message);
            }
            catch (Exception ex)
            {
                RampageLogger.Error(ex);
            }
        }

        /// <summary>iNat 查询公共参数（地理按行政区划优先，回退 bbox；采集口径 research+needs_id+带图+有坐标）/ iNat shared query params (administrative place first, bbox fallback; research+needs_id+photo+geo scope)</summary>
        private void FinishLog(SyncLog log, TaskRunResult result, SyncLogStatus status, string message)
        {
            UpdateFields<SyncLog> fields = new UpdateFields<SyncLog>();
            fields.Set(m => m.Status, status);
            fields.Set(m => m.EndTime, UtcNow);
            fields.Set(m => m.RequestCount, result.RequestCount);
            fields.Set(m => m.InsertCount, result.InsertCount);
            fields.Set(m => m.UpdateCount, result.UpdateCount);
            fields.Set(m => m.FailCount, result.FailCount);
            fields.Set(m => m.ReturnedCount, result.ReturnedCount);
            fields.Set(m => m.FilteredCount, result.FilteredCount);
            fields.Set(m => m.DuplicateCount, result.DuplicateCount);
            fields.Set(m => m.UnchangedCount, result.UnchangedCount);
            fields.Set(m => m.RequestFailCount, result.RequestFailCount);
            fields.Set(m => m.PageCount, result.PageCount);
            fields.Set(m => m.PageElapsedMs, result.PageElapsedMs);
            fields.Set(m => m.LockWaitMs, result.LockWaitMs);
            fields.Set(m => m.RateWaitMs, result.RateWaitMs);
            fields.Set(m => m.Message, Truncate(message, 1000));
            fields.Set(m => m.UpdateTime, UtcNow);
            SyncLogDao.UpdateById(log.Id, fields);
        }

        private Dictionary<string, object?> BuildInatBaseQuery(City city, int batchSize)
        {
            Dictionary<string, object?> query = new Dictionary<string, object?>
            {
                ["photos"] = "true",
                ["has"] = new List<object?> { "geo" },
                ["quality_grade"] = "research,needs_id",
                ["per_page"] = Math.Min(batchSize, 200),
                ["order_by"] = "id",
                ["order"] = "asc"
            };
            if (city.InatPlaceId.HasValue)
            {
                query["place_id"] = city.InatPlaceId.Value;
            }
            else
            {
                query["swlng"] = city.SwLng.ToString(CultureInfo.InvariantCulture);
                query["swlat"] = city.SwLat.ToString(CultureInfo.InvariantCulture);
                query["nelng"] = city.NeLng.ToString(CultureInfo.InvariantCulture);
                query["nelat"] = city.NeLat.ToString(CultureInfo.InvariantCulture);
            }
            return query;
        }

        /// <summary>GBIF 查询公共参数（过滤基线 PRESENT+坐标+静图；PRESENT 过滤同时放行新词汇 DETECTED、只排除缺席；geometry 按边界 WKT 优先，回退 bbox 矩形，并归一化环向）/ GBIF shared query params (PRESENT+coordinate+StillImage baseline; the PRESENT filter also passes the newer DETECTED spelling and only excludes absences; boundary WKT first, bbox rectangle fallback, ring orientation normalized)</summary>
        private Dictionary<string, object?> BuildGbifQuery(City city, string eventDate, int limit, int offset)
        {
            string geometry = GbifGeometry.NormalizeRingOrientation(
                !string.IsNullOrEmpty(city.BoundaryWkt) ? city.BoundaryWkt : BuildBboxWkt(city));
            return new Dictionary<string, object?>
            {
                ["geometry"] = geometry,
                ["occurrenceStatus"] = "PRESENT",
                ["hasCoordinate"] = "true",
                ["mediaType"] = "StillImage",
                ["eventDate"] = eventDate,
                ["limit"] = limit,
                ["offset"] = offset
            };
        }

        /// <summary>由城市 bbox 生成矩形 WKT / Build a rectangle WKT from the city bbox</summary>
        private string BuildBboxWkt(City city)
        {
            return FormattableString.Invariant(
                $"POLYGON(({city.SwLng} {city.SwLat},{city.NeLng} {city.SwLat},{city.NeLng} {city.NeLat},{city.SwLng} {city.NeLat},{city.SwLng} {city.SwLat}))");
        }

        /// <summary>解析 config JSONB 为可写节点；空/非法给空对象 / Parse the config JSONB into a mutable node; empty or invalid yields an empty object</summary>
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
                    // 非法 JSON 视为空配置（下一次运行会整体重建）
                }
            }
            return new JsonObject();
        }

        private int ReadConfigInt(JsonObject node, string key, int fallback)
        {
            return node.TryGetPropertyValue(key, out JsonNode? value) && (int?)value is int parsed ? parsed : fallback;
        }

        private string Truncate(string text, int maxLength)
        {
            return string.IsNullOrEmpty(text) ? string.Empty : (text.Length <= maxLength ? text : text.Substring(0, maxLength));
        }

        #endregion
    }
}
