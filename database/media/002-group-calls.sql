\set ON_ERROR_STOP on
BEGIN;
ALTER TABLE media.calls ADD COLUMN IF NOT EXISTS group_id uuid,
  ADD COLUMN IF NOT EXISTS group_name text,
  ADD COLUMN IF NOT EXISTS members jsonb;
CREATE UNIQUE INDEX IF NOT EXISTS ix_calls_live_group ON media.calls(group_id)
  WHERE group_id IS NOT NULL AND status <> 'ended';
COMMIT;
