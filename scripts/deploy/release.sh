#!/bin/bash
# NaturalistAtlas 发布安装：把解压到暂存区的产物换入 /opt/naturalist 并重启对应服务（可重复执行）
# Install a release: swap staged artifacts into /opt/naturalist and restart the affected services
#
# 用法 / usage: release.sh <staging-dir> <tag> [webapi|admin|collector|web ...]   （缺省为全部）
#
# 约定：
#   - 服务器上已有的 config/app.Production.json 优先保留（可能被手工调整过），首次发布用暂存目录里生成的；
#     与本次暂存版本不一致时只打印差异的键路径提醒，不自动覆盖
#   - 旧版本整体移入 backup/<tag>/（保留最近 3 次），日志经 __Logs 符号链接落在 logs/<app>/，发版不丢
#   - 只重启本次发布了的组件；只有 web 变更或 nginx 站点配置变化时才 reload（graceful，不影响 me.conf）
set -euo pipefail

STG="${1:?usage: release.sh <staging-dir> <tag> [components...]}"
TAG="${2:?usage: release.sh <staging-dir> <tag> [components...]}"
shift 2
ROOT=/opt/naturalist
SERVER_DIR="$STG/server"
TO_RESTART=""
WEB_CHANGED=0

log() { echo "[release] $*"; }

# selected <name> [components...]：未指定组件清单时视为全选 / everything is selected when no list is given
selected() {
    local want="$1" c
    if [ $# -eq 1 ]; then return 0; fi
    for c in "${@:2}"; do
        if [ "$c" = "$want" ]; then return 0; fi
    done
    return 1
}

# ------------------------------------------------------------------ .NET 应用
install_app() {
    local app="$1" src="$STG/$1" dst="$ROOT/$1" exe keep_cfg="" staged_cfg="$STG/config/$1/app.Production.json" bak changed
    case "$app" in
        webapi)    exe="Rampage.NaturalistAtlas.WebApi" ;;
        admin)     exe="Rampage.NaturalistAtlas.ManagementSite" ;;
        collector) exe="Rampage.NaturalistAtlas.Collector" ;;
    esac
    if [ ! -d "$src" ]; then log "$app: 本次发布不包含，跳过"; return 0; fi

    # 服务器上已有的生产配置优先保留；但它若还是仓库模板（Username=rampage 占位符）则不算数，下面用生成的覆盖
    if [ -f "$dst/config/app.Production.json" ] && ! grep -q 'Username=rampage;' "$dst/config/app.Production.json"; then
        keep_cfg="$(mktemp)"
        cp "$dst/config/app.Production.json" "$keep_cfg"
    fi

    systemctl stop "naturalist-$app" 2>/dev/null || true
    if [ -d "$dst" ]; then
        bak="$ROOT/backup/$TAG/$app"
        mkdir -p "$ROOT/backup/$TAG"
        # Move the previous directory exactly once, retaining its logs symlink for rollback.
        [ ! -e "$bak" ] || { log "$app: 备份位置已存在，拒绝覆盖"; exit 1; }
        mv -T "$dst" "$bak"
    fi
    mv "$src" "$dst"

    # 文件权限：目录 755 / 文件 644 / 宿主可执行 755（tar 从 Windows 上传时权限位不可靠）
    find "$dst" -type d -exec chmod 755 {} +
    find "$dst" -type f -exec chmod 644 {} +
    chmod 755 "$dst/$exe"

    # 生产配置来源：服务器上已有的优先（可能被手工调整过）；首发时用暂存目录里由 deploy.ps1 生成的版本
    # （publish 产物里的 config/app.Production.json 只是仓库模板，含占位符，绝不能直接上线）
    if [ -n "$keep_cfg" ]; then
        # 提醒：服务器配置 vs 本次生成的配置（= 仓库模板 + 密钥），不同的键说明仓库 app.Production.json 有改动需要手工合并
        if [ -f "$staged_cfg" ]; then
            changed="$(python3 - "$keep_cfg" "$staged_cfg" <<'PY'
import json, sys
def flat(o, p=''):
    if isinstance(o, dict):
        for k, v in o.items():
            yield from flat(v, f'{p}.{k}' if p else k)
    elif isinstance(o, list):
        for i, v in enumerate(o):
            yield from flat(v, f'{p}[{i}]')
    else:
        yield p, o
a = dict(flat(json.load(open(sys.argv[1], encoding='utf-8'))))
b = dict(flat(json.load(open(sys.argv[2], encoding='utf-8'))))
print(' '.join(sorted(k for k in a.keys() | b.keys() if a.get(k) != b.get(k))))
PY
)"
            if [ -n "$changed" ]; then
                log "$app: 服务器上的 app.Production.json 与本次生成的版本有以下键不同，已保留服务器版本（如需同步请手工合并）：$changed"
            fi
        fi
        cp "$keep_cfg" "$dst/config/app.Production.json"
        rm -f "$keep_cfg"
    elif [ -f "$staged_cfg" ]; then
        cp "$staged_cfg" "$dst/config/app.Production.json"
        log "$app: 已写入生成的生产配置（服务器上无有效旧配置）"
    else
        log "$app: 警告——没有可用的生产配置（服务器无旧配置、暂存区也无生成版本），当前为仓库模板！"
        exit 1
    fi
    chmod 640 "$dst/config/app.Production.json"
    ln -sfn "$ROOT/logs/$app" "$dst/__Logs"
    chown -R www-data:www-data "$dst"
    TO_RESTART="$TO_RESTART $app"
    log "$app: 已安装到 $dst"
}

