ALTER TABLE devices
    ADD COLUMN kind smallint NULL,
    ADD COLUMN lifecycle_status smallint NULL,
    ADD COLUMN transport_config text NULL,
    ADD COLUMN device_config text NULL,
    ADD COLUMN revision bigint NULL,
    ADD COLUMN activated_at timestamp with time zone NULL,
    ADD COLUMN decommissioned_at timestamp with time zone NULL;

UPDATE devices
SET kind = CASE WHEN parent_device_id IS NULL THEN 1 ELSE 3 END,
    lifecycle_status = 1,
    transport_config = '{}',
    device_config = '{}',
    revision = 1;

ALTER TABLE devices
    ALTER COLUMN kind SET NOT NULL,
    ALTER COLUMN lifecycle_status SET NOT NULL,
    ALTER COLUMN transport_config SET NOT NULL,
    ALTER COLUMN device_config SET NOT NULL,
    ALTER COLUMN revision SET NOT NULL,
    ADD CONSTRAINT ck_devices_kind CHECK (kind IN (1, 2, 3)),
    ADD CONSTRAINT ck_devices_lifecycle CHECK (lifecycle_status IN (1, 2, 3, 4)),
    ADD CONSTRAINT ck_devices_revision CHECK (revision > 0),
    ADD CONSTRAINT ck_devices_child_kind CHECK (
        (parent_device_id IS NULL AND kind IN (1, 2))
        OR (parent_device_id IS NOT NULL AND kind = 3));

CREATE TABLE device_credentials (
    id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    device_id uuid NOT NULL,
    type smallint NOT NULL,
    key_id varchar(128) NOT NULL,
    secret_hash varchar(64) NOT NULL,
    fingerprint varchar(16) NOT NULL,
    status smallint NOT NULL,
    expires_at timestamp with time zone NULL,
    revoked_at timestamp with time zone NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_device_credentials PRIMARY KEY (id),
    CONSTRAINT fk_device_credentials_device FOREIGN KEY (tenant_id, device_id)
        REFERENCES devices (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT ck_device_credentials_type CHECK (type IN (1, 2, 3)),
    CONSTRAINT ck_device_credentials_status CHECK (status IN (1, 2)),
    CONSTRAINT ck_device_credentials_hash CHECK (length(secret_hash) = 64),
    CONSTRAINT ck_device_credentials_fingerprint CHECK (length(fingerprint) = 16)
);

CREATE UNIQUE INDEX uq_device_credentials_active_key
    ON device_credentials (tenant_id, device_id, lower(key_id))
    WHERE status = 1;

CREATE INDEX ix_device_credentials_device
    ON device_credentials (tenant_id, device_id, status);

CREATE TABLE device_connection_states (
    tenant_id uuid NOT NULL,
    device_id uuid NOT NULL,
    connectivity smallint NOT NULL,
    session_id varchar(128) NULL,
    last_seen_at timestamp with time zone NULL,
    updated_at timestamp with time zone NOT NULL,
    version bigint NOT NULL,
    CONSTRAINT pk_device_connection_states PRIMARY KEY (tenant_id, device_id),
    CONSTRAINT fk_device_connection_states_device FOREIGN KEY (tenant_id, device_id)
        REFERENCES devices (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT ck_device_connection_connectivity CHECK (connectivity IN (1, 2, 3)),
    CONSTRAINT ck_device_connection_version CHECK (version > 0)
);

CREATE INDEX ix_device_connection_states_connectivity
    ON device_connection_states (tenant_id, connectivity, updated_at DESC);
