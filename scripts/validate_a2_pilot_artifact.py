"""Validate a frozen A2 artifact or opt into the synthetic MSPDI Result profile."""

import argparse
from copy import deepcopy
from decimal import Decimal, DecimalException
import hashlib
import json
from pathlib import Path

from jsonschema import Draft202012Validator, validators


ROOT = Path(__file__).resolve().parents[1] / "docs" / "contracts" / "a2-1.1.0"
SCHEMAS = {
    "result": ("ScheduleCalculationResult-1.1.0.schema.json",
               "bd5eb96384f1f81f8b7c0b7fde881a774e8f4209d69a27969b745f4e573b3416"),
    "request": ("ScheduleCalculationRequest-1.1.0.schema.json",
                "e2fe97615f85569ffe0335fe88319d92e20ab88d7c47dfede1686960a902326a"),
}
PROFILE = "MSPDI-SYNTHETIC-RESULT-NULL-ERRATUM-1"
SCOPE = "Synthetic/Test-MSPDI-Pilot"
SCOPE_FLOAT_PROFILE = "A2-SYNTHETIC-SCOPE-FLOAT-ERRATUM-1"
SCOPE_FLOAT_SCOPE = "Synthetic/Test-A2-Offline"
SCOPE_FLOATS = ("startFloatSeconds", "finishFloatSeconds", "totalFloatSeconds", "freeFloatSeconds")
LIMIT = 64 * 1024 * 1024
NO_RELATION_OR_LAG = (
    "ActivityDurationRetreat", "ProjectStartLowerBound", "SignedCalendarDifference",
    "TargetDrivenLatestEndpoint", "TerminalEarliestFinishBound",
)
KINDS_BY_FIELD = {
    "constraintId": (*NO_RELATION_OR_LAG, "DirectSuccessorFreeFloatBound",
                     "FSLatestFinishUpperBound", "FSStartLowerBound"),
    "lagSeconds": NO_RELATION_OR_LAG,
    "relationId": NO_RELATION_OR_LAG,
    "scopeId": ("FSStartLowerBound", "ProjectStartLowerBound"),
    "seconds": ("FSLatestFinishUpperBound", "FSStartLowerBound", "ProjectStartLowerBound",
                "TargetDrivenLatestEndpoint"),
}


def is_exact_integer(checker, value):
    if isinstance(value, Decimal):
        return value == value.to_integral_value()
    return Draft202012Validator.TYPE_CHECKER.is_type(value, "integer")


# Use the draft's mathematical integer semantics without binary-float rounding.
ExactDraft202012Validator = validators.extend(
    Draft202012Validator,
    type_checker=Draft202012Validator.TYPE_CHECKER.redefine("integer", is_exact_integer),
)


def read_bounded(path):
    with path.open("rb") as stream:
        data = stream.read(LIMIT + 1)
    if len(data) > LIMIT:
        raise ValueError(f"{path.name} exceeds the validation input limit.")
    return data


def unique_pairs(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"Duplicate JSON property {key!r}.")
        result[key] = value
    return result


def reject_constant(value):
    raise ValueError(f"Illegal JSON numeric constant {value!r}.")


def parse(data):
    return json.loads(data.decode("utf-8"), object_pairs_hook=unique_pairs,
                      parse_constant=reject_constant, parse_float=Decimal)


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def derive(frozen):
    # Preserve every original restriction, including required and additionalProperties.
    schema = deepcopy(frozen)
    evidence = schema["properties"]["evidenceRecords"]["items"]
    for field, kinds in KINDS_BY_FIELD.items():
        original = evidence["properties"][field]
        original["type"] = [original["type"], "null"]
        # Null at this property survives only when the item's kind explicitly matches.
        evidence.setdefault("allOf", []).append({
            "if": {"required": ["kind"], "properties": {"kind": {"enum": list(kinds)}}},
            "else": {"properties": {field: {"not": {"type": "null"}}}},
        })
    return schema


