-- Synthetic owner states in addition to the root dev seed. No external references.
BEGIN;
INSERT INTO messaging.spaces(id,space_type,created_by_user_id,created_at)
VALUES('aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',2,'11111111-1111-4111-8111-111111111111','2026-11-20');
INSERT INTO messaging.group_conversations(space_id,name,owner_user_id,max_members)
VALUES('aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa','Transfer group','11111111-1111-4111-8111-111111111111',10);
INSERT INTO messaging.space_members(space_id,user_id)
SELECT 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', id::uuid FROM unnest(ARRAY[
 '11111111-1111-4111-8111-111111111111','22222222-2222-4222-8222-222222222222','33333333-3333-4333-8333-333333333333']) id;
INSERT INTO messaging.messages(id,space_id,author_user_id,client_message_id,content,conversation_sequence,created_at)
VALUES('bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb','aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa','11111111-1111-4111-8111-111111111111','44444444-4444-4444-8444-444444444444','Parent',1,'2026-11-20');
INSERT INTO messaging.messages(id,space_id,author_user_id,client_message_id,content,reply_to_message_id,conversation_sequence,created_at)
VALUES('cccccccc-cccc-4ccc-8ccc-cccccccccccc','aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa','22222222-2222-4222-8222-222222222222','55555555-5555-4555-8555-555555555555','Reply','bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',2,'2026-11-20');
INSERT INTO messaging.messages(id,space_id,author_user_id,client_message_id,content,conversation_sequence,version,created_at,deleted_at)
VALUES('dddddddd-dddd-4ddd-8ddd-dddddddddddd','aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa','11111111-1111-4111-8111-111111111111','66666666-6666-4666-8666-666666666666',NULL,3,7,'2026-11-20','2026-11-21');
INSERT INTO messaging.send_operations(space_id,author_user_id,client_message_id,message_id,fingerprint_version,key_id,fingerprint,created_at)
SELECT space_id,author_user_id,client_message_id,id,1,'retained-fixture-key',decode(repeat('ab',32),'hex'),created_at FROM messaging.messages WHERE space_id='aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
INSERT INTO messaging.reactions(message_id,user_id,reaction_key)
VALUES('bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb','22222222-2222-4222-8222-222222222222','👍');
UPDATE messaging.spaces SET last_message_sequence=3,last_message_id='dddddddd-dddd-4ddd-8ddd-dddddddddddd',last_activity_at='2026-11-21' WHERE id='aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
INSERT INTO messaging.outbox_events(event_type,aggregate_type,aggregate_id,aggregate_version,space_id,payload,occurred_at,available_at,attempt_count,lease_token,lease_expires_at)
VALUES('Messaging.MessageChanged','Message','dddddddd-dddd-4ddd-8ddd-dddddddddddd',7,'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa','{"fixture":true}','2026-11-21','2026-11-21',4,'99999999-9999-4999-8999-999999999999','2030-01-01');
INSERT INTO messaging.inbox_events(consumer_name,event_id,payload_hash,last_error)
VALUES('fixture','eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee',repeat('e',64),'pending-fixture');
INSERT INTO messaging.access_fences(authority,scope_kind,user_id,min_epoch)
VALUES(1,1,'11111111-1111-4111-8111-111111111111',9);
INSERT INTO messaging.fence_receipts(authority,operation_id,batch_id,routing_generation,command_fingerprint,installed_scopes)
VALUES(1,'77777777-7777-4777-8777-777777777777','88888888-8888-4888-8888-888888888888',1,repeat('f',64),'[{"epoch":9}]');
INSERT INTO messaging.channel_provisions(operation_id,channel_id,server_id,actor_user_id,created_at,fingerprint,channel_epoch,routing_generation,phase,decision_version)
VALUES('aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaab','bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbc','cccccccc-cccc-4ccc-8ccc-cccccccccccd','11111111-1111-4111-8111-111111111111','2026-11-20',decode(repeat('cd',32),'hex'),1,1,2,1);
CREATE TABLE messaging.legacy_schema_migrations(id text PRIMARY KEY,applied_at timestamptz NOT NULL);
ALTER TABLE messaging.legacy_schema_migrations RENAME CONSTRAINT legacy_schema_migrations_applied_at_not_null TO schema_migrations_applied_at_not_null;
INSERT INTO messaging.legacy_schema_migrations VALUES('fixture-mvp-lineage','2026-10-01');
CREATE SEQUENCE messaging.transfer_fixture_sequence;
SELECT setval('messaging.transfer_fixture_sequence',37,true);
SELECT setval('messaging.messages_sequence_no_seq',1337,false);
COMMIT;
