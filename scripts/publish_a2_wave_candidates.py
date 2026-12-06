"""Materialize the approved A2 1.1.0 contract snapshot and two review-ready cases.

This is a contract/Golden authoring utility. It does not calculate CPM schedules.
Numeric task values come from the already-reviewed 01A worksheet and are checked
again by the separately maintained network-review program in this delivery.
"""
import copy,hashlib,json,pathlib,shutil,sys
import a2_contract_final_rules as rules

ROOT=pathlib.Path(__file__).resolve().parents[1]
SRC=ROOT/'docs'/'wave-a2-contract-01a'
OUT=ROOT/'docs'/'contracts'/'a2-1.1.0'
GOLD=ROOT/'docs'/'golden-fixtures'/'freeze-candidates-1.1.0'
VERSIONS={'rules':'CORE-M0-01-A2-RULES@1.0.0','supportId':'BASELINE-CORE-A2','supportVersion':'1.0.0',
          'request':'ScheduleCalculationRequest@1.1.0','result':'ScheduleCalculationResult@1.1.0',
          'hashId':'CORE-CANONICAL','hashVersion':'1.1.0'}
MAPPING_REVISION='A2-SOURCE-MAPPING@1.0.0'

def write_json(path,value):
    path.parent.mkdir(parents=True,exist_ok=True)
    path.write_text(json.dumps(value,ensure_ascii=False,indent=2)+'\n',encoding='utf-8',newline='\n')
def sha(path):return hashlib.sha256(path.read_bytes()).hexdigest()
def pin(schema,field,value):
    prop=schema['properties'][field];prop['const']=value;prop.pop('enum',None)
def json_schema(node):
    if 'discriminator' in node:
        d=node['discriminator'];variants=[]
        for kind,body in sorted(d['variants'].items()):
            branch=json_schema(body);branch.setdefault('properties',{})[d['property']]={'const':kind,'type':'string'}
            required=set(branch.get('required',[]));required.add(d['property']);branch['required']=sorted(required);variants.append(branch)
        return {'oneOf':variants}
    types=node['types']
    if 'object' in types:
        obj={'type':types if len(types)>1 else 'object','properties':{k:json_schema(v) for k,v in node.get('properties',{}).items()},
             'additionalProperties':False}
        req=sorted(k for k,v in node.get('properties',{}).items() if v.get('required'))
        if req:obj['required']=req
        return obj
    if 'array' in types:
        base={'type':types if len(types)>1 else 'array'}
        if node.get('items',{}).get('emptyOnly'):base['maxItems']=0
        elif 'items' in node:base['items']=json_schema(node['items'])
        return base
    typemap={'integer':'integer','string':'string','boolean':'boolean','null':'null'}
    out={'type':typemap[t] for t in types} if len(types)>1 else {'type':typemap[types[0]]}
    if 'enum' in node:out['enum']=node['enum']
    if 'const' in node:out['const']=node['const']
    if node.get('pattern'):out['pattern']=node['pattern']
    return out

