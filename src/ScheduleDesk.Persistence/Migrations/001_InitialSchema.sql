CREATE TABLE Projects (
    project_id TEXT NOT NULL PRIMARY KEY,
    name TEXT NOT NULL CHECK (length(trim(name)) > 0),
    data_origin TEXT NOT NULL CHECK (data_origin = 'Synthetic/Test'),
    created_at_utc TEXT NOT NULL
);

CREATE TABLE ScheduleVersions (
    schedule_version_id TEXT NOT NULL PRIMARY KEY,
    project_id TEXT NOT NULL,
    name TEXT NOT NULL CHECK (length(trim(name)) > 0),
    source_schema_version TEXT NOT NULL CHECK (length(trim(source_schema_version)) > 0),
    source_reference TEXT NOT NULL CHECK (length(trim(source_reference)) > 0),
    request_json TEXT NOT NULL CHECK (json_valid(request_json) = 1),
    request_content_sha256 TEXT NOT NULL CHECK (request_content_sha256 GLOB 'sha256:[0-9a-f]*'),
    lifecycle_state TEXT NOT NULL DEFAULT 'Committed' CHECK (lifecycle_state = 'Committed'),
    created_at_utc TEXT NOT NULL,
    UNIQUE (project_id, schedule_version_id),
    FOREIGN KEY (project_id) REFERENCES Projects(project_id) ON UPDATE RESTRICT ON DELETE RESTRICT
);
CREATE INDEX IX_ScheduleVersions_Project ON ScheduleVersions(project_id, created_at_utc, schedule_version_id);
CREATE TRIGGER TR_ScheduleVersions_NoUpdate BEFORE UPDATE ON ScheduleVersions
BEGIN SELECT RAISE(ABORT, 'ScheduleVersion snapshots are immutable'); END;
CREATE TRIGGER TR_ScheduleVersions_NoDelete BEFORE DELETE ON ScheduleVersions
BEGIN SELECT RAISE(ABORT, 'ScheduleVersion snapshots are immutable'); END;

CREATE TABLE CalculationRuns (
    run_id TEXT NOT NULL PRIMARY KEY,
    project_id TEXT NOT NULL,
    schedule_version_id TEXT NOT NULL,
    outcome TEXT NOT NULL CHECK (outcome IN ('Computed', 'Blocked', 'InputRejected', 'Failed')),
    engine_version TEXT NULL,
    started_at_utc TEXT NOT NULL,
    completed_at_utc TEXT NOT NULL,
    error_type TEXT NULL,
    error_message TEXT NULL,
    UNIQUE (run_id, project_id, schedule_version_id),
    FOREIGN KEY (project_id, schedule_version_id) REFERENCES ScheduleVersions(project_id, schedule_version_id) ON UPDATE RESTRICT ON DELETE RESTRICT,
    CHECK ((outcome IN ('Computed', 'Blocked') AND engine_version IS NOT NULL AND error_type IS NULL AND error_message IS NULL)
        OR (outcome = 'InputRejected' AND engine_version IS NULL AND error_type IS NULL AND error_message IS NOT NULL)
        OR (outcome = 'Failed' AND error_type IS NOT NULL AND error_message IS NOT NULL))
);
CREATE INDEX IX_CalculationRuns_Version ON CalculationRuns(project_id, schedule_version_id, started_at_utc, run_id);
CREATE TRIGGER TR_CalculationRuns_NoUpdate BEFORE UPDATE ON CalculationRuns
BEGIN SELECT RAISE(ABORT, 'CalculationRun records are immutable'); END;
CREATE TRIGGER TR_CalculationRuns_NoDelete BEFORE DELETE ON CalculationRuns
BEGIN SELECT RAISE(ABORT, 'CalculationRun records are immutable'); END;

CREATE TABLE CalculationResults (
    run_id TEXT NOT NULL PRIMARY KEY,
    result_schema_version TEXT NOT NULL,
    calculation_status TEXT NOT NULL CHECK (calculation_status IN ('Computed', 'Blocked')),
    input_hash TEXT NOT NULL CHECK (input_hash GLOB 'sha256:[0-9a-f]*'),
    core_output_hash TEXT NOT NULL CHECK (core_output_hash GLOB 'sha256:[0-9a-f]*'),
    result_json TEXT NOT NULL CHECK (json_valid(result_json) = 1),
    created_at_utc TEXT NOT NULL,
    FOREIGN KEY (run_id) REFERENCES CalculationRuns(run_id) ON UPDATE RESTRICT ON DELETE RESTRICT
);
CREATE TRIGGER TR_CalculationResults_NoUpdate BEFORE UPDATE ON CalculationResults
BEGIN SELECT RAISE(ABORT, 'CalculationResult snapshots are immutable'); END;
CREATE TRIGGER TR_CalculationResults_NoDelete BEFORE DELETE ON CalculationResults
BEGIN SELECT RAISE(ABORT, 'CalculationResult snapshots are immutable'); END;

CREATE TRIGGER TR_CalculationResults_RunOutcome
BEFORE INSERT ON CalculationResults
WHEN NOT EXISTS (
    SELECT 1 FROM CalculationRuns r
    WHERE r.run_id = NEW.run_id AND r.outcome = NEW.calculation_status
)
BEGIN SELECT RAISE(ABORT, 'CalculationResult status must match its run outcome'); END;

CREATE TABLE SchemaMigrations (
    version INTEGER NOT NULL PRIMARY KEY,
    applied_at_utc TEXT NOT NULL,
    description TEXT NOT NULL
);
PRAGMA user_version = 1;
