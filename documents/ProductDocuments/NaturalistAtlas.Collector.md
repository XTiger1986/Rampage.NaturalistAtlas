# 自然地图志采集器

[采集器入口](../../Rampage.NaturalistAtlas.Net/Rampage.NaturalistAtlas.Collector/NaturalistAtlasCollectorApplication.cs)负责绑定雪花机器码并启动[定时作业](../../Rampage.NaturalistAtlas.Net/Rampage.NaturalistAtlas.Collector/Jobs/CollectorSchedulerRegistry.cs)。[采集服务](../../Rampage.NaturalistAtlas.Net/Rampage.NaturalistAtlas.BLL/Collection/AtlasCollectionService.cs)负责请求、映射、按页入库、断点和日志。数据库变更见[数据表设计](../DatabaseTablesDesign/Readme.md)。

## 调度与并发

作业按采集器所在主机的本地时间调度。后台常规设置中的 `CollectionCityIds` 决定采集城市，未解析出有效正整数时回退到 `DefaultCityId`。下表列出默认值。

| 任务 | 执行时间 | 每轮范围 |
| --- | --- | --- |
| 增量 `increment` | 启动时及每小时 | 每源每城。iNaturalist 最多 50 页，每页 200 条。GBIF 默认 20 页，每页 300 条。 |
| 回补 `backfill` | 启动时及每 10 分钟 | 每源批量排除已完成城市，保留未建游标的新城市。每城一片，最多 50 页。 |
| 分类刷新 `taxon_refresh` | 每日 03:00 | 每源最久未更新的 100 个分类。 |
| 物候历史 `histogram` | 每日 03:30 | 有 iNaturalist 地点编号的城市，每城默认 90 个候选分类。 |
| 删除对账 `deletion_check` | 每周四 04:00 | 每源每城默认抽查 50 条正常或人工隐藏的观察。 |
| 集邮缺口 `wanted_sync` | 每周四 04:30 | 有 iNaturalist 地点编号的启用城市轮转。每轮按 91 次请求预算调度，每城默认最多 500 条。 |
| 中断日志处理 | 启动时及每 10 分钟 | 将开始超过 1 小时、且不在本进程活跃清单中的运行日志标为失败。 |
| 成功日志清理 | 每日 04:50 | 删除 30 天前的成功日志。 |

双源的增量、回补、分类刷新和对账各自独立调度并使用独立服务作用域。同一来源串行执行，当前任务结束后优先处理等待中的增量。来源锁、限流和活跃日志登记都只在本进程生效。多个采集器实例需要另行协调。

单项补跑参数为 `--run-histogram`、`--run-wanted` 或 `--run-check`。这些模式跳过常驻调度，仍会访问源站并写库。`--run-check` 按城市依次执行两个来源。外层入口在应用返回后仍可能等待按键，输入重定向时会保持进程存活。

## 配置、断点与写入

`sync_cursor` 按来源、城市、任务唯一定位，分类刷新和缺口同步使用城市号 0。后台修改 `config` 时递增 `config_version`。更改回补起止日期会重置该任务的 `progress`，保留已有观察。采集端按版本与原断点条件提交，旧运行若已被替代则停止推进，日志记为状态 4。

- **iNaturalist 增量**首次回看 2 小时，按 `updated_since` 查询，以递增 ID 续页。`IncSince`、`IncStartedAt`、`IncLastId`、`IncMaxUpdated` 跨轮保留。确认扫尽才推进水位，以本次跨轮扫描的开始时间为上界并回看 5 分钟。恰好满 50 页时，下轮首个有效空页也能完成扫描。旧断点缺少时间锚时，从原起点安全重读。
- **GBIF 增量**按观察日期滚动回看 45 天，`IncWindowEnd` 固定窗口终点，按 `IncOffset` 续页。扫完后重新锚定。水位只记录成功轮次的时间。
- **回补**默认从截止日前 24 个月开始，每片 30 天，首尾都含在内。片尾不超过截止日，下一片从次日开始。跨轮保存窗口与切片边界，按 `BfLastId` 或 `BfLastOffset` 续页，完成后写入 `BfDone`。无法确认旧片边界时重读该片。GBIF 增量和回补命中超过 10 万条会对半缩窗，单日仍超限则记录失败，需进一步细分采集范围。
- **入库**按来源和源站观察 ID 去重。每页先提交分类与观察事务，再写断点。两步之间中断可能重放一页。仅业务字段改变时更新正常或人工隐藏记录，保留人工处置。源站撤下行保持只读。GBIF 转发的 iNaturalist 记录计入过滤。

