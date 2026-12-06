"""Focused A2 publication and fixed-offset instant-boundary tests.

These tests validate contract/hash behavior only; they do not run CPM scheduling.
"""
import argparse,copy,json,pathlib,sys,unittest
import a2_contract_final_rules as rules
import publish_a2_wave_candidates as publisher

parser=argparse.ArgumentParser();parser.add_argument('--data',type=pathlib.Path,required=True);args=parser.parse_args()
ROOT=args.data
if (ROOT/'CONTRACT-REGISTRY.json').exists():REG=rules.read(ROOT/'CONTRACT-REGISTRY.json')
elif (ROOT/'02_正式Request_Result_Hash契约/CONTRACT-REGISTRY.json').exists():REG=rules.read(ROOT/'02_正式Request_Result_Hash契约/CONTRACT-REGISTRY.json')
elif (ROOT/'03_正式Request_Result_Hash契约/contract-registry.json').exists():REG=rules.read(ROOT/'03_正式Request_Result_Hash契约/contract-registry.json')
else:REG=rules.read(ROOT.parent.parent/'contracts'/'a2-1.1.0'/'contract-registry.json')

def load(case):
    if (ROOT/case/'fixture.json').exists():
        fixture=rules.read(ROOT/case/'fixture.json');expected=rules.read(ROOT/case/'expected.json')
        return copy.deepcopy(fixture['request']),copy.deepcopy(expected['result'])
    formal=ROOT/('04_GD-016b正式冻结候选' if case=='GD-016b' else '05_GD-026-2正式冻结候选')
    if (formal/'fixture.json').exists():
        fixture=rules.read(formal/'fixture.json');expected=rules.read(formal/'expected.json')
        return copy.deepcopy(fixture['request']),copy.deepcopy(expected['result'])
    fixture=rules.read(ROOT/case/'fixture-candidate.json');expected=rules.read(ROOT/case/'expected-structure-candidate.json')
    return copy.deepcopy(fixture['request']),copy.deepcopy(expected['draftResult'])

def make_computed(q,r):
    r['calculationStatus']='Computed';r['diagnostics']=[]
    for scope in r['scopeResults']:
        scope['diagnostics']=[]
        negatives=[t['taskId'] for t in scope['tasks'] if t['totalFloatSeconds'] is not None and t['totalFloatSeconds']<0]
        if negatives:
            d={'diagnosticId':'','code':'A2_TARGET_SHORTFALL','severity':'Advisory','scopeId':scope['scopeId'],
               'affectedTaskIds':sorted(negatives),'affectedRelationIds':[],'affectedCalendarIds':[],'sourceRecordIds':[]}
            d['diagnosticId']=rules.diagnostic_id(q,d);scope['diagnostics']=[copy.deepcopy(d)];r['diagnostics'].append(d)
    r['diagnostics'].sort(key=lambda x:x['diagnosticId'])
    for scope in r['scopeResults']:scope['diagnostics'].sort(key=lambda x:x['diagnosticId'])
    return r

def computed(case='GD-016b'):
    q,r=load(case);return q,make_computed(q,r)

def formalized_request(case='GD-016b'):
    """Return a request carrying the published mapping revision and linked IDs."""
    q,r=load(case)
    publisher.formalize_mapping_revision(q,r)
    return q

