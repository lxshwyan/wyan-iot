CREATE TABLE identity_directory_entries (
    subject_id varchar(200) PRIMARY KEY,
    display_name varchar(200) NOT NULL,
    first_seen_at timestamptz NOT NULL,
    last_seen_at timestamptz NOT NULL,
    CONSTRAINT ck_identity_directory_seen_order CHECK (last_seen_at >= first_seen_at)
);

CREATE INDEX ix_identity_directory_last_seen
    ON identity_directory_entries (last_seen_at DESC);
