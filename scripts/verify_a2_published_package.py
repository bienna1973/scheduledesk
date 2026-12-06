"""Offline validator for A2 1.1.0 formal contract and review-ready Golden cases."""
import argparse,copy,datetime as dt,hashlib,json,pathlib,re,sys,tempfile,unicodedata,runpy
import a2_contract_final_rules as rules

VERSIONS={'rules':'CORE-M0-01-A2-RULES@1.0.0','supportId':'BASELINE-CORE-A2','supportVersion':'1.0.0',
          'request':'ScheduleCalculationRequest@1.1.0','result':'ScheduleCalculationResult@1.1.0',
          'hashId':'CORE-CANONICAL','hashVersion':'1.1.0'}

def read_json(p):return rules.read(p)
def sha_bytes(b):return hashlib.sha256(b).hexdigest()
def require(cond,msg):
    if not cond:raise AssertionError(msg)

def independent_canonical(value,schema,path):
    """Second implementation; deliberately does not call rules.canonical/digest."""
    if schema.get('discriminator'):
        d=schema['discriminator'];kind=value.get(d['property'])
        require(type(kind) is str and kind in d['variants'],f'{path}: unknown union discriminator')
        return independent_canonical(value,d['variants'][kind],path)
    typ='null' if value is None else ('object' if type(value) is dict else 'array' if type(value) is list else 'string' if type(value) is str else 'integer' if type(value) is int else 'boolean' if type(value) is bool else 'invalid')
    require(typ in schema['types'],f'{path}: type {typ} outside schema')
    if typ=='null':return None
    if typ=='integer':require(-(1<<63)<=value<(1<<63),f'{path}: Int64 overflow');return value
    if typ=='boolean':
        if 'const' in schema:require(value is schema['const'],f'{path}: const mismatch')
        return value
    if typ=='string':
        x=unicodedata.normalize('NFC',value)
        if path.endswith('.value'):require(re.fullmatch(r'-?(0|[1-9][0-9]*)(\.[0-9]+)?',x) is not None,f'{path}: invalid Decimal text')
        if 'enum' in schema:require(x in schema['enum'],f'{path}: enum mismatch')
        if 'const' in schema:require(x==schema['const'],f'{path}: const mismatch')
        return x
    if typ=='object':
        props=schema['properties'];require(set(value)<=set(props),f'{path}: unexpected property')
        require(all(k in value for k,v in props.items() if v.get('required')),f'{path}: required property missing')
        return {k:independent_canonical(value[k],props[k],path+'.'+k) for k in sorted(value)}
    if schema['items'].get('emptyOnly'):require(value==[],f'{path}: must be empty');return []
    items=[independent_canonical(x,schema['items'],path+'[]') for x in value]
    order=schema['ordering']
    if order.startswith('key:'):
        key=order[4:];values=[x[key] for x in items];require(len(set(values))==len(values),f'{path}: duplicate stable key');items.sort(key=lambda x:x[key])
    elif order=='tuple:startUtcEpochSeconds,endUtcEpochSeconds':
        require(len({x['startUtcEpochSeconds'] for x in items})==len(items),f'{path}: duplicate interval start')
        items.sort(key=lambda x:(x['startUtcEpochSeconds'],x['endUtcEpochSeconds']))
    elif order=='path-set:taskIds,relationIds':
        keys=[(tuple(x['taskIds']),tuple(x['relationIds'])) for x in items];require(len(set(keys))==len(keys),f'{path}: duplicate path');items.sort(key=lambda x:(x['taskIds'],x['relationIds']))
    elif order=='string-set':require(len(set(items))==len(items),f'{path}: duplicate string');items.sort()
    else:require(order=='sequence',f'{path}: unspecified array order')
    return items

def json_bytes(value):return json.dumps(value,ensure_ascii=False,sort_keys=True,separators=(',',':')).encode('utf-8')
def independent_input_hash(q,reg):return 'sha256:'+sha_bytes(json_bytes(independent_canonical(q,reg['inputWhitelist'],'request')))
def independent_core_hash(q,r,reg):
    projection={'hashProfileId':q['hashProfileId'],'hashProfileVersion':q['hashProfileVersion'],
                'inputHash':independent_input_hash(q,reg),'result':independent_canonical(r,reg['resultWhitelist'],'result')}
    return 'sha256:'+sha_bytes(json_bytes(projection))

