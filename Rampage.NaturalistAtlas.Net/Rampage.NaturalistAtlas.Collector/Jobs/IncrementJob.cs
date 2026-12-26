using Rampage.NaturalistAtlas.Model.Enums;

namespace Rampage.NaturalistAtlas.Collector.Jobs
{
    /// <summary>增量同步。每个来源由独立调度实例在自己的服务作用域中执行。</summary>
    public abstract class IncrementJob : CollectorJobBase
    {
        protected abstract AtlasSource Source { get; }

        protected override void ExecuteJob()
        {
            foreach (int cityId in GetCollectionCityIds())
            {
                CollectionService.RunIncrementAsync(Source, cityId).GetAwaiter().GetResult();
            }
        }
    }

    public sealed class InatIncrementJob : IncrementJob
    {
        protected override AtlasSource Source => AtlasSource.INaturalist;
    }

    public sealed class GbifIncrementJob : IncrementJob
    {
        protected override AtlasSource Source => AtlasSource.Gbif;
    }
}
