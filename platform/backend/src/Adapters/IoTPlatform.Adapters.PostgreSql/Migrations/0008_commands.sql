CREATE TABLE device_commands (
    id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    device_id uuid NOT NULL,
    profile_id uuid NOT NULL,
    command_type varchar(128) NOT NULL,
    parameters_json jsonb NOT NULL,
    success_criterion smallint NOT NULL,
    is_idempotent boolean NOT NULL,
    is_retryable boolean NOT NULL,
    readback_expression text NULL,
    status smallint NOT NULL,
    output_json jsonb NOT NULL DEFAULT '{}',
    result_code varchar(200) NULL,
    result_message text NULL,
    idempotency_key varchar(200) NOT NULL,
    correlation_id varchar(200) NOT NULL,
    attempt_count integer NOT NULL,
    max_attempts integer NOT NULL,
    created_at timestamp with time zone NOT NULL,
    deadline timestamp with time zone NOT NULL,
    dispatched_at timestamp with time zone NULL,
    completed_at timestamp with time zone NULL,
    revision bigint NOT NULL,
    CONSTRAINT pk_device_commands PRIMARY KEY (id),
    CONSTRAINT fk_device_commands_device FOREIGN KEY (tenant_id, device_id)
        REFERENCES devices (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT ck_device_commands_status CHECK (status IN (1,2,3,4,5,10,11,12,13,14,15)),
    CONSTRAINT ck_device_commands_attempts CHECK (attempt_count >= 0 AND max_attempts BETWEEN 1 AND 10),
    CONSTRAINT ck_device_commands_revision CHECK (revision > 0),
    CONSTRAINT uq_device_commands_idempotency UNIQUE (tenant_id, idempotency_key)
);

CREATE INDEX ix_device_commands_dispatch
    ON device_commands (status, deadline, created_at)
    WHERE status = 1;
CREATE INDEX ix_device_commands_device
    ON device_commands (tenant_id, device_id, created_at DESC);

CREATE TABLE batch_command_tasks (
    id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    command_type varchar(128) NOT NULL,
    max_concurrency integer NOT NULL,
    command_ids uuid[] NOT NULL,
    created_at timestamp with time zone NOT NULL,
    cancellation_requested boolean NOT NULL,
    completed_at timestamp with time zone NULL,
    CONSTRAINT pk_batch_command_tasks PRIMARY KEY (id),
    CONSTRAINT fk_batch_command_tasks_tenant FOREIGN KEY (tenant_id)
        REFERENCES tenants (id) ON DELETE RESTRICT,
    CONSTRAINT ck_batch_command_concurrency CHECK (max_concurrency BETWEEN 1 AND 128),
    CONSTRAINT ck_batch_command_targets CHECK (cardinality(command_ids) BETWEEN 1 AND 10000)
);

CREATE INDEX ix_batch_command_tasks_tenant ON batch_command_tasks (tenant_id, created_at DESC);
