CREATE TABLE product_profiles (
    id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    name varchar(128) NOT NULL,
    manufacturer varchar(128) NOT NULL,
    model varchar(128) NOT NULL,
    version integer NOT NULL,
    published boolean NOT NULL DEFAULT false,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_product_profiles PRIMARY KEY (id),
    CONSTRAINT uq_product_profiles_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT ck_product_profiles_version CHECK (version > 0)
);

CREATE UNIQUE INDEX uq_product_profiles_tenant_identity
    ON product_profiles (tenant_id, lower(manufacturer), lower(model), version);

CREATE INDEX ix_product_profiles_tenant_name
    ON product_profiles (tenant_id, name);

CREATE TABLE devices (
    id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    product_profile_id uuid NOT NULL,
    parent_device_id uuid NULL,
    name varchar(128) NOT NULL,
    external_id varchar(128) NOT NULL,
    created_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_devices PRIMARY KEY (id),
    CONSTRAINT uq_devices_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT ck_devices_parent_not_self CHECK (parent_device_id IS NULL OR parent_device_id <> id),
    CONSTRAINT fk_devices_product FOREIGN KEY (tenant_id, product_profile_id)
        REFERENCES product_profiles (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT fk_devices_parent FOREIGN KEY (tenant_id, parent_device_id)
        REFERENCES devices (tenant_id, id) ON DELETE RESTRICT
);

CREATE UNIQUE INDEX uq_devices_tenant_external_id
    ON devices (tenant_id, lower(external_id));

CREATE INDEX ix_devices_tenant_name
    ON devices (tenant_id, name);

CREATE INDEX ix_devices_tenant_parent
    ON devices (tenant_id, parent_device_id);
