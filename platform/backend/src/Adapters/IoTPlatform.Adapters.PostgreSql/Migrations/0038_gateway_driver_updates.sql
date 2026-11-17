ALTER TABLE gateway_runtime_reports
    ADD COLUMN driver_updates_enabled boolean NOT NULL DEFAULT false,
    ADD COLUMN driver_update_tenant_ids uuid[] NOT NULL DEFAULT '{}';
