<#
.SYNOPSIS
    Rampage.NaturalistAtlas 一键部署：构建 → 暂存（生产配置 / SQL / 服务器脚本）→ 打包上传 → 远程安装
.DESCRIPTION
    与 Rampage.Me 的部署约定保持一致：
      服务器目录   /opt/naturalist/{webapi,admin,collector,web,logs,backup,incoming,staging,home}
      systemd      naturalist-webapi (127.0.0.1:5214) / naturalist-admin (127.0.0.1:5213) / naturalist-collector
      nginx        /etc/nginx/sites-enabled/naturalist.conf（独立于 me.conf，互不影响）
      证书         Let's Encrypt nature.1986z.com（nature + natureadmin，独立于 1986z.com 那张证书）
      数据库       PostgreSQL 角色 naturalist_app，库 naturalist / naturalist_management
    密钥来自 artifacts/deploy/server-secrets.json（由 scripts/new-server-secrets.ps1 生成，已 gitignore），
    只写入服务器上的 config/app.Production.json，不进入仓库、不打印到终端。
    服务器端逻辑见 scripts/deploy/provision.sh（供给，可重复执行）与 scripts/deploy/release.sh（每次发布）。
.EXAMPLE
    .\scripts\deploy.ps1                       # 全量构建并发布
    .\scripts\deploy.ps1 -Cert                 # 首次部署：完整发布后签发证书并切换到 HTTPS 配置（只需一次）
    .\scripts\deploy.ps1 -CertOnly             # 只签发/刷新证书并同步 HTTPS 配置，不构建不发布
    .\scripts\deploy.ps1 -Components web       # 只重新发布前端
    .\scripts\deploy.ps1 -SkipBuild            # 用上次的 publish/dist 产物重新发布
    .\scripts\deploy.ps1 -StageOnly            # 只构建 + 打包到 artifacts/deploy，不上传
#>
[CmdletBinding()]
param(
    [ValidateSet('webapi', 'admin', 'collector', 'web')]
    [string[]]$Components = @('webapi', 'admin', 'collector', 'web'),
    [switch]$SkipBuild,
    [switch]$StageOnly,
    [switch]$Cert,
    [switch]$CertOnly,
    [string]$Tag = (Get-Date -Format 'yyyyMMddHHmmss'),
    # 自包含发布打包进去的 .NET 运行时版本：与服务器上 Rampage.Me 已在跑的 8.0.34 对齐（SDK 默认会选更旧的 8.0.22）
    [string]$RuntimeVersion = '8.0.34',
    [string]$Server = 'root@106.14.250.93',
    [string]$SshKey = 'D:\Library\_MySiteKey.pem'
)

$ErrorActionPreference = 'Stop'
# -CertOnly：只做服务器侧证书步骤（不构建、不发布任何组件，但会把 server/ 脚本打包上传）
if ($CertOnly) { $Components = @() }

$Repo = Split-Path -Parent $PSScriptRoot
$Net = Join-Path $Repo 'Rampage.NaturalistAtlas.Net'
$Web = Join-Path $Repo 'Rampage.NaturalistAtlas.Web'
$Deploy = Join-Path $Repo 'artifacts\deploy'
$Publish = Join-Path $Deploy 'publish'
$Stage = Join-Path $Deploy "staging\$Tag"
$Tarball = Join-Path $Deploy "staging-$Tag.tar.gz"
$SshOpts = @('-i', $SshKey, '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=20')
$Utf8NoBom = New-Object System.Text.UTF8Encoding $false

# 组件名 → 项目名（publish 输出目录名）/ component → project name
$Projects = @{ webapi = 'WebApi'; admin = 'ManagementSite'; collector = 'Collector' }
# 配置里的数据库客户端名 → 库名 / database client name → database
$Databases = @{ NaturalistAtlas = 'naturalist'; RampageManagement = 'naturalist_management' }

function Invoke-Step([string] $Name, [scriptblock] $Body) {
    Write-Host ""
    Write-Host "==> $Name" -ForegroundColor Cyan
    & $Body
}

function Assert-LastExit([string] $What) {
    if ($LASTEXITCODE -ne 0) { throw "$What 失败（exit $LASTEXITCODE）" }
}

# 读取文本 → 去 BOM、CRLF→LF、UTF-8 无 BOM 写出（SQL 带 BOM 会让 psql 报语法错误；shell/conf/service 在 Linux 上需要 LF）
function Copy-NormalizedText([string] $Source, [string] $Target) {
    $text = [System.IO.File]::ReadAllText($Source, [System.Text.Encoding]::UTF8)
    $text = $text.TrimStart([char]0xFEFF) -replace "`r`n", "`n"
    [System.IO.File]::WriteAllText($Target, $text, $Utf8NoBom)
}

