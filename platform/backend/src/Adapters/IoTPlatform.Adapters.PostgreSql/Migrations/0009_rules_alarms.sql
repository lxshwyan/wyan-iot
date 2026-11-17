CREATE TABLE automation_rules (
    id uuid NOT NULL,
    rule_key uuid NOT NULL,
    tenant_id uuid NOT NULL,
    name varchar(200) NOT NULL,
    version integer NOT NULL,
    status smallint NOT NULL,
    alarm_type varchar(128) NOT NULL,
    severity smallint NOT NULL,
    condition_json jsonb NOT NULL,
    cooldown_seconds integer NOT NULL,
    maximum_triggers_per_hour integer NOT NULL,
    linkage_json jsonb NULL,
    created_at timestamp with time zone NOT NULL,
    published_at timestamp with time zone NULL,
    CONSTRAINT pk_automation_rules PRIMARY KEY (id),
    CONSTRAINT fk_automation_rules_tenant FOREIGN KEY (tenant_id) REFERENCES tenants (id) ON DELETE RESTRICT,
    CONSTRAINT uq_automation_rule_version UNIQUE (tenant_id, rule_key, version),
    CONSTRAINT ck_automation_rule_version CHECK (version > 0),
    CONSTRAINT ck_automation_rule_status CHECK (status IN (1,2,3)),
    CONSTRAINT ck_automation_rule_severity CHECK (severity IN (1,2,3)),
    CONSTRAINT ck_automation_rule_limits CHECK (cooldown_seconds BETWEEN 0 AND 86400 AND maximum_triggers_per_hour BETWEEN 1 AND 100000)
);

CREATE UNIQUE INDEX uq_automation_rule_published
    ON automation_rules (tenant_id, rule_key) WHERE status = 2;
CREATE INDEX ix_automation_rules_tenant_status ON automation_rules (tenant_id, status);

CREATE OR REPLACE FUNCTION protect_published_automation_rule()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.status = 2 THEN
            RAISE EXCEPTION 'published automation rule is immutable' USING ERRCODE = '55000';
        END IF;
        RETURN OLD;
    END IF;

    IF OLD.status = 2 THEN
        IF NEW.status = 3
           AND NEW.id = OLD.id AND NEW.rule_key = OLD.rule_key AND NEW.tenant_id = OLD.tenant_id
           AND NEW.name = OLD.name AND NEW.version = OLD.version AND NEW.alarm_type = OLD.alarm_type
           AND NEW.severity = OLD.severity AND NEW.condition_json = OLD.condition_json
           AND NEW.cooldown_seconds = OLD.cooldown_seconds
           AND NEW.maximum_triggers_per_hour = OLD.maximum_triggers_per_hour
           AND NEW.linkage_json IS NOT DISTINCT FROM OLD.linkage_json
           AND NEW.created_at = OLD.created_at AND NEW.published_at = OLD.published_at THEN
            RETURN NEW;
        END IF;
        RAISE EXCEPTION 'published automation rule is immutable' USING ERRCODE = '55000';
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_protect_published_automation_rule
BEFORE UPDATE OR DELETE ON automation_rules
FOR EACH ROW EXECUTE FUNCTION protect_published_automation_rule();

CREATE TABLE rule_evaluation_states (
    rule_id uuid NOT NULL,
    device_id uuid NOT NULL,
    consecutive_matches integer NOT NULL,
    last_triggered_at timestamp with time zone NULL,
    hour_window_start timestamp with time zone NOT NULL,
    hour_trigger_count integer NOT NULL,
    last_correlation_id varchar(200) NULL,
    revision bigint NOT NULL,
    CONSTRAINT pk_rule_evaluation_states PRIMARY KEY (rule_id, device_id),
    CONSTRAINT fk_rule_evaluation_state_rule FOREIGN KEY (rule_id) REFERENCES automation_rules (id) ON DELETE CASCADE,
    CONSTRAINT ck_rule_evaluation_counts CHECK (consecutive_matches >= 0 AND hour_trigger_count >= 0 AND revision >= 0)
);

CREATE TABLE alarms (
    id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    rule_id uuid NOT NULL,
    device_id uuid NOT NULL,
    alarm_type varchar(128) NOT NULL,
    severity smallint NOT NULL,
    status smallint NOT NULL,
    message text NOT NULL,
    correlation_id varchar(200) NOT NULL,
    occurrence_count integer NOT NULL,
    first_occurred_at timestamp with time zone NOT NULL,
    last_occurred_at timestamp with time zone NOT NULL,
    acknowledged_at timestamp with time zone NULL,
    acknowledged_by varchar(200) NULL,
    recovered_at timestamp with time zone NULL,
    closed_at timestamp with time zone NULL,
    CONSTRAINT pk_alarms PRIMARY KEY (id),
    CONSTRAINT fk_alarms_rule FOREIGN KEY (rule_id) REFERENCES automation_rules (id) ON DELETE RESTRICT,
    CONSTRAINT fk_alarms_device FOREIGN KEY (tenant_id, device_id) REFERENCES devices (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT ck_alarms_severity CHECK (severity IN (1,2,3)),
    CONSTRAINT ck_alarms_status CHECK (status IN (1,2,3,4)),
    CONSTRAINT ck_alarms_occurrences CHECK (occurrence_count > 0)
);

CREATE UNIQUE INDEX uq_alarms_open_rule_device ON alarms (tenant_id, rule_id, device_id) WHERE status IN (1,2);
CREATE INDEX ix_alarms_tenant_status_time ON alarms (tenant_id, status, last_occurred_at DESC);
