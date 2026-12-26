-- Apply before starting the new API, management site and collector.
ALTER TABLE observation ADD COLUMN IF NOT EXISTS source_user_id varchar(64);
ALTER TABLE observation ADD COLUMN IF NOT EXISTS withdrawal_reason varchar(32);
CREATE INDEX IF NOT EXISTS idx_observation_source_user ON observation (source, source_user_id, city_id)
    WHERE source_user_id IS NOT NULL AND status = 0;

-- One durable, transactional generation across all web workers. A bulk action
-- changes it at most once per transaction. A rollback cannot publish a change.
CREATE TABLE IF NOT EXISTS atlas_visibility (
    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
    generation bigint NOT NULL DEFAULT 1,
    changed_by xid8
);
INSERT INTO atlas_visibility(singleton) VALUES(true) ON CONFLICT DO NOTHING;

CREATE OR REPLACE FUNCTION atlas_observation_visibility_changed() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    UPDATE atlas_visibility SET generation = generation + 1, changed_by = pg_current_xact_id()
    WHERE singleton AND changed_by IS DISTINCT FROM pg_current_xact_id();
    RETURN NULL;
END;
$$;
DROP TRIGGER IF EXISTS tr_observation_visibility ON observation;
CREATE TRIGGER tr_observation_visibility AFTER UPDATE OF status, geoprivacy, lng, lat ON observation
    FOR EACH ROW WHEN (OLD.status IS DISTINCT FROM NEW.status OR OLD.geoprivacy IS DISTINCT FROM NEW.geoprivacy
        OR (NEW.geoprivacy = 1 AND (OLD.lng, OLD.lat) IS DISTINCT FROM (NEW.lng, NEW.lat)))
    EXECUTE FUNCTION atlas_observation_visibility_changed();
