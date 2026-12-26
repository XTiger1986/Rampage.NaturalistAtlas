# 自然地图志 (Naturalist Atlas)

> 基于 **iNaturalist** 与 **GBIF** 开放生物多样性数据的自然探索观察地图。

[English](Readme.md) | 简体中文

[三阶段升级与验证](documents/DeploymentDocuments/Atlas-Upgrade-And-Verification.md)包含已有数据库的六个增量脚本、发布顺序、隔离测试和采集回放实测。

**自然地图志**是一张只读的自然探索地图，观察记录仍由用户在源站上传。打开分享链接时优先进入链接指定的已启用城市，找不到时依次使用后台配置的默认城市、首个已启用城市。

---

## 功能特性

- 🗺 **地图探索** — 支持按类群、月份或旬、鉴定级别和「仅看有图」组合筛选。地图聚合全城最多 8,000 个点，结果截断后缩小范围可按视野补查。列表跟随视野，全球视角可跨城市浏览。
- **矢量底图**随前端提供全球陆地、湖泊、双语地名、国界、省州界和有数据覆盖的城市界线。浏览器缓存数据，街道与建筑详情可在图层菜单切换至 OpenFreeMap。
- 🐦 **物种** — 按记录数、观察者数或稀缺度（仅研究级）排序。分享链接保留搜索词、排序和页码，CSV 最多导出前 500 条。详情含照片墙、分类祖先链和相似物种。
- 🌸 **物候** — 曲线标明数据来源和回退到本站记录的原因。全年矩阵按页面排序导出全部入选行，PNG 注明实际筛选口径。
- 🏙 **城市总览** — 近 12 个月趋势、类群构成、本月新星，分别列出本站最近成功增量同步和源站最新发布时间。
- 🎯 **集邮缺口** — 浏览周边已记录、本市尚未记录的物种。照片展示来源署名，授权未知时明确标注。
- 🚩 **内容安全** — 观察详情支持举报。活动页面定期复核公开版本，返回前台立即复核。版本变化或复核超期时撤下旧记录并关闭大图。
- 🛠 **管理后台** — 城市联动、分类、举报与运营看板。支持按来源账号或勾选记录预览、隐藏和撤销，任务参数与执行断点分开管理。
- 🔄 **双源采集器** — iNaturalist 与 GBIF 独立调度，同源串行并优先执行增量。支持时间窗回补、隐私和删除复核、重试限流及未变数据跳过。

## 技术栈

