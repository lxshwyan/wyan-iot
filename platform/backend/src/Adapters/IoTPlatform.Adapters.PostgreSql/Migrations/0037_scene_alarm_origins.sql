ALTER TABLE alarms ALTER COLUMN rule_id DROP NOT NULL;
ALTER TABLE alarms ADD COLUMN scene_id uuid;
ALTER TABLE alarms ADD COLUMN scene_kind varchar(80) GENERATED ALWAYS AS
    (CASE WHEN scene_id IS NOT NULL THEN 'automation-scene'::varchar(80) END) STORED;
ALTER TABLE alarms ADD CONSTRAINT ck_alarm_origin CHECK ((rule_id IS NULL) <> (scene_id IS NULL));
ALTER TABLE alarms ADD CONSTRAINT fk_alarm_scene FOREIGN KEY (tenant_id,scene_kind,scene_id)
    REFERENCES platform_documents(tenant_id,kind,id) ON DELETE RESTRICT;
CREATE UNIQUE INDEX uq_alarms_open_scene_device ON alarms(tenant_id,scene_id,device_id)
    WHERE scene_id IS NOT NULL AND status IN (1,2);
