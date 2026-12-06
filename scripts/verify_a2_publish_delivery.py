"""Independent-directory verifier for the complete A2 PUBLISH-01 delivery ZIP."""
import argparse,hashlib,json,pathlib,subprocess,sys,tempfile,zipfile

def run(name,args,cwd):
    p=subprocess.run([str(x) for x in args],cwd=cwd,capture_output=True,text=True,encoding='utf-8',errors='replace')
    print(f'[{name}] exit={p.returncode}')
    if p.stdout:print(p.stdout,end='' if p.stdout.endswith('\n') else '\n')
    if p.stderr:print(p.stderr,end='' if p.stderr.endswith('\n') else '\n',file=sys.stderr)
    if p.returncode:raise SystemExit(f'{name} FAILED')

def main():
    ap=argparse.ArgumentParser();ap.add_argument('--data',type=pathlib.Path,required=True);args=ap.parse_args();root=args.data.resolve()
    manifest=root/'10_SHA256校验清单.txt';count=0
    for line in manifest.read_text(encoding='utf-8').splitlines():
        if not line.strip() or line.startswith('SHA-256  '):continue
        expected,rel=line.split('  ',1);p=(root/rel).resolve()
        if not p.is_relative_to(root):raise SystemExit('manifest path escapes package')
        actual=hashlib.sha256(p.read_bytes()).hexdigest()
        if actual!=expected:raise SystemExit(f'checksum mismatch: {rel}')
        count+=1
    print('DELIVERY CHECKSUMS PASS',count)
    scripts=root/'08_验证脚本与实际日志'/'scripts'
    run('P0 and request/result protocol tests',[sys.executable,scripts/'test_a2_publish_01.py','--data',root],root)
    run('A2 formal cases and independent hashes/math',[sys.executable,scripts/'verify_a2_published_package.py','--data',root],root)
    old=root/'07_独立审查资料'/'01A-original-delivery.zip'
    with zipfile.ZipFile(old) as z:
        if z.testzip() is not None:raise SystemExit('original 01A package CRC failure')
        temp=pathlib.Path(tempfile.mkdtemp(prefix='a2-publish-01a-review-'))
        for n in z.namelist():
            p=(temp/n).resolve()
            if not p.is_relative_to(temp):raise SystemExit('unsafe entry in original 01A ZIP')
        z.extractall(temp)
    candidates=list(temp.rglob('verify_a2_contract_01a_delivery.py'))
    if len(candidates)!=1:raise SystemExit('could not locate original 01A offline verifier')
    run('historical 01A package, Frozen and four 1.0.1 hashes',[sys.executable,candidates[0]],candidates[0].parent)
    print('OFFLINE DELIVERY RECHECK PASS; .NET 10/82 C# tests remain historical evidence only.')

if __name__=='__main__':main()
