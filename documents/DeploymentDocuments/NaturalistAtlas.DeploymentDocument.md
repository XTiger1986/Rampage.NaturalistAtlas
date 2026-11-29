# 自然地图志 · 部署说明

> 服务器：106.14.250.93（Ubuntu 22.04，与 Rampage.Me 同机共存，互不影响）
> 域名：主站 **nature.1986z.com** · 管理后台 **natureadmin.1986z.com**

---

## 1. 服务器布局

| 项目 | 位置 / 名称 | 说明 |
| --- | --- | --- |
| 应用目录 | `/opt/naturalist/webapi` · `admin` · `collector` · `web` | 自包含 .NET 8（linux-x64）发布产物；`web` 为 Vite `dist/` 静态文件 |
| 日志 | `/opt/naturalist/logs/<app>/` | 应用目录内 `__Logs` 为指向此处的符号链接，发版不丢日志 |
| 备份 | `/opt/naturalist/backup/<tag>/` | 每次发布把旧版本整体移入，自动保留最近 3 次 |
| 暂存 / 上传 | `/opt/naturalist/incoming/` · `staging/` | 上传包与解压目录 |
| 运行账户 | `www-data`，`HOME=/opt/naturalist/home` | DataProtection 密钥落在此处 |
| systemd | `naturalist-webapi`（127.0.0.1:5214）· `naturalist-admin`（127.0.0.1:5213）· `naturalist-collector` | 开机自启，崩溃自动重启 |
| nginx | `/etc/nginx/sites-enabled/naturalist.conf` | 与 `me.conf` 完全独立 |
| 证书 | `/etc/letsencrypt/live/nature.1986z.com/` | Let's Encrypt，`nature` + `natureadmin` 双域名，独立于 `1986z.com` 那张；`certbot.timer` 自动续期 |
| PostgreSQL | 角色 `naturalist_app`；库 `naturalist` · `naturalist_management` | 与 `me` / `me_app` 隔离 |
| Redis | 与 Me 共用实例，`PrefixKey=NaturalistAtlas` 隔离键空间 | |
| 文件日志 | `/opt/naturalist/logs/<app>/naturalist-<app>.log` | `FileAppender`（WARN 及以上），`logrotate` 按天轮转保留 14 天 |

请求链路：

```
nature.1986z.com       ── nginx ──┬─ /            → /opt/naturalist/web（静态，SPA 回退 index.html）
                                   └─ /api/        → 127.0.0.1:5214（WebApi）
natureadmin.1986z.com  ── nginx ───── /            → 127.0.0.1:5213（ManagementSite）
```

> 前端 `VITE_API_BASE_URL` 留空即同源请求 `/api/...`，无需额外接口域名、无跨域。
> 如需改成独立接口域名：前端填 `https://<域名>`，nginx 新增对应 server 反代 5214，并把域名加入 WebApi `config/app.json` 的 `Cors.AllowedOrigins`。

---

## 2. 本地前置

- .NET SDK、Node.js、OpenSSH（`ssh` / `scp` / `tar`，Windows 10+ 自带）
- `artifacts/deploy/server-secrets.json`：首次在本机执行 `scripts/new-server-secrets.ps1` 生成（已 gitignore，**不要提交、不要丢失**；服务器上的生产配置全部由它派生）
- 服务器私钥：`D:\Library\_MySiteKey.pem`

密钥文件字段：`pg_app_user` / `pg_app_password` / `redis_password` / `aes_key` / `webapi_jwt` / `webapi_jwt_api` / `admin_jwt` / `admin_login_password`（master 后台初始口令）。

> 后台地址 https://natureadmin.1986z.com，账号 `master`，初始口令即 `admin_login_password`（建库时通过 `999000.ADMIN-reset.sql` 覆盖了仓库种子里的默认口令）。首次登录后请在后台修改口令。

---

## 3. 首次部署（新服务器）

```powershell
.\scripts\new-server-secrets.ps1     # 生成密钥（已存在则跳过）
.\scripts\deploy.ps1 -Cert           # 构建 → 暂存 → 上传 → 供给（目录/单元/数据库/nginx）→ 发布 → 签发证书
```

`-Cert` 只需一次（证书由 certbot.timer 自动续期）。前提：两个域名的 A 记录已指向服务器，80/443 已放行。

---

## 4. 日常发布

```powershell
.\scripts\deploy.ps1                        # 全量：构建并发布四个组件
.\scripts\deploy.ps1 -Components web        # 只发前端
.\scripts\deploy.ps1 -Components webapi collector
.\scripts\deploy.ps1 -SkipBuild             # 用上次的 publish/dist 产物重新发布
.\scripts\deploy.ps1 -StageOnly             # 只构建打包到 artifacts/deploy，不上传
.\scripts\deploy.ps1 -CertOnly             # 只签发/刷新证书并同步 HTTPS 配置（不构建不发布）
```