def formal_registry():
    r=rules.read(SRC/'CONTRACT-REGISTRY.json')
    r['proposalId']='CORE-M0-01-A2-CONTRACT-1.1.0'
    r['status']='PUBLISHED_FOR_A2_GOLDEN_REVIEW'
    r.pop('proposedPublication',None)
    r['publication']={'rules':VERSIONS['rules'],'supportProfile':f"{VERSIONS['supportId']}@{VERSIONS['supportVersion']}",
                      'request':VERSIONS['request'],'result':VERSIONS['result'],
                      'canonicalHash':f"{VERSIONS['hashId']}@{VERSIONS['hashVersion']}",
                      'syntheticSourceMappingRevision':MAPPING_REVISION,
                      'approvalBasis':'User instruction CORE-M0-01-WAVE-A2-PUBLISH-01 states A2-APP-01 through A2-APP-05 are approved; approval metadata/signature was not supplied.',
                      'effectiveDate':'2026-10-25','frozenGoldenStatus':'New cases remain Frozen=false'}
    r['diagnosticPolicy']['status']='PUBLISHED_A2_1.1.0'
    r['diagnosticPolicy']['approvalBasis']=r['publication']['approvalBasis']
    for key,value in [('requestSchemaVersion',VERSIONS['request']),('hashProfileId',VERSIONS['hashId']),
                      ('hashProfileVersion',VERSIONS['hashVersion']),('rulesVersion',VERSIONS['rules']),
                      ('supportProfileId',VERSIONS['supportId']),('supportProfileVersion',VERSIONS['supportVersion']),
                      ('timeBasis','BaselineNetwork')]:pin(r['inputWhitelist'],key,value)
    pin(r['inputWhitelist']['properties']['syntheticSourceRecords']['items']['discriminator']['variants']['SyntheticFixtureMapping'],'mappingRevision',MAPPING_REVISION)
    for key,value in [('resultSchemaVersion',VERSIONS['result']),('rulesVersion',VERSIONS['rules']),
                      ('supportProfileId',VERSIONS['supportId']),('supportProfileVersion',VERSIONS['supportVersion']),
                      ('timeBasis','BaselineNetwork')]:pin(r['resultWhitelist'],key,value)
    # Q-CONTRACT-02 remains excluded; do not publish its multi-activity conversion witness.
    r['resultWhitelist']['properties'].pop('durationConversionEvidence',None)
    instant=r['resultWhitelist']['properties']['scopeResults']['items']['properties']['targetInstant']
    # Set strict display constraints on every computed Result Instant schema.
    def visit(n):
        if n.get('types')==['object'] and {'utcEpochSeconds','localDateTime','originalOffset','calculationPrecision'}<=set(n.get('properties',{})):
            n['properties']['localDateTime']['pattern']=r'^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\+08:00$'
            n['properties']['originalOffset']['const']='+08:00'
            n['properties']['calculationPrecision']['const']='second'
        if n.get('types')==['object'] and 'properties' in n:
            for child in n['properties'].values():visit(child)
        if n.get('types')==['array'] and 'items' in n:visit(n['items'])
        if 'discriminator' in n:
            for child in n['discriminator']['variants'].values():visit(child)
    visit(r['resultWhitelist'])
    r['encoding']='UTF-8 without BOM; Unicode NFC; compact JSON; object keys sorted by Unicode code point; array order per registry; Int64 integers only; source Decimal retained as validated text; SHA-256 lowercase hex prefixed sha256:.'
    r['qualityAxis']='No independent Quality field; presentation may derive completeness from CalculationStatus and field validity.'
    r['envelopeExcluded']=['authoringEvidence','verificationEvidence','lifecycle','hashes','manifest','review signatures','test logs','execution environment']
    return r

def formalize_mapping_revision(q,result):
    """Promote the synthetic mapping revision and rederive its dependent identities."""
    namespace=rules.uuid.UUID('d71b3d50-ef94-4b9a-b321-f1c35c9696d8')
    mappings={x['recordId']:x for x in q['syntheticSourceRecords'] if x['recordKind']=='SyntheticFixtureMapping'}
    for rid,record in mappings.items():
        record['mappingRevision']=MAPPING_REVISION
        record['recordRevisionId']=str(rules.uuid.uuid5(namespace,rid+'/'+record['basis']['sourceFixtureSha256']+'/'+MAPPING_REVISION))
    def update_sources(node):
        if isinstance(node,dict):
            rid=node.get('sourceRecordId')
            if rid in mappings:node['sourceRevisionId']=mappings[rid]['recordRevisionId']
            rid=node.get('recordId')
            if rid in mappings and 'revisionId' in node:node['revisionId']=mappings[rid]['recordRevisionId']
            for value in node.values():update_sources(value)
        elif isinstance(node,list):
            for value in node:update_sources(value)
    update_sources(q);update_sources(result)
    evidence_map={}
    for item in result['evidenceRecords']:
        old=item['evidenceId'];item['evidenceId']=rules.evidence_id(q,item);evidence_map[old]=item['evidenceId']
    def update_evidence_refs(node):
        if isinstance(node,dict):
            for key,value in list(node.items()):
                if key in ('forwardEvidence','backwardEvidence','floatChecks') and isinstance(value,list):node[key]=[evidence_map[x] for x in value]
                else:update_evidence_refs(value)
        elif isinstance(node,list):
            for value in node:update_evidence_refs(value)
    update_evidence_refs(result)
    diagnostic_map={}
    for item in result['diagnostics']:
        old=item['diagnosticId'];item['diagnosticId']=rules.diagnostic_id(q,item);diagnostic_map[old]=item['diagnosticId']
    for scope in result['scopeResults']:
        for item in scope['diagnostics']:item['diagnosticId']=diagnostic_map[item['diagnosticId']]
    return result

