-- 已有历史月谱留在原表。只有能和 iNaturalist 分类对应的历史才允许进入公开读路径。
CREATE TABLE IF NOT EXISTS emergence_history_refresh (
    city_id INTEGER NOT NULL,
    taxon_id VARCHAR(100) NOT NULL,
    source_taxon_id VARCHAR(100) NOT NULL,
    checked_at TIMESTAMP NOT NULL,
    retry_after TIMESTAMP NULL,
    coverage_from VARCHAR(7) NULL,
    coverage_to VARCHAR(7) NULL,
    PRIMARY KEY (city_id, taxon_id)
);
COMMENT ON TABLE emergence_history_refresh IS 'iNaturalist 直方图来源及有记录月份范围。retry_after 非空表示最近一次为有效空结果。';

INSERT INTO emergence_history_refresh (city_id, taxon_id, source_taxon_id, checked_at)
SELECT h.city_id, h.taxon_id, t.source_taxon_id, MAX(h.update_time)
FROM emergence_history h
JOIN taxon t ON t.id = h.taxon_id AND t.source = 1 AND t.source_taxon_id ~ '^[1-9][0-9]*$'
GROUP BY h.city_id, h.taxon_id, t.source_taxon_id
ON CONFLICT (city_id, taxon_id) DO NOTHING;

ALTER TABLE city_wanted_taxon
    ADD COLUMN IF NOT EXISTS photo_license_known BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS photo_attribution TEXT NULL;
COMMENT ON COLUMN city_wanted_taxon.photo_license_known IS '能区分源站明确的 0 与旧版写入遗漏产生的默认值';
COMMENT ON COLUMN city_wanted_taxon.photo_attribution IS '源站提供的照片署名原文，非用户账号';
