CREATE TABLE solution_packages (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    package_id varchar(100) NOT NULL,
    package_version varchar(50) NOT NULL,
    kind smallint NOT NULL,
    base_package_id varchar(100),
    base_package_version varchar(50),
    definition jsonb NOT NULL,
    digest_sha256 char(64) NOT NULL,
    created_by varchar(200) NOT NULL,
    created_at timestamptz NOT NULL,
    CONSTRAINT uq_solution_packages_version UNIQUE (tenant_id,package_id,package_version),
    CONSTRAINT ck_solution_packages_kind CHECK (kind IN (1,2)),
    CONSTRAINT ck_solution_packages_definition_object CHECK (jsonb_typeof(definition) = 'object'),
    CONSTRAINT ck_solution_packages_digest CHECK (digest_sha256 ~ '^[a-f0-9]{64}$'),
    CONSTRAINT ck_solution_packages_base CHECK (
        (kind = 1 AND base_package_id IS NULL AND base_package_version IS NULL)
        OR (kind = 2 AND base_package_id IS NOT NULL AND base_package_version IS NOT NULL)
    )
);

CREATE INDEX ix_solution_packages_tenant_created
    ON solution_packages (tenant_id,created_at DESC);

ALTER TABLE solution_installations
    ADD COLUMN upgraded_from_version varchar(50);
