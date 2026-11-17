CREATE TABLE tenants (
    id uuid NOT NULL,
    name varchar(128) NOT NULL,
    status smallint NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_tenants PRIMARY KEY (id),
    CONSTRAINT ck_tenants_status CHECK (status IN (1, 2))
);

CREATE UNIQUE INDEX uq_tenants_name ON tenants (lower(name));

INSERT INTO tenants (id, name, status, created_at)
SELECT tenant_id, 'Migrated tenant ' || left(tenant_id::text, 8), 1, min(created_at)
FROM (
    SELECT tenant_id, created_at FROM product_profiles
    UNION ALL
    SELECT tenant_id, created_at FROM devices
) existing_tenants
GROUP BY tenant_id
ON CONFLICT (id) DO NOTHING;

ALTER TABLE product_profiles
    ADD CONSTRAINT fk_product_profiles_tenant
    FOREIGN KEY (tenant_id) REFERENCES tenants (id) ON DELETE RESTRICT;

ALTER TABLE devices
    ADD CONSTRAINT fk_devices_tenant
    FOREIGN KEY (tenant_id) REFERENCES tenants (id) ON DELETE RESTRICT;

CREATE TABLE tenant_memberships (
    tenant_id uuid NOT NULL,
    subject_id varchar(200) NOT NULL,
    role smallint NOT NULL,
    active boolean NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_tenant_memberships PRIMARY KEY (tenant_id, subject_id),
    CONSTRAINT fk_tenant_memberships_tenant FOREIGN KEY (tenant_id)
        REFERENCES tenants (id) ON DELETE RESTRICT,
    CONSTRAINT ck_tenant_memberships_role CHECK (role IN (1, 2, 3, 4))
);

CREATE INDEX ix_tenant_memberships_subject
    ON tenant_memberships (subject_id, active);

CREATE TABLE resource_grants (
    id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    subject_id varchar(200) NOT NULL,
    resource_type varchar(200) NOT NULL,
    resource_id uuid NULL,
    action varchar(200) NOT NULL,
    effect smallint NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_resource_grants PRIMARY KEY (id),
    CONSTRAINT fk_resource_grants_membership FOREIGN KEY (tenant_id, subject_id)
        REFERENCES tenant_memberships (tenant_id, subject_id) ON DELETE CASCADE,
    CONSTRAINT ck_resource_grants_effect CHECK (effect IN (1, 2))
);

CREATE INDEX ix_resource_grants_lookup
    ON resource_grants (tenant_id, subject_id, action, resource_type, resource_id);

CREATE TABLE audit_events (
    id uuid NOT NULL,
    tenant_id uuid NULL,
    actor_subject_id varchar(200) NOT NULL,
    action varchar(200) NOT NULL,
    resource_type varchar(100) NOT NULL,
    resource_id uuid NULL,
    outcome smallint NOT NULL,
    trace_id varchar(128) NOT NULL,
    source_ip varchar(64) NULL,
    summary varchar(500) NULL,
    occurred_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_audit_events PRIMARY KEY (id),
    CONSTRAINT fk_audit_events_tenant FOREIGN KEY (tenant_id)
        REFERENCES tenants (id) ON DELETE RESTRICT,
    CONSTRAINT ck_audit_events_outcome CHECK (outcome IN (1, 2, 3))
);

CREATE INDEX ix_audit_events_tenant_time
    ON audit_events (tenant_id, occurred_at DESC);

CREATE INDEX ix_audit_events_trace
    ON audit_events (trace_id);
