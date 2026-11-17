CREATE TABLE firmware_packages (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    product_profile_id uuid NOT NULL REFERENCES product_profiles (id) ON DELETE RESTRICT,
    name varchar(128) NOT NULL,
    version varchar(64) NOT NULL,
    download_uri text NOT NULL,
    sha256 char(64) NOT NULL,
    size_bytes bigint NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT uq_firmware_package_version UNIQUE (tenant_id, product_profile_id, version),
    CONSTRAINT ck_firmware_package_size CHECK (size_bytes BETWEEN 1 AND 10737418240)
);

CREATE INDEX ix_firmware_packages_tenant ON firmware_packages (tenant_id, created_at DESC);

CREATE TABLE maintenance_tasks (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    kind smallint NOT NULL,
    name varchar(128) NOT NULL,
    firmware_package_id uuid NULL REFERENCES firmware_packages (id) ON DELETE RESTRICT,
    device_ids uuid[] NOT NULL,
    command_type varchar(128) NOT NULL,
    parameters jsonb NOT NULL,
    max_concurrency integer NOT NULL,
    idempotency_key varchar(200) NOT NULL,
    command_batch_id uuid NULL REFERENCES batch_command_tasks (id) ON DELETE RESTRICT,
    status smallint NOT NULL,
    created_at timestamp with time zone NOT NULL,
    submitted_at timestamp with time zone NULL,
    revision bigint NOT NULL,
    CONSTRAINT uq_maintenance_task_idempotency UNIQUE (tenant_id, idempotency_key),
    CONSTRAINT ck_maintenance_task_kind CHECK (kind IN (1,2)),
    CONSTRAINT ck_maintenance_task_status CHECK (status IN (1,2,3)),
    CONSTRAINT ck_maintenance_task_targets CHECK (cardinality(device_ids) BETWEEN 1 AND 10000),
    CONSTRAINT ck_maintenance_task_concurrency CHECK (max_concurrency BETWEEN 1 AND 128),
    CONSTRAINT ck_maintenance_task_revision CHECK (revision > 0)
);

CREATE INDEX ix_maintenance_tasks_tenant ON maintenance_tasks (tenant_id, created_at DESC);
