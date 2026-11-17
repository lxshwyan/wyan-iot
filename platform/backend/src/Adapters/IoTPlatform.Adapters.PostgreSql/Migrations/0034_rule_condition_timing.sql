ALTER TABLE rule_evaluation_states
    ADD COLUMN match_started_at timestamp with time zone NULL,
    ADD COLUMN last_sample_at timestamp with time zone NULL;

ALTER TABLE rule_evaluation_states ADD CONSTRAINT ck_rule_sample_timing
    CHECK (match_started_at IS NULL OR (last_sample_at IS NOT NULL AND match_started_at <= last_sample_at));
