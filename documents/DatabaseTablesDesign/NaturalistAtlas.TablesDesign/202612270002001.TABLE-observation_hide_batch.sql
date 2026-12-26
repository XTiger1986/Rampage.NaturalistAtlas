-- 按来源账号或明确勾选的观察批量隐藏。预览记录固定成员，撤销只认仍归此批次的隐藏行。
-- 依赖 observation.source_user_id。历史记录不依据昵称推断身份。
ALTER TABLE observation ADD COLUMN IF NOT EXISTS hide_batch_id VARCHAR(32);
CREATE INDEX IF NOT EXISTS idx_observation_hide_batch
    ON observation (hide_batch_id) WHERE hide_batch_id IS NOT NULL;

CREATE TABLE IF NOT EXISTS observation_hide_batch (
    id VARCHAR(32) PRIMARY KEY,
    admin_id INTEGER NOT NULL,
    source SMALLINT NOT NULL,
    source_user_id TEXT,
    user_login VARCHAR(255) NOT NULL,
    city_count INTEGER NOT NULL,
    observation_ids VARCHAR(100)[] NOT NULL,
    preview_time TIMESTAMP NOT NULL,
    applied_time TIMESTAMP,
    undone_time TIMESTAMP,
    restored_count INTEGER,
    CHECK (cardinality(observation_ids) > 0)
);
-- 兼容先前只有全站作者批次的版本。空账号仅表示按明确 ID 勾选，不能进行作者匹配。
ALTER TABLE observation_hide_batch ALTER COLUMN source_user_id DROP NOT NULL;
ALTER TABLE observation_hide_batch ADD COLUMN IF NOT EXISTS scope_city_id INTEGER;
CREATE INDEX IF NOT EXISTS idx_hide_batch_admin
    ON observation_hide_batch (admin_id, applied_time DESC) WHERE undone_time IS NULL;
CREATE INDEX IF NOT EXISTS idx_hide_batch_preview
    ON observation_hide_batch (preview_time) WHERE applied_time IS NULL;

-- 表单与 DTO 支持 500 字。只扩宽旧表，兼容已使用 TEXT 或更宽列的部署。
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_schema = current_schema() AND table_name = 'report'
                 AND column_name = 'handle_remark' AND character_maximum_length < 500) THEN
        ALTER TABLE report ALTER COLUMN handle_remark TYPE VARCHAR(500);
    END IF;
END $$;
