CREATE TABLE ProjectBaselineV0 (
    project_id TEXT NOT NULL PRIMARY KEY,
    schedule_version_id TEXT NOT NULL,
    source_origin_sha256 TEXT NOT NULL CHECK (
        length(source_origin_sha256) = 71
        AND substr(source_origin_sha256, 1, 7) = 'sha256:'
        AND substr(source_origin_sha256, 8) NOT GLOB '*[^0-9a-f]*'
    ),
    source_reference TEXT NOT NULL CHECK (length(trim(source_reference)) > 0),
    source_raw_bytes BLOB NOT NULL CHECK (length(source_raw_bytes) > 0),
    provenance_json TEXT NOT NULL CHECK (json_valid(provenance_json) = 1),
    registered_at_utc TEXT NOT NULL,
    UNIQUE (project_id, schedule_version_id),
    FOREIGN KEY (project_id, schedule_version_id)
        REFERENCES ScheduleVersions(project_id, schedule_version_id)
        ON UPDATE RESTRICT ON DELETE RESTRICT
);

CREATE TRIGGER TR_ProjectBaselineV0_NoReplace BEFORE INSERT ON ProjectBaselineV0
WHEN EXISTS (SELECT 1 FROM ProjectBaselineV0 WHERE project_id = NEW.project_id)
BEGIN SELECT RAISE(ABORT, 'ProjectBaselineV0 already registered for this project'); END;

CREATE TRIGGER TR_ProjectBaselineV0_NoUpdate BEFORE UPDATE ON ProjectBaselineV0
BEGIN SELECT RAISE(ABORT, 'ProjectBaselineV0 registration is immutable'); END;

CREATE TRIGGER TR_ProjectBaselineV0_NoDelete BEFORE DELETE ON ProjectBaselineV0
BEGIN SELECT RAISE(ABORT, 'ProjectBaselineV0 registration is immutable'); END;

PRAGMA user_version = 2;
