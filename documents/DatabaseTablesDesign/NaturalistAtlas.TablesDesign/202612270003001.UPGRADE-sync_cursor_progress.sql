-- 停止旧版采集器后执行。仅首次迁移旧 config 中的断点，保留未知配置项。
ALTER TABLE sync_cursor
    ADD COLUMN IF NOT EXISTS config_version INTEGER NOT NULL DEFAULT 1,
    ADD COLUMN IF NOT EXISTS progress JSONB NOT NULL DEFAULT '{}'::jsonb CHECK (jsonb_typeof(progress) = 'object');

WITH legacy AS (
    SELECT id, jsonb_object_agg(k, v) AS checkpoint
    FROM sync_cursor CROSS JOIN LATERAL jsonb_each(config) AS pair(k, v)
    WHERE k IN ('BfNextDate', 'BfDone', 'BfLastId', 'BfLastOffset', 'IncOffset',
                'IncWindowEnd', 'IncLastId', 'IncSince', 'CityIndex')
    GROUP BY id
)
UPDATE sync_cursor AS c
SET config = c.config - ARRAY(SELECT jsonb_object_keys(legacy.checkpoint)),
    progress = legacy.checkpoint || c.progress
FROM legacy
WHERE c.id = legacy.id;

-- 旧切片没有记录实际截止日，程序会从本片起点重读，避免沿用旧 offset 遗漏记录。
-- 首片中途暂停时也可能没有 BfNextDate，恢复当时默认的 24 个月回看起点。
UPDATE sync_cursor
SET progress = jsonb_set(progress, '{BfNextDate}',
    to_jsonb(COALESCE(config->>'FromDate',
        to_char(COALESCE((config->>'ToDate')::date, last_run_time::date) - INTERVAL '24 months', 'YYYY-MM-DD'))))
WHERE task = 'backfill' AND (progress ? 'BfLastId' OR progress ? 'BfLastOffset')
    AND NOT (progress ? 'BfNextDate') AND last_run_time >= TIMESTAMP '0003-01-01';

COMMENT ON COLUMN sync_cursor.config IS '操作员任务参数';
COMMENT ON COLUMN sync_cursor.config_version IS '配置版本，操作员变更参数时递增';
COMMENT ON COLUMN sync_cursor.progress IS '采集端续跑断点，按版本及旧断点条件写入';
COMMENT ON COLUMN sync_log.status IS '状态(0=运行中,1=成功,2=失败,3=熔断跳过,4=已被替代)';
