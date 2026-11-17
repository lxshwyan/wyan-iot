ALTER TABLE gateway_runtime_reports
    ADD COLUMN host_metrics jsonb NULL;

ALTER TABLE gateway_runtime_reports
    ADD CONSTRAINT ck_gateway_runtime_host_metrics_object
    CHECK (host_metrics IS NULL OR jsonb_typeof(host_metrics) = 'object');
