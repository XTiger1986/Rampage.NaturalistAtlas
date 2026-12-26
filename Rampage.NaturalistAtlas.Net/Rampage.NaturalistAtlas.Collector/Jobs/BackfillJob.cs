using Rampage.NaturalistAtlas.Model.Enums;

namespace Rampage.NaturalistAtlas.Collector.Jobs
{
    /// <summary>历史回补，批量筛选待处理城市，每城推进一个切片。每个来源由独立调度实例在自己的服务作用域中执行。</summary>
    public abstract class BackfillJob : CollectorJobBase
    {
        protected abstract AtlasSource Source { get; }

        protected override void ExecuteJob()
        {
            foreach (int cityId in CollectionService.GetPendingBackfillCityIds(Source, GetCollectionCityIds()))
            {
                CollectionService.RunBackfillSliceAsync(Source, cityId).GetAwaiter().GetResult();
            }
        }
    }

    public sealed class InatBackfillJob : BackfillJob
    {
        protected override AtlasSource Source => AtlasSource.INaturalist;
    }

    public sealed class GbifBackfillJob : BackfillJob
    {
        protected override AtlasSource Source => AtlasSource.Gbif;
    }
}