def derive_scope_float(frozen):
    schema = derive(frozen)
    row = schema["properties"]["scopeResults"]["items"]["properties"]["tasks"]["items"]
    for field in SCOPE_FLOATS:
        assert row["properties"][field]["type"] == "integer" and field in row["required"]
        row["properties"][field]["type"] = ["integer", "null"]
    return schema


def scope_float_errors(instance):
    """Cross-check A2 scope semantics after the derived structural schema passes."""
    errors = []

    def report(path, message):
        errors.append({"path": path, "schemaPath": [], "validator": "ScopeFloatSemantics", "message": message})

    if instance["calculationStatus"] != "Computed" or not instance["scopeResults"]:
        report(["calculationStatus"], "Scope-float validation requires a Computed Result with at least one scope.")
        return errors
    scope_ids = set()
    for i, scope in enumerate(instance["scopeResults"]):
        prefix = ["scopeResults", i]
        sid = scope["scopeId"]
        if sid in scope_ids:
            report(prefix + ["scopeId"], "Duplicate scope ID.")
        scope_ids.add(sid)
        in_list, out_list = scope["scopeMembershipTaskIds"], scope["outOfScopeTaskIds"]
        members, outside = set(in_list), set(out_list)
        ids = [row["taskId"] for row in scope["tasks"]]
        if (not members or scope["targetTaskId"] not in members or members & outside
                or len(members) != len(in_list) or len(outside) != len(out_list)
                or len(set(ids)) != len(ids) or set(ids) != members | outside):
            report(prefix, "Tasks must form a disjoint, duplicate-free scope partition containing the target in scope.")
        for j, row in enumerate(scope["tasks"]):
            path = prefix + ["tasks", j]
            out = row["scopeMembership"] == "OutOfScope"
            expected_set = outside if out else members
            if row["taskId"] not in expected_set:
                report(path + ["scopeMembership"], "Task membership must agree with this scope's partition.")
            reasons = {}
            for entry in row["nullReasons"]:
                if entry["field"] in SCOPE_FLOATS:
                    reasons.setdefault(entry["field"], []).append(entry["code"])
            for field in SCOPE_FLOATS:
                why = reasons.get(field, [])
                if out and (row[field] is not None or why != ["OutOfScope"]):
                    report(path + [field], "Out-of-scope float must be null with exactly one matching OutOfScope reason.")
                elif not out and (row[field] is None or why):
                    report(path + [field], "In-scope float must be an integer without a null reason.")
    return errors


def describe_scope_float(frozen_hash):
    return {
        "version": SCOPE_FLOAT_PROFILE, "status": "CandidateOfflineErratum",
        "scope": SCOPE_FLOAT_SCOPE, "frozenSchemaSha256": frozen_hash,
        "derivesFromProfile": PROFILE,
        "instancePath": ["scopeResults", "*", "tasks", "*"],
        "requiredFloatFields": list(SCOPE_FLOATS),
        "computedScopesOnly": True,
        "requiresExactDisjointScopePartition": True,
        "outOfScopeFloat": "NullWithUniqueMatchingOutOfScopeReason",
        "inScopeFloat": "IntegerWithoutMatchingNullReason",
        "scopeBasis": "CallerDeclaration",
    }


def describe(frozen_hash):
    return {
        "version": PROFILE,
        "status": "CandidatePilotErratum",
        "scope": SCOPE,
        "frozenSchemaSha256": frozen_hash,
        "rules": [
            {"instancePath": ["evidenceRecords", "*", field],
             "schemaPath": ["properties", "evidenceRecords", "items", "properties", field, "type"],
             "kinds": list(kinds), "additionalAcceptedValue": None}
            for field, kinds in KINDS_BY_FIELD.items()
        ],
    }


