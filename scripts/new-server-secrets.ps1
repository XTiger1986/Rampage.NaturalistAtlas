# 生成服务器密钥（仅首次生成，已存在则不覆盖）/ Generate server secrets once (never overwritten)
# 密钥只落在 artifacts/deploy/server-secrets.json（已 gitignore），不进入仓库、不打印到终端。
$ErrorActionPreference = 'Stop'
$repo = 'D:\Studio\XTiger1986\Rampage.NaturalistAtlas'
$deployDir = Join-Path $repo 'artifacts\deploy'
$secretsPath = Join-Path $deployDir 'server-secrets.json'
New-Item -ItemType Directory -Force $deployDir | Out-Null

function New-RandomString([int] $Length, [string] $Charset) {
    $bytes = New-Object byte[] $Length
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($bytes)
    $rng.Dispose()
    $sb = New-Object System.Text.StringBuilder $Length
    foreach ($b in $bytes) { [void]$sb.Append($Charset[$b % $Charset.Length]) }
    return $sb.ToString()
}

if (Test-Path $secretsPath) {
    Write-Host "server-secrets.json 已存在，沿用现有密钥 / secrets already exist, keeping them"
} else {
    $alnum = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
    $hex = '0123456789abcdef'
    # Redis 密码沿用服务器现有实例（与 Rampage.Me 共用同一个 Redis，靠 PrefixKey 隔离）
    $redisPassword = (ssh -i 'D:\Library\_MySiteKey.pem' -o BatchMode=yes root@106.14.250.93 "grep -E '^requirepass ' /etc/redis/redis.conf | awk '{print `$2}'").Trim()
    if ([string]::IsNullOrWhiteSpace($redisPassword)) { throw '未能从服务器读取 Redis requirepass' }

    $secrets = [ordered]@{
        pg_app_user          = 'naturalist_app'
        pg_app_password      = New-RandomString 32 $alnum
        redis_password       = $redisPassword
        aes_key              = New-RandomString 32 $alnum     # WebApi / ManagementSite 共用（两边加解密同一份数据）
        webapi_jwt           = New-RandomString 128 $hex      # JwtAuthenticationConfig: Rampage.NaturalistAtlas
        webapi_jwt_api       = New-RandomString 128 $hex      # JwtAuthenticationConfig: Rampage.NaturalistAtlas.Api
        admin_jwt            = New-RandomString 128 $hex      # JwtAuthenticationConfig: Rampage.Management
        admin_login_password = New-RandomString 20 $alnum     # master 管理员初始口令（登录后请修改）
    }
    $json = $secrets | ConvertTo-Json
    [System.IO.File]::WriteAllText($secretsPath, $json, (New-Object System.Text.UTF8Encoding $false))
    Write-Host "已生成 server-secrets.json / secrets generated"
}
$s = Get-Content -Raw $secretsPath | ConvertFrom-Json
$s.PSObject.Properties | ForEach-Object { "{0,-22} len={1}" -f $_.Name, $_.Value.Length }
