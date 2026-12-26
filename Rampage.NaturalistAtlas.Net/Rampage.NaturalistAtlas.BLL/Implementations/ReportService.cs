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
    /// 举报工单管理服务实现（管理后台）
    /// Report admin service implementation: hide-path closes the observation and the report in one transaction
    /// </summary>
    public class ReportService : SuperService<Report, IReportDao>, IReportService
    {
        [Auto]
        protected IReportDao ReportDao = default!;

        [Auto]
        protected IObservationDao ObservationDao = default!;


        /// <inheritdoc/>
        public List<ReportRowDto> GetReportPageList(ReportAdminFilter filter, PagerInfo pager)
        {
            FilterWrapper<Report> wrapper = new(filter);
            // 提交时间区间由筛选器 ValueScope 原生构建；待处理优先，其余按提交新→旧（两键排序：多次 OrderBy 叠加）
            wrapper.OrderBy(m => m.Status);
            wrapper.OrderByDescending(m => m.CreateTime);

            List<Report> list = ReportDao.SelectPage(pager, wrapper);
            if (list.Count == 0)
            {
                return new List<ReportRowDto>();
            }

            // 批量补齐观察摘要，避免逐行 N+1
            Dictionary<string, Observation> observationDict = ObservationDao
                .SelectByIds(list.Where(r => !string.IsNullOrEmpty(r.ObservationId))
                    .Select(r => r.ObservationId!).Distinct().ToList())
                .ToDictionary(o => o.Id);

            return list.Select(po => {
                Observation? observation = po.ObservationId != null && observationDict.TryGetValue(po.ObservationId!, out Observation? item) ? item : null;
                return new ReportRowDto
                {
                    Id = po.Id,
                    ObservationId = po.ObservationId,
                    Reason = po.Reason,
                    Content = po.Content,
                    Contact = po.Contact,
                    Status = po.Status,
                    CreateTime = po.CreateTime,
                    HandleAdminId = po.HandleAdminId,
                    HandleTime = po.HandleTime,
                    HandleRemark = po.HandleRemark,
                    ObservationPhotoSquareUrl = observation?.PhotoSquareUrl,
                    ObservationSourceId = observation?.SourceObservationId,
                    ObservationStatus = observation?.Status,
                    ObservationIconicTaxon = observation?.IconicTaxon,
                    ObservationUserLogin = observation?.UserLogin
                };
            }).ToList();
        }

        /// <inheritdoc/>
        public Model.Po.Report? GetReport(string reportId)
        {
            if (string.IsNullOrWhiteSpace(reportId))
            {
                return null;
            }
            return ReportDao.SelectById(reportId);
        }

        /// <inheritdoc/>
        public R HandleReport(HandleReportInput input, int adminId)
        {
            if (input == null || string.IsNullOrWhiteSpace(input.ReportId) || adminId <= 0)
            {
                return R.Failure("参数无效");
            }
            if (!input.Hide.HasValue)
            {
                return R.Failure("请选择处理动作");
            }
            if (input.Remark?.Length > 500)
            {
                return R.Failure("处理备注不能超过 500 字");
            }

            bool hide = input.Hide.Value;
            if (!ReportDao.HandlePending(input.ReportId, hide, input.Remark ?? string.Empty, adminId))
            {
                Report? current = GetReport(input.ReportId);
                if (current == null)
                {
                    return R.Failure("指定的举报不存在");
                }
                return current.Status == ReportStatus.Pending
                    ? R.Failure("对应观察已下线或不存在，无法隐藏。请刷新后选择驳回结单")
                    : R.Failure("该工单已处理，未重复操作。请返回列表查看结果");
            }
            if (hide)
            {
                RemoveWebCacheByPrefix(Rampage.NaturalistAtlas.Common.CacheKeys.PUBLIC_PREFIX);
            }
            return R.Success();
        }
    }
}
