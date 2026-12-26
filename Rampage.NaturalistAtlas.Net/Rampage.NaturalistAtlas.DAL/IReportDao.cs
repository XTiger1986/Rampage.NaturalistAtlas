using Rampage.Hierarchy;
using Rampage.NaturalistAtlas.Model.Po;
using System;

namespace Rampage.NaturalistAtlas.DAL
{
    public interface IReportDao : ISuperDao<Report>
    {
        /// <summary>仅结单待处理举报，必要时在同一条语句中隐藏观察。</summary>
        bool HandlePending(string reportId, bool hide, string remark, int adminId);
    }
}
