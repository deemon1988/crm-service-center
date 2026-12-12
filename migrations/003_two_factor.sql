BEGIN;
ALTER TABLE staff ADD COLUMN totp_secret text, ADD COLUMN totp_enabled boolean NOT NULL DEFAULT false;
INSERT INTO schema_migrations VALUES(3);
COMMIT;
