CREATE TABLE data_sink_subscriptions (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    name varchar(128) NOT NULL,
    kind smallint NOT NULL,
    event_types text[] NOT NULL,
    protected_configuration text NOT NULL,
    status smallint NOT NULL,
    created_at timestamptz NOT NULL,
    CONSTRAINT ck_data_sink_subscriptions_kind CHECK (kind BETWEEN 1 AND 3),
    CONSTRAINT ck_data_sink_subscriptions_status CHECK (status BETWEEN 1 AND 2)
);

CREATE INDEX ix_data_sink_subscriptions_events ON data_sink_subscriptions USING gin (event_types);
CREATE INDEX ix_data_sink_subscriptions_tenant ON data_sink_subscriptions (tenant_id, name);

CREATE TABLE data_sink_deliveries (
    id uuid PRIMARY KEY,
    subscription_id uuid NOT NULL REFERENCES data_sink_subscriptions (id) ON DELETE RESTRICT,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    event_type varchar(128) NOT NULL,
    correlation_id varchar(200) NOT NULL,
    payload jsonb NOT NULL,
    status smallint NOT NULL,
    attempt_count integer NOT NULL,
    created_at timestamptz NOT NULL,
    next_attempt_at timestamptz NOT NULL,
    delivered_at timestamptz NULL,
    last_error varchar(1000) NULL,
    revision bigint NOT NULL,
    CONSTRAINT ck_data_sink_deliveries_status CHECK (status BETWEEN 1 AND 3),
    CONSTRAINT ck_data_sink_deliveries_attempt_count CHECK (attempt_count >= 0),
    CONSTRAINT ck_data_sink_deliveries_revision CHECK (revision > 0)
);

CREATE INDEX ix_data_sink_deliveries_due ON data_sink_deliveries (next_attempt_at) WHERE status = 1;
CREATE INDEX ix_data_sink_deliveries_tenant ON data_sink_deliveries (tenant_id, created_at DESC);
