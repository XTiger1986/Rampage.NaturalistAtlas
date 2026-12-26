namespace Rampage.NaturalistAtlas.Collector.Jobs
{
    /// <summary>每 10 分钟收尾已中断的运行日志，覆盖已经停用或完成回补的城市。</summary>
    public sealed class InterruptedRunJob : CollectorJobBase
    {
        protected override void ExecuteJob()
        {
            int count = CollectionService.UpdateInterruptedRuns();
            if (count > 0)
            {
                LogInfo($"[日志清理] 已收尾 {count} 条中断的采集任务");
            }
        }
    }
}