class InstantContract(unittest.TestCase):
    def test_canonical_fixed_plus08_result_is_valid(self):
        q,r=computed();rules.validate_result(r,REG,q)
        self.assertTrue(rules.digest(r,REG['resultWhitelist'],'result').isalnum())

    def _reject_result(self,mutate):
        q,r=computed();mutate(r['scopeResults'][0]['tasks'][0]['es'])
        for operation in (lambda:rules.validate_result(r,REG,q),
                          lambda:rules.canonical(r,REG['resultWhitelist'],'result'),
                          lambda:rules.digest(r,REG['resultWhitelist'],'result'),
                          lambda:rules.core_output_hash(q,r,REG)):
            with self.assertRaises((AssertionError,ValueError,TypeError,OverflowError)):
                operation()

    def test_result_space_separator_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(localDateTime='2027-01-08 08:00:00+08:00'))
    def test_result_zero_fraction_3_digits_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(localDateTime='2027-01-08T08:00:00.000+08:00'))
    def test_result_zero_fraction_6_digits_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(localDateTime='2027-01-08T08:00:00.000000+08:00'))
    def test_result_compact_offset_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(localDateTime='2027-01-08T08:00:00+0800'))
    def test_result_hour_offset_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(localDateTime='2027-01-08T08:00:00+08'))
    def test_result_wrong_original_offset_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(originalOffset='-03:00'))
    def test_result_empty_original_offset_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(originalOffset=''))
    def test_result_null_original_offset_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(originalOffset=None))
    def test_result_missing_original_offset_rejected_before_validation_or_hash(self):
        def mutate(x):x.pop('originalOffset')
        self._reject_result(mutate)
    def test_result_local_utc_mismatch_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(utcEpochSeconds=x['utcEpochSeconds']+1))
    def test_result_non_second_precision_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(calculationPrecision='minute'))
    def test_result_invalid_date_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(localDateTime='2027-02-30T08:00:00+08:00'))
    def test_result_invalid_time_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(localDateTime='2027-01-08T25:61:00+08:00'))
    def test_result_int64_overflow_rejected_before_validation_or_hash(self):
        self._reject_result(lambda x:x.update(utcEpochSeconds=1<<63))

    def test_request_original_minute_precision_and_text_are_preserved(self):
        q=formalized_request('GD-016b');node=q['projectEarliestStart']
        node['localDateTime']='2027-01-08T08:00+08:00';node['sourcePrecision']='minute'
        canonical=rules.canonical(q,REG['inputWhitelist'],'request')
        self.assertEqual(canonical['projectEarliestStart']['localDateTime'],'2027-01-08T08:00+08:00')
        self.assertEqual(canonical['projectEarliestStart']['sourcePrecision'],'minute')
        self.assertTrue(rules.input_hash(q,REG).startswith('sha256:'))

    def test_request_original_offset_mismatch_is_blocked_and_unhashed(self):
        q=formalized_request('GD-016b');q['projectEarliestStart']['originalOffset']='-03:00'
        decision=rules.classify_input(json.dumps(q),REG)
        self.assertEqual((decision['outcome'],decision['code']),('Blocked','A2_INCONSISTENT_INPUT'))
        with self.assertRaises(rules.RequestInstantError):rules.input_hash(q,REG)

    def test_request_utc_epoch_mismatch_is_blocked_and_unhashed(self):
        q=formalized_request('GD-016b');q['projectEarliestStart']['utcEpochSeconds']+=60
        decision=rules.classify_input(json.dumps(q),REG)
        self.assertEqual((decision['outcome'],decision['code']),('Blocked','A2_INCONSISTENT_INPUT'))
        with self.assertRaises(rules.RequestInstantError):rules.input_hash(q,REG)

    def test_request_malformed_offset_is_input_rejected(self):
        q=formalized_request('GD-016b');q['projectEarliestStart']['originalOffset']=''
        decision=rules.classify_input(json.dumps(q),REG)
        self.assertEqual((decision['outcome'],decision['code'],decision['resultAllowed']),('InputRejected','A2_INPUT_SHAPE',False))

    def test_request_source_offset_spelling_is_preserved_when_semantically_consistent(self):
        q=formalized_request('GD-016b');node=q['projectEarliestStart']
        node['localDateTime']='2027-01-08T08:00:00+0800';node['originalOffset']='+0800'
        canonical=rules.canonical(q,REG['inputWhitelist'],'request')
        self.assertEqual(canonical['projectEarliestStart']['localDateTime'],node['localDateTime'])
        self.assertEqual(canonical['projectEarliestStart']['originalOffset'],node['originalOffset'])

if __name__=='__main__':
    result=unittest.TextTestRunner(verbosity=2).run(unittest.defaultTestLoader.loadTestsFromTestCase(InstantContract))
    print(json.dumps({'tests':result.testsRun,'failures':len(result.failures),'errors':len(result.errors),'status':'PASS' if result.wasSuccessful() else 'FAIL'},ensure_ascii=False))
    sys.exit(0 if result.wasSuccessful() else 1)
