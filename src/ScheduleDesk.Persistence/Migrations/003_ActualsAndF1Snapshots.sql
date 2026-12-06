CREATE TABLE PendingE1Facts (
    fact_id TEXT NOT NULL PRIMARY KEY,
    project_id TEXT NOT NULL,
    v0_schedule_version_id TEXT NOT NULL,
    task_id TEXT NOT NULL,
    fact_state TEXT NOT NULL CHECK (fact_state IN ('Pending', 'Confirmed', 'Rejected')),
    activity_status TEXT NOT NULL CHECK (activity_status IN ('NotStarted', 'InProgress', 'Completed')),
    actual_start_utc TEXT NULL,
    actual_finish_utc TEXT NULL,
    remaining_duration_seconds INTEGER NOT NULL CHECK (remaining_duration_seconds >= 0),
    partial_handover_flag INTEGER NOT NULL DEFAULT 0 CHECK (partial_handover_flag IN (0, 1)),
    observed_at_utc TEXT NOT NULL,
    reported_at_utc TEXT NOT NULL,
    confirmed_by TEXT NULL,
    confirmed_at_utc TEXT NULL,
    rejection_reason TEXT NULL,
    FOREIGN KEY (project_id, v0_schedule_version_id)
        REFERENCES ProjectBaselineV0(project_id, schedule_version_id)
        ON UPDATE RESTRICT ON DELETE RESTRICT
);

CREATE INDEX IX_PendingE1Facts_ProjectState ON PendingE1Facts(project_id, fact_state, observed_at_utc);

CREATE TABLE F1WeeklySnapshots (
    f1_snapshot_id TEXT NOT NULL PRIMARY KEY,
    project_id TEXT NOT NULL,
    v0_schedule_version_id TEXT NOT NULL,
    cycle_number INTEGER NOT NULL CHECK (cycle_number >= 1),
    revision_number INTEGER NOT NULL DEFAULT 1 CHECK (revision_number >= 1),
    cutoff_utc TEXT NOT NULL,
    data_date_utc TEXT NOT NULL,
    time_zone_id TEXT NOT NULL CHECK (length(trim(time_zone_id)) > 0),
    utc_offset_minutes INTEGER NOT NULL,
    approved_by TEXT NOT NULL CHECK (length(trim(approved_by)) > 0),
    approved_at_utc TEXT NOT NULL,
    confirmed_fact_ids_json TEXT NOT NULL CHECK (json_valid(confirmed_fact_ids_json) = 1),
    canonical_input_json TEXT NOT NULL CHECK (json_valid(canonical_input_json) = 1),
    input_overlay_sha256 TEXT NOT NULL CHECK (
        length(input_overlay_sha256) = 71
        AND substr(input_overlay_sha256, 1, 7) = 'sha256:'
        AND substr(input_overlay_sha256, 8) NOT GLOB '*[^0-9a-f]*'
    ),
    result_json TEXT NOT NULL CHECK (json_valid(result_json) = 1),
    core_output_hash TEXT NOT NULL CHECK (
        length(core_output_hash) = 71
        AND substr(core_output_hash, 1, 7) = 'sha256:'
        AND substr(core_output_hash, 8) NOT GLOB '*[^0-9a-f]*'
    ),
    prior_f1_snapshot_id TEXT NULL,
    UNIQUE (project_id, cycle_number, revision_number),
    FOREIGN KEY (project_id, v0_schedule_version_id)
        REFERENCES ProjectBaselineV0(project_id, schedule_version_id)
        ON UPDATE RESTRICT ON DELETE RESTRICT,
    FOREIGN KEY (prior_f1_snapshot_id)
        REFERENCES F1WeeklySnapshots(f1_snapshot_id)
        ON UPDATE RESTRICT ON DELETE RESTRICT
);

CREATE TRIGGER TR_F1WeeklySnapshots_NoReplace BEFORE INSERT ON F1WeeklySnapshots
WHEN EXISTS (SELECT 1 FROM F1WeeklySnapshots WHERE f1_snapshot_id = NEW.f1_snapshot_id OR (project_id = NEW.project_id AND cycle_number = NEW.cycle_number AND revision_number = NEW.revision_number))
BEGIN SELECT RAISE(ABORT, 'F1WeeklySnapshots records are immutable and cannot be replaced'); END;

CREATE TRIGGER TR_F1WeeklySnapshots_NoUpdate BEFORE UPDATE ON F1WeeklySnapshots
BEGIN SELECT RAISE(ABORT, 'F1WeeklySnapshots records are immutable'); END;

CREATE TRIGGER TR_F1WeeklySnapshots_NoDelete BEFORE DELETE ON F1WeeklySnapshots
BEGIN SELECT RAISE(ABORT, 'F1WeeklySnapshots records are immutable'); END;

PRAGMA user_version = 3;
