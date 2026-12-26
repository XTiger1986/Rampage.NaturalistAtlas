# Runs the database tests exclusively in a new disposable local PostgreSQL cluster.
[CmdletBinding()]
param(
    [string]$PgBin = "$env:ProgramFiles\PostgreSQL\18\bin",
    [string]$Filter,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$parent = [IO.Path]::GetFullPath((Join-Path $root 'artifacts'))
$work = Join-Path $parent ("atlas-db-" + [Guid]::NewGuid().ToString('N'))
$cluster = Join-Path $work 'data'
$previous = $env:NATURALIST_ATLAS_TEST_DATABASE
$oldPassword = $env:PGPASSWORD
$started = $false

function Invoke-PostgresTool([string]$Name, [string[]]$Arguments) {
    & (Join-Path $PgBin $Name) @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Name failed ($LASTEXITCODE)" }
}

try {
    New-Item -ItemType Directory -Path $work | Out-Null
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
    $listener.Stop()
    $env:PGPASSWORD = [Guid]::NewGuid().ToString('N')
    $pw = Join-Path $work 'password'
    [IO.File]::WriteAllText($pw, $env:PGPASSWORD)
    Invoke-PostgresTool 'initdb' @('-D',$cluster,'-U','atlas_test','-A','scram-sha-256',"--pwfile=$pw",'-E','UTF8','--locale=C')
    Invoke-PostgresTool 'pg_ctl' @('-D',$cluster,'-o',"-p $port -h 127.0.0.1",'-w','-l',(Join-Path $work 'postgres.log'),'start')
    $started = $true
    $connect = @('-h','127.0.0.1','-p',[string]$port,'-U','atlas_test')
    Invoke-PostgresTool 'createdb' ($connect + @('atlas_regression'))
    $sql = Join-Path $root 'documents/DatabaseTablesDesign/NaturalistAtlas.TablesDesign'
    $files = Get-ChildItem -LiteralPath $sql -Filter '*.sql' | Where-Object { $_.Name -notmatch '\.SEED-' } | Sort-Object Name
    $psql = $connect + @('-X','-q','-v','ON_ERROR_STOP=1','-d','atlas_regression')
    $upgrades = $files | Where-Object { $_.Name -match '^20261227000[1-6]001\.' }
    foreach ($file in $files) {
        if ($file.Name -eq $upgrades[0].Name) {
            # Upgrade fixtures run only inside this newly initialized cluster.
            $legacy = @'
INSERT INTO sync_cursor(source,city_id,task,config,last_run_time)
VALUES (1,-7,'backfill','{"FromDate":"2025-01-01","Extra":9,"BfLastId":35}', '2025-01-03');
INSERT INTO taxon(id,source,source_taxon_id,rank,scientific_name,iconic_taxon) VALUES
    ('legacy_i',1,'73301',7,'Legacy A',1), ('legacy_g',2,'73301',7,'Legacy B',1);
INSERT INTO emergence_history(id,city_id,taxon_id,month,record_count) VALUES
    ('history_i',-7,'legacy_i',3,1), ('history_g',-7,'legacy_g',4,1);
INSERT INTO city_wanted_taxon(id,city_id,source_taxon_id,photo_square_url)
VALUES ('legacy_w',-7,'73301','square');
'@
            Invoke-PostgresTool 'psql' ($psql + @('-c',$legacy))
        }
        Invoke-PostgresTool 'psql' ($psql + @('-f',$file.FullName))
    }
    # Re-apply only the additive migrations. Legacy TABLE files drop their own tables.
    foreach ($file in $upgrades) {
        Invoke-PostgresTool 'psql' ($psql + @('-f',$file.FullName))
    }
    $verify = @'
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM sync_cursor WHERE city_id = -7 AND config_version = 1
        AND config = '{"FromDate":"2025-01-01","Extra":9}'::jsonb
        AND progress = '{"BfLastId":35,"BfNextDate":"2025-01-01"}'::jsonb)
    THEN RAISE EXCEPTION 'legacy progress migration failed'; END IF;
    IF (SELECT count(*) FROM emergence_history WHERE city_id = -7) <> 2
       OR (SELECT array_agg(taxon_id::text) FROM emergence_history_refresh WHERE city_id = -7)
           IS DISTINCT FROM ARRAY['legacy_i']
    THEN RAISE EXCEPTION 'history provenance migration failed'; END IF;
    IF NOT EXISTS (SELECT 1 FROM city_wanted_taxon WHERE city_id = -7 AND NOT photo_license_known)
    THEN RAISE EXCEPTION 'legacy license migration failed'; END IF;
END $$;
'@
    Invoke-PostgresTool 'psql' ($psql + @('-c',$verify))
    Invoke-PostgresTool 'psql' ($psql + @('-f',(Join-Path $PSScriptRoot 'audit-atlas-data.sql'))) | Out-Null
    $env:NATURALIST_ATLAS_TEST_DATABASE = "Host=127.0.0.1;Port=$port;Database=atlas_regression;Username=atlas_test;Password=$env:PGPASSWORD;Pooling=false"
    $options = @('test',(Join-Path $root 'Rampage.NaturalistAtlas.Net/Rampage.NaturalistAtlas.Tests'),'--no-restore','-m:1')
    if ($Filter) { $options += @('--filter',$Filter) }
    if ($NoBuild) { $options += '--no-build' }
    & dotnet @options
    if ($LASTEXITCODE -ne 0) { throw "Atlas tests failed ($LASTEXITCODE)" }
} finally {
    $env:NATURALIST_ATLAS_TEST_DATABASE = $previous
    $env:PGPASSWORD = $oldPassword
    if ($started) { Invoke-PostgresTool 'pg_ctl' @('-D',$cluster,'-w','-m','fast','stop') }
    if ((Test-Path -LiteralPath $work) -and (Resolve-Path -LiteralPath $work).Path -eq $work -and
        [IO.Path]::GetDirectoryName($work) -eq $parent -and [IO.Path]::GetFileName($work) -match '^atlas-db-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