def independent_result_instants(result):
    fixed=dt.timezone(dt.timedelta(hours=8))
    for node in rules.walk(result):
        if not isinstance(node,dict) or 'utcEpochSeconds' not in node:continue
        epoch=node['utcEpochSeconds'];require(type(epoch) is int and -(1<<63)<=epoch<(1<<63),'Result epoch outside Int64')
        require(node.get('originalOffset')=='+08:00','Result offset is not canonical')
        require(node.get('calculationPrecision')=='second' and 'sourcePrecision' not in node,'Result precision tag invalid')
        text=dt.datetime.fromtimestamp(epoch,fixed).isoformat(timespec='seconds')
        require(node.get('localDateTime')==text,'Result datetime not canonical for epoch')

def run_independent_math(case,folder):
    expected=read_json(folder/'expected.json');fixture=read_json(folder/'fixture.json')
    worksheet=expected['authoringEvidence']['reviewedWorksheet']
    temp=pathlib.Path(tempfile.mkdtemp(prefix='a2-math-'+case+'-'))
    sub='02_GD-016b候选审核资料' if case=='GD-016b' else '03_GD-026-2候选审核资料'
    target=temp/sub;target.mkdir(parents=True)
    (target/'fixture.json').write_text(json.dumps(fixture,ensure_ascii=False),encoding='utf-8')
    (target/'expected-candidate.json').write_text(json.dumps({'tasks':worksheet['tasks']},ensure_ascii=False),encoding='utf-8')
    script=folder/'evidence'/'independent-network-review.py'
    ns=runpy.run_path(str(script))
    ns['review'](case,temp)

