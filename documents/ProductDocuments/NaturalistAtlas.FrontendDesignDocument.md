# 自然地图志（Naturalist Atlas）前端设计

| 项 | 内容 |
|---|---|
| 文档版本 | v1.1 |
| 适用代码 | `Rampage.NaturalistAtlas.Web`（前端）、`Rampage.NaturalistAtlas.WebApi`（公开站接口） |
| 关联文档 | [产品文档](NaturalistAtlas.ProductDocument.md) · [后台操作](NaturalistAtlas.Management.md) · [采集器](NaturalistAtlas.Collector.md) |
| 读者 | 前端工程师、后端工程师（§6 接口契约）、设计与测试 |

> 本文记录主站界面、查询口径和公开接口。性能预算是目标，隔离环境的测试范围及结果见[升级与验证](../DeploymentDocuments/Atlas-Upgrade-And-Verification.md)。

---

## 一、技术选型与工程规范

### 1.1 技术栈

| 领域 | 选型 | 版本 | 用途与理由 |
|---|---|---|---|
| 框架 | Vue 3（`<script setup>` + TS） | 3.5 | 团队主栈；组合式 API 便于把地图命令式 API 包进可复用逻辑 |
| 构建 | Vite | 7 | 秒级冷启动；`manualChunks` 拆出 maplibre / echarts / naive 三个大块 |
| 类型 | TypeScript strict | 5.9 | 开启 `noUnusedLocals` / `noUnusedParameters`，`npm run build` 前置 `vue-tsc -b` |
| 地图 | MapLibre GL JS | 5.24 | 开源免 key；单引擎同时支持 mercator / globe 投影、地形、天空、fill-extrusion，2D/2.5D/3D 不需换库 |
| 客户端聚合 | supercluster | 9 | 按视野聚合。城市点位被截断后，缩小范围可补查 |
| UI 组件 | naive-ui | 2.45 | 按需引入、TS 友好、`themeOverrides` 可被设计令牌完全驱动 |
| 样式 | Tailwind CSS v4 | 4.2 | `@theme inline` 把 CSS 变量映射为语义类，主题切换零重渲染 |
| 数据请求 | @tanstack/vue-query | 5 | 缓存与去重、分页、按公开版本清理内容 |
| 状态 | Pinia（setup store） | 3 | 城市、筛选、榜单、地图视图、主题、UI |
| 图表 | ECharts + vue-echarts | 6 / 8 | 物候曲线、类群环图；按需注册（`plugins/echarts.ts`） |
| 工具 | @vueuse/core、@vueuse/motion | 15 / 3 | 响应式断点、防抖、入场动效 |
| 国际化 | vue-i18n（composition 模式） | 11 | 中文优先，英文完整对照 |

### 1.2 目录结构

```
src/
├── api/            http.ts（请求封装 + camelCase 转换）、types.ts（接口契约）、atlas.ts（每个端点一个函数）
├── composables/    queries.ts、useUrlSync.ts、usePublicState.ts、useNavigation.ts、useResponsive.ts
├── i18n/           zh-CN.ts、en-US.ts（类型受 zh-CN 约束）、index.ts
├── map/            MapEngine.ts、basemaps.ts、viewModes.ts
│   └── layers/     ObservationCardLayer、HeatmapLayer、GlobalTileLayer、CityBoundsLayer、CityLabelLayer、SpeciesFocusLayer、markers.css
├── plugins/        echarts.ts
├── router/         index.ts
├── stores/         theme、city、filter、rank、mapView、ui
├── styles/         main.css（Tailwind 入口 + 全局样式）
├── theme/          tokens.css（设计令牌）、themes.ts、naiveTheme.ts、taxonPalette.ts
├── utils/          format.ts、viewportBounds.ts、emergence.ts、csv.ts、reported.ts 等
├── components/
│   ├── layout/     AppShell、TopBar、CitySelect、ThemeSwitcher、SidePanel、MobileSheet
│   ├── map/        MapCanvas、MapHud、ViewModeSwitch、LayerSwitcher、GeoSearchBox、TaxonLegendFilter、TimeSlider
│   ├── common/     TaxonChip、PanelHeader、QueryState、EmptyState、LicenseBadge
│   ├── observation/PhotoCard、PhotoLightbox、ReportDialog
│   ├── species/    SpeciesRankItem、PhotoWall、EmergenceChart
│   ├── phenology/  PhenologyMatrix、matrixRows.ts、matrixPng.ts
│   └── stats/      OverviewCards、TaxonDonut
└── views/          Explore、Overview、SpeciesList、SpeciesDetail、Phenology、Gaps、NotFound
```

### 1.3 编码规范

1. **注释**：每个文件顶部写用途与关键约定；导出函数/组件 props 写 JSDoc；非显然的约束（阈值、口径、兼容性）就地说明。
2. **集中取数**。业务查询由 `composables/queries.ts` 管理，`queryKey` 包含领域、动作及实际参数。公开版本由 `usePublicState` 复核，城市目录由 `city.load()` 加载。
3. **颜色只走令牌**：组件内禁止硬编码色值，用 Tailwind 语义类（§3.4）或 `var(--c-*)`；类群色只从 `taxonPalette.ts` 取。
4. **地图只走 `MapEngine` 与图层类**：Vue 组件不直接持有 `maplibregl.Map`；唯一的胶水层是 `MapCanvas.vue`（store → 引擎命令，moveend → store）。
5. **自有地图资源 id 统一 `atlas-` 前缀**，避免与底图样式冲突。
6. **照片署名**。面板和大图使用 `LicenseBadge`。地图 HTML 缩略卡展示授权微标，完整署名见大图。代表图署名来自同一张图（产品文档 §9）。
7. **i18n**：界面文案一律 `t('key')`；新增 key 同时补 `zh-CN.ts` 与 `en-US.ts`（en-US 类型受约束，漏写会编译失败）。
8. **提交前**：`npm run build` 必须通过（含类型检查）。

### 1.4 环境变量与命令

| 变量 | 默认 | 说明 |
|---|---|---|
| `VITE_API_BASE_URL` | `http://localhost:5214` | WebApi 基地址（开发期跨域直连，后端 CORS `AllowLocalhost`） |
| `VITE_TIANDITU_KEY` | 空 | 天地图 key；为空则底图列表不出现天地图 |

```bash
npm ci --include=dev        # 使用锁文件，包含测试和构建依赖
npm run dev                 # http://localhost:5174（固定端口，区别于 SourcePower 前端）
npm run build               # vue-tsc -b && vite build
npm test                    # Vitest
node ../scripts/test-atlas-web.mjs  # Chrome + 模拟 API，使用本机 5197 端口
```

---

## 二、底图选型与合规

### 2.1 推荐的免费公开底图服务

