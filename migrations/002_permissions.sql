BEGIN;
ALTER TABLE staff ADD COLUMN stock_access boolean NOT NULL DEFAULT false, ADD COLUMN price_access boolean NOT NULL DEFAULT false;
UPDATE staff SET stock_access=true WHERE role='manager' AND EXISTS(SELECT 1 FROM settings WHERE key='demo_seeded');
ALTER TABLE outbox ADD COLUMN last_error text, ADD COLUMN lease uuid;
CREATE INDEX outbox_pending ON outbox(channel,next_attempt) WHERE status IN ('queued','error','sending','accepted');
INSERT INTO schema_migrations VALUES(2);
COMMIT;