def collect_errors(schema, instance):
    errors = [
        {"path": list(error.absolute_path), "schemaPath": list(error.absolute_schema_path),
         "validator": error.validator, "message": error.message}
        for error in ExactDraft202012Validator(schema).iter_errors(instance)
    ]
    return sorted(errors, key=lambda row: (json.dumps(row["path"]), json.dumps(row["schemaPath"]), row["message"]))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("artifact", nargs="?", type=Path)
    parser.add_argument("--document", choices=SCHEMAS, default="result")
    parser.add_argument("--schema", type=Path, help="read a byte-identical copy of the frozen Schema")
    parser.add_argument("--profile", help="explicit candidate Erratum Profile version")
    parser.add_argument("--scope", help=f"caller declaration required with --profile: {SCOPE}")
    parser.add_argument("--describe-profile", action="store_true", help="emit the versioned profile definition")
    parser.add_argument("--describe-scope-float-profile", action="store_true",
                        help="emit the separate offline scope-float candidate definition")
    args = parser.parse_args()
    describe_requested = args.describe_profile or args.describe_scope_float_profile
    filename, expected = SCHEMAS[args.document]
    report = {
        "document": args.document,
        "mode": "Profile" if args.profile is not None else "Strict",
        "profileVersion": args.profile,
        "declaredScope": args.scope,
        "sourceSha256": None,
        "frozenSchemaSha256": None,
        "expectedFrozenSchemaSha256": expected,
        "strict": None,
        "compatibility": None,
    }
    try:
        if describe_requested:
            if args.describe_profile and args.describe_scope_float_profile:
                raise ValueError("Select at most one profile description.")
            if args.artifact is not None or args.profile is not None or args.scope is not None or args.document != "result":
                raise ValueError("Use --describe-profile without an artifact, profile, scope or Request mode.")
        elif args.artifact is None:
            raise ValueError("An artifact path is required.")
        else:
            artifact = read_bounded(args.artifact)
            report["sourceSha256"] = sha256(artifact)

        raw_schema = read_bounded(args.schema or ROOT / filename)
        report["frozenSchemaSha256"] = sha256(raw_schema)
        if report["frozenSchemaSha256"] != expected:
            raise ValueError("Frozen Schema byte fingerprint does not match.")
        frozen = parse(raw_schema)
        if describe_requested:
            schema = derive_scope_float(frozen) if args.describe_scope_float_profile else derive(frozen)
            Draft202012Validator.check_schema(schema)
            definition = describe_scope_float(expected) if args.describe_scope_float_profile else describe(expected)
            print(json.dumps(definition, indent=2, ensure_ascii=True))
            return 0
        if args.profile is not None and args.profile not in (PROFILE, SCOPE_FLOAT_PROFILE):
            raise ValueError("Unknown Erratum Profile version.")
        expected_scope = SCOPE_FLOAT_SCOPE if args.profile == SCOPE_FLOAT_PROFILE else SCOPE
        if args.profile and (args.document != "result" or args.scope != expected_scope):
            raise ValueError(f"The profile requires Result mode and explicit --scope {expected_scope}.")
        if args.scope is not None and not args.profile:
            raise ValueError("A scope declaration requires an explicit profile.")

        instance = parse(artifact)
        strict_errors = collect_errors(frozen, instance)
        report["strict"] = {"valid": not strict_errors, "errorCount": len(strict_errors), "errors": strict_errors}
        if args.profile:
            extended = args.profile == SCOPE_FLOAT_PROFILE
            schema = derive_scope_float(frozen) if extended else derive(frozen)
            unwaived = collect_errors(schema, instance)
            if extended and not unwaived:
                unwaived = scope_float_errors(instance)
            report["compatibility"] = {
                "valid": not unwaived, "unwaivedErrorCount": len(unwaived), "unwaivedErrors": unwaived,
                "scopeBasis": "CallerDeclaration",
            }
            valid = not unwaived
        else:
            valid = not strict_errors
        print(json.dumps(report, indent=2, ensure_ascii=True))
        return 0 if valid else 2
    except (OSError, ValueError, RecursionError, DecimalException) as error:
        report["inputError"] = str(error)
        print(json.dumps(report, indent=2, ensure_ascii=True))
        return 3


if __name__ == "__main__":
    raise SystemExit(main())
