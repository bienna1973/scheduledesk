"""Validate draft shapes, provenance and reviewed-value mapping; NOT a CPM calculator."""
import argparse,copy,datetime as dt,fractions,hashlib,json,pathlib,re,unicodedata,uuid

class ContractValidationError(ValueError):
    """Always-on failure for published A2 contract and hash-gate validation."""

def require(condition,message=None):
    """Raise independently of Python optimization mode."""
    if not condition:
        raise ContractValidationError(message if message is not None else 'A2 contract validation failed')

class RequestInstantError(Exception):
    def __init__(self,outcome,code,message):
        super().__init__(message);self.outcome=outcome;self.code=code
def pairs(items):
    result={}
    for k,v in items:
        k=unicodedata.normalize('NFC',k)
        if k in result:raise ValueError('duplicate/NFC-colliding property')
        result[k]=v
    return result
def read(p):return json.loads(p.read_text(encoding='utf-8-sig'),object_pairs_hook=pairs)

def _validate_computed_instants(value):
    """Enforce the A2 Result instant byte representation before any Result hash."""
    fixed=dt.timezone(dt.timedelta(hours=8))
    for node in walk(value):
        if not isinstance(node,dict) or 'utcEpochSeconds' not in node:continue
        epoch=node.get('utcEpochSeconds')
        require((type(epoch) is int and -(1 << 63) <= epoch < 1 << 63), 'utcEpochSeconds must be Int64')
        require((node.get('originalOffset') == '+08:00'), 'Computed Result originalOffset must be exactly +08:00')
        require((node.get('calculationPrecision') == 'second' and 'sourcePrecision' not in node))
        try:
            expected=dt.datetime.fromtimestamp(epoch,fixed).isoformat(timespec='seconds')
        except (OverflowError,OSError,ValueError) as ex:
            raise ContractValidationError('utcEpochSeconds is outside the supported calendar representation') from ex
        require((type(node.get('localDateTime')) is str and node['localDateTime'] == expected), 'Computed Result localDateTime must exactly equal fixed +08:00 seconds form from utcEpochSeconds')

def _validate_request_instants(value):
    """Check raw source instants semantically while preserving their source text/precision."""
    for node in walk(value):
        if not isinstance(node,dict) or 'utcEpochSeconds' not in node:continue
        try:
            epoch=node['utcEpochSeconds'];text=node['localDateTime'];offset=node['originalOffset']
            if type(epoch) is not int or not -(1<<63)<=epoch<(1<<63):raise ValueError('utcEpochSeconds is not Int64')
            if type(text) is not str:raise ValueError('localDateTime is not text')
            date=dt.datetime.fromisoformat(text)
            match=re.fullmatch(r'([+-])(\d{2}):?(\d{2})?',offset) if type(offset) is str else None
            if not match:raise ValueError('originalOffset has invalid syntax')
            hours=int(match.group(2));minutes=int(match.group(3) or '00')
            if hours>23 or minutes>59:raise ValueError('originalOffset is out of range')
            sign=1 if match.group(1)=='+' else -1
            declared_offset=dt.timedelta(minutes=sign*(hours*60+minutes))
        except (KeyError,TypeError,ValueError,OverflowError,OSError) as ex:
            raise RequestInstantError('InputRejected','A2_INPUT_SHAPE',str(ex)) from ex
        if date.utcoffset()!=declared_offset:
            raise RequestInstantError('Blocked','A2_INCONSISTENT_INPUT','local timestamp offset contradicts originalOffset')
        if declared_offset!=dt.timedelta(hours=8):
            raise RequestInstantError('Blocked','A2_UNSUPPORTED_SEMANTIC','outside fixed +08:00 synthetic profile')
        if date.microsecond:
            raise RequestInstantError('Blocked','A2_PRECISION_UNSUPPORTED','source instant is finer than integer seconds')
        if int(date.timestamp())!=epoch:
            raise RequestInstantError('Blocked','A2_INCONSISTENT_INPUT','local timestamp contradicts utcEpochSeconds')

