-- 已有日志没有分项，保留原计数。列默认值不触发历史日志重算。
ALTER TABLE sync_log
    ADD COLUMN IF NOT EXISTS returned_count integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS filtered_count integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS duplicate_count integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS unchanged_count integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS request_fail_count integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS page_count integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS page_elapsed_ms bigint NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS lock_wait_ms bigint NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS rate_wait_ms bigint NOT NULL DEFAULT 0;

COMMENT ON COLUMN sync_log.returned_count IS '有效观察页的源记录数';
COMMENT ON COLUMN sync_log.filtered_count IS '按公开口径排除的记录数';
COMMENT ON COLUMN sync_log.duplicate_count IS '页内重复记录数';
COMMENT ON COLUMN sync_log.unchanged_count IS '业务字段未变化的记录数';
COMMENT ON COLUMN sync_log.request_fail_count IS '请求失败次数（包含后续重试成功的尝试）';
COMMENT ON COLUMN sync_log.page_count IS '已提交的观察页数';
COMMENT ON COLUMN sync_log.page_elapsed_ms IS '已提交观察页的累计耗时（毫秒）';
COMMENT ON COLUMN sync_log.lock_wait_ms IS '等待来源锁的时间（毫秒）';
COMMENT ON COLUMN sync_log.rate_wait_ms IS '等待请求配额或重试的时间（毫秒）';
