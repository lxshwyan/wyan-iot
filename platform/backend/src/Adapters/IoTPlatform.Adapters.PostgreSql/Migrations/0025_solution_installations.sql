CREATE TABLE solution_installations (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    package_id varchar(100) NOT NULL,
    package_version varchar(50) NOT NULL,
    package_name varchar(200) NOT NULL,
    status smallint NOT NULL,
    resources jsonb NOT NULL DEFAULT '[]'::jsonb,
    last_error varchar(500),
    revision bigint NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    completed_at timestamptz,
    CONSTRAINT uq_solution_installations_package UNIQUE (tenant_id, package_id, package_version),
    CONSTRAINT ck_solution_installations_status CHECK (status IN (1, 2, 3)),
    CONSTRAINT ck_solution_installations_resources_array CHECK (jsonb_typeof(resources) = 'array'),
    CONSTRAINT ck_solution_installations_revision CHECK (revision > 0),
    CONSTRAINT ck_solution_installations_time_order CHECK (updated_at >= created_at)
);

CREATE INDEX ix_solution_installations_tenant_updated
    ON solution_installations (tenant_id, updated_at DESC);