## 异常与公开数据

默认每分钟 iNaturalist 30 次、GBIF 60 次。每次 HTTP 调用最多尝试 4 次，超时覆盖响应头和正文。429、5xx、网络异常或 JSON 解析失败会退避重试，响应提供 `Retry-After` 时优先使用，等待上限 300 秒。观察分页缺字段、数量矛盾或 ID 无效时停止推进，保留已提交页。

**对账与隐私**　iNaturalist 每批最多 100 个 ID，先检查响应完整性，再逐条复核缺席项。复核后仍缺席至少 5 条且占本批一半以上时，暂停本批缺席下线。明确私密或已模糊但无有效公开位置的记录撤下，有效模糊坐标按源更新。GBIF 单条对账仅在明确收到 HTTP 404 时按删除处理。日常重采不会自动恢复已撤下记录。

**分类刷新**　iNaturalist 的 `/v2/taxa/{id}` 显式设置 `locale=en` 与 `fields=id,name,rank,iconic_taxon_id,ancestry,preferred_common_name,is_active,threatened`。仅接受唯一且编号相符、学名非空、阶元可识别、启用状态明确的结果。保留本地中文名，缺失的英文俗名、类群、祖先链和受威胁标记沿用旧值。校验失败的记录跳过写入，计入 `filtered_count`，日志注明跳过数量和单条原因。整批均无有效结果时任务记为失败，原档案保持不变。

确认过的中间阶元 `subfamily`、`subgenus`、`superfamily` 和 `tribe` 允许刷新名称，保留原本地阶元，不强制归到上一级。本次历史空名称的修复和逐行回退见[专用脚本](../../scripts/repairs/20261227-inat-names.psql)。它只适用于两次已定位的旧任务，禁止纳入常规数据库部署。

**物候历史**　候选查询、请求和缓存读取均校验 iNaturalist 来源。有效空结果保留原月谱，暂停公开旧缓存，7 天后可重试。请求全历史但仅看研究级或缺少可信历史时，改用本站逐月明细。接口以 `dataSource` 标明 `inatHistogram` 或 `local`，以 `fallbackReason` 说明 `researchOnly` 或 `noHistory`。有记录的首尾月份由 `coverageFrom`、`coverageTo` 返回，旧缓存可能缺失。

**集邮缺口**　按 13 个类群轮流取页、去重并分配名额。预算耗尽时将未完成城市暂存到 `WantedDraft`，下轮从相应类群页码继续。只有满足完成条件才事务替换全城快照。结果缺失或分页矛盾时保留旧版。记录照片协议和原始署名，未确认的旧协议零值在公开接口返回空值。

## 读懂运行日志

先按来源、城市和任务筛选 `sync_log`。状态 0 为运行中、1 为成功、2 为失败、3 为源站不可用而跳过、4 为配置或进度已被替代。成功可能只完成了当前预算内的页，需结合 `progress` 判断整窗是否完成。

| 指标 | 含义 |
| --- | --- |
| `request_count`、`request_fail_count` | HTTP 尝试数和失败尝试数。重试后成功仍保留此前失败次数。 |
| `returned_count`、`filtered_count`、`duplicate_count` | 有效观察页返回量、口径过滤量和页内重复量。 |
| `insert_count`、`update_count`、`unchanged_count`、`fail_count` | 观察入库新增、实际变更、跳过写入和写入失败数。未变化含受保护的撤下记录。其他任务的更新数按各自处理对象统计。 |
| `page_count`、`page_elapsed_ms` | 已提交的观察页数和累计页耗时，含取数、等待及写入。 |
| `lock_wait_ms`、`rate_wait_ms` | 等待同源执行权、等待请求配额及重试的时间。配额等待可能已包含在页耗时内。 |

正常捕获的失败保留此前已完成页的计数。强制终止时未收尾日志可能缺少分项，恢复位置以数据库断点为准。旧日志未补算新增字段。核查存量可使用[只读审计脚本](../../scripts/audit-atlas-data.sql)，离线回归方法见[升级与验证说明](../DeploymentDocuments/Atlas-Upgrade-And-Verification.md)。