def canonical(value,schema,path,overlay=False):
    if path=='result':_validate_computed_instants(value)
    if path=='request':_validate_request_instants(value)
    if overlay and (path in ('result.calculationStatus','result.diagnostics','result.scopeResults[].diagnostics')):
        require((value is None), 'Candidate cannot fabricate approved status/diagnostics')
        return None
    typ='null' if value is None else {dict:'object',list:'array',str:'string',int:'integer',bool:'boolean'}.get(type(value),'unsupported')
    require((typ in schema['types']), (path, typ, schema['types']))
    if typ=='null':return None
    if typ=='integer':require((-(1 << 63) <= value < 1 << 63));return value
    if typ=='boolean':
        if 'const' in schema:require((value is schema['const']))
        return value
    if typ=='string':
        value=unicodedata.normalize('NFC',value)
        if path.endswith('.value'):require((re.fullmatch('-?(0|[1-9][0-9]*)(\\.[0-9]+)?', value)), 'Noncanonical Decimal')
        if 'enum' in schema:require((value in schema['enum']))
        if 'const' in schema:require((value == schema['const']))
        return value
    if typ=='object':
        if 'discriminator' in schema:
            discriminator=schema['discriminator'];key=value.get(discriminator['property'])
            require((type(key) is str and key in discriminator['variants']), (path, 'unknown discriminant', key))
            return canonical(value,discriminator['variants'][key],path,overlay)
        props=schema['properties'];require((set(value) <= set(props)), (path, 'unknown fields', set(value) - set(props)))
        require((all((k in value for k, s in props.items() if s.get('required')))), (path, 'required field'))
        return {k:canonical(value[k],props[k],path+'.'+k,overlay) for k in sorted(value)}
    if schema['items'].get('emptyOnly'):require((value == []));return []
    values=[canonical(x,schema['items'],path+'[]',overlay) for x in value]
    order=schema['ordering']
    if order.startswith('key:'):
        key=order[4:];keys=[v[key] for v in values];require((len(set(keys)) == len(keys)), (path, 'duplicate ID'));values.sort(key=lambda x:x[key])
    elif order=='tuple:startUtcEpochSeconds,endUtcEpochSeconds':
        require((len({v['startUtcEpochSeconds'] for v in values}) == len(values)))
        values.sort(key=lambda x:(x['startUtcEpochSeconds'],x['endUtcEpochSeconds']))
    elif order=='path-set:taskIds,relationIds':
        keys=[(tuple(v['taskIds']),tuple(v['relationIds'])) for v in values];require((len(set(keys)) == len(keys)))
        values.sort(key=lambda x:(x['taskIds'],x['relationIds']))
    elif order=='string-set':require((len(set(values)) == len(values)));values.sort()
    else:require((order == 'sequence'))
    return values
def digest(value,schema,path,overlay=False):
    return hashlib.sha256(json.dumps(canonical(value,schema,path,overlay),ensure_ascii=False,sort_keys=True,separators=(',',':')).encode()).hexdigest()

def input_hash(request,registry):
    return 'sha256:'+digest(request,registry['inputWhitelist'],'request')

def core_output_hash(request,result,registry):
    """Return a formal A2 hash only after the entire authoritative Result validates."""
    validate_result(result,registry,request,candidate=False)
    ih=input_hash(request,registry)
    fields=registry['coreOutputProjectionFields']
    allowed={'hashProfileId':request['hashProfileId'],'hashProfileVersion':request['hashProfileVersion'],
             'inputHash':ih,'result':result}
    require((fields == ['hashProfileId', 'hashProfileVersion', 'inputHash', 'result']))
    projection={k:allowed[k] for k in fields}
    normalized={
        'hashProfileId':canonical(projection['hashProfileId'],registry['inputWhitelist']['properties']['hashProfileId'],'projection.hashProfileId'),
        'hashProfileVersion':canonical(projection['hashProfileVersion'],registry['inputWhitelist']['properties']['hashProfileVersion'],'projection.hashProfileVersion'),
        'inputHash':projection['inputHash'],
        'result':canonical(result,registry['resultWhitelist'],'result'),
    }
    raw=json.dumps(normalized,ensure_ascii=False,sort_keys=True,separators=(',',':')).encode('utf-8')
    return 'sha256:'+hashlib.sha256(raw).hexdigest()
def walk(x):
    yield x
    if isinstance(x,dict):
        for v in x.values():yield from walk(v)
    if isinstance(x,list):
        for v in x:yield from walk(v)

# Contract identities only, not activity network calculation.
EVIDENCE_NAMESPACE=uuid.UUID('e6431425-12c1-5354-89d6-3a76a807305b')
DIAGNOSTIC_NAMESPACE=uuid.UUID('7880ab7b-5744-58a6-a681-76a0bbc7c487')
def identity_bytes(x):
    def normalize(v):
        if isinstance(v,str):return unicodedata.normalize('NFC',v)
        if type(v) is dict:return {unicodedata.normalize('NFC',k):normalize(i) for k,i in sorted(v.items())}
        if type(v) is list:return [normalize(i) for i in v]
        if type(v) is int:require((-(1 << 63) <= v < 1 << 63))
        return v
    return json.dumps(normalize(x),ensure_ascii=False,sort_keys=True,separators=(',',':'))
