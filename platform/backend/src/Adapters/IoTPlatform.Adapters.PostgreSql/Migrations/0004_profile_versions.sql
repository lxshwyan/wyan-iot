ALTER TABLE product_profiles
    ADD COLUMN profile_key uuid NULL,
    ADD COLUMN status smallint NULL,
    ADD COLUMN driver_id varchar(128) NULL,
    ADD COLUMN driver_version_range varchar(128) NULL,
    ADD COLUMN transport_config_schema text NULL,
    ADD COLUMN device_config_schema text NULL,
    ADD COLUMN properties_json text NULL,
    ADD COLUMN functions_json text NULL,
    ADD COLUMN events_json text NULL,
    ADD COLUMN widget_hints text NULL,
    ADD COLUMN platform_contract_range varchar(128) NULL,
    ADD COLUMN checksum varchar(64) NULL,
    ADD COLUMN published_at timestamp with time zone NULL,
    ADD COLUMN revision bigint NULL;

UPDATE product_profiles
SET profile_key = id,
    status = CASE WHEN published THEN 3 ELSE 1 END,
    driver_id = 'unassigned',
    driver_version_range = '*',
    transport_config_schema = '{}',
    device_config_schema = '{}',
    properties_json = '[]',
    functions_json = '[]',
    events_json = '[]',
    platform_contract_range = '1.x',
    revision = 1;

ALTER TABLE product_profiles
    ALTER COLUMN profile_key SET NOT NULL,
    ALTER COLUMN status SET NOT NULL,
    ALTER COLUMN driver_id SET NOT NULL,
    ALTER COLUMN driver_version_range SET NOT NULL,
    ALTER COLUMN transport_config_schema SET NOT NULL,
    ALTER COLUMN device_config_schema SET NOT NULL,
    ALTER COLUMN properties_json SET NOT NULL,
    ALTER COLUMN functions_json SET NOT NULL,
    ALTER COLUMN events_json SET NOT NULL,
    ALTER COLUMN platform_contract_range SET NOT NULL,
    ALTER COLUMN revision SET NOT NULL;

ALTER TABLE product_profiles
    ADD CONSTRAINT ck_product_profiles_status CHECK (status IN (1, 2, 3, 4)),
    ADD CONSTRAINT ck_product_profiles_revision CHECK (revision > 0),
    ADD CONSTRAINT ck_product_profiles_checksum CHECK (checksum IS NULL OR length(checksum) = 64);

CREATE UNIQUE INDEX uq_product_profiles_tenant_profile_version
    ON product_profiles (tenant_id, profile_key, version);

CREATE INDEX ix_product_profiles_profile_versions
    ON product_profiles (tenant_id, profile_key, version DESC);