def get_source_report(case_dir):
    report=ROOT/'docs'/'reviews'/'CORE-M0-01-WAVE-A2-PREP-01-ChatGPT独立复审报告.md'
    script=ROOT/'docs'/'reviews'/'CORE-M0-01-WAVE-A2-独立网络计算.py'
    ev=case_dir/'evidence';ev.mkdir(parents=True,exist_ok=True)
    shutil.copyfile(report,ev/'independent-math-review.md')
    shutil.copyfile(script,ev/'independent-network-review.py')
    return ev/'independent-math-review.md',ev/'independent-network-review.py'

def main():
    # These destinations were confirmed absent at the start of this task. Re-running
    # this authoring script in the same task is intentionally idempotent.
    OUT.mkdir(parents=True,exist_ok=True);GOLD.mkdir(parents=True,exist_ok=True)
    registry=formal_registry();write_json(OUT/'contract-registry.json',registry)
    write_json(OUT/'ScheduleCalculationRequest-1.1.0.schema.json',{'$schema':'https://json-schema.org/draft/2020-12/schema','$id':VERSIONS['request'],'title':VERSIONS['request'],**json_schema(registry['inputWhitelist'])})
    write_json(OUT/'ScheduleCalculationResult-1.1.0.schema.json',{'$schema':'https://json-schema.org/draft/2020-12/schema','$id':VERSIONS['result'],'title':VERSIONS['result'],**json_schema(registry['resultWhitelist'])})
    write_json(OUT/'diagnostics-1.1.0.json',registry['diagnosticPolicy'])
    write_json(OUT/'CORE-CANONICAL-1.1.0-REGISTRY.json',{'profileId':VERSIONS['hashId'],'version':VERSIONS['hashVersion'],'projectionFields':registry['coreOutputProjectionFields'],'encoding':registry['encoding'],'envelopeExcluded':registry['envelopeExcluded'],'inputWhitelist':registry['inputWhitelist'],'resultWhitelist':registry['resultWhitelist']})
    (OUT/'CORE-M0-01-A2-RULES-1.0.0.md').write_text(RULES_MD,encoding='utf-8',newline='\n')
    (OUT/'BASELINE-CORE-A2-1.0.0.md').write_text(SUPPORT_MD,encoding='utf-8',newline='\n')
    (OUT/'CORE-CANONICAL-1.1.0.md').write_text(HASH_MD,encoding='utf-8',newline='\n')
    (OUT/'A2-1.1.0-PUBLICATION-RECORD.md').write_text(PUBLISH_MD,encoding='utf-8',newline='\n')
    for case in ('GD-016b','GD-026-2'):
        src=SRC/case;old=rules.read(src/'history'/'r2-fixture.json');candidate=rules.read(src/'fixture-candidate.json')
        q=copy.deepcopy(candidate['request'])
        q.update(requestSchemaVersion=VERSIONS['request'],hashProfileId=VERSIONS['hashId'],hashProfileVersion=VERSIONS['hashVersion'],
                 rulesVersion=VERSIONS['rules'],supportProfileId=VERSIONS['supportId'],supportProfileVersion=VERSIONS['supportVersion'])
        folder=GOLD/case;folder.mkdir(exist_ok=True)
        (folder/'history').mkdir(exist_ok=True);shutil.copyfile(src/'history'/'r2-fixture.json',folder/'history'/'r2-fixture.json')
        wrapper={'fixtureSchemaVersion':'ScheduleCalculationFixture@1.1.0','caseId':case,'sourceHistory':candidate['previousFixture'],
                 'sourceMappingRevision':MAPPING_REVISION,'request':q,'lifecycle':{'readyForFreeze':True,'frozen':False}}
        result=copy.deepcopy(rules.read(src/'expected-structure-candidate.json')['draftResult'])
        result.update(resultSchemaVersion=VERSIONS['result'],rulesVersion=VERSIONS['rules'],supportProfileId=VERSIONS['supportId'],supportProfileVersion=VERSIONS['supportVersion'])
        result['calculationStatus']='Computed';result['diagnostics']=[]
        for scope in result['scopeResults']:
            scope['diagnostics']=[]
            neg=sorted(t['taskId'] for t in scope['tasks'] if t['totalFloatSeconds'] is not None and t['totalFloatSeconds']<0)
            if neg:
                d={'diagnosticId':'','code':'A2_TARGET_SHORTFALL','severity':'Advisory','scopeId':scope['scopeId'],
                   'affectedTaskIds':neg,'affectedRelationIds':[],'affectedCalendarIds':[],'sourceRecordIds':[]}
                d['diagnosticId']=rules.diagnostic_id(q,d);scope['diagnostics']=[copy.deepcopy(d)];result['diagnostics'].append(d)
        result['diagnostics'].sort(key=lambda x:x['diagnosticId'])
        for scope in result['scopeResults']:scope['diagnostics'].sort(key=lambda x:x['diagnosticId'])
        result=formalize_mapping_revision(q,result)
        wrapper['request']=q
        write_json(folder/'fixture.json',wrapper)
        rules.validate_result(result,registry,q)
        ih=rules.input_hash(q,registry);ch=rules.core_output_hash(q,result,registry)
        math_report,math_script=get_source_report(folder)
        author=rules.read(src/'expected-structure-candidate.json')
        expected={'expectedSchemaVersion':'ScheduleCalculationExpectedEnvelope@1.1.0','caseId':case,
                  'lifecycle':{'readyForFreeze':True,'frozen':False,'state':'ReadyForFreeze_PendingChatGPTFormalHashReview'},
                  'formalContractVersions':VERSIONS,'hashes':{'inputHash':ih,'coreOutputHash':ch},'result':result,
                  'verificationEvidence':{'mathReviewReport':'evidence/independent-math-review.md','mathReviewReportSha256':rules.hashlib.sha256(math_report.read_bytes()).hexdigest(),
                    'independentReviewerProgram':'evidence/independent-network-review.py','scope':'Historical independent math review covers numeric candidates; rerun against formal 1.1.0 snapshot is recorded separately. Formal 1.1.0 Hash is pending ChatGPT independent review.',
                    'engineExecution':'NOT RUN; A1.1 does not support the expanded A2 semantics.'},
                  'authoringEvidence':{'reviewedWorksheet':author['reviewedWorksheet'],'sourceDraftAudit':author['finalDraftAudit'],'previousResultInstantTag':author['authoringEvidence']}}
        write_json(folder/'expected.json',expected)
        history_sha=sha(folder/'history'/'r2-fixture.json')
        manifest={'manifestSchemaVersion':'ScheduleDeskGoldenManifest@1.1.0','caseId':case,'fixtureSchemaVersion':'ScheduleCalculationFixture@1.1.0',
                  'expectedSchemaVersion':'ScheduleCalculationExpectedEnvelope@1.1.0','contractVersions':VERSIONS,
                  'fixturePath':'fixture.json','fixtureSha256':sha(folder/'fixture.json'),'expectedPath':'expected.json','expectedSha256':sha(folder/'expected.json'),
                  'sourceHistoryPath':'history/r2-fixture.json','sourceHistorySha256':history_sha,'inputHash':ih,'coreOutputHash':ch,
                  'readyForFreeze':True,'frozen':False,'engineExecution':'NOT RUN'}
        write_json(folder/'manifest.json',manifest)
    print('Published A2 contract snapshot and two ReadyForFreeze candidates; Frozen=false. CPM engine NOT run.')

