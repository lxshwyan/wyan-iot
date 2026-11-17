CREATE TABLE device_events (
    message_id varchar(200) NOT NULL,
    tenant_id uuid NOT NULL,
    device_id uuid NOT NULL,
    gateway_id uuid NULL,
    profile_id uuid NOT NULL,
    profile_version integer NOT NULL,
    event_type varchar(200) NOT NULL,
    payload_json jsonb NOT NULL,
    observed_at timestamp with time zone NOT NULL,
    received_at timestamp with time zone NOT NULL,
    sequence bigint NULL,
    quality smallint NOT NULL,
    source smallint NOT NULL,
    correlation_id varchar(200) NOT NULL,
    CONSTRAINT pk_device_events PRIMARY KEY (tenant_id, message_id),
    CONSTRAINT fk_device_events_device FOREIGN KEY (tenant_id, device_id)
        REFERENCES devices (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT ck_device_events_profile_version CHECK (profile_version > 0),
    CONSTRAINT ck_device_events_quality CHECK (quality BETWEEN 0 AND 3),
    CONSTRAINT ck_device_events_source CHECK (source BETWEEN 0 AND 4)
);

CREATE INDEX ix_device_events_query
    ON device_events (tenant_id, device_id, observed_at DESC, message_id DESC);
CREATE INDEX ix_device_events_type
    ON device_events (tenant_id, device_id, event_type, observed_at DESC);
CREATE INDEX ix_device_events_retention
    ON device_events (tenant_id, observed_at);
