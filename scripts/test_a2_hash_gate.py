"""A2 Request/Result hash-gate regressions; not a CPM scheduling test."""
import argparse
import copy
import datetime as dt
import json
import pathlib
import sys
import unittest

import a2_contract_final_rules as rules

parser = argparse.ArgumentParser()
parser.add_argument('--data', type=pathlib.Path, required=True)
args = parser.parse_args()
DATA = args.data.resolve()
REPO = pathlib.Path(__file__).resolve().parents[1]
REGISTRY = rules.read(REPO / 'docs/contracts/a2-1.1.0/contract-registry.json')


def load_case(case_id):
    folder = DATA / case_id
    fixture = rules.read(folder / 'fixture.json')
    expected = rules.read(folder / 'expected.json')
    request = copy.deepcopy(fixture['request'])
    result = copy.deepcopy(expected['result'])
    result['calculationStatus'] = 'Computed'
    result['diagnostics'] = []
    for scope in result['scopeResults']:
        scope['diagnostics'] = []
        negative = sorted(t['taskId'] for t in scope['tasks']
                          if t['totalFloatSeconds'] is not None and t['totalFloatSeconds'] < 0)
        if negative:
            diagnostic = {
                'diagnosticId': '', 'code': 'A2_TARGET_SHORTFALL', 'severity': 'Advisory',
                'scopeId': scope['scopeId'], 'affectedTaskIds': negative,
                'affectedRelationIds': [], 'affectedCalendarIds': [], 'sourceRecordIds': [],
            }
            diagnostic['diagnosticId'] = rules.diagnostic_id(request, diagnostic)
            scope['diagnostics'] = [copy.deepcopy(diagnostic)]
            result['diagnostics'].append(diagnostic)
    result['diagnostics'].sort(key=lambda x: x['diagnosticId'])
    for scope in result['scopeResults']:
        scope['diagnostics'].sort(key=lambda x: x['diagnosticId'])
    return request, result


class ResultHashGate(unittest.TestCase):
    def setUp(self):
        self.request, self.result = load_case('GD-016b')

    def assert_rejected_by_hash_entry(self, mutate):
        request, result = copy.deepcopy(self.request), copy.deepcopy(self.result)
        mutate(request, result)
        with self.assertRaises(rules.ContractValidationError):
            rules.validate_result(result, REGISTRY, request)
        with self.assertRaises(rules.ContractValidationError):
            rules.core_output_hash(request, result, REGISTRY)

    def test_valid_result_has_stable_formal_hash(self):
        self.assertEqual(rules.core_output_hash(self.request, self.result, REGISTRY),
                         rules.core_output_hash(self.request, self.result, REGISTRY))

    def test_request_result_project_identity_mismatch_rejected(self):
        self.assert_rejected_by_hash_entry(lambda q, r: r.update(projectId='00000000-0000-4000-8000-999999999999'))

    def test_request_result_version_identity_mismatch_rejected(self):
        self.assert_rejected_by_hash_entry(lambda q, r: r.update(scheduleVersionId='00000000-0000-4000-8000-999999999999'))

    def test_scope_target_task_mismatch_rejected(self):
        self.assert_rejected_by_hash_entry(lambda q, r: r['scopeResults'][0].update(targetTaskId=q['activities'][0]['taskId']))

    def test_scope_endpoint_mismatch_rejected(self):
        self.assert_rejected_by_hash_entry(lambda q, r: r['scopeResults'][0].update(targetEndpoint='Start'))

    def test_scope_anchor_basis_mismatch_rejected(self):
        self.assert_rejected_by_hash_entry(lambda q, r: r['scopeResults'][0].update(anchorBasis='ExplicitTargetDate'))

    def test_scope_target_source_mismatch_rejected(self):
        self.assert_rejected_by_hash_entry(lambda q, r: r['scopeResults'][0].update(targetSource='Internal'))

    def test_scope_missing_rejected(self):
        self.assert_rejected_by_hash_entry(lambda q, r: r['scopeResults'].clear())

    def test_scope_duplicate_rejected(self):
        self.assert_rejected_by_hash_entry(lambda q, r: r['scopeResults'].append(copy.deepcopy(r['scopeResults'][0])))

    def test_scope_extra_rejected(self):
        def mutate(q, r):
            extra = copy.deepcopy(r['scopeResults'][0])
            extra['scopeId'] = 'd5000000-0000-4000-8000-999999999999'
            r['scopeResults'].append(extra)
        self.assert_rejected_by_hash_entry(mutate)

    def test_explicit_target_instant_must_match_request(self):
        request, result = load_case('GD-026-2')
        target = next(t for t in request['analysisTargets'] if t['anchorBasis'] == 'ExplicitTargetDate')
        scope = next(s for s in result['scopeResults'] if s['scopeId'] == target['scopeId'])
        scope['targetInstant']['utcEpochSeconds'] += 60
        local = dt.datetime.fromtimestamp(scope['targetInstant']['utcEpochSeconds'], dt.timezone(dt.timedelta(hours=8)))
        scope['targetInstant']['localDateTime'] = local.isoformat(timespec='seconds')
        with self.assertRaises(rules.ContractValidationError):
            rules.core_output_hash(request, result, REGISTRY)

    def test_malformed_result_instant_rejected_by_every_public_entry(self):
        result = copy.deepcopy(self.result)
        result['scopeResults'][0]['tasks'][0]['es']['localDateTime'] = '2027-01-08 08:00:00+08:00'
        for operation in (
            lambda: rules.validate_result(result, REGISTRY, self.request),
            lambda: rules.canonical(result, REGISTRY['resultWhitelist'], 'result'),
            lambda: rules.digest(result, REGISTRY['resultWhitelist'], 'result'),
            lambda: rules.core_output_hash(self.request, result, REGISTRY),
        ):
            with self.assertRaises(rules.ContractValidationError):
                operation()


if __name__ == '__main__':
    suite = unittest.defaultTestLoader.loadTestsFromTestCase(ResultHashGate)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    valid_hashes = {case: rules.core_output_hash(*load_case(case), REGISTRY)
                    for case in ('GD-016b', 'GD-026-2')}
    print('VALID_HASHES=' + json.dumps(valid_hashes, sort_keys=True))
    print(json.dumps({'tests': result.testsRun, 'failures': len(result.failures),
                      'errors': len(result.errors), 'status': 'PASS' if result.wasSuccessful() else 'FAIL'},
                     sort_keys=True))
    sys.exit(0 if result.wasSuccessful() else 1)
