#!/bin/bash
# NaturalistAtlas 服务器供给（一次性，可重复执行）/ one-time server provisioning (idempotent, re-runnable)
#
# 用法 / usage: provision.sh <staging-dir> [dirs|units|postgres|nginx|cert|all]
#   <staging-dir>  解压后的暂存目录（含 config/、sql/、server/）
#   all = dirs + units + postgres + nginx（cert 需显式指定：证书签发要等 DNS 生效）
#
# 与 Rampage.Me（/opt/me、me-*.service、me.conf）完全隔离：只创建 naturalist* 命名的对象，
# 不触碰 me.conf、1986z.com 证书与 me_* 服务。nginx 只做 nginx -t 通过后的 graceful reload。
set -euo pipefail

STG="${1:?usage: provision.sh <staging-dir> [dirs|units|postgres|nginx|cert|all]}"
PHASE="${2:-all}"

ROOT=/opt/naturalist
DOMAIN_MAIN=nature.1986z.com
DOMAIN_ADMIN=natureadmin.1986z.com
CERT_NAME=nature.1986z.com
CERT_LIVE="/etc/letsencrypt/live/${CERT_NAME}/fullchain.pem"
SERVER_DIR="$STG/server"
NGINX_AVAILABLE=/etc/nginx/sites-available/naturalist.conf
NGINX_ENABLED=/etc/nginx/sites-enabled/naturalist.conf
PG_ROLE=naturalist_app

log() { echo "[provision] $*"; }

