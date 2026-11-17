CREATE TABLE device_groups (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    name varchar(128) NOT NULL,
    description varchar(500) NULL,
    created_at timestamp with time zone NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    revision bigint NOT NULL,
    CONSTRAINT uq_device_groups_tenant_name UNIQUE (tenant_id, name),
    CONSTRAINT ck_device_groups_revision CHECK (revision > 0)
);

CREATE INDEX ix_device_groups_tenant ON device_groups (tenant_id, name);

CREATE TABLE device_group_members (
    group_id uuid NOT NULL REFERENCES device_groups (id) ON DELETE CASCADE,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    device_id uuid NOT NULL REFERENCES devices (id) ON DELETE CASCADE,
    PRIMARY KEY (group_id, device_id)
);

CREATE INDEX ix_device_group_members_device ON device_group_members (tenant_id, device_id);

CREATE TABLE device_tags (
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    device_id uuid NOT NULL REFERENCES devices (id) ON DELETE CASCADE,
    tag_key varchar(64) NOT NULL,
    tag_value varchar(256) NOT NULL,
    updated_at timestamp with time zone NOT NULL,
    PRIMARY KEY (tenant_id, device_id, tag_key)
);

CREATE INDEX ix_device_tags_lookup ON device_tags (tenant_id, tag_key, tag_value);