| 层 | 技术 |
| --- | --- |
| 后端 | .NET 8、自研 **Rampage** 框架（MVC / DAL / 调度）、PostgreSQL |
| 管理后台 | ASP.NET Core Razor（构建期编译）、Bootstrap 5、jQuery、Chart.js |
| 前端 | Vue 3 + Vite + TypeScript、MapLibre GL、supercluster、Pinia、TanStack Query、vue-i18n、Naive UI、ECharts、Vitest |
| 数据源 | [iNaturalist API v2](https://api.inaturalist.org/v2/docs/)、[GBIF Occurrence API](https://www.gbif.org/developer/summary) |

## 项目结构

```
Rampage.NaturalistAtlas/
├── Rampage.NaturalistAtlas.Net/                  # .NET 8 后端（见目录内 Readme.md）
│   ├── Rampage.NaturalistAtlas.Model             # Po / Dto / 枚举 / 筛选模型
│   ├── Rampage.NaturalistAtlas.Common            # 项目级通用逻辑
│   ├── Rampage.NaturalistAtlas.DAL               # 数据访问层（SQL 只允许出现在这一层）
│   ├── Rampage.NaturalistAtlas.BLL               # 业务逻辑层
│   ├── Rampage.NaturalistAtlas.WebApi            # 公开 / 管理 JSON API
│   ├── Rampage.NaturalistAtlas.ManagementSite    # 管理后台（Razor，端口 5213）
│   ├── Rampage.NaturalistAtlas.Collector         # 采集服务（iNat / GBIF ETL）
│   ├── Rampage.NaturalistAtlas.Tests             # 单元测试（xUnit）
│   └── Rampage.NaturalistAtlas.sln
├── Rampage.NaturalistAtlas.Web/                  # Vue 3 单页前端（开发端口 5174）
└── documents/                                    # 产品文档、前端设计文档、数据表设计
```

## 快速开始

### 环境要求

- .NET 8 SDK
- Node.js 推荐使用 24.x（24.15 及以上，兼容当前前端测试依赖）
- PostgreSQL 14+

### 1. 数据库

首次安装在两个空库中分别按文件名顺序执行[数据库脚本](documents/DatabaseTablesDesign/Readme.md)。已部署的数据库只执行对应版本之后的增量，旧建表脚本包含删表操作。

- `NaturalistAtlas.TablesDesign` — 业务库：country / province / city / taxon / observation / observation_hide_batch / atlas_visibility / sync_cursor / sync_log / report / emergence_stat / emergence_history / emergence_history_refresh / city_wanted_taxon，含地理种子数据（249 国家、357 省份、362 城市）
- `NaturalistAtlas.Management.TablesDesign` — 后台库：管理员、菜单、权限、设置、操作日志

### 2. 后端

将配套的 `Rampage` 仓库放在本仓库的同级目录。各宿主从自己的 `config/app.json` 和环境配置读取数据库连接、AES 密钥等设置。配置好本地环境后可启动两个 Web 站点。

```bash
# 公开 JSON API（http://localhost:5214）
dotnet run --project Rampage.NaturalistAtlas.Net/Rampage.NaturalistAtlas.WebApi

# 管理后台（http://localhost:5213）
dotnet run --project Rampage.NaturalistAtlas.Net/Rampage.NaturalistAtlas.ManagementSite
```

#### 日志升级与验证

WebApi、ManagementSite 和 Collector 通过 `../Rampage/Rampage/Rampage.csproj` 引入 **log4net 3.6.0**。升级共享框架后，三个宿主都要重新构建并生成发布包。已有发布目录不会自动更新。

Rampage 优先用首个启动参数作为环境名，未传时读取 `DOTNET_ENVIRONMENT`，默认 `Development`。它在宿主目录下查找 `config/log4net.{环境名}.config`，文件缺失时回退到 `config/log4net.config`。

- 开发和默认配置用 `RollingFileAppender`，级别为 `ALL`。
- `Production` 使用 `FileAppender` 和 `MinimalLock`，仅记录 `WARN` 及以上级别。让服务账号可写 `__Logs/`，并用系统工具轮转 `naturalist-webapi.log`、`naturalist-admin.log` 和 `naturalist-collector.log`。

使用仅含测试配置的工作副本，在仓库根目录打开 PowerShell。下列命令按部署脚本的 Linux 参数生成本地文件，不执行远程部署。

```powershell
$net = 'Rampage.NaturalistAtlas.Net'
$env:NATURALIST_ATLAS_TEST_DATABASE = $null
dotnet build "$net/Rampage.NaturalistAtlas.sln" -c Release
dotnet test "$net/Rampage.NaturalistAtlas.Tests" -c Release --no-build
foreach ($name in 'WebApi', 'ManagementSite', 'Collector') {
    $hostName = "Rampage.NaturalistAtlas.$name"
    $out = "artifacts/log-check/$name"
    dotnet publish "$net/$hostName" -c Release -r linux-x64 --self-contained true `
        -p:RuntimeFrameworkVersion=8.0.34 -p:ServerGarbageCollection=false -o $out
    Select-String -Path "$out/$hostName.deps.json" -SimpleMatch '"log4net/3.6.0"'
}
```

测试前清除 `NATURALIST_ATLAS_TEST_DATABASE`，数据库用例会跳过。可另用 [test-atlas-db.ps1](scripts/test-atlas-db.ps1) 在临时 PostgreSQL 集群运行完整套件。逐包核对依赖清单、`log4net.dll` 和三份日志 XML。在隔离环境检查两个 Web 站点的 `/healthz` 返回 `200 ok`，另用测试日志验证中文、编号和异常消息，并确认生产配置过滤 `INFO`。

离线验证 Collector 时仅连接临时空库，确认设置和城市表中没有采集目标，再以 `Production --run-histogram` 启动。一次性任务完成后需停止后台等待的进程。这个检查不覆盖外部采集，也无法验证目标 Linux 主机的目录权限和日志轮转。

### 3. 前端

```bash
cd Rampage.NaturalistAtlas.Web
npm ci --include=dev
npm run dev        # http://localhost:5174
npm run build      # 类型检查 + 生产构建，输出 dist/
npm test           # Vitest
node ../scripts/test-atlas-web.mjs  # 隔离浏览器回归，使用模拟 API、Chrome 和本机 5197 端口
```

### 4. 采集端

```bash
dotnet run --project Rampage.NaturalistAtlas.Net/Rampage.NaturalistAtlas.Collector
```

`sync_cursor` 分列保存配置版本、续采断点和水位。任务包括增量、回补、分类刷新、删除对账、物候和集邮缺口。执行 `--run-wanted` 后进程会继续等待，使用方式见[采集器说明](documents/ProductDocuments/NaturalistAtlas.Collector.md)。

## 公开 API（JSON）

| 端点 | 说明 |
| --- | --- |
| `GET /api/geo/search` · `GET /api/geo/cities` | 地点搜索、已启用城市列表 |
| `GET /api/geo/public-state` | 公开版本、复核有效期与默认城市 ID |
| `GET /api/observation/points` · `GET /api/observation/list` · `GET /api/observation/{id}` | 城市或视野点位、观察卡片分页、观察详情 |
| `GET /api/species/rank` · `GET /api/species/{id}` · `GET /api/species/{id}/similar` · `GET /api/species/{id}/emergence` | 物种榜、详情、相似物种、物候序列 |
| `GET /api/taxon/{id}/ancestors` | 分类祖先链 |
| `GET /api/phenology/matrix` | 物候矩阵（Top 物种 × 12 月） |
| `GET /api/stats/overview` | 城市总览统计 |
| `GET /api/gaps` | 城市集邮缺口（Wanted 物种） |
| `POST /api/report` | 提交举报 |

## 代码规范

C# 规范由 [.editorconfig](Rampage.NaturalistAtlas.Net/.editorconfig) 固化：类型/成员 Pascal 命名、局部变量驼峰、常量 `UPPER_SNAKE_CASE`、4 空格缩进、花括号独占一行且不可省略、using 字母音序、单行单语句，以及 Service/DAO 命名规约（`Get…` / `…List` / `…Count` / `Save…` / `Remove/Delete` / `Update…`）。SQL 只允许写在 DAL 层。

## 文档

- [后台操作与权限](documents/ProductDocuments/NaturalistAtlas.Management.md)
- [采集任务与断点](documents/ProductDocuments/NaturalistAtlas.Collector.md)
- [部署与运维](documents/DeploymentDocuments/NaturalistAtlas.DeploymentDocument.md)

- 产品文档：[documents/ProductDocuments/NaturalistAtlas.ProductDocument.md](documents/ProductDocuments/NaturalistAtlas.ProductDocument.md)
- 前端设计文档：[documents/ProductDocuments/NaturalistAtlas.FrontendDesignDocument.md](documents/ProductDocuments/NaturalistAtlas.FrontendDesignDocument.md)
- 数据表设计：[documents/DatabaseTablesDesign/](documents/DatabaseTablesDesign/)
- 后端说明：[Rampage.NaturalistAtlas.Net/Readme.md](Rampage.NaturalistAtlas.Net/Readme.md)

## 作者

**Nicholas Chow (XTiger1986)** · [1986z.com](https://1986z.com)

## 许可协议

本项目基于 [MIT License](LICENSE) 开源。

许可证仅覆盖本仓库自身的代码。内置的第三方库与地图数据，以及应用中展示的观察记录照片，仍沿用各自的许可协议。
