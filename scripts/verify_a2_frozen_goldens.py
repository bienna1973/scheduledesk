from __future__ import annotations
import argparse, copy, hashlib, json, pathlib, sys, zipfile
ROOT=pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT/'scripts'))
import a2_contract_final_rules as rules
EXPECTED={
 'GD-016b':('sha256:1c0058efca2662c9e172172fb02ccda9ed0a097a5959abd132f07400ddc1df34','sha256:5d14646c70b7d3494cea2e2f9bae82edde7094330018cc411ce7836495885351',{'fixture.json':'320f4c5e2c4234b0a8e60de98f84d46eafba5acf886e08dc92deb9ee01c37f8a','expected.json':'01f0b6a1ee4caca3354ba4e9d577075a2151bfe5a605da2a432507961983cb95'}),
 'GD-026-2':('sha256:9d1471e3403e8e3ddc54ef2f16209a980b32f58d46272f509d32a7929b3a372e','sha256:b25b77e2cd2af417791d56a1fa830d3a04c36bc7d02f70d0c97752c03f414bc9',{'fixture.json':'212422e82c59ef52cacd29aad67cae23654f7294b1b000357924a6dd34d90997','expected.json':'3d258438d860c8ce50849d225a968fbd25e860af95f8819410ba0aab62370fcd'})}
VERSIONS={'rules':'CORE-M0-01-A2-RULES@1.0.0','supportId':'BASELINE-CORE-A2','supportVersion':'1.0.0','request':'ScheduleCalculationRequest@1.1.0','result':'ScheduleCalculationResult@1.1.0','hashId':'CORE-CANONICAL','hashVersion':'1.1.0'}
def need(ok,msg):
 if not ok: raise ValueError(msg)
