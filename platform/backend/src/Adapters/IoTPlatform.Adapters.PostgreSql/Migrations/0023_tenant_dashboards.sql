CREATE TABLE tenant_dashboards (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL UNIQUE REFERENCES tenants (id) ON DELETE RESTRICT,
    name varchar(128) NOT NULL,
    widgets jsonb NOT NULL,
    revision bigint NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    CONSTRAINT ck_tenant_dashboards_widgets_array CHECK (jsonb_typeof(widgets) = 'array'),
    CONSTRAINT ck_tenant_dashboards_revision CHECK (revision > 0)
);
