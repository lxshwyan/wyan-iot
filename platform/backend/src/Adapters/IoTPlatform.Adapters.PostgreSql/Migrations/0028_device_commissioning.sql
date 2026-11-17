CREATE TABLE device_commissioning_runs (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    device_id uuid NOT NULL,
    created_by varchar(200) NOT NULL,
    assigned_gateway_id varchar(128) NOT NULL,
    status smallint NOT NULL,
    point_ids text[] NOT NULL,
    command_type varchar(128),
    command_parameters jsonb,
    command_id uuid,
    cancellation_requested boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    purge_at timestamptz NOT NULL,
    started_at timestamptz,
    ended_at timestamptz,
    stages jsonb NOT NULL,
    error_code varchar(200),
    error_message varchar(500),
    revision bigint NOT NULL,
    CONSTRAINT fk_device_commissioning_runs_device FOREIGN KEY (tenant_id, device_id)
        REFERENCES devices (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_device_commissioning_runs_command FOREIGN KEY (command_id)
        REFERENCES device_commands (id) ON DELETE SET NULL,
    CONSTRAINT ck_device_commissioning_runs_status CHECK (status IN (1, 2, 3, 4, 5)),
    CONSTRAINT ck_device_commissioning_runs_points CHECK (cardinality(point_ids) BETWEEN 1 AND 20),
    CONSTRAINT ck_device_commissioning_runs_command CHECK (
        (command_type IS NULL AND command_parameters IS NULL)
        OR (command_type IS NOT NULL AND command_parameters IS NOT NULL)),
    CONSTRAINT ck_device_commissioning_runs_time_order CHECK (expires_at > created_at AND purge_at > expires_at),
    CONSTRAINT ck_device_commissioning_runs_revision CHECK (revision > 0)
);

CREATE INDEX ix_device_commissioning_runs_tenant_created
    ON device_commissioning_runs (tenant_id, created_at DESC);

CREATE INDEX ix_device_commissioning_runs_gateway_queue
    ON device_commissioning_runs (assigned_gateway_id, created_at)
    WHERE status = 1;

CREATE INDEX ix_device_commissioning_runs_active_device
    ON device_commissioning_runs (tenant_id, device_id, expires_at DESC)
    WHERE status IN (1, 2);
