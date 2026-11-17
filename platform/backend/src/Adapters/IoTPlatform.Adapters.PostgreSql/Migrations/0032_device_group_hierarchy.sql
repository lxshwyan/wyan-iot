ALTER TABLE device_groups
    ADD COLUMN parent_group_id uuid NULL;

ALTER TABLE device_groups
    ADD CONSTRAINT fk_device_groups_parent
    FOREIGN KEY (parent_group_id) REFERENCES device_groups (id) ON DELETE RESTRICT;

ALTER TABLE device_groups
    ADD CONSTRAINT ck_device_groups_parent_not_self CHECK (parent_group_id IS NULL OR parent_group_id <> id);

CREATE INDEX ix_device_groups_parent ON device_groups (tenant_id, parent_group_id, name);
