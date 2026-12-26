-- Run on the business database after applying the upgrades. No automatic
-- restoration: author names and numeric taxon IDs are not cross-source identities.
BEGIN TRANSACTION READ ONLY;

-- Source withdrawals without a new verified reason need individual review.
SELECT source, city_id, id, source_observation_id, withdrawal_reason, update_time
FROM observation WHERE status = 2 AND withdrawal_reason IS NULL
ORDER BY source, city_id, update_time DESC;

SELECT source, city_id,
       count(*) FILTER (WHERE status = 0 AND geoprivacy = 2) AS private_visible,
       count(*) FILTER (WHERE status = 0 AND source_user_id IS NULL) AS no_account_id,
       count(*) FILTER (WHERE status = 0 AND photo_medium_url = '') AS no_medium_photo
FROM observation GROUP BY source, city_id ORDER BY source, city_id;

-- Unverified historical rows are kept for review, excluded from public monthly series.
SELECT h.city_id, h.taxon_id, t.source, t.source_taxon_id AS current_source_id,
       r.source_taxon_id AS cached_source_id, count(*) AS months, max(h.update_time) AS last_written
FROM emergence_history h
LEFT JOIN taxon t ON t.id = h.taxon_id
LEFT JOIN emergence_history_refresh r ON r.city_id = h.city_id AND r.taxon_id = h.taxon_id
WHERE t.source IS DISTINCT FROM 1 OR r.taxon_id IS NULL OR t.source_taxon_id IS DISTINCT FROM r.source_taxon_id
GROUP BY h.city_id, h.taxon_id, t.source, t.source_taxon_id, r.source_taxon_id
ORDER BY h.city_id, h.taxon_id;

-- A valid empty histogram is retried after the waiting period. Existing monthly rows remain isolated.
SELECT city_id, count(*) AS empty_results, min(retry_after) AS earliest_retry
FROM emergence_history_refresh WHERE retry_after IS NOT NULL GROUP BY city_id ORDER BY city_id;

-- Only unverified zero codes should be reviewed. Re-fetch by city before changing attribution.
SELECT city_id, count(*) AS verify_photo_license, min(source_taxon_id) AS sample_source_taxon_id
FROM city_wanted_taxon
WHERE (photo_square_url <> '' OR photo_medium_url <> '') AND photo_license = 0 AND NOT photo_license_known
GROUP BY city_id ORDER BY city_id;

SELECT source, city_id, task, config_version, config, progress, last_run_status, last_run_time
FROM sync_cursor WHERE task IN ('backfill','increment') AND progress <> '{}'::jsonb
ORDER BY source, city_id, task;

COMMIT;
