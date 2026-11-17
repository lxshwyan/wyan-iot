ALTER TABLE device_latest_values DROP CONSTRAINT ck_device_latest_source;
ALTER TABLE device_latest_values ADD CONSTRAINT ck_device_latest_source CHECK (source BETWEEN 0 AND 5);
ALTER TABLE telemetry_samples DROP CONSTRAINT ck_telemetry_source;
ALTER TABLE telemetry_samples ADD CONSTRAINT ck_telemetry_source CHECK (source BETWEEN 0 AND 5);
ALTER TABLE device_events DROP CONSTRAINT ck_device_events_source;
ALTER TABLE device_events ADD CONSTRAINT ck_device_events_source CHECK (source BETWEEN 0 AND 5);
