CREATE TABLE IF NOT EXISTS product_templates (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    name varchar(128) NOT NULL,
    category varchar(128) NOT NULL,
    description varchar(1000) NOT NULL,
    driver_id varchar(128) NOT NULL,
    driver_version_range varchar(128) NOT NULL,
    transport_config_schema text NOT NULL,
    device_config_schema text NOT NULL,
    properties_json text NOT NULL DEFAULT '[]',
    functions_json text NOT NULL DEFAULT '[]',
    events_json text NOT NULL DEFAULT '[]',
    widget_hints text NULL,
    platform_contract_range varchar(128) NOT NULL,
    revision bigint NOT NULL CHECK (revision > 0),
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_product_templates_tenant_name
    ON product_templates (tenant_id, lower(name));

CREATE INDEX IF NOT EXISTS ix_product_templates_tenant_updated
    ON product_templates (tenant_id, updated_at DESC);
