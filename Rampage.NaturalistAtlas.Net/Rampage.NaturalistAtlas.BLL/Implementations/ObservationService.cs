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
using System.Collections.Generic;
using System.Linq;

namespace Rampage.NaturalistAtlas.BLL
{
    /// <summary>
    /// 观察数据管理服务实现（管理后台） / Observation admin service implementation
    /// </summary>
    public class ObservationService : SuperService<Observation, IObservationDao>, IObservationService
    {
        [Auto]
        protected IObservationDao ObservationDao = default!;

        [Auto]
        protected ITaxonDao TaxonDao = default!;

        [Auto]
        protected ICityDao CityDao = default!;

        [Auto]
        protected IReportDao ReportDao = default!;


        /// <inheritdoc/>
        public List<ObservationRowDto> GetObservationPageList(ObservationAdminFilter filter, PagerInfo pager, string sort = "create_desc")
        {
            FilterWrapper<Observation> wrapper = new(filter);
            // 观察日期区间由筛选器 ValueScope 原生构建；排序档位由列表页下拉传入（白名单外的取值回落默认）
            // Date ranges build natively via ValueScope; the sort comes from the list dropdown
            // (values outside the whitelist fall back to the default)
            switch (sort)
            {
                case "create_asc":
                    wrapper.OrderBy(m => m.CreateTime);
                    break;
                case "observed_desc":
                    wrapper.OrderByDescending(m => m.ObservedOn);
                    wrapper.OrderByDescending(m => m.CreateTime);
                    break;
                case "observed_asc":
                    wrapper.OrderBy(m => m.ObservedOn);
                    wrapper.OrderByDescending(m => m.CreateTime);
                    break;
                default:
                    wrapper.OrderByDescending(m => m.CreateTime);
                    break;
            }

            List<Observation> list = ObservationDao.SelectPage(pager, wrapper);
            if (list.Count == 0)
            {
                return new List<ObservationRowDto>();
            }

            // 批量补齐展示名：分类与城市各一次查询，避免逐行 N+1
            Dictionary<string, Taxon> taxonDict = TaxonDao.SelectByIds(list.Where(o => !string.IsNullOrEmpty(o.TaxonId))
                .Select(o => o.TaxonId!).Distinct().ToList())
                .ToDictionary(t => t.Id);
            Dictionary<int, City> cityDict = CityDao.SelectByIds(list.Select(o => o.CityId).Distinct().ToList())
                .ToDictionary(c => c.Id);

            return list.Select(po => new ObservationRowDto
            {
                Id = po.Id,
                Source = po.Source,
                SourceObservationId = po.SourceObservationId,
                CityId = po.CityId,
                CityName = cityDict.TryGetValue(po.CityId, out City? city) ? city.Name : null,
                TaxonId = po.TaxonId,
                TaxonScientificName = po.TaxonId != null && taxonDict.TryGetValue(po.TaxonId, out Taxon? taxon) ? taxon.ScientificName : null,
                TaxonCommonNameCn = po.TaxonId != null && taxonDict.TryGetValue(po.TaxonId, out Taxon? taxonCn) ? taxonCn.CommonNameCn : null,
                IconicTaxon = po.IconicTaxon,
                QualityGrade = po.QualityGrade,
                ObservedOn = po.ObservedOn,
                Lng = po.Lng,
                Lat = po.Lat,
                PhotoSquareUrl = po.PhotoSquareUrl,
                UserLogin = po.UserLogin,
                SourceUserId = po.SourceUserId,
                Status = po.Status,
                CreateTime = po.CreateTime
            }).ToList();
        }

        /// <inheritdoc/>
        public ObservationDetailDto? GetObservationDetail(string observationId)
        {
            if (string.IsNullOrWhiteSpace(observationId))
            {
                return null;
            }
            Observation? po = ObservationDao.SelectById(observationId);
            if (po == null)
            {
                return null;
            }

            Taxon? taxon = string.IsNullOrEmpty(po.TaxonId) ? null : TaxonDao.SelectById(po.TaxonId!);
            City? city = CityDao.SelectById(po.CityId);

            return new ObservationDetailDto
            {
                Observation = po,
                CityName = city?.Name,
                Taxon = taxon,
                ReportList = ReportDao.SelectList(r => r.ObservationId == observationId)
                    .OrderByDescending(r => r.CreateTime)
                    .ToList()
            };
        }

