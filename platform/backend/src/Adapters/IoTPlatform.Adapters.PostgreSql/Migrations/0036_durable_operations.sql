CREATE TABLE platform_documents (
    id uuid NOT NULL,
    tenant_id uuid NOT NULL REFERENCES tenants(id),
    kind varchar(80) NOT NULL,
    name varchar(200) NOT NULL,
    state varchar(40) NOT NULL,
    due_at timestamptz,
    parent_id uuid,
    payload jsonb NOT NULL CHECK (jsonb_typeof(payload) = 'object'),
    revision bigint NOT NULL CHECK (revision > 0),
    updated_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, kind, id)
);
CREATE INDEX ix_platform_documents_list ON platform_documents(tenant_id,kind,updated_at DESC,id);
CREATE INDEX ix_platform_documents_due ON platform_documents(kind,due_at) WHERE due_at IS NOT NULL;
CREATE INDEX ix_platform_documents_parent ON platform_documents(tenant_id,kind,parent_id,updated_at DESC,id);
