-- Additive/replayable index coverage for channel outbox claiming and published outbox retention pruning.
CREATE INDEX IF NOT EXISTS ix_messaging_outbox_dispatch_all
    ON messaging.outbox_events (available_at, lease_expires_at, occurred_at, id)
    WHERE published_at IS NULL
      AND event_type IN ('Messaging.MessageChanged', 'Messaging.ChannelMessageChanged');

CREATE INDEX IF NOT EXISTS ix_messaging_outbox_published_prune
    ON messaging.outbox_events (published_at)
    WHERE published_at IS NOT NULL;

