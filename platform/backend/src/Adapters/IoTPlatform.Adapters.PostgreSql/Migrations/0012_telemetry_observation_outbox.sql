CREATE TABLE telemetry_observation_outbox (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    message_id varchar(200) NOT NULL,
    message jsonb NOT NULL,
    receipt jsonb NOT NULL,
    status smallint NOT NULL,
    attempt_count integer NOT NULL DEFAULT 0,
    created_at timestamp with time zone NOT NULL,
    next_attempt_at timestamp with time zone NOT NULL,
    processed_at timestamp with time zone NULL,
    last_error varchar(2000) NULL,
    revision bigint NOT NULL DEFAULT 0,
    CONSTRAINT uq_telemetry_observation_message UNIQUE (tenant_id, message_id),
    CONSTRAINT ck_telemetry_observation_status CHECK (status IN (1, 2, 3)),
    CONSTRAINT ck_telemetry_observation_attempts CHECK (attempt_count >= 0)
);

CREATE INDEX ix_telemetry_observation_due
    ON telemetry_observation_outbox (next_attempt_at, id)
    WHERE status = 1;

CREATE INDEX ix_telemetry_observation_processed
    ON telemetry_observation_outbox (processed_at)
    WHERE status = 2;
