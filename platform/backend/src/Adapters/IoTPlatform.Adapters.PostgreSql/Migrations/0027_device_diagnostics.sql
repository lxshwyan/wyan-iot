CREATE TABLE device_diagnostic_sessions (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    device_id uuid NOT NULL,
    created_by varchar(200) NOT NULL,
    status smallint NOT NULL,
    created_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    purge_at timestamptz NOT NULL,
    ended_at timestamptz,
    max_entries integer NOT NULL,
    entry_count integer NOT NULL DEFAULT 0,
    CONSTRAINT fk_device_diagnostic_sessions_device FOREIGN KEY (tenant_id, device_id)
        REFERENCES devices (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT ck_device_diagnostic_sessions_status CHECK (status IN (1, 2, 3)),
    CONSTRAINT ck_device_diagnostic_sessions_capacity CHECK (max_entries BETWEEN 10 AND 500 AND entry_count BETWEEN 0 AND max_entries),
    CONSTRAINT ck_device_diagnostic_sessions_time_order CHECK (expires_at > created_at AND purge_at > expires_at)
);

CREATE INDEX ix_device_diagnostic_sessions_tenant_created
    ON device_diagnostic_sessions (tenant_id, created_at DESC);

CREATE INDEX ix_device_diagnostic_sessions_active_device
    ON device_diagnostic_sessions (tenant_id, device_id, expires_at DESC)
    WHERE status = 1;

CREATE TABLE device_diagnostic_traces (
    id uuid PRIMARY KEY,
    session_id uuid NOT NULL REFERENCES device_diagnostic_sessions (id) ON DELETE CASCADE,
    tenant_id uuid NOT NULL,
    device_id uuid NOT NULL,
    sequence bigint NOT NULL,
    operation_kind smallint NOT NULL,
    correlation_id varchar(128),
    point_ids text[] NOT NULL,
    request_frame jsonb,
    response_frame jsonb,
    decoded_payload text,
    transformed_payload text,
    duration_ms double precision NOT NULL,
    succeeded boolean NOT NULL,
    error_code varchar(200),
    error_message varchar(500),
    captured_at timestamptz NOT NULL,
    CONSTRAINT uq_device_diagnostic_traces_sequence UNIQUE (session_id, sequence),
    CONSTRAINT ck_device_diagnostic_traces_operation CHECK (operation_kind IN (1, 2, 3, 4)),
    CONSTRAINT ck_device_diagnostic_traces_duration CHECK (duration_ms >= 0 AND duration_ms <= 3600000)
);

CREATE INDEX ix_device_diagnostic_traces_session_sequence
    ON device_diagnostic_traces (session_id, sequence);
