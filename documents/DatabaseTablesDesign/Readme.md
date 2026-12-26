# 自然地图志数据表设计说明

项目使用 PostgreSQL 14+。业务库与管理库分别执行各自目录的脚本。

| 目录 | 主要数据 |
| --- | --- |
| [NaturalistAtlas.TablesDesign](NaturalistAtlas.TablesDesign/) | 地理区域、物种、观察、举报与处置批次、公开版本、采集游标与日志、物候和集邮缺口、全局设置 |
| [NaturalistAtlas.Management.TablesDesign](NaturalistAtlas.Management.TablesDesign/) | 管理员、管理组、菜单、权限、登录与操作日志 |

## 初始化与升级

新库按文件名升序执行所在目录的 SQL，包含建表、种子与后续升级脚本。脚本使用 UTF-8 无 BOM，文件名以 `yyyyMMddHHmmxxx` 排序号开头，随后使用 `.TABLE-`、`.SEED-` 或 `.UPGRADE-`。

**已有库只执行未应用的增量脚本。** 早期建表文件含 `DROP TABLE`。本次六个增量脚本都在业务库目录内，其中第二个文件以 `.TABLE-` 命名。升级前停旧采集器，备份数据库，按[升级与验证说明](../DeploymentDocuments/Atlas-Upgrade-And-Verification.md)安排发布和回退。

| 增量脚本，按执行顺序 | 数据结构与用途 |
| --- | --- |
| [001001 · 公开版本](NaturalistAtlas.TablesDesign/202612270001001.UPGRADE-public_visibility.sql) | `observation` 增加来源账号 `source_user_id` 和撤下原因 `withdrawal_reason`。单行表 `atlas_visibility` 在事务内维护公开内容版本。 |
| [002001 · 隐藏批次](NaturalistAtlas.TablesDesign/202612270002001.TABLE-observation_hide_batch.sql) | `observation_hide_batch` 保存预览成员、管理员、来源、账号或勾选范围、城市与撤销结果。`observation.hide_batch_id` 标识当前批次归属。`report.handle_remark` 至少容纳 500 字。 |
| [003001 · 采集断点](NaturalistAtlas.TablesDesign/202612270003001.UPGRADE-sync_cursor_progress.sql) | `sync_cursor.config` 保存参数，`config_version` 从 1 起递增，`progress` 保存 JSONB 断点。迁移已知旧断点键，保留其他配置。`sync_log.status = 4` 表示本轮已被替代。 |
| [004001 · 历史与缺口](NaturalistAtlas.TablesDesign/202612270004001.UPGRADE-history_wanted.sql) | `emergence_history_refresh` 按城市、分类记录 iNaturalist 来源号、检查与重试时间、有记录的首尾月份。`city_wanted_taxon` 新增 `photo_license_known` 和 `photo_attribution`，区分未知授权与已确认的协议。 |
| [005001 · 采集计量](NaturalistAtlas.TablesDesign/202612270005001.UPGRADE-sync_metrics.sql) | `sync_log` 新增返回、过滤、重复、未变更、请求失败、页数和三项毫秒耗时。历史日志保留默认值，未回算。 |
| [006001 · 中断日志索引](NaturalistAtlas.TablesDesign/202612270006001.UPGRADE-stale_log_index.sql) | 部分索引 `idx_sync_log_running_start` 仅覆盖 `status = 0` 的运行中日志，供周期清理使用。 |

## 数据约定

- 时间戳按 UTC 写入，`observed_on` 等日期字段保留业务日期。全局设置保存在业务库 `setting` 表，由代码中的 DTO 解释。
- 观察与分类的来源 ID 分别与 `source` 组成唯一键。来源 1 为 iNaturalist，2 为 GBIF。跨来源的同号分类、同名观察者不能直接合并。
- 观察状态 0 为正常、1 为人工隐藏、2 为源站撤下。普通重采不恢复处置状态，撤销批次只恢复仍归该批次的人工隐藏记录。
- 业务逻辑主要在服务层与 DAL。公开版本使用数据库触发器 `tr_observation_visibility`，观察状态或位置隐私变化、模糊位置坐标变化时调用 `atlas_observation_visibility_changed()`。同一事务最多推进一次版本，回滚时版本也回滚。

升级后用[只读审计脚本](../../scripts/audit-atlas-data.sql)核查存量数据。断点字段、日志计量与异常处理见[采集器说明](../ProductDocuments/NaturalistAtlas.Collector.md)。
