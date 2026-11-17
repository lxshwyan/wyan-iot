CREATE TABLE ingested_device_messages (
    tenant_id uuid NOT NULL,
    message_id varchar(200) NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_ingested_device_messages PRIMARY KEY (tenant_id, message_id)
);

CREATE INDEX ix_ingested_device_messages_expiry ON ingested_device_messages (expires_at);

CREATE TABLE device_latest_values (
    tenant_id uuid NOT NULL,
    device_id uuid NOT NULL,
    point_id varchar(200) NOT NULL,
    value_json jsonb NOT NULL,
    observed_at timestamp with time zone NOT NULL,
    received_at timestamp with time zone NOT NULL,
    sequence bigint NULL,
    quality smallint NOT NULL,
    source smallint NOT NULL,
    message_id varchar(200) NOT NULL,
    CONSTRAINT pk_device_latest_values PRIMARY KEY (tenant_id, device_id, point_id),
    CONSTRAINT fk_device_latest_values_device FOREIGN KEY (tenant_id, device_id)
        REFERENCES devices (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT ck_device_latest_quality CHECK (quality BETWEEN 0 AND 3),
    CONSTRAINT ck_device_latest_source CHECK (source BETWEEN 0 AND 4)
);

CREATE INDEX ix_device_latest_values_observed ON device_latest_values (tenant_id, device_id, observed_at DESC);

CREATE TABLE device_shadows (
    tenant_id uuid NOT NULL,
    device_id uuid NOT NULL,
    desired_json jsonb NOT NULL DEFAULT '{}',
    desired_version bigint NOT NULL DEFAULT 0,
    reported_json jsonb NOT NULL DEFAULT '{}',
    reported_version bigint NOT NULL DEFAULT 0,
    updated_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_device_shadows PRIMARY KEY (tenant_id, device_id),
    CONSTRAINT fk_device_shadows_device FOREIGN KEY (tenant_id, device_id)
        REFERENCES devices (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT ck_device_shadow_versions CHECK (desired_version >= 0 AND reported_version >= 0)
);

CREATE TABLE telemetry_samples (
    message_id varchar(200) NOT NULL,
    tenant_id uuid NOT NULL,
    device_id uuid NOT NULL,
    gateway_id uuid NULL,
    profile_id uuid NOT NULL,
    profile_version integer NOT NULL,
    point_id varchar(200) NOT NULL,
    value_json jsonb NOT NULL,
    observed_at timestamp with time zone NOT NULL,
    received_at timestamp with time zone NOT NULL,
    sequence bigint NULL,
    quality smallint NOT NULL,
    source smallint NOT NULL,
    correlation_id varchar(200) NOT NULL,
    is_late boolean NOT NULL,
    CONSTRAINT ck_telemetry_profile_version CHECK (profile_version > 0),
    CONSTRAINT ck_telemetry_quality CHECK (quality BETWEEN 0 AND 3),
    CONSTRAINT ck_telemetry_source CHECK (source BETWEEN 0 AND 4)
) PARTITION BY RANGE (observed_at);

CREATE TABLE telemetry_samples_default PARTITION OF telemetry_samples DEFAULT;

CREATE INDEX ix_telemetry_samples_query
    ON telemetry_samples (tenant_id, device_id, point_id, observed_at, message_id);
CREATE INDEX ix_telemetry_samples_retention
    ON telemetry_samples (tenant_id, observed_at);