def evidence_id(request,evidence):
    key={k:evidence[k] for k in ('scopeId','taskId','kind','field','relationId','constraintId','calendarId','calendarRevisionId','sourceRecordId','sourceRevisionId','seconds','lagSeconds')}
    key.update(identityVersion='A2-EVIDENCE-ID-v1',projectId=request['projectId'],scheduleVersionId=request['scheduleVersionId'],relatedTaskIds=sorted(set(evidence['relatedTaskIds'])))
    for k in ('inputInstant','boundInstant','resolvedInstant'):key[k]=evidence[k]['utcEpochSeconds'] if evidence[k] is not None else None
    return str(uuid.uuid5(EVIDENCE_NAMESPACE,identity_bytes(key)))
def diagnostic_id(request,diagnostic):
    key={k:diagnostic[k] for k in ('code','severity','scopeId')}
    key.update(identityVersion='A2-DIAGNOSTIC-ID-v1',projectId=request['projectId'],scheduleVersionId=request['scheduleVersionId'])
    for k in ('affectedTaskIds','affectedRelationIds','affectedCalendarIds','sourceRecordIds'):key[k]=sorted(set(diagnostic[k]))
    return str(uuid.uuid5(DIAGNOSTIC_NAMESPACE,identity_bytes(key)))
def validate_sources(request,historical_request,source_file_sha256):
    """Validate supplied immutable synthetic source context, never load a hidden file.
    Caller verifies historical bytes against sha before passing this context.
    Existing Calendar source revisions remain unchanged, bound to those exact bytes.
    """
    require((re.fullmatch('[0-9a-f]{64}', source_file_sha256)))
    records=request['syntheticSourceRecords'];ids={r['recordId'] for r in records};require((len(ids) == len(records)))
    old_cal={c['sourceRecordId']:c for c in historical_request['calendars']}
    for record in records:
        kind=record.get('recordKind')
        if kind=='SyntheticCalendarDefinition':
            require((set(record) == {'recordId', 'recordRevisionId', 'recordKind', 'ruleVersion', 'sourceReference', 'recordScope', 'notExternalEvidence'}))
            require((record['notExternalEvidence'] is True))
            require((set(record['sourceReference']) == {'path', 'description'} and all(record['sourceReference'].values())))
            require((record['recordId'] in old_cal))
            original=old_cal[record['recordId']]
            require((record == original['syntheticSourceRecord']), 'Calendar source identity/revision/context changed')
            cal=next(c for c in request['calendars'] if c['sourceRecordId']==record['recordId'])
            require((cal == original), 'Calendar definition or resolved provenance changed')
            keys='calendarKey timeZoneId ruleDefinitionFromExistingCaseSpec coverageStart coverageEndExclusive resolvedWorkIntervals calendarRuleVersion utcOffsetProcessingBasis'.split()
            raw=json.dumps({k:cal[k] for k in keys},sort_keys=True,separators=(',',':'),ensure_ascii=False).encode()
            require(('sha256:' + hashlib.sha256(raw).hexdigest() == cal['contentHash']))
        elif kind=='SyntheticFixtureMapping':
            require((set(record) == {'recordId', 'recordRevisionId', 'recordKind', 'synthetic', 'notExternalEvidence', 'mappingRevision', 'basis'}))
            require((record['synthetic'] is True and record['notExternalEvidence'] is True))
            mapping_revision=record['mappingRevision']
            require((mapping_revision in ('A2-SOURCE-MAPPING-DRAFT-01', 'A2-SOURCE-MAPPING@1.0.0')))
            b=record['basis'];require((set(b) == {'sourceFixtureId', 'sourceFixtureSha256', 'sourceScheduleVersionId', 'sourceEntityId', 'sourceEntityRevisionId', 'sourceFieldPaths'}))
            require((b['sourceFixtureSha256'] == source_file_sha256))
            require((b['sourceScheduleVersionId'] == historical_request['scheduleVersionId']))
            require((b['sourceFieldPaths'] and len(set(b['sourceFieldPaths'])) == len(b['sourceFieldPaths'])))
            namespace=uuid.UUID('d71b3d50-ef94-4b9a-b321-f1c35c9696d8')
            require((record['recordRevisionId'] == str(uuid.uuid5(namespace, record['recordId'] + '/' + source_file_sha256 + '/' + mapping_revision))))
            entities={a['taskId']:('Activity',a['activityRevisionId']) for a in historical_request['activities']}
            entities.update({r['relationId']:('Relationship',r['revisionId']) for r in historical_request['relationships']})
            entities.update({c['constraintId']:('Constraint',c['revisionId']) for c in historical_request['constraints']})
            entities.update({t['scopeId']:('AnalysisTarget',None) for t in historical_request['analysisTargets']})
            entities[historical_request['projectId']]=('ProjectStart',None)
            entity_kind,revision=entities[b['sourceEntityId']]
            require((b['sourceEntityRevisionId'] == revision))
            require((record['recordId'] == str(uuid.uuid5(namespace, b['sourceFixtureId'] + '/source/' + entity_kind + '/' + b['sourceEntityId']))))
        else:raise ContractValidationError('Unsupported synthetic recordKind: '+str(kind))
        uuid.UUID(record['recordId']);uuid.UUID(record['recordRevisionId'])
