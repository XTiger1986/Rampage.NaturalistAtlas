using Rampage.NaturalistAtlas.Model.Enums;

namespace Rampage.NaturalistAtlas.Collector.Jobs
{
    /// <summary>周度删除对账。每个来源由独立调度实例在自己的服务作用域中执行。</summary>
    public abstract class DeletionCheckJob : CollectorJobBase
    {
        protected abstract AtlasSource Source { get; }

        protected override void ExecuteJob()
        {
            foreach (int cityId in GetCollectionCityIds())
            {
                CollectionService.RunDeletionCheckAsync(Source, cityId).GetAwaiter().GetResult();
            }
        }
    }

    public sealed class InatDeletionCheckJob : DeletionCheckJob
    {
        protected override AtlasSource Source => AtlasSource.INaturalist;
    }

    public sealed class GbifDeletionCheckJob : DeletionCheckJob
    {
        protected override AtlasSource Source => AtlasSource.Gbif;
    }
}