| id | 服务 | 类型 | key | 坐标系 | 用途 |
|---|---|---|---|---|---|
| `offline` | **Natural Earth + Overture Maps** | 矢量 GeoJSON | 无需 | WGS-84 | **默认**，包含陆地、湖泊、分级行政边界和城市注记，随前端发布 |
| `openfreemap` | **OpenFreeMap**（OpenMapTiles schema） | 矢量 | 无需 | WGS-84 / Web 墨卡托 | 在线街道和建筑详情。主题样式依次使用 `positron`、`dark`、`liberty`，`building` 图层用于建筑挤出 |
| `tianditu` | **天地图**（国家地理信息公共服务平台） | 栅格 WMTS（`vec_w` + `cva_w`） | 免费申请 | CGCS2000 ≈ WGS-84 | 面向中国大陆公众上线的合规底图（带审图号）；配置 `VITE_TIANDITU_KEY` 后出现 |
| `imagery` | **Esri World Imagery** | 栅格影像 | 无需 | Web 墨卡托 | 卫星影像；必须保留署名 |
| DEM | **AWS Terrain Tiles**（Terrarium 编码） | raster-dem | 无需 | Web 墨卡托 | 3D 地形与山体阴影 |
| 全球视角 | **iNaturalist v1 瓦片** `api.inaturalist.org/v1/heatmap/{z}/{x}/{y}.png` | 栅格叠加 | 无需 | Web 墨卡托 | 全球观察热力（**仅 v1 提供瓦片**，v2 没有） |
| 全球视角 | **GBIF v2 密度瓦片** `api.gbif.org/v2/map/occurrence/density/{z}/{x}/{y}@1x.png` | 栅格叠加 | 无需 | Web 墨卡托 | 全球记录密度（内置 greenHeat / orangeHeat / blueHeat 配色，按主题选用） |
| 物种分布 | **iNaturalist v1** `api.inaturalist.org/v1/taxon_ranges/{id}/{z}/{x}/{y}.png` | 栅格叠加 | 无需 | Web 墨卡托 | 物种详情页全球分布范围（使用源站 taxon id） |

> 备选（未接入，按需评估）：MapTiler / Stadia（免费额度需 key，样式更丰富）、Protomaps（自托管 PMTiles，零外部依赖）。

