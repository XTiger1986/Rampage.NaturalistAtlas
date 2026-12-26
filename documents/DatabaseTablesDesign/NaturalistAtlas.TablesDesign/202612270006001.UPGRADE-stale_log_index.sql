-- 仅运行中日志参加周期扫描。完成后自动退出部分索引。
CREATE INDEX IF NOT EXISTS idx_sync_log_running_start ON sync_log (start_time) WHERE status = 0;
