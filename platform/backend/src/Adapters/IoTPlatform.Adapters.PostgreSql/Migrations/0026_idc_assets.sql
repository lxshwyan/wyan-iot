CREATE TABLE asset_catalogues (
    tenant_id uuid PRIMARY KEY REFERENCES tenants (id) ON DELETE RESTRICT,
    revision bigint NOT NULL DEFAULT 0,
    CONSTRAINT ck_asset_catalogues_revision CHECK (revision >= 0)
);

CREATE TABLE asset_nodes (
    id uuid NOT NULL,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    parent_id uuid,
    kind smallint NOT NULL,
    code varchar(64) NOT NULL,
    name varchar(128) NOT NULL,
    description varchar(500),
    rack_units integer,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    revision bigint NOT NULL,
    CONSTRAINT pk_asset_nodes PRIMARY KEY (id),
    CONSTRAINT uq_asset_nodes_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT fk_asset_nodes_parent FOREIGN KEY (tenant_id, parent_id)
        REFERENCES asset_nodes (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT ck_asset_nodes_kind CHECK (kind IN (1, 2, 3)),
    CONSTRAINT ck_asset_nodes_rack_units CHECK (
        (kind = 3 AND rack_units BETWEEN 1 AND 60)
        OR (kind IN (1, 2) AND rack_units IS NULL)
    ),
    CONSTRAINT ck_asset_nodes_revision CHECK (revision > 0),
    CONSTRAINT ck_asset_nodes_time_order CHECK (updated_at >= created_at)
);

CREATE UNIQUE INDEX uq_asset_nodes_tenant_code
    ON asset_nodes (tenant_id, lower(code));

CREATE INDEX ix_asset_nodes_tenant_parent
    ON asset_nodes (tenant_id, parent_id, kind, code);

CREATE TABLE asset_placements (
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    device_id uuid NOT NULL,
    node_id uuid NOT NULL,
    start_unit integer,
    unit_height integer,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    revision bigint NOT NULL,
    CONSTRAINT pk_asset_placements PRIMARY KEY (tenant_id, device_id),
    CONSTRAINT fk_asset_placements_device FOREIGN KEY (tenant_id, device_id)
        REFERENCES devices (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_asset_placements_node FOREIGN KEY (tenant_id, node_id)
        REFERENCES asset_nodes (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT ck_asset_placements_position CHECK (
        (start_unit IS NULL AND unit_height IS NULL)
        OR (start_unit > 0 AND unit_height > 0)
    ),
    CONSTRAINT ck_asset_placements_revision CHECK (revision > 0),
    CONSTRAINT ck_asset_placements_time_order CHECK (updated_at >= created_at)
);

CREATE INDEX ix_asset_placements_tenant_node
    ON asset_placements (tenant_id, node_id, start_unit);

CREATE TABLE asset_import_plans (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    status smallint NOT NULL,
    expected_catalogue_revision bigint NOT NULL,
    payload jsonb NOT NULL,
    created_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    completed_at timestamptz,
    CONSTRAINT ck_asset_import_plans_status CHECK (status IN (1, 2)),
    CONSTRAINT ck_asset_import_plans_revision CHECK (expected_catalogue_revision >= 0),
    CONSTRAINT ck_asset_import_plans_time_order CHECK (expires_at > created_at),
    CONSTRAINT ck_asset_import_plans_payload_object CHECK (jsonb_typeof(payload) = 'object')
);

CREATE INDEX ix_asset_import_plans_tenant_created
    ON asset_import_plans (tenant_id, created_at DESC);
