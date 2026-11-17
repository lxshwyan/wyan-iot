CREATE TABLE api_clients (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    name varchar(128) NOT NULL,
    secret_hash char(64) NOT NULL,
    scopes text[] NOT NULL,
    status smallint NOT NULL,
    created_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone NULL,
    CONSTRAINT ck_api_client_status CHECK (status IN (1,2)),
    CONSTRAINT ck_api_client_scopes CHECK (cardinality(scopes) BETWEEN 1 AND 20)
);

CREATE INDEX ix_api_clients_tenant ON api_clients (tenant_id, name);

CREATE TABLE api_access_tokens (
    id uuid PRIMARY KEY,
    client_id uuid NOT NULL REFERENCES api_clients (id) ON DELETE CASCADE,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE CASCADE,
    token_hash char(64) NOT NULL UNIQUE,
    scopes text[] NOT NULL,
    created_at timestamp with time zone NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone NULL,
    CONSTRAINT ck_api_token_expiry CHECK (expires_at > created_at)
);

CREATE INDEX ix_api_access_tokens_expiry ON api_access_tokens (expires_at);

CREATE TABLE webhook_subscriptions (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    name varchar(128) NOT NULL,
    endpoint text NOT NULL,
    event_types text[] NOT NULL,
    protected_signing_secret text NOT NULL,
    status smallint NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT ck_webhook_status CHECK (status IN (1,2)),
    CONSTRAINT ck_webhook_events CHECK (cardinality(event_types) BETWEEN 1 AND 32)
);

CREATE INDEX ix_webhook_subscriptions_events ON webhook_subscriptions USING gin (event_types);
CREATE INDEX ix_webhook_subscriptions_tenant ON webhook_subscriptions (tenant_id, name);

CREATE TABLE webhook_deliveries (
    id uuid PRIMARY KEY,
    subscription_id uuid NOT NULL REFERENCES webhook_subscriptions (id) ON DELETE RESTRICT,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    event_type varchar(128) NOT NULL,
    correlation_id varchar(200) NOT NULL,
    payload jsonb NOT NULL,
    status smallint NOT NULL,
    attempt_count integer NOT NULL,
    created_at timestamp with time zone NOT NULL,
    next_attempt_at timestamp with time zone NOT NULL,
    delivered_at timestamp with time zone NULL,
    last_error varchar(1000) NULL,
    revision bigint NOT NULL,
    CONSTRAINT ck_webhook_delivery_status CHECK (status IN (1,2,3)),
    CONSTRAINT ck_webhook_delivery_attempts CHECK (attempt_count >= 0),
    CONSTRAINT ck_webhook_delivery_revision CHECK (revision > 0)
);

CREATE INDEX ix_webhook_deliveries_due ON webhook_deliveries (next_attempt_at) WHERE status = 1;
CREATE INDEX ix_webhook_deliveries_tenant ON webhook_deliveries (tenant_id, created_at DESC);