离线底图采用 Natural Earth v5.1.2 的 1∶5000 万陆地和湖泊、1∶1000 万居民点，仅保留几何、名称、优先级与显示缩放级别。Vite 将数据生成为带内容哈希的 `/assets/` 文件，生产环境以 gzip 传输，并允许浏览器缓存一年。MapLibre 使用设备字体绘制注记，无需请求外部字形。站点入口、观察记录、全球密度瓦片和 3D 高程仍依赖各自的服务。[Natural Earth 数据源](https://github.com/nvkelso/natural-earth-vector/tree/v5.1.2/geojson) · [公有领域使用条款](https://www.naturalearthdata.com/about/terms-of-use/)

国界和省州界来自同版本的 Natural Earth 1∶1000 万行政界线，优先采用来源给出的 `FCLASS_CN` 分类。普通国界为实线，争议和未定界线为虚线。全球视角显示国界，缩放级别 3.5 起显示省州界，级别 6 起显示城市行政边界。城市轮廓来自 Overture Maps `2026-11-18.0` 的 `division_area` 陆地区划，包含中国地级行政区及能与站内目录对应的城市。选中城市的目录 bbox 作为「城市视野框」，可在图层面板切换。[Natural Earth 分类说明](https://github.com/nvkelso/natural-earth-vector/blob/v5.1.2/packages/Natural_Earth_quick_start/LOCALIZATION.md) · [Overture 区划数据](https://docs.overturemaps.org/guides/divisions/)

再生成时，下载同一 Natural Earth 标签下的 `ne_10m_admin_0_boundary_lines_land`、`ne_10m_admin_0_boundary_lines_disputed_areas`、`ne_10m_admin_0_boundary_lines_map_units` 和 `ne_10m_admin_1_states_provinces_lines` GeoJSON。安装 Shapely 与 DuckDB 2.0.1 后运行 `python scripts/build-offline-boundaries.py <Natural Earth 下载目录>`。脚本按固定版本提取、简化并输出三个独立缓存文件。`world-city-boundaries.json` 按 ODbL 1.0 提供，地图署名列出 OpenStreetMap、geoBoundaries 和 Overture Maps。[ODbL 1.0](https://opendatacommons.org/licenses/odbl/1-0/) · [Overture 署名说明](https://docs.overturemaps.org/attribution/)

两种矢量底图的城市注记优先使用当前界面语言，按主题配置高对比文字与描边。旧版 `na.basemap=ofm` 使用新的默认底图，用户可在图层菜单中选择在线 OpenFreeMap。

### 2.2 选型原则与合规

1. **坐标一致性优先**：观察点为 WGS-84，底图必须是 WGS-84/CGCS2000 系，**禁止**高德/腾讯等 GCJ-02 底图（会产生 100~700 米系统偏移）。
2. **中国大陆公开上线须用带审图号底图**：生产环境对中国大陆访客默认切到天地图，并在署名补充当年审图号（`basemaps.ts` 已留注释位）；OpenFreeMap 用于开发与海外访问。
3. **署名**：MapLibre `AttributionControl` 常驻右下角（紧凑模式），所有数据源署名不可移除。
4. **流量**：全球瓦片由浏览器直连源站 CDN，不经后端、不占采集端请求预算。

---

## 三、三套视觉方案（全部实现，可切换）

主题通过 `<html data-theme="journal|night|spectrum">` 切换，由 `stores/theme.ts` 写入并持久化到 `localStorage['na.theme']`。切换时同时作用于：CSS 令牌 → naive-ui `themeOverrides` → 矢量底图补丁 → 栅格底图调色 → 天空/山体阴影 → 类群调色板 → 照片卡与聚合簇样式。

### 3.1 方案 A · 博物志·纸本（`journal`）

- **气质**：自然博物馆标本柜与野外手账——暖米纸、墨线、矿物颜料色，安静耐读，适合教师投屏与长时间阅读。
- **界面**：不透明纸片面板 + 1px 墨线描边、几乎无阴影；标题用宋体（Noto Serif SC）；圆角 2~6px；背景叠极轻 SVG 噪点纸纹。
- **地图**：OpenFreeMap `positron` + 米色陆地 / 灰青水体 / 橄榄绿地补丁；影像底图降饱和 + 暖色偏移，像旧地图集。
- **照片卡**：白色"标本签"——照片下方一条朱砂红标签线，写物种名与学名（斜体）；聚合簇为墨线环。

### 3.2 方案 B · 夜观·萤火（`night`，默认）

- **气质**：夜观自然、萤火虫与头灯——深林夜色里的点点荧光，第一眼的"惊艳感"最强，契合"照片卡片地图是第一印象"。
- **界面**：玻璃拟态面板（`backdrop-filter: blur(18px)`、62% 透明墨绿）、萤火绿强调色 `#7cf2b0`；圆角 8~18px。
- **地图**：OpenFreeMap `dark` + 墨绿陆地 / 深青水体补丁；影像底图压暗降饱和；3D 模式为深青天空与夜雾。
- **照片卡**：圆角照片卡 + 类群色光晕（`--glow`），聚合簇外环为类群构成色环并带呼吸动画（`firefly-breath`，`prefers-reduced-motion` 时关闭）。

### 3.3 方案 C · 四季·光谱（`spectrum`）

- **气质**：明亮通透的季节杂志——大照片、柔和阴影，强调色随时间滑块月份在 12 色光谱间流转（1 月冰蓝 → 4 月樱粉 → 7 月盛夏绿 → 10 月枫橙）。
- **界面**：白色半透明面板（82% + blur 14px）、大圆角 10~24px、无描边柔阴影。
- **地图**：OpenFreeMap `liberty` + 浅灰陆地 / 明亮水体 / 嫩绿补丁；3D 模式为晴空蓝天。
- **实现要点**：`SEASON_ACCENTS[12]`（`theme/themes.ts`）；`stores/theme.ts` 监听时间滑块月份写入 `--c-accent` 并同步 naive 主色。

### 3.4 设计令牌表

组件使用 Tailwind 语义类（左列），不直接写变量：

| 语义类 | CSS 变量 | journal | night | spectrum |
|---|---|---|---|---|
| `bg-bg` | `--c-bg` | `#efe6d2` | `#0b1512` | `#f7f9fb` |
| `bg-surface` | `--c-surface` | `#fbf7ee` | `#14231f` | `#ffffff` |
| `bg-surface-2` | `--c-surface-2` | `#f3ecdc` | `#1b2e29` | `#f1f4f7` |
| `bg-glass` / `.glass-panel` | `--c-surface-glass` + `--panel-blur` | 96% / 0 | 62% / 18px | 82% / 14px |
| `border-line` | `--c-line` | `#d6c7a6` | 14% 薄荷 | `#e3e8ee` |
| `text-ink` | `--c-ink` | `#2b2118` | `#e7f3ec` | `#17202b` |
| `text-ink-2` | `--c-ink-2` | `#5a4a38` | `#a9c2b6` | `#4a5665` |
| `text-ink-3` | `--c-ink-3` | `#8c7a62` | `#6f8a7e` | `#8a96a5` |
| `text-accent` / `bg-accent` | `--c-accent` | `#7a4f2a` 赭石 | `#7cf2b0` 萤火绿 | 随月份（默认 `#2f9e5b`） |
| `bg-accent-soft` | `--c-accent-soft` | 12% 赭石 | 14% 萤火绿 | 14% 当月色 |
| `rounded-chip` / `rounded-card` / `rounded-panel` | `--radius-sm/md/lg` | 2 / 4 / 6px | 8 / 12 / 18px | 10 / 16 / 24px |
| `font-display` | `--font-display` | Noto Serif SC | Noto Sans SC | Noto Sans SC |
| — | `--panel-shadow` / `--card-shadow` | 纸片投影 | 深色长投影 | 柔和投影 |
| — | `--card-border` / `--card-label-line` | 墨线 / 朱砂 | 薄荷细线 / 无 | 无 / 无 |
| — | `--cluster-ring` / `--glow` | 墨色 / 无 | 白 / 光晕 | 白 / 无 |

共享令牌：`--topbar-h: 56px`、`--panel-w: 420px`、层级 `--z-map/overlay/panel/topbar/modal = 0/10/20/30/50`、动效 `--ease-out`、`--dur-fast/base/slow = 150/260/480ms`。

### 3.5 类群调色板

`theme/taxonPalette.ts` 是全站唯一类群色源，代码与后端 `IconicTaxon` 一致。三主题共享色相序列、只调明度/饱和度，保证"图例即筛选器"跨主题语义一致：

| 代码 | 类群 | 字形 | journal（矿物色） | night（荧光色） | spectrum（标准色） |
|---|---|---|---|---|---|
| 1 | 鸟类 Birds | 鸟 | `#3d6e9e` | `#5eb3ff` | `#3b82f6` |
| 2 | 哺乳 Mammals | 兽 | `#8b5a3c` | `#e8a877` | `#a0522d` |
| 3 | 两栖 Amphibians | 蛙 | `#3f8f86` | `#3ee6c8` | `#14b8a6` |
| 4 | 爬行 Reptiles | 蜥 | `#7d8b3a` | `#b6f24a` | `#65a30d` |
| 5 | 辐鳍鱼 Ray-finned Fishes | 鱼 | `#4f5b93` | `#8b8cff` | `#6366f1` |
| 6 | 昆虫 Insects | 虫 | `#c8702a` | `#ffa24a` | `#f97316` |
| 7 | 蛛形 Arachnids | 蛛 | `#a8423c` | `#ff5f7a` | `#e11d48` |
| 8 | 软体 Mollusks | 螺 | `#b8913a` | `#ffd35a` | `#eab308` |
| 9 | 植物 Plants | 植 | `#4d8a4a` | `#5cf28a` | `#22c55e` |
| 10 | 真菌 Fungi | 菌 | `#a6537a` | `#ff6ec7` | `#ec4899` |
| 11 | 其他动物 | 动 | `#7b7d80` | `#b3c2d6` | `#64748b` |
| 12 | 原生动物 | 原 | `#6d5a92` | `#b58cff` | `#8b5cf6` |
| 13 | 色藻 Chromista | 藻 | `#8a6d3b` | `#d9a55a` | `#a16207` |
| 14 | 未知 | ? | `#8c8c8c` | `#8894a6` | `#94a3b8` |

图例只展示 1~13；14 仅用于兜底着色。

### 3.6 新增主题的步骤

1. `themes.ts` 的 `ThemeId` 与 `THEMES` 增加条目；2. `tokens.css` 新增 `[data-theme='x']` 块（变量必须齐全）；3. `taxonPalette.ts` 每个类群补 `colors.x`；4. `basemaps.ts` 补 `OFM_STYLE` / `PATCH` / `rasterPaint`；5. `viewModes.ts` 补 `skyOf`；6. `naiveTheme.ts` 与 `GlobalTileLayer` 的 GBIF 配色补分支；7. i18n 补主题名。

---

## 四、应用骨架与地图内核

### 4.1 地图引擎（`map/MapEngine.ts`）

单例 `mapEngine` 封装一个 `maplibregl.Map`，对外只暴露命令式 API：

| 方法 | 说明 |
|---|---|
| `init({ container, center, zoom, bbox, locale, theme, basemap, mode })` | 创建地图和控件，投影初始化后用城市 bbox 设置首屏相机 |
| `setTheme(theme)` / `setBasemap(id)` / `setLocale(locale)` | 更新底图样式和矢量注记 |
| `setMode(mode)` | 调用 `applyViewMode`（§4.2） |
| `addLayer(layer)` / `removeLayer(id)` | 注册实现 `AtlasLayer { id, mount(map), unmount(map), setTheme?(theme) }` 的图层 |
| `onReady(cb)` | 首次样式加载完成回调 |
| `fitBBox(bbox, animate?)` / `flyTo(center, zoom)` / `getBBox()` | 相机控制 |
| `destroy()` | 卸载全部图层并销毁地图 |

样式重载时，`transformStyle` 先设置投影，`style.load` 再恢复视图配置和相机倾角，并按注册顺序挂载自有图层。首次加载时，引擎使用实际画布尺寸适配城市范围。图层的 `mount` 保持幂等，图层实例保存数据、可见性和筛选状态。

### 4.2 视图模式状态机（`map/viewModes.ts`）

| 模式 | 投影 | 倾角 | 地形 DEM | 山体阴影 | 建筑挤出 | 天空/大气 | 旋转 |
|---|---|---|---|---|---|---|---|
| `2d` | mercator | 0（动画后 `setMaxPitch(0)` 锁定） | 关 | 关 | 关 | 关 | 禁用 |
| `2.5d` | mercator | 55° | 关 | 关 | 开（zoom ≥ 13 淡入） | 关 | 允许 |
| `3d` | globe | zoom ≥ 6 时 60°，否则 0 | 开（夸张 ×1.4） | 开 | 开 | 开（按主题） | 允许 |

- 模式切换的相机过渡为 1200 ms，样式重载时即时恢复。3D 缩放至 6 以下时，相机在移动结束后回到 0°，避免城市尺度的倾角把地球仪推到视窗下方。
- `3d` 的 globe 投影在高缩放时自动过渡为墨卡托观感，所以"地球仪 → 城市地形"是连续的，不另设"地球仪"模式。
- 选用 OpenFreeMap 时，2.5D 和 3D 可使用 OpenMapTiles `building` 图层绘制建筑挤出。`ViewModeSwitch` 随底图更新提示。
- 面和栅格叠加层由 `firstBasemapDetailLayerId` 插在行政界线和地名下方，保证热力图开启时仍能看到界线。
- 模式持久化在 `mapView.mode`（`localStorage['na.viewMode']`），首次访问默认 `2d`；低端移动设备（`navigator.hardwareConcurrency <= 4`）切到 3D 时建议提示耗电（待开发）。

### 4.3 布局与路由

`AppShell.vue` 让地图常驻全屏底层。桌面（≥ 1024px）在顶部显示导航与地点搜索，内容显示于可收起的 420px 侧栏。移动端将导航与搜索放进三档底部抽屉（§7.2）。两端顶部均保留城市、主题与语言切换。`MapHud` 提供图例、时间滑块、视图与图层开关、取数范围和失败重试提示。切换路由不重建地图。

| 路由 | 名称 | 视图 | 地图联动 |
|---|---|---|---|
| `/` | explore | ExploreView：本视野观察卡片列表 | 照片卡层 + 热力；列表悬停高亮地图卡片 |
| `/overview` | overview | OverviewView：城市总览 | 保持探索图层 |
| `/species` | species-list | SpeciesListView 物种榜 | 保持探索图层 |
| `/species/:id` | species-detail | SpeciesDetailView | SpeciesFocusLayer 高亮本市分布点与源站分布图层 |
| `/phenology` | phenology | PhenologyView 物候矩阵与曲线 | 点击矩阵行更新曲线与 `taxon` 参数 |
| `/gaps` | gaps | GapsView 集邮缺口 | 图例筛选联动 |
| `/:pathMatch(.*)*` | not-found | NotFoundView | — |

`titleKey` 对应页面标题的 i18n 键。`nav` 标记所属导航，物种详情归入物种榜。桌面和移动端通过 `useNavigation` 共用五个入口。

### 4.4 图层栈

自下而上（注册顺序即叠放顺序）：

1. 底图（矢量/栅格）+ 山体阴影 + 建筑挤出（插在 symbol 之下）
2. `CityBoundsLayer`：城市范围外半透明遮罩（带洞多边形）+ 虚线边框
3. `GlobalTileLayer`：iNat / GBIF 全球瓦片（全球视角时显现）
4. `HeatmapLayer`：本地观察热力（按类群色加权）
5. `CityLabelLayer` 显示可点选的城市地名。物种详情挂载 `SpeciesFocusLayer` 展示分布点和可用的分布范围瓦片。
6. `ObservationCardLayer`：照片卡与聚合簇（HTML Marker，始终在 canvas 之上）

### 4.5 状态管理与 URL 同步

| store | 职责 | 持久化 |
|---|---|---|
| `theme` | `theme`、`seasonMonth`、`accentOverride`、naive 主题对象；watch 写 `data-theme`、`--c-accent`、meta theme-color | `na.theme` |
| `city` | 城市目录、`requestedSlug`、`currentId`、`defaultCityId`、`loading` 和 `offline` | URL `city` |
| `filter` | 类群、月或旬、鉴定级别（默认 `[1,2]`）、仅看有图，派生含城市 ID 的查询 | URL `t` `m` `u` `d` `q` `p` |
| `rank` | 排序、搜索词、页码 | 榜单与物种详情 URL `order` `keyword` `page` |
| `mapView` | `mode`、`basemap`、`globalProvider`、`overlays`（cards/heatmap/global/cityBounds）、`bounds`、`zoom`、`inGlobalView`、`ready` | mode/basemap/provider/overlays |
| `ui` | `publicRevision`、`panelOpen`、`sheetSnap`、`lightboxId`、`reportId`、`hoverId`、`presenting` | 否 |

**城市与筛选**。初次访问及历史前进、后退都从目标 URL 恢复。控件操作通过 `router.replace` 更新当前项，保留其他查询参数和锚点。城市按有效的 `city`、已启用的后台默认城市、首个已启用城市依次选择。目录和公开状态都就绪后才回写解析出的城市，避免异步返回覆盖分享链接。

| URL 示例 | 作用 |
|---|---|
| `city=beijing&t=1,6,9` | 城市 slug 和类群代码（1~14），类群缺省时全选 |
| `m=3-5` 或 `m=11-2` | 月份区间，支持跨年，全年省略 |
| `u=tenDay&d=7-9` | 当年 1~36 旬，换算为含首尾日期的 `d1`、`d2`。与 `m` 互斥，全年省略 `d` |
| `q=1&p=1` | 研究级、仅看有图。`q=2` 为待鉴定，两种全选时省略 `q`。关闭有图筛选时省略 `p` |
| `order=observer&keyword=bird&page=2` | 榜单状态随物种详情链接保留。默认记录数排序、空搜索词及第 1 页省略 |
| `taxon=123` | 物候日历中选中的本站物种 ID |

**目录重连**。首次加载目录失败时使用内置城市（负 ID）定位地图，保留网址中的选择。面板提供重连，公开状态复核成功时也会重试离线目录。并发调用共享一次 `city.load()`。

**公开状态复核**（`usePublicState.ts`）。底图和筛选可独立使用。首次复核成功前暂停展示站内记录。轮询只取 `/geo/public-state`，不定时重拉全部内容。

1. 有效期取响应中的 `hiddenObservationCacheTtlSeconds`（30~300 秒），从该次请求发起时计算。下一次复核间隔取剩余有效期的一半，最长 60 秒。页面隐藏时暂停轮询，重新可见、`pageshow` 或联网时立即检查是否到期并复核。
2. 请求超时 8 秒。失败或响应无效不续期，活动页面 10 秒后重试。旧版本超期时即使网络请求仍在等待，也暂停展示，提供手动重试。
3. 版本变化或到期时，清除观察、物种、总览、物候、缺口、分类查询及预取数据，撤下点位、热力与详情，关闭大图及举报框。保留底图、城市和筛选。复核成功后按新的本地 `publicRevision` 重建面板，版本未变且未过期时仅续期。

### 4.6 性能预算

| 项 | 预算 | 手段 |
|---|---|---|
| 首屏可交互 | ≤ 2s（4G） | 路由懒加载；maplibre/echarts/naive 独立 chunk；地图先渲染底图再灌点位 |
| 点位接口 | 主站单次 ≤ 8,000 点，API 上限 10,000 | 截断后按缩小的视野补查，全城与视野分别提示 |
| 聚合索引 | 1 万点建索引 < 100ms | supercluster（radius 64，maxZoom 16） |
| 单屏 Marker | ≤ 400 | 按视野 diff 增删 HTML Marker，复用 DOM |
| 帧率 | 平移缩放 ≥ 50fps | moveend 才重绘 Marker；热力为 GPU 图层 |
| 请求去重 | 复用同一公开版本下的相同查询 | Vue Query 明细新鲜期 2 分钟、统计 10 分钟。视野点位闲置 30 秒后可回收，内容撤下优先清理 |

---

## 五、功能详细设计

### 5.1 地图探索 · 照片卡（P0，`ObservationCardLayer`、`ExploreView`、`PhotoCard`）

1. **全城点位**。城市视角下，地图与提示条共享 `/observation/points` 查询。先按城市及筛选取最新 8,000 条以内的点位，返回不足上限时直接以行数为总数，达到上限时再核对总数。仅总数超过返回量才标记 `truncated`。
2. **视野补查**。全城结果截断、当前筛选已返回且视野范围缩小后，等待边界稳定 400 ms，带城市 ID 和 `bbox` 补查。边界四周各留 6% 的聚合余量，仍能覆盖整座城市时跳过。平移后按新范围查询，若补查仍截断则提示当前范围的总量。失败时可重试。
3. **地图展示**。supercluster 生成带类群色环的聚合簇和单条卡片，缩放级别 ≥ 15 时显示物种名。点击簇放大，点击卡片打开详情。侧栏悬停可高亮地图卡片。
4. **探索列表**。按实际视野边界查询 `/observation/list`，不使用点位聚合余量。视野变化后防抖 400 ms，新范围从首页开始，每页 30 条，接近底部时加载下一页。默认按观察日期从新到旧，可按离视野中心的距离重排已加载记录。
5. **有图条件**。默认保留无图历史记录。勾选「仅看有图」同步更新点位、探索列表、物种榜及全年矩阵。该条件不替代城市总览、缺口和物候曲线各自的统计口径。

### 5.2 类群图例筛选（P0，`TaxonLegendFilter`、`stores/filter.ts`）

图例显示 13 个类群，可横向滚动。单击切换多选，空选表示全部。双击或长按 500 ms 只看该类，长按后抑制紧随的单击。总览环图点击扇区同样调用 `soloTaxon`。

类群与月或旬、鉴定级别、有图条件取交集。研究级和待鉴定至少保留一项。清除筛选恢复全类群、全年、两种级别及不限照片。「仅看有图」开关在探索列表。只有同城同一公开版本的全城点位可在切换筛选时短暂沿用旧结果。

### 5.3 双视角 · 全球瓦片（P0，`GlobalTileLayer`）

当 `zoom < min(8, 城市完整显示级别 − 1.5)` 或视野中心离开已选城市 bbox 时进入全球视角，隐藏本地照片卡和热力，暂停本地点位查询。回到城市内后恢复。提示条提供返回已选城市的入口。

- **本站列表**按实际 bbox 跨城市分页，不传 `cityId`，保留类群、时间、鉴定级别和有图条件。侧栏显示经纬度范围。西界大于东界表示跨日界线，服务端合并日界线两侧记录后排序、计数和分页。
- **外部瓦片**可切换 iNaturalist 热力或 GBIF 密度。iNaturalist 接收类群、月份与鉴定级别，旬档扩大到覆盖月份。GBIF 按主题配色。两者均不应用本站的有图筛选。提示条说明实际范围。当前来源累计超过 5 次匹配的非取消错误时隐藏瓦片并提示。

### 5.4 时间滑块 ·「城市苏醒」（P1，`TimeSlider`）

月档（1~12）和旬档（当年 1~36）使用双滑块。播放从当前区间起点开始，按所选粒度每 1.8 秒推进一档并循环，地图照片卡与热力随筛选更新。当前月控制季节字幕与光谱主题强调色。投屏时隐藏内容面板。

城市视角、有效城市和公开版本均就绪时，播放会通过 `pointsOptions` 预取下一档全城点位，与地图共用查询键。已过期的公开版本及全球视角不预取。

### 5.5 城市物种榜（P0，`SpeciesListView`、`SpeciesRankItem`）

- 按记录数或观察者数降序，跨页比例条以第 1 页首名为基准。稀缺榜（`order=rare`）只计研究级，按记录数、观察者数依次升序，隐藏比例条。
- 榜头显示城市、实际鉴定范围、月份或旬档的起止日期、有图条件。每页 30 条。物种名搜索最多 50 个字符，防抖 300 ms。改城市、筛选、排序或关键词时回到第 1 页，恢复链接时保留目标页，越界时回到末页。
- 条目展示名次、代表图与署名、名称、类群及当前排序指标。详情链接保留榜单查询参数，返回时在数据就绪后恢复面板滚动位置。移动端排序和搜索可换行。
- CSV 使用点击时的查询与排序，最多取 5 页、每页 100 条。尚未取得榜单数据、搜索防抖中或城市目录离线时不可导出。

### 5.6 物种详情 · 照片墙（P0，`SpeciesDetailView`、`PhotoWall`、`SpeciesFocusLayer`）

详情展示分类档案、已同步的分类祖先链、本市记录和观察者数、首末次日期、曲线及相似物种。祖先链跳过尚未同步的层级。相似物种来自同来源、同祖先链且本市有记录的其他物种，最多 12 个。代表图保留作者与授权，链接内使用纯文本署名。

物种详情接口提供最新 60 条以内的有图记录及最多 3,000 个分布点。首图用于详情头部，照片墙另按 `/observation/list?cityId=…&taxonId=…&photoOnly=true` 每页 30 条加载，采用两列瀑布流。地图聚焦本市分布点，根据物种来源显示 iNaturalist 分布范围或 GBIF 密度瓦片。曲线样本足够时提示常被记录的时段。

### 5.7 物候曲线与物候矩阵（P0/P1，`EmergenceChart`、`PhenologyMatrix`、`PhenologyView`）

**曲线**按物种和城市独立取数。逐旬明细为上一自然年起的 36 个旬序，逐月历史为 12 个月序。显示来源、样本量和已知的有记录月份范围。历史模式在缺少可信直方图或选择仅研究级时使用本站月统计，明确提示原因。日历中的研究级开关只作用于曲线。

**矩阵**按全年总量选前 30、50 或 100 个物种。请求保留全局类群、鉴定级别和有图条件，移除月份及旬日期窗。表头和虚拟行共用网格和滚动区，名称列固定。点击行更新曲线和 URL 中的 `taxon`。

**PNG**与屏幕共用 `sortedMatrixRows` 的完整行序。默认按总量，点击月份按该月记录数降序，点击峰值按峰值月从早到晚排列。重复点击同一排序恢复默认。导出保留全部入选行，注明鉴定级别、已选类群、有图条件和按行归一化的含义。查询期间、失败、离线或无行时禁用导出。

### 5.8 城市总览（P0，`OverviewView`、`OverviewCards`、`TaxonDonut`）

指标卡展示总记录、研究级数、物种数、观察者数和本月记录数。近 12 个月趋势含当月，空月补零。总览的「仅研究级」开关独立于地图筛选。类群环图可联动地图筛选。

本月新星按累计第 5 条研究级观察的日期判断，展示首次达标日期。另列活跃观察者前 10 名。页尾分别显示本站最近成功增量同步时间和源站最新发布时间，缺失时分别提示。

### 5.9 集邮缺口（P2，`GapsView`）

`GET /api/gaps?cityId=…&iconic=…` 读取 `city_wanted_taxon` 城市快照，最多返回 500 条。仅跟随城市和图例类群，展示代表图、名称、周边记录数及 iNaturalist 外链。无记录时显示引导。原文署名按纯文本呈现，协议未知与明确保留所有权利分开标注。

### 5.10 大图与举报（P0，`PhotoLightbox`、`ReportDialog`）

- 大图渐进加载，展示名称、观察者、时间、鉴定级别、授权署名、保护提示和源站链接。可定位到地图或进入物种详情。列表和照片墙支持用左右键切换，举报框打开或编辑文字时停用。
- 详情返回 `Code=410` 时显示已下架或不存在，重置关联查询。其他失败可重试，加载和错误状态均可关闭。
- 举报原因五选一，选「其他」须填说明。说明最多 500 字、联系方式最多 100 字。每次打开生成新的 `Idempotency-Key`，提交时固定观察 ID 和会话键，旧请求的迟到响应不能关闭新表单。
- 公开版本切换或过期打断填写时，只在当前页面内按观察 ID 暂存草稿，再次打开同一记录可继续。主动取消不保存。成功后本地只记录已举报的观察 ID（`na.reported`，最多 500 条）。

### 5.11 地点搜索与城市切换（P0，`GeoSearchBox`、`CitySelect`、`CityLabelLayer`）

地点搜索输入防抖 300 ms 后请求 `/geo/search`。结果展示名称、层级及上级名称。选择已上线城市触发 `city.setCity(slug)` 并适配城市范围。其他地点有 bbox 时适配范围，否则按中心点定位。城市切换器支持搜索，超过 30 个城市时按国家分组。

地图使用与下拉框相同的 `city.cities` 绘制带圆点的地名。标注跟随界面语言，按地图缩放与碰撞避让自动取舍，并优先显示及高亮当前城市。鼠标点击或触摸直接调用 `city.setCity(slug)`，更新城市范围、观察记录和 URL。再次点选当前城市会重新定位。城市标注随底图和主题样式恢复，后端不可用时显示内置城市。

搜索框使用 `NAutoComplete`，支持键盘选择。空输入时显示本机最近搜索，无匹配时显示提示。初始城市优先级和离线重连见 §4.5。

---

## 六、接口契约

基址 `${VITE_API_BASE_URL}/api`。后端 JSON 为 **PascalCase**（Rampage 框架约定，幂等回放缓存也按 PascalCase 序列化），`api/http.ts` 在解包前**递归转换为 camelCase**，前端类型（`api/types.ts`）一律 camelCase。后端 DTO 位于 `Rampage.NaturalistAtlas.Model/Dto/Public/`，两侧字段一一对应，改一侧必须同步另一侧与本节。

### 6.1 通用约定

- 响应保留 `{ Code, Message, Data }`，`Code=0` 成功。观察详情不可用时可返回业务码 `410`。前端将网络失败、HTTP 失败及业务失败包装为 `ApiError`，根据场景提供重试或关闭。
- 分页：`{ Pager: { PageIndex, PageSize, RecordCount, TotalPage }, DataList }`。
- 数字代码用于数据源（1=iNat、2=GBIF）、类群（1~14）、鉴定级别（1=research、2=needs_id、3=casual）、坐标保护（0~2）、授权（0~8）和举报原因（0~4）。排序、物候模式、数据来源和回退原因使用字符串。
- 日期：`observedOn` 为观察者本地日期 `YYYY-MM-DD`；时刻类（`observedAt`、`newestSourceCreatedAt`）为 ISO 8601 UTC（带 `Z`）。
- 请求头：`Accept-Language`（zh-CN / en-US）、`X-Timezone`（IANA）、POST 带 `Idempotency-Key`。
- 数组参数逗号分隔，非法值静默忽略。

### 6.2 组合筛选参数（`AtlasObservationQuery`）

| 参数 | 类型 | 说明 |
|---|---|---|
| `cityId` | int | 已选城市，全球探索列表省略 |
| `bbox` | `w,s,e,n` | 视野矩形，西界大于东界时跨日界线 |
| `iconic` | `"1,6,9"` | 类群代码 1~14 |
| `monthFrom` / `monthTo` | 1~12 | 月份区间；`from > to` 表示跨年（11~2）；1~12 视为不筛选 |
| `quality` | `"1,2"` | 鉴定级别，缺省 `1,2` |
| `d1` / `d2` | `YYYY-MM-DD` | 观察日期窗（含两端） |
| `taxonId` | string | 限定物种 |
| `photoOnly` | boolean | 默认 `false`。设为 `true` 时只取中图地址非空的观察，适用于点位、列表、榜单、物候矩阵 |

### 6.3 端点

| 方法 | 路径 | 额外参数 | 返回 `Data` | 服务端缓存 |
|---|---|---|---|---|
| GET | `/geo/cities` | — | `CityItem[]` | 10 分钟 |
| GET | `/geo/public-state` | — | `PublicState`，见 §4.5 | HTTP `no-store`，每次读取公开版本，默认城市与时限配置缓存 10 秒 |
| GET | `/geo/search` | `keyword`、`limit`(12, ≤30) | `GeoSearchItem[]` | — |
| GET | `/observation/points` | 筛选 + `limit`（8,000，≤10,000） | `ObservationPointResult` | 无 bbox 时 5 分钟，按视野补查不缓存 |
| GET | `/observation/list` | 筛选 + `pageIndex`、`pageSize`（默认 24，主站传 30，≤60） | `PageData<ObservationCard>` | — |
| GET | `/observation/{id}` | — | `ObservationDetail`，下线或不存在时 `Code=410` | — |
| GET | `/species/rank` | 筛选 + `order`(record/observer/rare)、`keyword`、`pageIndex`、`pageSize`(30, ≤100) | `PageData<SpeciesRankItem>` | 5 分钟 |
| GET | `/species/{id}` | `cityId` | `SpeciesDetail` | 5 分钟 |
| GET | `/species/{id}/emergence` | `cityId`、`mode`(detail/history)、`researchOnly` | `EmergenceResult` 带 `dataSource`（inatHistogram/local），可空的 `coverageFrom`、`coverageTo`（YYYY-MM）及 `fallbackReason`（researchOnly/noHistory） | 10 分钟 |
| GET | `/species/{id}/similar` | `cityId` | `SpeciesRankItem[]` | 10 分钟 |
| GET | `/taxon/{id}/ancestors` | — | `TaxonAncestor[]` | 10 分钟 |
| GET | `/gaps` | `cityId`、`iconic` | `WantedTaxonItem[]` 含可空的 `photoAttribution` 原文和 `photoLicense`，0 为保留所有权利，null 为未知 | 10 分钟 |
| GET | `/phenology/matrix` | 筛选 + `top`（30，5~100）。服务端忽略月份，主站同时移除日期窗 | `PhenologyMatrix` | 10 分钟 |
| GET | `/stats/overview` | `cityId`、`researchOnly` | `CityOverview` | 10 分钟 |
| POST | `/report` | JSON `ReportInput` + `Idempotency-Key` | 举报 id（string） | — |

### 6.4 数据结构

```ts
PublicState     { version: string, hiddenObservationCacheTtlSeconds: number, defaultCityId: number }
CityItem        { id, name, nameEn, slug, countryId, countryName, provinceName, bbox: [swLng, swLat, neLng, neLat], center: [lng, lat] }
GeoSearchItem   { level: 'country'|'province'|'city', id, name, nameEn, parentName, center, bbox|null, slug|null }
ObservationPoint{ id, lng, lat, iconicTaxon, qualityGrade, taxonId, name, photoSquareUrl, license, observedOn }
ObservationPointResult { points, total, truncated }
ObservationCard { id, source, taxonId, scientificName, commonNameCn, commonNameEn, iconicTaxon, qualityGrade,
                  observedOn, observedAt, lng, lat, geoprivacy, photoSquareUrl, photoMediumUrl, license,
                  userLogin, datasetTitle, threatened }
ObservationDetail extends ObservationCard { sourceObservationId, photoLargeUrl, positionalAccuracy,
                  identificationsCount, recordBasis, cityName, sourceUrl }
ReportInput     { observationId, reason: 0..4, content?, contact? }
SpeciesRankItem { taxonId, scientificName, commonNameCn, commonNameEn, iconicTaxon, threatened,
                  recordCount, observerCount, photoSquareUrl, photoMediumUrl, photoLicense?, photoUserLogin?, lastObservedOn, reachedOn? }
TaxonInfo       { taxonId, source, sourceTaxonId, rank, scientificName, commonNameCn, commonNameEn, iconicTaxon, threatened, ancestry }
TaxonAncestor   { taxonId, rank: 0..11, scientificName, commonNameCn, commonNameEn }
WantedTaxonItem { sourceTaxonId, rank, scientificName, commonNameCn, commonNameEn, iconicTaxon,
                  nearbyCount, photoSquareUrl, photoMediumUrl, photoAttribution?: string|null, photoLicense?: number|null }
SpeciesDetail   { taxon, recordCount, observerCount, firstObservedOn, lastObservedOn, photos: ObservationCard[], points: ObservationPoint[] }
EmergenceResult { mode: 'detail'|'history', unit: 'tenDay'|'month', dataSource: 'inatHistogram'|'local',
                  coverageFrom?: string|null, coverageTo?: string|null, fallbackReason?: 'researchOnly'|'noHistory'|null,
                  sampleSize, series: [{ index, recordCount, researchCount }] }
PhenologyMatrix { rows: [{ taxonId, scientificName, commonNameCn, iconicTaxon, total, counts: number[12] }] }
CityOverview    { cityId, cityName, totalObservation, researchCount, speciesCount, observerCount, monthObservation,
                  monthly12?: [{ month: 'YYYY-MM', count }], iconicDistribution: [{ iconicTaxon, count }],
                  risingStars: SpeciesRankItem[], topObservers: [{ userLogin, count }], newestSourceCreatedAt, lastSuccessfulSyncAt }
```

### 6.5 后端实现要点（`Rampage.NaturalistAtlas.WebApi`）

- 分层：`InternalApi/*ApiController` → BLL `IAtlas*Service`（`AtlasGeoService`、`AtlasObservationService`、`AtlasSpeciesService`、`AtlasStatsService`）→ DAL（`ObservationDao.Public.cs`、`CityDao`、`TaxonDao`、`EmergenceStatDao`、`EmergenceHistoryDao`）。
- `AtlasFilterSql` 要求 `status = 0 AND geoprivacy <> 2`。`photoOnly=true` 追加 `photo_medium_url <> ''`。跨年月份和跨日界线经度分别使用两段范围的并集。
- 数据库在观察状态、坐标隐私或已模糊位置发生相关变更的事务中更新 `atlas_visibility.generation`。点位、物种榜与详情、相似物种、物候和总览的服务端缓存键带公开版本，旧版本不会被其他 API 实例继续命中。
- 城市 center = bbox 中点；源站链接：iNat `https://www.inaturalist.org/observations/{id}`、GBIF `https://www.gbif.org/occurrence/{id}`。
- 逐旬明细先查 `emergence_stat`，无结果则聚合上一年 1 月起的本站记录。历史逐月优先使用核对过来源的 iNaturalist 直方图。缺少可用历史时返回 `local` 和 `noHistory`，选择仅研究级时返回 `local` 和 `researchOnly`。`coverageFrom` 与 `coverageTo` 表示有记录的首末月份，未知时可空。
- 本月新星：研究级累计在本月 1 日前 < 5 且当前 ≥ 5（口径固定研究级，不受开关影响）。
- 举报：校验原因、长度、观察存在且正常；`SnowflakeTool.NextIdString()` 主键；空说明/联系方式存空串。

---

## 七、响应式与无障碍

### 7.1 断点

| 断点 | 宽度 | 布局 |
|---|---|---|
| phone | < 640px | 底部抽屉含五个导航入口，图例使用短标，工具组换行 |
| tablet | 640~1023px | 底部抽屉含同一组导航，图例显示名称 |
| desktop | ≥ 1024px | 左侧 420px 侧栏（可收起）；MapHud 四角完整 |

`useResponsive()` 提供 `isDesktop` / `isPhone`，布局组件据此切换 SidePanel / MobileSheet。

### 7.2 移动端底部抽屉（`MobileSheet`）

抽屉有 `peek`（18dvh）、`half`（50dvh）和 `full`（88dvh）三档。容器固定为最高档高度，使用 `translateY` 移动。顶部五个标签支持横向滚动，触控目标至少 44px，轻触标签从 `peek` 展开至 `half`。搜索框位于标签栏下方。

拖动把手或内容滚到顶部继续下拉时，依据最近 100 ms 位移估算速度。松手时速度绝对值超过 0.5 px/ms 则按方向切换一档，否则就近吸附。大图打开时收到 `peek`，关闭后恢复之前的档位。

### 7.3 无障碍

- 对比度：三套主题正文 ≥ 4.5:1、次级文字 ≥ 3:1（令牌已按此取色，新增色须复核）。
- 交互式类群图例使用 `button`、本地化 `aria-label` 和 `aria-pressed`。列表、详情和卡片中的分类标识使用静态元素，避免链接内再嵌按钮。英文短标使用名称前两个字母，未知类群显示 `?`。
- 键盘：Tab 顺序 TopBar → HUD → 面板；地图可用方向键平移、+/- 缩放（MapLibre 内置）；大图 Esc 关闭。
- `prefers-reduced-motion`：关闭呼吸光晕、相机飞行改瞬移、卡片入场动效跳过。
- 物种照片以物种名作为替代文本，作者和协议由独立署名展示。装饰性头图可使用空替代文本。

---

## 八、国际化

- `vue-i18n` composition 模式；`zh-CN.ts` 为权威源，`en-US.ts` 类型为 `typeof zhCN`（缺 key 编译失败）。
- 语言切换：TopBar 语言按钮 → `setLocale()` 同步 `<html lang>` 与请求头 `Accept-Language`（`setRequestLocale`），持久化 `na.locale`；naive-ui 语言包由 `App.vue` 随 `locale` 计算切换。
- 物种名显示规则（`utils/format.ts speciesName`）：中文界面 中文名 > 英文名 > 学名；英文界面 英文名 > 学名；学名始终斜体副标题。
- 日期时间：`observedOn` 原样按本地化格式显示（不做时区换算）；`observedAt` 等 UTC 时刻按访客时区格式化；相对时间用 `Intl.RelativeTimeFormat`。
- 数字：`Intl.NumberFormat` 千分位。

---

## 九、测试策略

| 层 | 工具 | 覆盖 |
|---|---|---|
| 单元 | Vitest | 城市选择与重连、URL 恢复、公开版本和到期、视野边界、跨年与跨日界线、筛选查询 |
| 组件 | Vitest + @vue/test-utils | 大图与举报会话、榜单与署名、物候排序与导出、历史回退说明 |
| 浏览器 | [无头 Chrome 回归脚本](../../scripts/test-atlas-web.mjs) | 模拟 API 下验证二次视野补查、照片筛选、自动撤下、榜单历史、英文手机导航、矩阵对齐和 PNG 绘制顺序 |
| 数据库 | [隔离 PostgreSQL 测试](../../scripts/test-atlas-db.ps1) | 公开可见性与数据库读写。执行条件见[升级与验证](../DeploymentDocuments/Atlas-Upgrade-And-Verification.md) |

手工检查三套主题、不同底图与视图模式下的图层恢复，断网超期后的撤下及重连，中英文切换和窄屏滚动。浏览器回归使用独立临时配置、模拟接口、本机 5197 端口和 Chrome（路径可用 `CHROME_PATH` 指定）。它检查 PNG 绘制内容并阻止实际下载。

---

## 十、任务拆分与排期

| # | 任务 | 章节 | 优先级 | 估时 | 状态 |
|---|---|---|---|---|---|
| 1 | 框架、主题、布局、路由、store、i18n | §1~§4 | P0 | — | ✅ 已完成 |
| 2 | 地图内核、视图模式、底图、图层栈 | §2、§4 | P0 | — | ✅ 已完成 |
| 3 | 公开站 WebApi 全部端点 | §6 | P0 | — | ✅ 已完成 |
| 4 | 探索列表无限滚动 + 截断提示 + 距离排序 | §5.1 | P0 | 1.5d | ✅ 已完成 |
| 5 | 全球视角渐变衔接与降级 | §5.3 | P0 | 1d | ✅ 已完成 |
| 6 | 物种详情瀑布流照片墙 + 最佳观察时间 | §5.6 | P0 | 2d | ✅ 已完成 |
| 7 | 大图键盘切换 / LQIP / 已举报标记 | §5.10 | P0 | 1d | ✅ 已完成 |
| 8 | 地点搜索键盘操作与最近搜索 | §5.11 | P0 | 0.5d | ✅ 已完成 |
| 9 | 移动抽屉惯性拖拽 | §7.2 | P0 | 1d | ✅ 已完成 |
| 10 | 时间滑块逐旬档位 + 季节剧本 + 投屏 | §5.4 | P1 | 2d | ✅ 已完成 |
| 11 | 物候矩阵排序 / TopN / 虚拟滚动 | §5.7 | P1 | 1.5d | ✅ 已完成 |
| 12 | 总览趋势迷你图 + 新星横滑（含后端字段） | §5.8 | P1 | 1.5d | ✅ 已完成 |
| 13 | 稀缺物种榜 + 导出（含后端分支） | §5.5 | P1 | 1d | ✅ 已完成 |
| 14 | 分类阶元面包屑（含后端接口） | §5.6 | P1 | 1d | ✅ 已完成 |
| 15 | Vitest 单元与组件测试、无头 Chrome 交互回归 | §9 | P1 | 2d | ✅ 已完成 |
| 16 | 集邮缺口（含采集缓存表与接口） | §5.9 | P2 | 3d | ✅ 已完成 |
| 17 | 矩阵导出 PNG、相似物种推荐 | §5.6/§5.7 | P2 | 2d | ✅ 已完成 |
| 18 | 公开版本复核、目录重连、视野补查、照片筛选、榜单链接与来源标注 | §4.5、§5、§6 | P0 | — | ✅ 已完成 |

---

## 十一、上线前检查清单

1. 天地图 key 配置并在署名补当年审图号；中国大陆访客默认天地图底图。
2. `VITE_API_BASE_URL` 指向生产域名，后端 CORS 白名单加入生产前端域名。
3. 核对地图微标、详情和代表图署名，区分授权未知与保留所有权利。检查私密记录不可见、受保护坐标提示，以及后台处置后活动页面和恢复可见页面的撤下行为。
4. 三主题对比度复核；`prefers-reduced-motion` 验证。
5. 首屏性能（Lighthouse 移动端 Performance ≥ 80）、点位接口 P95 ≤ 500ms。
6. 源站瓦片失败降级验证（断网 iNat / GBIF 域名）。