wait_http() {  # $1=service $2=url：等待 200/301/302，最多 40s，超时打印日志
    local i code
    for i in $(seq 1 40); do
        code="$(curl -s -o /dev/null -m 3 -w '%{http_code}' "$2" || true)"
        case "$code" in
            200|301|302) log "$1: 已就绪（$code $2）"; return 0 ;;
        esac
        sleep 1
    done
    log "$1: 40s 内未就绪，最近日志："
    journalctl -u "$1" -n 60 --no-pager
    return 1
}

# restart_needed <app>：本次发布是否包含该组件 / whether the component was (re)installed in this run
restart_needed() {
    local a
    for a in $TO_RESTART; do
        if [ "$a" = "$1" ]; then return 0; fi
    done
    return 1
}

start_apps() {
    local app svc
    # 未运行的服务（首次 / 重启后）一并拉起；本次发布了的组件重启
    for app in webapi admin collector; do
        svc="naturalist-$app"
        systemctl cat "$svc" >/dev/null 2>&1 || { log "$svc: 单元不存在，跳过"; continue; }
        [ -d "$ROOT/$app" ] || { log "$svc: 目录不存在，跳过"; continue; }
        systemctl enable "$svc" >/dev/null 2>&1 || true
        if [ "$app" = collector ] && restart_needed collector; then
            wait_http naturalist-webapi "http://127.0.0.1:5214/healthz"
            wait_http naturalist-admin "http://127.0.0.1:5213/health"
        fi
        if restart_needed "$app" || ! systemctl is-active --quiet "$svc"; then
            systemctl restart "$svc"
        fi
    done
    # 任何服务没起来都算发布失败：打印日志退出（unit 不存在 / 目录不存在的组件已在上面跳过，不在此列）
    for app in webapi admin collector; do
        svc="naturalist-$app"
        systemctl cat "$svc" >/dev/null 2>&1 && [ -d "$ROOT/$app" ] || continue
        if ! systemctl is-active --quiet "$svc"; then
            log "$svc: 未运行，最近日志："
            journalctl -u "$svc" -n 80 --no-pager
            exit 1
        fi
    done
    wait_http naturalist-webapi "http://127.0.0.1:5214/healthz"
    wait_http naturalist-admin "http://127.0.0.1:5213/health"
    # 采集器无 HTTP 端口：确认 3s 后仍在运行（没有崩溃重启）
    sleep 3
    systemctl is-active --quiet naturalist-collector || { journalctl -u naturalist-collector -n 60 --no-pager; exit 1; }
    log "naturalist-collector: 运行中"
}

# ------------------------------------------------------------------ 前端静态
install_web() {
    local src="$STG/web" dst="$ROOT/web"
    if [ ! -d "$src" ]; then log "web: 本次发布不包含，跳过"; return 0; fi
    if [ -d "$dst" ]; then
        mkdir -p "$ROOT/backup/$TAG"
        mv "$dst" "$ROOT/backup/$TAG/web"
    fi
    mv "$src" "$dst"
    chown -R root:root "$dst"
    find "$dst" -type d -exec chmod 755 {} +
    find "$dst" -type f -exec chmod 644 {} +
    log "web: 已安装到 $dst"
    WEB_CHANGED=1
}

# ------------------------------------------------------------------ 清理（备份与上传包各保留最近 3 次；不删正在使用的本次暂存目录）
prune_backups() {
    local old cur
    cur="$(readlink -f "$STG")"
    while IFS= read -r old; do
        rm -rf "$old"
        log "清理旧备份 $(basename "$old")"
    done < <(ls -1dt "$ROOT"/backup/*/ 2>/dev/null | tail -n +4)
    while IFS= read -r old; do
        if [ "$(readlink -f "$old")" != "$cur" ]; then
            rm -rf "$old"
            log "清理旧上传目录 $(basename "$old")"
        fi
    done < <(ls -1dt "$ROOT"/incoming/*/ 2>/dev/null | tail -n +4)
    while IFS= read -r old; do
        if [ "$(readlink -f "$old")" != "$(readlink -f "$STG/../staging-$TAG.tar.gz" 2>/dev/null)" ]; then
            rm -f "$old"
            log "清理旧上传包 $(basename "$old")"
        fi
    done < <(ls -1t "$ROOT"/incoming/*.tar.gz 2>/dev/null | tail -n +4)
}

[[ "$TAG" =~ ^[a-zA-Z0-9_-]+$ ]] || { log "发布标记无效"; exit 1; }
[ ! -e "$ROOT/backup/$TAG" ] || { log "发布标记已使用，请选择新标记"; exit 1; }
log "发布 $TAG → $ROOT（组件：${*:-全部}）"
if selected webapi "$@"; then install_app webapi; fi
if selected admin "$@"; then install_app admin; fi
if selected collector "$@"; then install_app collector; fi
if selected web "$@"; then install_web; fi

start_apps

# nginx：web 变更则 reload 刷新；站点配置有变化交给 provision.sh（内容相同则内部跳过，nginx -t 失败自动回滚）
if [ "$WEB_CHANGED" = 1 ]; then systemctl reload nginx; log "nginx: reload（静态文件已更新）"; fi
if [ "${NATURALIST_KEEP_NGINX:-0}" != 1 ]; then
    bash "$SERVER_DIR/provision.sh" "$STG" nginx
fi

if [ "${NATURALIST_KEEP_BACKUPS:-0}" != 1 ]; then prune_backups; fi
log "完成 $TAG"