        /// <inheritdoc/>
        public R UpdateObservationStatus(string observationId, ObservationStatus status)
        {
            if (string.IsNullOrWhiteSpace(observationId))
            {
                return R.Failure("参数无效");
            }
            if (status != ObservationStatus.Normal && status != ObservationStatus.Hidden)
            {
                return R.Failure("仅允许在「正常」与「隐藏」之间切换；源站已删除的记录为只读");
            }
            if (!ObservationDao.UpdateModerationStatus(observationId, status))
            {
                return R.Failure("观察状态已变化或记录已下线，请刷新后核对");
            }
            InvalidatePublicCaches();
            return R.Success();
        }

        /// <inheritdoc/>
        public R PreviewAuthorHide(string observationId, string scope, int adminId)
        {
            if (string.IsNullOrWhiteSpace(observationId) || adminId <= 0 || scope is not ("city" or "all"))
            {
                return R.Failure("请先选择一条观察并指定当前城市或全站");
            }

            AuthorHideBatchDto? preview = ObservationDao.PreviewAuthorHide(observationId, adminId, scope == "city");
            return preview == null
                ? R.Failure("观察已下线或缺少可靠的来源账号 ID，无法按作者批量隐藏")
                : R.Success(preview);
        }

        /// <inheritdoc/>
        public R PreviewSelectedHide(string[] observationIds, int adminId)
        {
            if (adminId <= 0) return R.Failure("请先登录");
            AuthorHideBatchDto? preview = ObservationDao.PreviewSelectedHide(observationIds, adminId);
            return preview == null
                ? R.Failure("请勾选同一来源的 1 至 100 条正常观察。如状态已变化，请刷新后重新选择")
                : R.Success(preview);
        }

        /// <inheritdoc/>
        public R ApplyAuthorHide(HideByAuthorInput input, int adminId)
        {
            if (input == null || adminId <= 0 || !Guid.TryParseExact(input.BatchId, "N", out _)
                || string.IsNullOrWhiteSpace(input.SourceUserId))
            {
                return R.Failure("请先预览并确认来源账号 ID");
            }
            return CompleteHide(input.BatchId, ObservationDao.ApplyAuthorHide(input.BatchId, input.SourceUserId, adminId));
        }

        /// <inheritdoc/>
        public R ApplySelectedHide(string batchId, string[] observationIds, int adminId)
        {
            if (adminId <= 0 || !Guid.TryParseExact(batchId, "N", out _))
            {
                return R.Failure("请先预览勾选的观察");
            }
            return CompleteHide(batchId, ObservationDao.ApplySelectedHide(batchId, observationIds, adminId));
        }

        private R CompleteHide(string batchId, int affected)
        {
            if (affected == 0)
            {
                return R.Failure("预览已失效、账号不匹配或记录范围已变化，请重新预览");
            }
            InvalidatePublicCaches();
            return R.Success(new { BatchId = batchId, AffectedCount = affected });
        }

        /// <inheritdoc/>
        public List<AuthorHideBatchDto> GetActiveAuthorHides(int adminId)
        {
            return ObservationDao.GetActiveAuthorHides(adminId);
        }

        /// <inheritdoc/>
        public R UndoAuthorHide(string batchId, int adminId)
        {
            if (adminId <= 0 || !Guid.TryParseExact(batchId, "N", out _))
            {
                return R.Failure("请选择本人执行的批次");
            }
            int restored = ObservationDao.UndoAuthorHide(batchId, adminId);
            if (restored < 0)
            {
                return R.Failure("批次不存在、已撤销或不属于当前账号，请刷新后核对");
            }
            if (restored > 0)
            {
                InvalidatePublicCaches();
            }
            return R.Success(restored);
        }

        /// <summary>
        /// 隐藏/恢复后主动失效公开站缓存前缀（NaturalistAtlas:Public:*）：
        /// 榜单/详情/总览/物候缓存 10 分钟，超出产品验收"5 分钟内不可见"
        /// Invalidate the public cache prefix after hide/restore (NaturalistAtlas:Public:*):
        /// rank/detail/overview caches live 10 minutes, exceeding the acceptance "invisible within 5"
        /// </summary>
        protected void InvalidatePublicCaches()
        {
            RemoveWebCacheByPrefix(Rampage.NaturalistAtlas.Common.CacheKeys.PUBLIC_PREFIX);
        }
    }
}