def validate_result(result,registry,request,candidate=False):
    canonical(result,registry['resultWhitelist'],'result',candidate)
    validate_result_binding(request,result,registry)
    evidence={e['evidenceId']:e for e in result['evidenceRecords']};require((len(evidence) == len(result['evidenceRecords'])))
    for eid,e in evidence.items():require((eid == evidence_id(request, e)), 'Evidence semantic identity mismatch')
    for scope in result['scopeResults']:
        for row in scope['tasks']:
            for field in ('forwardEvidence','backwardEvidence','floatChecks'):
                for eid in row[field]:
                    require((eid in evidence and evidence[eid]['taskId'] == row['taskId']))
                    require((evidence[eid]['scopeId'] in (None, scope['scopeId'])))
    if candidate:return
    targets={t['scopeId'] for t in request['analysisTargets']};seen=set();root=result['diagnostics']
    codes=registry['diagnosticPolicy']['resultCodes']
    valid_ids={k:{x[idkey] for x in request[collection]} for k,collection,idkey in [('affectedTaskIds','activities','taskId'),('affectedRelationIds','relationships','relationId'),('affectedCalendarIds','calendars','calendarId'),('sourceRecordIds','syntheticSourceRecords','recordId')]}
    for d in root:
        require((d['diagnosticId'] not in seen));seen.add(d['diagnosticId'])
        require((d['code'] in codes and d['severity'] == codes[d['code']]['severity']))
        require((d['scopeId'] is None or d['scopeId'] in targets))
        require((d['diagnosticId'] == diagnostic_id(request, d)))
        for field,ids in valid_ids.items():require((set(d[field]) <= ids))
        if d['code']=='A2_TARGET_SHORTFALL':
            scope=next((s for s in result['scopeResults'] if s['scopeId']==d['scopeId']),None)
            require((scope is not None and d['scopeId'] is not None))
            negative={t['taskId'] for t in scope['tasks'] if t['totalFloatSeconds'] is not None and t['totalFloatSeconds']<0}
            require((d['affectedTaskIds'] and set(d['affectedTaskIds']) <= negative))
    for scope in result['scopeResults']:
        sid=scope['scopeId'];require((sid in targets))
        require((all((d['scopeId'] == sid for d in scope['diagnostics']))))
        require((sorted(scope['diagnostics'], key=lambda x: x['diagnosticId']) == sorted([d for d in root if d['scopeId'] == sid], key=lambda x: x['diagnosticId'])), 'Scope diagnostics must exactly mirror root catalog')
    status=result['calculationStatus'];errors=[d for d in root if d['severity']=='Error']
    if status=='Blocked':
        require((errors and result['scopeResults'] == []), 'Blocked is whole request; no authoritative Scope values')
        require((result['evidenceRecords'] == [] and result['effectiveRelationships'] == [] and (result['effectiveConstraints'] == [])))
        require(('durationConversionEvidence' not in result))
    elif status=='Computed':
        require((not errors and {s['scopeId'] for s in result['scopeResults']} == targets))
        for scope in result['scopeResults']:
            negative=False
            for t in scope['tasks']:
                fields=('ls','lf','startFloatSeconds','finishFloatSeconds','totalFloatSeconds','freeFloatSeconds')
                if t['scopeMembership']=='InScope':
                    require((all((t[k] is not None for k in fields)) and t['nullReasons'] == []))
                    negative|=t['totalFloatSeconds']<0
                else:
                    require((t['scopeMembership'] == 'OutOfScope' and all((t[k] is None for k in fields))))
                    require(({n['field'] for n in t['nullReasons']} == set(fields) and all((n['code'] == 'OutOfScope' for n in t['nullReasons']))))
            if negative:require((any((d['code'] == 'A2_TARGET_SHORTFALL' for d in scope['diagnostics']))))
    else:raise ContractValidationError('Limited reserved; no approved partial isolation profile')