RULES_MD='''# CORE-M0-01-A2-RULES@1.0.0\n\nStatus: Published for the limited A2 synthetic Golden profile under the user-approved A2-APP-01..05 directions recorded in this task. This publication does not claim a signed approval record or implement a CPM engine.\n\nThe rules use BaselineNetwork, exact Decimal-to-Int64 working-second conversion, fixed-offset +08:00 synthetic calendars, positive-duration CPM activities, FS with zero or positive Lag, independent LagCalendar, ProjectEarliestStart and SNET lower bounds, multiple Finish AnalysisTargets, one shared forward network and independent reverse calculations per Scope. Internal ExplicitTargetDate is an analysis target, never a hard constraint. Negative TF is retained and may remain Computed with the scoped A2_TARGET_SHORTFALL Advisory. Scope-out activities retain ES/EF; their Scope-specific LS/LF and Float fields are null with OutOfScope. Free Float checks every direct successor, including successors outside the Scope predecessor closure.\n\nThe exact machine fields, diagnostics, evidence identity and normalization are specified by the companion 1.1.0 contract registry. Original candidate math is sourced from the pre-existing independent review; no calculation engine is represented as having run.\n\nExcluded: negative Lag, SS/FF/SF, actual progress, arbitrary calendars, TZDB/DST, real project timezone rules, MPP, SQLite, resource leveling, F1/F2 and Q-CONTRACT-02 multi-activity conversion evidence.\n'''
SUPPORT_MD='''# BASELINE-CORE-A2@1.0.0\n\n## Supported input\n\n- BaselineNetwork only; project/work item identities and source revisions are stable and explicit.\n- Int64 integer seconds for computed durations, Lag and time endpoints. Original Decimal value text, unit, project MinutesPerWorkingDay and source provenance are retained; conversion must be exact and in range. No rounding.\n- Synthetic finite fixed-offset +08:00 C24 (continuous), C5 (Monday-Friday 08:00-12:00 and 13:00-17:00), and C7 (daily same sessions); intervals are half-open. This is not an Asia/Shanghai TZDB/DST implementation.\n- Positive-duration CPM activities and FS relationships with zero or positive Lag. Lag is accumulated on its declared independent LagCalendar; zero Lag is endpoint identity.\n- ProjectEarliestStart and SNET are forward lower bounds. Multiple Finish AnalysisTargets share forward ES/EF and have independently calculated reverse Scope results.\n- EarliestAchievableEndpoint and ExplicitTargetDate are the supported anchors. Internal target dates are not constraints. Negative float is retained.\n- Scope-out rows retain ES/EF and have null Scope reverse/float fields with OutOfScope reasons. FF uses all direct successors, including those outside the predecessor closure.\n\n## Failure boundary\n\nMalformed/un-normalizable requests are InputRejected without Result or formal Hash. A canonical but unsupported or contradictory request is Blocked with Error and no authoritative partial Scope values. Limited is not enabled. Unexpected program faults remain program faults. No independent Quality axis exists.\n\n## Excluded\n\nNegative Lag, SS/FF/SF, Actual/Remaining Network, non-synthetic calendars, DST/TZDB, arbitrary time zones, MPP, database persistence, resource leveling, F1/F2, and Q-CONTRACT-02 multiple sub-minute duration evidence.\n'''
HASH_MD='''# CORE-CANONICAL@1.1.0\n\nInputHash is SHA-256 over the complete ScheduleCalculationRequest@1.1.0 whitelist. CoreOutputHash is SHA-256 over exactly `{hashProfileId, hashProfileVersion, inputHash, result}`. The registry files are the complete recursive field allowlists and array order specification. Golden lifecycle fields, authoring/reviewer evidence, test logs and execution environment are excluded.\n\nCanonical bytes: UTF-8 without BOM; strings and keys Unicode NFC; duplicate or NFC-colliding keys rejected; compact JSON; object properties sorted by Unicode code point; arrays sorted only by their declared stable key/tuple/path-set rule; sequence arrays retain defined sequence; null differs from empty array; integers are Int64 only; raw Decimal values remain validated decimal text preserving scale. SHA-256 is lowercase 64-character hex prefixed `sha256:`.\n\nEvery computed Result Instant has Int64 `utcEpochSeconds`, `localDateTime` exactly equal to the fixed +08:00 `datetime.isoformat(timespec="seconds")` representation rebuilt from that epoch, `originalOffset` exactly `+08:00`, and `calculationPrecision` exactly `second`. Validation and CoreOutputHash use the same rule. Invalid Result instants are rejected before a CoreOutputHash is returned. Request source instants are checked semantically for local/offset/UTC consistency while preserving legal source text/precision.\n\nThis contract does not define arbitrary TZDB/DST. Golden expected hashes are fingerprints of the declared expected Result and do not prove the CPM engine executed.\n'''
PUBLISH_MD='''# A2 1.1.0 publication record\n\nPublication snapshot: 2026-10-25. Basis: the user's current task explicitly states A2-APP-01 through A2-APP-05 are approved. This record does not invent an approver name, signature or approval timestamp.\n\nPublished identities: CORE-M0-01-A2-RULES@1.0.0; BASELINE-CORE-A2@1.0.0; ScheduleCalculationRequest@1.1.0; ScheduleCalculationResult@1.1.0; CORE-CANONICAL@1.1.0; synthetic source mapping A2-SOURCE-MAPPING@1.0.0. New 1.1.0 artifacts are versioned separately; historical 1.0.1 contracts, Golden bytes and hashes remain unchanged. Q-CONTRACT-02 is excluded.\n\nThe new GD-016b/GD-026-2 outputs are independently math-reviewed expected results. A1.1 has not run these A2 semantics. Their lifecycle is ReadyForFreeze=true, Frozen=false, pending ChatGPT independent review of the formal 1.1.0 fields and hashes and a later explicit user freeze instruction. No Frozen tag is created.\n'''

if __name__=='__main__':main()
