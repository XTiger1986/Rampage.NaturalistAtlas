using Rampage.NaturalistAtlas.Model.Enums;

namespace Rampage.NaturalistAtlas.Collector.Jobs
{
    /// <summary>分类档案刷新。每个来源由独立调度实例在自己的服务作用域中执行。</summary>
    public abstract class TaxonRefreshJob : CollectorJobBase
    {
        protected abstract AtlasSource Source { get; }

        protected override void ExecuteJob()
        {
            CollectionService.RunTaxonRefreshAsync(Source).GetAwaiter().GetResult();
        }
    }

    public sealed class InatTaxonRefreshJob : TaxonRefreshJob
    {
        protected override AtlasSource Source => AtlasSource.INaturalist;
    }

    public sealed class GbifTaxonRefreshJob : TaxonRefreshJob
    {
        protected override AtlasSource Source => AtlasSource.Gbif;
    }
}