发布过程（`scripts/deploy/release.sh`）：

1. 停对应服务 → 旧目录整体移入 `backup/<tag>/` → 新目录换入 → 起服务并等待健康检查；
2. `config/app.Production.json`：**服务器上已有的优先保留**（可能被手工调过），与本次暂存版本不同的键只打印提醒、不覆盖；首次发布才使用本地生成的版本；
3. 只有 `web` 变更或 nginx 站点配置变化时才 `reload nginx`（graceful，不影响 1986z.com 的连接）。

回滚：`mv` 回 `backup/<tag>/<app>` 后 `systemctl restart naturalist-<app>`；前端同理（回滚后 `systemctl reload nginx`）。

---

## 5. 服务器端脚本（随每次发布放在 `/opt/naturalist/incoming/<tag>/server/`）

| 脚本 | 作用 |
| --- | --- |
| `provision.sh <staging> all` | 目录布局 → systemd 单元 → 数据库角色/库/建表 → nginx 站点配置；全部可重复执行 |
| `provision.sh <staging> cert` | webroot 方式签发/刷新证书并切换到 HTTPS 配置 |
| `provision.sh <staging> nginx` | 只同步 nginx 配置（内容未变则跳过；`nginx -t` 失败自动回滚） |
| `release.sh <staging> <tag> [组件...]` | 安装一次发布 |

> nginx 配置安装前会备份旧文件，`nginx -t` 不通过立即回滚，保证 `me.conf` 所在的 nginx 始终以有效配置运行。

---

## 6. 数据库变更流程

- 建表脚本是 **`DROP TABLE` + `CREATE`** 的全量脚本，`provision.sh` **只在空库上执行一次**；
- 执行完写入 `rampage_deploy_version`（与 `Rampage.DatabaseDeployer` 的版本表一致，`DbVersion` = 最大脚本版本号），之后用 `Rampage.DatabaseDeployer` 做增量时不会重跑全量脚本；
- 日常新增脚本：在 `documents/DatabaseTablesDesign/` 按命名规则新增（版本号递增），用 `Rampage.DatabaseDeployer`（`SqlScripts/Rampage.NaturalistAtlas*` 的 `deploy.json` 指向服务器库）或手工执行增量脚本。
- 注意：设计文档标注 PostgreSQL 18+，但现有脚本只用到了 PG 14 已支持的语法，服务器 PostgreSQL 14.24 可直接运行；若以后用到 PG15+ 特性需先升级服务器。

---

## 7. 运维速查

```bash
# 服务 / 日志
systemctl status naturalist-webapi naturalist-admin naturalist-collector
journalctl -u naturalist-webapi -f                      # 控制台输出（ASP.NET 请求日志、启动信息）
tail -f /opt/naturalist/logs/*/naturalist-*.log         # log4net 业务日志（WARN 及以上）
tail -f /var/log/nginx/access.log /var/log/nginx/error.log

# 健康检查（本机回环）
curl http://127.0.0.1:5214/healthz ; curl http://127.0.0.1:5213/health

# 证书
certbot certificates ; certbot renew --dry-run

# 数据库（口令见 config/app.Production.json）
psql "host=127.0.0.1 dbname=naturalist user=naturalist_app"
```

---

## 8. 为什么和本地默认配置不一样（线上特有调整）

| 调整 | 原因 |
| --- | --- |
| 三个进程 **Workstation GC**（`DOTNET_gcServer=0`，发布时 `ServerGarbageCollection=false`），每个约 100–160MB | 服务器只有 1.7G 内存且已跑着 Rampage.Me 的三个进程（Server GC，每个 150–250MB+）。如果以后单独部署到大内存机器可去掉 |
| `log4net.Production.config` 用 **FileAppender + MinimalLock**，WARN 级别 | `RollingFileAppender` 滚动时要创建命名 Mutex，在这台服务器上因共享内存不可用而初始化失败、文件日志整体失效（Rampage.Me 线上同样改法）。开发环境（Windows）不受影响 |
| 自包含运行时钉 **8.0.34**（`-RuntimeVersion`） | 与服务器上 Me 已在跑的版本一致；SDK 默认会选更旧的 8.0.22 |
| 管理后台生产开启登录验证码、`AllowedHosts=natureadmin.1986z.com` | 与 Me 线上一致 |
| `ManagementSite.csproj` 额外引用 `SkiaSharp 4.153.1` + `SkiaSharp.NativeAssets.Linux` | 验证码走 Rampage.Drawing → SkiaSharp 2.88.8，该基础包不含 Linux 原生库，否则 linux-x64 发布产物缺 `libSkiaSharp.so`、线上验证码抛 `SKImageInfo` 异常（与 `Rampage.Me.ManagementSite` 做法一致；必须用带 fontconfig 的版本） |
| SQL 建表脚本暂存时统一去 BOM、LF | 管理库脚本带 UTF-8 BOM，psql 会报语法错误 |
