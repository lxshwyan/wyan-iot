CREATE TABLE gateway_runtime_reports (
    gateway_id varchar(128) PRIMARY KEY,
    started_at timestamp with time zone NOT NULL,
    heartbeat_at timestamp with time zone NOT NULL,
    manifests jsonb NOT NULL,
    instances jsonb NOT NULL,
    CONSTRAINT ck_gateway_runtime_manifests_array CHECK (jsonb_typeof(manifests) = 'array'),
    CONSTRAINT ck_gateway_runtime_instances_array CHECK (jsonb_typeof(instances) = 'array')
);

CREATE INDEX ix_gateway_runtime_reports_heartbeat
    ON gateway_runtime_reports (heartbeat_at DESC);
