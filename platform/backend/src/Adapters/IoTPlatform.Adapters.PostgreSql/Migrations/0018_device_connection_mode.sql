ALTER TABLE devices
    ADD COLUMN connection_mode smallint NULL;

UPDATE devices
SET connection_mode = CASE
    WHEN parent_device_id IS NULL THEN 1
    ELSE 2
END;

ALTER TABLE devices
    ALTER COLUMN connection_mode SET NOT NULL,
    ADD CONSTRAINT ck_devices_connection_mode CHECK (connection_mode IN (1, 2)),
    ADD CONSTRAINT ck_devices_child_connection_mode CHECK (
        parent_device_id IS NULL OR connection_mode = 2);