# ---------------------------------------------------------------- dirs
phase_dirs() {
    log "目录布局 $ROOT"
    mkdir -p "$ROOT"/incoming "$ROOT"/staging "$ROOT"/backup "$ROOT"/home \
             "$ROOT"/logs/webapi "$ROOT"/logs/admin "$ROOT"/logs/collector
    chown www-data:www-data "$ROOT/home" "$ROOT/logs" "$ROOT"/logs/webapi "$ROOT"/logs/admin "$ROOT"/logs/collector
    # 生产 log4net 为 FileAppender（不自动轮转）：按天轮转，保留 14 天；MinimalLock 每次写都重新打开文件，copytruncate 安全
    cat > /etc/logrotate.d/naturalist <<'EOF'
/opt/naturalist/logs/*/*.log {
    daily
    rotate 14
    compress
    missingok
    notifempty
    copytruncate
    su www-data www-data
}
EOF
}

# ---------------------------------------------------------------- systemd units
phase_units() {
    log "systemd 单元"
    install -m 644 "$SERVER_DIR"/naturalist-webapi.service "$SERVER_DIR"/naturalist-admin.service \
                     "$SERVER_DIR"/naturalist-collector.service /etc/systemd/system/
    systemctl daemon-reload
    systemctl enable naturalist-webapi naturalist-admin naturalist-collector >/dev/null 2>&1 || true
}

# ---------------------------------------------------------------- postgres
# 从暂存的 WebApi 生产配置读取数据库密码（不经过命令行参数）
pg_password() {
    python3 - "$STG/config/webapi/app.Production.json" <<'PY'
import json, sys
cfg = json.load(open(sys.argv[1], encoding='utf-8'))
cs = cfg['DatabaseFactory']['Clients'][0]['ConnectionString']
for kv in cs.split(';'):
    k, _, v = kv.partition('=')
    if k.strip().lower() == 'password':
        print(v)
PY
}

psql_app() {  # 以业务角色经 TCP 连接（scram-sha-256），与线上应用同权限执行脚本
    PGPASSWORD="$PG_PW" psql "host=127.0.0.1 port=5432 dbname=$1 user=$PG_ROLE" -X -q -v ON_ERROR_STOP=1 "${@:2}"
}

# 建表脚本为 DROP TABLE + CREATE 的全量脚本：只在空库上执行一次，
# 完成后写入 rampage_deploy_version（与 Rampage.DatabaseDeployer 的版本表一致），避免工具再次执行全量脚本。
run_sql_scripts() {
    local db="$1" dir="$2"
    local ver n f v max=0
    ver="$(psql_app "$db" -Atc "SELECT to_regclass('public.rampage_deploy_version')")"
    if [ "$ver" = "rampage_deploy_version" ]; then
        log "  $db: 已初始化（存在 rampage_deploy_version），跳过建表脚本"
        return
    fi
    n="$(psql_app "$db" -Atc "SELECT count(*) FROM pg_tables WHERE schemaname='public'")"
    if [ "$n" != "0" ]; then
        log "  $db: 非空且无 rampage_deploy_version，拒绝执行 DROP/CREATE 全量脚本，请人工处理"
        exit 1
    fi
    while IFS= read -r f; do
        log "  $db: $(basename "$f")"
        psql_app "$db" --single-transaction -f "$f"
        v="$(basename "$f" | grep -oE '^[0-9]+')"
        if [ "$v" -gt "$max" ]; then max="$v"; fi
    done < <(find "$dir" -maxdepth 1 -name '*.sql' ! -name '*-ADMIN-reset.sql' | sort)
    while IFS= read -r f; do
        log "  $db: $(basename "$f")"
        psql_app "$db" --single-transaction -f "$f"
    done < <(find "$dir" -maxdepth 1 -name '*-ADMIN-reset.sql' | sort)
    psql_app "$db" -c "CREATE TABLE rampage_deploy_version (DbVersion bigint NOT NULL DEFAULT 1); INSERT INTO rampage_deploy_version (DbVersion) VALUES ($max);"
    log "  $db: 初始化完成，DbVersion=$max"
}

phase_postgres() {
    if [ ! -f "$STG/config/webapi/app.Production.json" ]; then
        log "暂存区无 config/webapi/app.Production.json（本次未发布 webapi），跳过 postgres"
        return
    fi
    log "PostgreSQL 角色 / 数据库"
    PG_PW="$(pg_password)"
    cd /tmp   # 避免 sudo -u postgres 抱怨无法进入 /root
    local exists db
    exists="$(sudo -u postgres psql -Atc "SELECT 1 FROM pg_roles WHERE rolname='$PG_ROLE'")"
    if [ -z "$exists" ]; then
        python3 - "$PG_PW" <<'PY' | sudo -u postgres psql -X -q -v ON_ERROR_STOP=1
import sys
print("CREATE ROLE naturalist_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD '%s';" % sys.argv[1].replace("'", "''"))
PY
        log "  已创建角色 $PG_ROLE"
    else
        log "  角色 $PG_ROLE 已存在，跳过"
    fi
    for db in naturalist naturalist_management; do
        exists="$(sudo -u postgres psql -Atc "SELECT 1 FROM pg_database WHERE datname='$db'")"
        if [ -z "$exists" ]; then
            sudo -u postgres createdb -O "$PG_ROLE" -E UTF8 -T template0 "$db"
            log "  已创建数据库 $db（owner=$PG_ROLE）"
        else
            log "  数据库 $db 已存在，跳过"
        fi
        if [ "$db" = "naturalist" ]; then
            run_sql_scripts "$db" "$STG/sql/naturalist"
        else
            run_sql_scripts "$db" "$STG/sql/management"
        fi
    done
    unset PG_PW
}

# ---------------------------------------------------------------- nginx / cert
# 安装站点配置：内容未变则跳过（不 reload）。
# 注意不能写成 `[ -L ... ] && cmp -s ... && ...`：set -e 下 && 链末尾命令失败会让脚本直接退出。
install_nginx_conf() {
    if [ -L "$NGINX_ENABLED" ] && cmp -s "$1" "$NGINX_AVAILABLE"; then
        log "nginx: naturalist.conf 无变化，跳过"
        return
    fi
    install_nginx_conf_force "$1"
}

# 真正安装：备份旧文件 → 替换 → nginx -t；失败立即回滚，保证现有站点（me.conf）始终以有效配置运行
install_nginx_conf_force() {
    local prev=""
    if [ -f "$NGINX_AVAILABLE" ]; then
        prev="$(mktemp)"
        cp "$NGINX_AVAILABLE" "$prev"
    fi
    install -m 644 "$1" "$NGINX_AVAILABLE"
    ln -sfn "$NGINX_AVAILABLE" "$NGINX_ENABLED"
    if ! nginx -t 2>&1; then
        if [ -n "$prev" ]; then
            cp "$prev" "$NGINX_AVAILABLE"
        else
            rm -f "$NGINX_AVAILABLE" "$NGINX_ENABLED"
        fi
        rm -f "$prev"
        log "nginx -t 失败，已回滚 naturalist.conf"
        exit 1
    fi
    rm -f "$prev"
    systemctl reload nginx
    log "nginx: 已安装 $(basename "$1") 并 reload"
}

phase_nginx() {
    if [ -f "$CERT_LIVE" ]; then
        install_nginx_conf "$SERVER_DIR/nginx-naturalist.conf"
    else
        install_nginx_conf "$SERVER_DIR/nginx-naturalist-http.conf"
        log "证书尚未签发：当前为 HTTP 引导配置，执行 provision.sh <staging-dir> cert 签发"
    fi
}

# webroot 方式签发独立证书（nature.1986z.com + natureadmin.1986z.com）：
# 不改 nginx 配置、不触碰 1986z.com 那条证书链；deploy-hook 写入续期配置，续期后自动 reload nginx
phase_cert() {
    if [ -f "$CERT_LIVE" ]; then
        log "证书 $CERT_NAME 已存在，跳过（续期由 certbot.timer 自动处理）"
        install_nginx_conf "$SERVER_DIR/nginx-naturalist.conf"
        return
    fi
    log "签发证书 $DOMAIN_MAIN + $DOMAIN_ADMIN（webroot）"
    certbot certonly --webroot -w /var/www/html --cert-name "$CERT_NAME" \
        -d "$DOMAIN_MAIN" -d "$DOMAIN_ADMIN" \
        --non-interactive --agree-tos --keep-until-expiring \
        --deploy-hook "systemctl reload nginx"
    install_nginx_conf "$SERVER_DIR/nginx-naturalist.conf"
}

case "$PHASE" in
    dirs)    phase_dirs ;;
    units)   phase_units ;;
    postgres) phase_postgres ;;
    nginx)   phase_nginx ;;
    cert)    phase_cert ;;
    all)     phase_dirs; phase_units; phase_postgres; phase_nginx ;;
    *) echo "unknown phase: $PHASE" >&2; exit 2 ;;
esac
log "完成（$PHASE）"
