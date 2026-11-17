ALTER TABLE batch_command_tasks
    ADD COLUMN idempotency_key varchar(200);

UPDATE batch_command_tasks
SET idempotency_key = 'legacy:' || replace(id::text, '-', '')
WHERE idempotency_key IS NULL;

ALTER TABLE batch_command_tasks
    ALTER COLUMN idempotency_key SET NOT NULL;

CREATE UNIQUE INDEX uq_batch_command_tasks_idempotency
    ON batch_command_tasks (tenant_id, idempotency_key);