def validate_result_binding(request,result,registry):
    """Bind a validated Result identity and each Scope target to its Request.

    This is a contract/hash gate, not a CPM recalculation. The Request and
    Result shapes are normalized first; exact Scope cardinality and target
    identity are then compared before any formal CoreOutputHash is returned.
    """
    canonical(request,registry['inputWhitelist'],'request')
    require(result['projectId']==request['projectId'],'Result projectId does not match Request')
    require(result['scheduleVersionId']==request['scheduleVersionId'],'Result scheduleVersionId does not match Request')
    targets=request['analysisTargets']
    target_by_scope={target['scopeId']:target for target in targets}
    require(len(target_by_scope)==len(targets),'Request contains duplicate AnalysisTarget scopeId')
    scopes=result['scopeResults']
    # The published 1.1.0 Result contract intentionally emits no authoritative
    # Scope values for a request-level Blocked result. Such a result has no
    # Scope identities to bind; validate_result below still enforces its Error
    # diagnostics and empty-result invariants. Every scope-producing Result is
    # required to map the complete target set exactly.
    if result['calculationStatus']=='Blocked' and not scopes:
        return
    scope_by_id={scope['scopeId']:scope for scope in scopes}
    require(len(scope_by_id)==len(scopes),'Result contains duplicate ScopeId')
    require(set(scope_by_id)==set(target_by_scope),'Result Scope set must exactly match Request AnalysisTarget set')
    for scope_id,target in target_by_scope.items():
        scope=scope_by_id[scope_id]
        for result_field,request_field in (
            ('targetTaskId','targetTaskId'),
            ('targetEndpoint','endpoint'),
            ('anchorBasis','anchorBasis'),
            ('targetSource','targetSource'),
        ):
            require(scope[result_field]==target[request_field],
                    f'Result Scope {scope_id} {result_field} does not match Request AnalysisTarget')
        if target['anchorBasis']=='ExplicitTargetDate':
            require(target['targetDate'] is not None,'ExplicitTargetDate requires Request targetDate')
            require(scope['targetInstant']['utcEpochSeconds']==target['targetDate']['utcEpochSeconds'],
                    f'Result Scope {scope_id} targetInstant does not match explicit Request targetDate')

def classify_input(raw_text,registry):
    """Proposed API gate only. Returns a classification, never a scheduling Result."""
    try:
        request=json.loads(raw_text,object_pairs_hook=pairs,parse_constant=lambda x:(_ for _ in ()).throw(ValueError('nonfinite')))
        canonical(request,registry['inputWhitelist'],'request')
        time_fields={'calendarCoverageStart','calendarCoverageEndExclusive','coverageStart','coverageEndExclusive','startLocalInclusive','endLocalExclusive'}
        for obj in walk(request):
            if not isinstance(obj,dict):continue
            for key,text in obj.items():
                if key not in time_fields:continue
                date=dt.datetime.fromisoformat(text)
                if date.utcoffset()!=dt.timedelta(hours=8):return dict(outcome='Blocked',code='A2_UNSUPPORTED_SEMANTIC',resultAllowed=True)
                if date.microsecond:return dict(outcome='Blocked',code='A2_PRECISION_UNSUPPORTED',resultAllowed=True)
    except RequestInstantError as ex:
        return dict(outcome=ex.outcome,code=ex.code,resultAllowed=ex.outcome=='Blocked')
    except ValueError:
        return dict(outcome='InputRejected',code='A2_INPUT_SHAPE',resultAllowed=False)
    quantities=[(a['originalDuration'],a['calculationDurationSeconds'],True) for a in request['activities']]+[(r['originalLag'],r['lagSeconds'],False) for r in request['relationships']]
    for original,declared,activity in quantities:
        unit=original['unit'];value=fractions.Fraction(original['value'])
        if unit=='WorkingDay':value*=original['projectMinutesPerWorkingDay']*60
        elif unit=='Minute':value*=60
        elif unit!='Second':return dict(outcome='Blocked',code='A2_UNSUPPORTED_SEMANTIC',resultAllowed=True)
        if value.denominator!=1 or not -(1<<63)<=value<(1<<63):return dict(outcome='Blocked',code='A2_PRECISION_UNSUPPORTED',resultAllowed=True)
        if int(value)!=declared:return dict(outcome='Blocked',code='A2_INCONSISTENT_INPUT',resultAllowed=True)
        if (activity and value<=0) or (not activity and value<0):return dict(outcome='Blocked',code='A2_UNSUPPORTED_SEMANTIC',resultAllowed=True)
    return dict(outcome='AcceptedForContractValidation',code=None,resultAllowed=True)