def read(path): return rules.read(path)
def sha(path): return hashlib.sha256(path.read_bytes()).hexdigest()
def check(root: pathlib.Path):
 root=root.resolve(); reg=read(root/'docs/contracts/a2-1.1.0/contract-registry.json'); need(reg['status']=='PUBLISHED_FOR_A2_GOLDEN_REVIEW','published contract status mismatch')
 report=root/'docs/reviews/CORE-M0-01-WAVE-A2-PUBLISH-01A-HASH-GATE/CORE-M0-01-WAVE-A2-PUBLISH-01A-HASH-GATE-ChatGPT独立验收.md'
 report_sha='77d9d1f52a68fce792cacc73f62b0ae9838d06107d90e7d06cdc0a26d254924c'
 need(sha(report)==report_sha,'ChatGPT independent review report SHA mismatch')
 review_zip=root/'docs/reviews/CORE-M0-01-WAVE-A2-PUBLISH-01A-HASH-GATE/02_ChatGPT独立复审资料.zip'
 with zipfile.ZipFile(review_zip) as z:
  need(z.testzip() is None,'archived review ZIP CRC failure')
  listed={}
  for line in (root/'docs/reviews/CORE-M0-01-WAVE-A2-PUBLISH-01A-HASH-GATE/SHA256.txt').read_text(encoding='utf-8').splitlines():
   if not line.strip():continue
   h,n=line.split('  ',1);listed[n]=h
  for n,h in listed.items(): need(hashlib.sha256(z.read(n)).hexdigest()==h,f'review package member SHA mismatch: {n}')
 auth=root/'docs/approvals/CORE-M0-01-WAVE-A2-FREEZE-01/user-authorization-source.md'
 auth_sha=sha(auth)
 need(auth_sha=='e8b88ac40d5d18f43a65094b22a95fff7feb45946b909becd624f9c8a2f6c274','user approval evidence digest mismatch')
 approval=root/'docs/approvals/CORE-M0-01-WAVE-A2-FREEZE-01-APPROVAL.md'
 text=approval.read_text(encoding='utf-8')
 for case,(ih,ch,_) in EXPECTED.items(): need(case in text and ih in text and ch in text,'approval record does not bind authorized case and hashes')
 need(report_sha in text and auth_sha in text,'approval record omits evidence digest')
 for case,(input_hash,core_hash,source_hashes) in EXPECTED.items():
  frozen=root/'docs/golden-fixtures/frozen-1.1.0'/case; candidate=root/'docs/golden-fixtures/freeze-candidates-1.1.0'/case
  fx=read(frozen/'fixture.json'); ex=read(frozen/'expected.json'); mf=read(frozen/'manifest.json')
  cfx=read(candidate/'fixture.json'); cex=read(candidate/'expected.json'); cmf=read(candidate/'manifest.json')
  need(sha(candidate/'fixture.json')==source_hashes['fixture.json'],case+' candidate fixture bytes changed')
  need(sha(candidate/'expected.json')==source_hashes['expected.json'],case+' candidate Expected bytes changed')
  need((frozen/'fixture.json').read_bytes()==(candidate/'fixture.json').read_bytes(),case+' fixture differs from candidate')
  need(ex['caseId']==case==fx['caseId']==mf['caseId'],'case identity mismatch '+case)
  need(ex['lifecycle']=={'readyForFreeze':True,'frozen':True,'state':'Frozen'},case+' Expected lifecycle invalid')
  need(mf['readyForFreeze'] is True and mf['frozen'] is True and mf['state']=='Frozen',case+' Manifest lifecycle invalid')
  need(cex['lifecycle']=={'readyForFreeze':True,'frozen':False,'state':'ReadyForFreeze_PendingChatGPTFormalHashReview'},case+' source Candidate changed')
  ce=copy.deepcopy(ex);ce.pop('lifecycle');cc=copy.deepcopy(cex);cc.pop('lifecycle');need(ce==cc,case+' Frozen Expected changed outside lifecycle envelope')
  cm=copy.deepcopy(mf)
  for k in ('expectedSha256','readyForFreeze','frozen','state'):cm.pop(k,None)
  ccm=copy.deepcopy(cmf)
  for k in ('expectedSha256','readyForFreeze','frozen','state'):ccm.pop(k,None)
  need(cm==ccm,case+' Manifest changed outside Frozen lifecycle')
  q=fx['request'];r=ex['result'];need(ex['hashes']=={'inputHash':input_hash,'coreOutputHash':core_hash},case+' Expected Hash mismatch')
  need(mf['inputHash']==input_hash and mf['coreOutputHash']==core_hash,case+' Manifest Hash mismatch')
  need(r['calculationStatus']=='Computed',case+' expected status mismatch')
  need(r.get('quality') is None,case+' has unauthorized Quality axis')
  for k,v in [('rules',VERSIONS['rules']),('supportId',VERSIONS['supportId']),('supportVersion',VERSIONS['supportVersion']),('request',VERSIONS['request']),('result',VERSIONS['result']),('hashId',VERSIONS['hashId']),('hashVersion',VERSIONS['hashVersion'])]:need(mf['contractVersions'][k]==v,case+' version '+k+' mismatch')
  need(sha(frozen/'fixture.json')==mf['fixtureSha256'],case+' fixture manifest digest mismatch')
  need(sha(frozen/'expected.json')==mf['expectedSha256'],case+' Expected manifest digest mismatch')
  history=frozen/mf['sourceHistoryPath'];need(history.is_file() and sha(history)==mf['sourceHistorySha256']==fx['sourceHistory']['sha256'],case+' source history mismatch')
  rules.validate_sources(q,read(history)['request'],sha(history));rules.validate_result(r,reg,q)
  need(rules.input_hash(q,reg)==input_hash,case+' InputHash recompute mismatch')
  need(rules.core_output_hash(q,r,reg)==core_hash,case+' CoreOutputHash recompute mismatch')
  ve=ex['verificationEvidence'];ae=ex['authoringEvidence']
  for rel,stored in ((ve['mathReviewReport'],ve['mathReviewReportSha256']),(ve['independentReviewerProgram'],None),(ae['reviewedWorksheet']['inputFixturePath'],ae['reviewedWorksheet']['inputFileSha256']),(ae['sourceDraftAudit']['reportPath'],ae['sourceDraftAudit']['reportSha256'])):
   p=(frozen/rel).resolve();need(p.is_relative_to(root) and p.is_file(),case+' missing/outside evidence reference '+rel)
   if stored:need(sha(p)==stored,case+' evidence SHA mismatch '+rel)
  target=ae['reviewedWorksheet'].get('analysisTargets',[])
  for t in target:
   ref=t.get('targetSourceRef')
   if ref and ref.get('path'):
    source=(root/ref['path'].split('#',1)[0]).resolve();need(source.is_relative_to(root) and source.is_file(),case+' target source path missing '+ref['path'])
  if case=='GD-026-2':
   need(any(t['totalFloatSeconds']==-7200 for s in r['scopeResults'] for t in s['tasks'] if t['scopeMembership']=='InScope'), 'GD-026-2 negative TF not preserved')
   need(any(s['scopeId']=='d5000000-0000-4000-8000-000000000002' for s in r['scopeResults']),'GD-026-2 Scope D missing')
  print(case,'PASS',input_hash,core_hash,'frozen expected SHA256='+sha(frozen/'expected.json'))
 print('APPROVAL, review package, Frozen Candidate immutability, identities, versions, paths, diagnostics/result schema and four formal hashes PASS')
if __name__=='__main__':
 ap=argparse.ArgumentParser();ap.add_argument('--root',type=pathlib.Path,default=ROOT);a=ap.parse_args();check(a.root)
