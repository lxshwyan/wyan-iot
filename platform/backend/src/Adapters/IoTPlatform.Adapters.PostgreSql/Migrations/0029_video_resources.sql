CREATE TABLE video_resources (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    name varchar(128) NOT NULL,
    kind smallint NOT NULL,
    device_id uuid,
    asset_node_id uuid,
    vendor varchar(128),
    model varchar(128),
    serial_number varchar(128),
    status smallint NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    revision bigint NOT NULL,
    CONSTRAINT uq_video_resources_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT uq_video_resources_tenant_name UNIQUE (tenant_id, name),
    CONSTRAINT fk_video_resources_device FOREIGN KEY (tenant_id, device_id)
        REFERENCES devices (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT fk_video_resources_asset_node FOREIGN KEY (tenant_id, asset_node_id)
        REFERENCES asset_nodes (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT ck_video_resources_kind CHECK (kind IN (1, 2)),
    CONSTRAINT ck_video_resources_status CHECK (status IN (1, 2)),
    CONSTRAINT ck_video_resources_revision CHECK (revision > 0)
);

CREATE TABLE video_channels (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    resource_id uuid NOT NULL,
    name varchar(128) NOT NULL,
    channel_code varchar(64) NOT NULL,
    media_node_id varchar(128) NOT NULL,
    stream_path varchar(128) NOT NULL UNIQUE,
    protected_source_uri text NOT NULL,
    source_label varchar(300) NOT NULL,
    recording_enabled boolean NOT NULL,
    status smallint NOT NULL,
    last_error varchar(500),
    last_synchronized_at timestamptz,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    revision bigint NOT NULL,
    CONSTRAINT uq_video_channels_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT uq_video_channels_resource_code UNIQUE (tenant_id, resource_id, channel_code),
    CONSTRAINT fk_video_channels_resource FOREIGN KEY (tenant_id, resource_id)
        REFERENCES video_resources (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT ck_video_channels_status CHECK (status IN (1, 2, 3, 4)),
    CONSTRAINT ck_video_channels_revision CHECK (revision > 0)
);

CREATE INDEX ix_video_channels_tenant_status
    ON video_channels (tenant_id, status, updated_at DESC);

CREATE TABLE video_recordings (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    channel_id uuid NOT NULL,
    started_at timestamptz NOT NULL,
    duration_seconds numeric(12, 3) NOT NULL,
    indexed_at timestamptz NOT NULL,
    CONSTRAINT uq_video_recordings_channel_start UNIQUE (tenant_id, channel_id, started_at),
    CONSTRAINT fk_video_recordings_channel FOREIGN KEY (tenant_id, channel_id)
        REFERENCES video_channels (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT ck_video_recordings_duration CHECK (duration_seconds > 0 AND duration_seconds <= 86400)
);

CREATE INDEX ix_video_recordings_channel_started
    ON video_recordings (tenant_id, channel_id, started_at DESC);

CREATE TABLE video_playback_grants (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    channel_id uuid NOT NULL,
    recording_id uuid REFERENCES video_recordings (id) ON DELETE CASCADE,
    subject_id varchar(200) NOT NULL,
    protocol smallint NOT NULL,
    token_hash char(64) NOT NULL UNIQUE,
    created_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    revoked_at timestamptz,
    CONSTRAINT fk_video_playback_grants_channel FOREIGN KEY (tenant_id, channel_id)
        REFERENCES video_channels (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT ck_video_playback_grants_protocol CHECK (protocol IN (1, 2, 3)),
    CONSTRAINT ck_video_playback_grants_recording CHECK (
        (protocol = 3 AND recording_id IS NOT NULL)
        OR (protocol IN (1, 2) AND recording_id IS NULL)),
    CONSTRAINT ck_video_playback_grants_time CHECK (expires_at > created_at AND expires_at <= created_at + interval '15 minutes')
);

CREATE INDEX ix_video_playback_grants_tenant_created
    ON video_playback_grants (tenant_id, created_at DESC);

CREATE INDEX ix_video_playback_grants_expiry
    ON video_playback_grants (expires_at);
