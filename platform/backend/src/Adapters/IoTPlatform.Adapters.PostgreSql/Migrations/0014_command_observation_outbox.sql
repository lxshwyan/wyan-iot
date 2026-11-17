CREATE TABLE command_observation_outbox (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    command_id uuid NOT NULL,
    command jsonb NOT NULL,
    status smallint NOT NULL,
    attempt_count integer NOT NULL DEFAULT 0,
    created_at timestamp with time zone NOT NULL,
    next_attempt_at timestamp with time zone NOT NULL,
    processed_at timestamp with time zone NULL,
    last_error varchar(2000) NULL,
    revision bigint NOT NULL DEFAULT 0,
    CONSTRAINT fk_command_observation_command FOREIGN KEY (command_id)
        REFERENCES device_commands (id) ON DELETE CASCADE,
    CONSTRAINT ck_command_observation_status CHECK (status IN (1, 2, 3)),
    CONSTRAINT ck_command_observation_attempts CHECK (attempt_count >= 0)
);

CREATE INDEX ix_command_observation_due ON command_observation_outbox (next_attempt_at, id) WHERE status = 1;
CREATE INDEX ix_command_observation_processed ON command_observation_outbox (processed_at) WHERE status = 2;
