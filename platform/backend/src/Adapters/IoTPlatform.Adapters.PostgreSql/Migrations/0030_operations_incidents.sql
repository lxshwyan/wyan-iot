CREATE TABLE operations_responder_groups (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    name varchar(128) NOT NULL,
    member_subject_ids jsonb NOT NULL,
    enabled boolean NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    revision bigint NOT NULL,
    CONSTRAINT uq_operations_responder_groups_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT uq_operations_responder_groups_name UNIQUE (tenant_id, name),
    CONSTRAINT ck_operations_responder_groups_members CHECK (jsonb_typeof(member_subject_ids) = 'array' AND jsonb_array_length(member_subject_ids) BETWEEN 1 AND 50),
    CONSTRAINT ck_operations_responder_groups_revision CHECK (revision > 0)
);

CREATE TABLE operations_escalation_policies (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    name varchar(128) NOT NULL,
    minimum_severity smallint NOT NULL,
    stages jsonb NOT NULL,
    auto_create_work_order boolean NOT NULL,
    enabled boolean NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    revision bigint NOT NULL,
    CONSTRAINT uq_operations_escalation_policies_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT uq_operations_escalation_policies_name UNIQUE (tenant_id, name),
    CONSTRAINT ck_operations_escalation_policies_severity CHECK (minimum_severity IN (1, 2, 3)),
    CONSTRAINT ck_operations_escalation_policies_stages CHECK (jsonb_typeof(stages) = 'array' AND jsonb_array_length(stages) BETWEEN 1 AND 3),
    CONSTRAINT ck_operations_escalation_policies_revision CHECK (revision > 0)
);

CREATE TABLE operations_alarm_incidents (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    alarm_id uuid NOT NULL REFERENCES alarms (id) ON DELETE RESTRICT,
    device_id uuid NOT NULL,
    policy_id uuid NOT NULL,
    severity smallint NOT NULL,
    alarm_type varchar(128) NOT NULL,
    summary varchar(500) NOT NULL,
    correlation_id varchar(200) NOT NULL,
    status smallint NOT NULL,
    current_stage integer NOT NULL,
    first_occurred_at timestamptz NOT NULL,
    last_occurred_at timestamptz NOT NULL,
    next_escalation_at timestamptz,
    acknowledged_at timestamptz,
    acknowledged_by varchar(200),
    recovered_at timestamptz,
    closed_at timestamptz,
    work_order_id uuid,
    revision bigint NOT NULL,
    CONSTRAINT uq_operations_alarm_incidents_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT uq_operations_alarm_incidents_alarm UNIQUE (tenant_id, alarm_id),
    CONSTRAINT fk_operations_alarm_incidents_device FOREIGN KEY (tenant_id, device_id) REFERENCES devices (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT fk_operations_alarm_incidents_policy FOREIGN KEY (tenant_id, policy_id) REFERENCES operations_escalation_policies (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT ck_operations_alarm_incidents_severity CHECK (severity IN (1, 2, 3)),
    CONSTRAINT ck_operations_alarm_incidents_status CHECK (status IN (1, 2, 3, 4, 5)),
    CONSTRAINT ck_operations_alarm_incidents_stage CHECK (current_stage BETWEEN 1 AND 3),
    CONSTRAINT ck_operations_alarm_incidents_revision CHECK (revision > 0)
);

CREATE INDEX ix_operations_alarm_incidents_due
    ON operations_alarm_incidents (next_escalation_at)
    WHERE status = 1 AND next_escalation_at IS NOT NULL;

CREATE TABLE operations_notifications (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    incident_id uuid NOT NULL,
    alarm_id uuid NOT NULL REFERENCES alarms (id) ON DELETE RESTRICT,
    responder_group_id uuid NOT NULL,
    recipient_subject_id varchar(200) NOT NULL,
    stage integer NOT NULL,
    title varchar(256) NOT NULL,
    body varchar(500) NOT NULL,
    deduplication_key varchar(500) NOT NULL UNIQUE,
    created_at timestamptz NOT NULL,
    delivered_at timestamptz NOT NULL,
    read_at timestamptz,
    CONSTRAINT fk_operations_notifications_incident FOREIGN KEY (tenant_id, incident_id) REFERENCES operations_alarm_incidents (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_operations_notifications_group FOREIGN KEY (tenant_id, responder_group_id) REFERENCES operations_responder_groups (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT ck_operations_notifications_stage CHECK (stage BETWEEN 1 AND 3)
);

CREATE INDEX ix_operations_notifications_recipient
    ON operations_notifications (tenant_id, recipient_subject_id, created_at DESC);

CREATE TABLE operations_work_orders (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    alarm_id uuid NOT NULL REFERENCES alarms (id) ON DELETE RESTRICT,
    incident_id uuid,
    number varchar(32) NOT NULL,
    title varchar(160) NOT NULL,
    description varchar(2000) NOT NULL,
    priority smallint NOT NULL,
    status smallint NOT NULL,
    assigned_to varchar(200),
    created_by varchar(200) NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    accepted_at timestamptz,
    started_at timestamptz,
    verification_requested_at timestamptz,
    closed_at timestamptz,
    resolution varchar(2000),
    revision bigint NOT NULL,
    CONSTRAINT uq_operations_work_orders_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT uq_operations_work_orders_alarm UNIQUE (tenant_id, alarm_id),
    CONSTRAINT uq_operations_work_orders_number UNIQUE (tenant_id, number),
    CONSTRAINT fk_operations_work_orders_incident FOREIGN KEY (tenant_id, incident_id) REFERENCES operations_alarm_incidents (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT ck_operations_work_orders_priority CHECK (priority IN (1, 2, 3, 4)),
    CONSTRAINT ck_operations_work_orders_status CHECK (status IN (1, 2, 3, 4, 5, 6)),
    CONSTRAINT ck_operations_work_orders_revision CHECK (revision > 0)
);

ALTER TABLE operations_alarm_incidents
    ADD CONSTRAINT fk_operations_alarm_incidents_work_order
    FOREIGN KEY (tenant_id, work_order_id) REFERENCES operations_work_orders (tenant_id, id) ON DELETE RESTRICT;

CREATE INDEX ix_operations_work_orders_tenant_status
    ON operations_work_orders (tenant_id, status, updated_at DESC);

CREATE TABLE operations_work_order_activities (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
    work_order_id uuid NOT NULL,
    action varchar(64) NOT NULL,
    actor varchar(200) NOT NULL,
    comment varchar(2000),
    status smallint NOT NULL,
    created_at timestamptz NOT NULL,
    CONSTRAINT fk_operations_work_order_activities_order FOREIGN KEY (tenant_id, work_order_id) REFERENCES operations_work_orders (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT ck_operations_work_order_activities_status CHECK (status IN (1, 2, 3, 4, 5, 6))
);

CREATE INDEX ix_operations_work_order_activities_order
    ON operations_work_order_activities (tenant_id, work_order_id, created_at);