def verify(root):
    root=pathlib.Path(root);contract=root/'02_正式Request_Result_Hash契约'
    if not contract.exists():contract=root/'03_正式Request_Result_Hash契约'
    if not contract.exists():contract=root/'contracts'/'a2-1.1.0'
    if not contract.exists():contract=root.parent.parent/'contracts'/'a2-1.1.0'
    reg=read_json(contract/'contract-registry.json');require(reg['status']=='PUBLISHED_FOR_A2_GOLDEN_REVIEW','contract not formally published')
    require(reg['publication']['request']==VERSIONS['request'],'Request version mismatch')
    require(reg['publication']['result']==VERSIONS['result'],'Result version mismatch')
    require(reg['publication']['canonicalHash']==f"{VERSIONS['hashId']}@{VERSIONS['hashVersion']}",'Hash version mismatch')
    require('durationConversionEvidence' not in reg['resultWhitelist']['properties'],'Q-CONTRACT-02 leaked into A2 Result')
    checks=[];hashes={}
    for case in ('GD-016b','GD-026-2'):
        folder=root/case
        if not folder.exists():folder=root/('04_GD-016b正式冻结候选' if case=='GD-016b' else '05_GD-026-2正式冻结候选')
        if not folder.exists():folder=root/'golden-fixtures'/'freeze-candidates-1.1.0'/case
        fixture=read_json(folder/'fixture.json');expected=read_json(folder/'expected.json');manifest=read_json(folder/'manifest.json')
        q=fixture['request'];result=expected['result']
        require(expected['caseId']==case==fixture['caseId']==manifest['caseId'],case+' ID mismatch')
        require(fixture['sourceMappingRevision']=='A2-SOURCE-MAPPING@1.0.0',case+' fixture mapping revision mismatch')
        require(all(x['recordKind']!='SyntheticFixtureMapping' or x['mappingRevision']=='A2-SOURCE-MAPPING@1.0.0' for x in q['syntheticSourceRecords']),case+' source mapping record revision mismatch')
        require(expected['lifecycle']=={'readyForFreeze':True,'frozen':False,'state':'ReadyForFreeze_PendingChatGPTFormalHashReview'},case+' lifecycle invalid')
        require(fixture['lifecycle']['readyForFreeze'] is True and fixture['lifecycle']['frozen'] is False,case+' fixture lifecycle invalid')
        for key,val in [('requestSchemaVersion',VERSIONS['request']),('hashProfileId',VERSIONS['hashId']),('hashProfileVersion',VERSIONS['hashVersion']),('rulesVersion',VERSIONS['rules']),('supportProfileId',VERSIONS['supportId']),('supportProfileVersion',VERSIONS['supportVersion'])]:require(q[key]==val,case+' request '+key+' version mismatch')
        for key,val in [('resultSchemaVersion',VERSIONS['result']),('rulesVersion',VERSIONS['rules']),('supportProfileId',VERSIONS['supportId']),('supportProfileVersion',VERSIONS['supportVersion'])]:require(result[key]==val,case+' result '+key+' version mismatch')
        history=folder/'history'/'r2-fixture.json';old=read_json(history)['request'];history_sha=sha_bytes(history.read_bytes())
        require(fixture['sourceHistory']['sha256']==history_sha==manifest['sourceHistorySha256'],case+' historical source digest mismatch')
        rules.validate_sources(q,old,history_sha);rules.validate_result(result,reg,q);independent_result_instants(result)
        ih1=rules.input_hash(q,reg);ih2=independent_input_hash(q,reg)
        ch1=rules.core_output_hash(q,result,reg);ch2=independent_core_hash(q,result,reg)
        require(ih1==ih2==expected['hashes']['inputHash']==manifest['inputHash'],case+' InputHash paths disagree')
        require(ch1==ch2==expected['hashes']['coreOutputHash']==manifest['coreOutputHash'],case+' CoreOutputHash paths disagree')
        require(sha_bytes((folder/'fixture.json').read_bytes())==manifest['fixtureSha256'],case+' fixture file digest mismatch')
        require(sha_bytes((folder/'expected.json').read_bytes())==manifest['expectedSha256'],case+' expected file digest mismatch')
        # Review envelope changes must not affect the authoritative CoreOutputHash.
        tampered=copy.deepcopy(expected);tampered['authoringEvidence']['reviewedWorksheet']['pendingFields']=['changed envelope note']
        require(rules.core_output_hash(q,tampered['result'],reg)==ch1,case+' envelope entered CoreOutputHash')
        worksheet=expected['authoringEvidence']['reviewedWorksheet']
        require(worksheet['caseId']==case and worksheet['tasks'],'review worksheet missing')
        rows={(x['scopeId'],x['taskId']):x for x in worksheet['tasks']}
        for scope in result['scopeResults']:
            for task in scope['tasks']:
                row=rows[(scope['scopeId'],task['taskId'])]
                for field,ws in [('es','ES'),('ef','EF'),('ls','LS'),('lf','LF')]:
                    require((task[field]['localDateTime'] if task[field] else None)==row[ws],case+' '+task['taskId']+' '+field+' mismatch')
                for field in ('durationSeconds','startFloatSeconds','finishFloatSeconds','totalFloatSeconds','freeFloatSeconds'):require(task[field]==row[field],case+' numeric '+field+' mismatch')
        # Canonical order and sensitivity checks.
        q2=copy.deepcopy(q);q2['activities'].reverse();q2['relationships'].reverse();q2['analysisTargets'].reverse();q2['syntheticSourceRecords'].reverse()
        require(rules.input_hash(q2,reg)==ih1 and independent_input_hash(q2,reg)==ih2,case+' request order changed InputHash')
        result2=copy.deepcopy(result);result2['scopeResults'].reverse();result2['evidenceRecords'].reverse()
        require(rules.core_output_hash(q,result2,reg)==ch1 and independent_core_hash(q,result2,reg)==ch2,case+' result order changed CoreOutputHash')
        hashes[case]={'inputHash':ih1,'coreOutputHash':ch1};checks.extend([case+': versions',case+': sources',case+': schema/status',case+': P0 instants',case+': dual InputHash',case+': dual CoreOutputHash',case+': manifest',case+': expected worksheet',case+': envelope exclusion',case+': stable array ordering'])
        run_independent_math(case,folder);checks.append(case+': independent network math program')
        print(case,'PASS',ih1,ch1)
    return {'status':'PASS','cases':hashes,'checks':checks,'checkCount':len(checks)}

if __name__=='__main__':
    ap=argparse.ArgumentParser();ap.add_argument('--data',type=pathlib.Path,required=True);args=ap.parse_args()
    result=verify(args.data);print(json.dumps(result,ensure_ascii=False,indent=2));sys.exit(0 if result['status']=='PASS' else 1)