# 与 Rampage.SecurityTool 的 PBKDF2-SHA256 存储格式一致：迭代次数$盐(Base64)$摘要(Base64)
function New-PasswordHash([string] $Password) {
    $salt = New-Object byte[] 16
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($salt)
    $rng.Dispose()
    $kdf = New-Object System.Security.Cryptography.Rfc2898DeriveBytes($Password, $salt, 100000, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
    $hash = $kdf.GetBytes(32)
    $kdf.Dispose()
    return 'PBKDF2-SHA256$100000$' + [Convert]::ToBase64String($salt) + '$' + [Convert]::ToBase64String($hash)
}

# 属性存在则覆盖、不存在则追加 / set or add a top-level note property
function Set-NoteProperty($Object, [string] $Name, $Value) {
    if ($Object.PSObject.Properties.Name -contains $Name) { $Object.$Name = $Value }
    else { $Object | Add-Member -NotePropertyName $Name -NotePropertyValue $Value }
}

# 配置键名带点（如 Rampage.NaturalistAtlas.Api），PowerShell 的 $obj['a.b'] 取不到，须经 PSObject.Properties 按名取
function Set-JwtSecret($JwtConfig, [string] $Name, [string] $SecretKey) {
    $JwtConfig.PSObject.Properties[$Name].Value.SecretKey = $SecretKey
}

# 以仓库的 config/app.Production.json 为模板，注入服务器密钥，生成服务器专用生产配置
function New-ProductionConfig([string] $Component) {
    $project = $Projects[$Component]
    $template = Join-Path $Net "Rampage.NaturalistAtlas.$project\config\app.Production.json"
    $cfg = [System.IO.File]::ReadAllText($template, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    $pgFormat = 'Host=127.0.0.1;Port=5432;Database={0};Username={1};Password={2};Timeout=15;Command Timeout=30;'
    $redisFormat = '127.0.0.1:6379,password={0},defaultDatabase=0,connectTimeout=3000,syncTimeout=5000,abortConnect=false'

    Set-NoteProperty $cfg 'SecurityUtility' ([pscustomobject]@{ AES_KEY = $Secrets.aes_key })
    foreach ($client in @($cfg.DatabaseFactory.Clients)) {
        $client.ConnectionString = $pgFormat -f $Databases[$client.Name], $Secrets.pg_app_user, $Secrets.pg_app_password
    }
    Set-NoteProperty $cfg 'RedisFactory' ([pscustomobject]@{
        Clients = @([pscustomobject]@{
            Name = 'NaturalistAtlas'
            ConnectionString = $redisFormat -f $Secrets.redis_password
            PrefixKey = 'NaturalistAtlas'
        })
    })
    if ($Component -eq 'webapi') {
        Set-JwtSecret $cfg.JwtAuthenticationConfig 'Rampage.NaturalistAtlas' $Secrets.webapi_jwt
        Set-JwtSecret $cfg.JwtAuthenticationConfig 'Rampage.NaturalistAtlas.Api' $Secrets.webapi_jwt_api
    }
    if ($Component -eq 'admin') {
        Set-JwtSecret $cfg.JwtAuthenticationConfig 'Rampage.Management' $Secrets.admin_jwt
    }

    $dir = Join-Path $Stage "config\$Component"
    New-Item -ItemType Directory -Force $dir | Out-Null
    $json = ($cfg | ConvertTo-Json -Depth 10) -replace "`r`n", "`n"
    [System.IO.File]::WriteAllText((Join-Path $dir 'app.Production.json'), $json + "`n", $Utf8NoBom)
}

function Copy-SqlScripts([string] $DesignFolder, [string] $TargetFolder) {
    $source = Join-Path $Repo "documents\DatabaseTablesDesign\$DesignFolder"
    $target = Join-Path $Stage "sql\$TargetFolder"
    New-Item -ItemType Directory -Force $target | Out-Null
    Get-ChildItem $source -Filter *.sql | Sort-Object Name | ForEach-Object {
        Copy-NormalizedText $_.FullName (Join-Path $target $_.Name)
    }
}

# --------------------------------------------------------------- 0. 密钥
$secretsPath = Join-Path $Deploy 'server-secrets.json'
if (-not (Test-Path $secretsPath)) { throw "缺少 $secretsPath，请先运行 scripts\new-server-secrets.ps1" }
$Secrets = [System.IO.File]::ReadAllText($secretsPath, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
Write-Host "发布标记 Tag = $Tag；组件 = $(if ($Components.Count) { $Components -join ', ' } else { '（无，仅服务器步骤）' })"

# --------------------------------------------------------------- 1. 构建
if (-not $SkipBuild -and $Components.Count) {
    Invoke-Step "构建 $($Components -join ', ')" {
        foreach ($c in $Components) {
            if ($c -eq 'web') {
                Push-Location $Web
                try { npm run build; Assert-LastExit 'npm run build' } finally { Pop-Location }
                continue
            }
            $project = $Projects[$c]
            $out = Join-Path $Publish $project
            if (Test-Path $out) { Remove-Item -Recurse -Force $out }
            dotnet publish (Join-Path $Net "Rampage.NaturalistAtlas.$project\Rampage.NaturalistAtlas.$project.csproj") `
                -c Release -r linux-x64 --self-contained true -p:RuntimeFrameworkVersion=$RuntimeVersion `
                -p:ServerGarbageCollection=false -o $out --nologo -v minimal
            Assert-LastExit "dotnet publish $project"
        }
    }
}

# --------------------------------------------------------------- 2. 暂存
Invoke-Step "暂存到 $Stage" {
    if (Test-Path $Stage) { Remove-Item -Recurse -Force $Stage }
    New-Item -ItemType Directory -Force $Stage | Out-Null

    foreach ($c in @('webapi', 'admin', 'collector')) {
        if ($Components -notcontains $c) { continue }
        $published = Join-Path $Publish $Projects[$c]
        if (-not (Test-Path $published)) { throw "缺少发布产物 $published（去掉 -SkipBuild 重新构建）" }
        Copy-Item -Recurse $published (Join-Path $Stage $c)
        New-ProductionConfig $c
    }
    if ($Components -contains 'web') {
        $dist = Join-Path $Web 'dist'
        if (-not (Test-Path (Join-Path $dist 'index.html'))) { throw "缺少前端产物 $dist\index.html（去掉 -SkipBuild 重新构建）" }
        Copy-Item -Recurse $dist (Join-Path $Stage 'web')
    }

    # 建表脚本（规范化编码）；管理库附带 master 口令重置脚本（版本号 999000 低于其它脚本，DatabaseDeployer 不会重复执行）
    Copy-SqlScripts 'NaturalistAtlas.TablesDesign' 'naturalist'
    Copy-SqlScripts 'NaturalistAtlas.Management.TablesDesign' 'management'
    $resetSql = "-- 部署时生成：重置 master 管理员口令（PBKDF2-SHA256/100000/16B盐/32B摘要）；口令见 artifacts/deploy/server-secrets.json`n" +
        "UPDATE admin SET password = '$(New-PasswordHash $Secrets.admin_login_password)', status = 1, is_master = TRUE, update_time = CURRENT_TIMESTAMP WHERE username = 'master';`n"
    [System.IO.File]::WriteAllText((Join-Path $Stage 'sql\management\999000.ADMIN-reset.sql'), $resetSql, $Utf8NoBom)

    # 服务器端脚本（provision.sh / release.sh / systemd 单元 / nginx 配置）
    $server = Join-Path $Stage 'server'
    New-Item -ItemType Directory -Force $server | Out-Null
    Get-ChildItem (Join-Path $PSScriptRoot 'deploy') -File | ForEach-Object {
        Copy-NormalizedText $_.FullName (Join-Path $server $_.Name)
    }
}

# --------------------------------------------------------------- 3. 打包
Invoke-Step "打包 $Tarball" {
    if (Test-Path $Tarball) { Remove-Item -Force $Tarball }
    tar -czf $Tarball -C (Join-Path $Deploy 'staging') $Tag
    Assert-LastExit 'tar'
    '{0:N1} MB' -f ((Get-Item $Tarball).Length / 1MB)
    # 本地只保留最近 3 次暂存目录与上传包（Tag 为时间戳，按名排序即按时间）
    Get-ChildItem (Join-Path $Deploy 'staging') -Directory | Sort-Object Name -Descending | Select-Object -Skip 3 | Remove-Item -Recurse -Force
    Get-ChildItem $Deploy -Filter 'staging-*.tar.gz' -File | Sort-Object Name -Descending | Select-Object -Skip 3 | Remove-Item -Force
}
if ($StageOnly) { Write-Host "已按 -StageOnly 停止：产物在 $Tarball"; return }

# --------------------------------------------------------------- 4. 上传 + 远程执行
function Invoke-Remote([string] $Command) {
    & ssh @SshOpts $Server $Command
    Assert-LastExit '远程执行'
}

Invoke-Step '上传' {
    Invoke-Remote 'mkdir -p /opt/naturalist/incoming'
    & scp @SshOpts $Tarball "${Server}:/opt/naturalist/incoming/"
    Assert-LastExit 'scp'
}

Invoke-Step '远程安装' {
    # 解压到 incoming/<tag>/ → 供给（目录/单元/数据库/nginx，均可重复）→ 发布
    Invoke-Remote ('set -e; cd /opt/naturalist/incoming && rm -rf ./{0} && tar -xzf staging-{0}.tar.gz && bash {0}/server/provision.sh $PWD/{0} all' -f $Tag)
    if ($Components.Count) {
        Invoke-Remote ('bash /opt/naturalist/incoming/{0}/server/release.sh /opt/naturalist/incoming/{0} {0} {1}' -f $Tag, ($Components -join ' '))
    }
}

if ($Cert -or $CertOnly) {
    Invoke-Step '签发证书并切换 HTTPS 配置' {
        Invoke-Remote ('bash /opt/naturalist/incoming/{0}/server/provision.sh /opt/naturalist/incoming/{0} cert' -f $Tag)
    }
}

Write-Host ""
Write-Host '部署完成 / done: https://nature.1986z.com  https://natureadmin.1986z.com' -ForegroundColor Green
exit 0
