"""Run the installed validator on published synthetic Results and controlled mutations."""
from copy import deepcopy
import hashlib
import json
from pathlib import Path
import subprocess
import sys

script = Path(__file__).with_name("validate_a2_pilot_artifact.py")
new = ["--profile", "A2-SYNTHETIC-SCOPE-FLOAT-ERRATUM-1", "--scope", "Synthetic/Test-A2-Offline"]
old = ["--profile", "MSPDI-SYNTHETIC-RESULT-NULL-ERRATUM-1", "--scope", "Synthetic/Test-MSPDI-Pilot"]
fields = ("startFloatSeconds", "finishFloatSeconds", "totalFloatSeconds", "freeFloatSeconds")
pilot_dir, controls, output = (Path(a).resolve() for a in sys.argv[1:])
output.mkdir()
tests = []
def sha(p): return hashlib.sha256(p.read_bytes()).hexdigest()

def invoke(label, p, args, rc, strict_count=None, residual=None, kind=None, strict_valid=None):
    cmd = [sys.executable, "-B", str(script), str(p), *args]
    run = subprocess.run(cmd, capture_output=True, timeout=40)
    (output / (label+".stdout")).write_bytes(run.stdout)
    (output / (label+".stderr")).write_bytes(run.stderr)
    tests.append({"case": label, "args": cmd, "actualExit": run.returncode, "expectedExit": rc})
    assert run.returncode == rc, (label, run.stdout[:300], run.stderr)
    ret = json.loads(run.stdout)
    assert ret["sourceSha256"] == sha(p)
    if strict_count is not None:
        assert ret["strict"]["errorCount"] == strict_count
    if strict_valid is not None:
        assert ret["strict"]["valid"] == strict_valid
    if not args and rc != 3:
        assert ret["mode"] == "Strict" and ret["compatibility"] is None
    if residual is not None:
        assert ret["compatibility"]["unwaivedErrorCount"] == residual
    if kind:
        assert kind in {e["validator"] for e in ret["compatibility"]["unwaivedErrors"]}, label
    return ret

def write(path, val):
    path.write_text(json.dumps(val, ensure_ascii=False, indent=2)+"\n", encoding="utf-8")
    return path

pilot = pilot_dir / "result.json"
request = pilot_dir / "request.json"
protected = [pilot, request, pilot_dir/"snapshot.sqlite3", pilot_dir/"receipt.json", *sorted(controls.glob("GD-*.json"))]
before = [sha(f) for f in protected]
invoke("pilot_strict", pilot, [], 2, 51)
invoke("pilot_old", pilot, old, 0, 51, 0)
invoke("pilot_new", pilot, new, 0, 51, 0, strict_valid=False)
invoke("request_strict", request, ["--document","request"], 0, 0)
control_counts = {}
for p in sorted(controls.glob("GD-*.json")):
    envelope = json.loads(p.read_bytes())
    assert envelope["inputHash"] and envelope["coreOutputHash"]
    raw = write(output/(p.stem+"_result.json"), envelope["result"])
    if p.stem == "GD-026-2":
        invoke("control_strict", raw, [], 2, 107)
        invoke("control_old", raw, old, 2, 107, 8)
        invoke("control_new", raw, new, 0, 107, 0, strict_valid=False)
    else:
        def probe(label, args):
            ret = subprocess.run([sys.executable, "-B", str(script), str(raw), *args], capture_output=True, timeout=40)
            assert ret.returncode in (0,2), (label,ret.stderr,ret.stdout[:300])
            report = json.loads(ret.stdout)
            assert report["sourceSha256"] == sha(raw)
            (output/(label+".stdout")).write_bytes(ret.stdout)
            (output/(label+".stderr")).write_bytes(ret.stderr)
            tests.append({"case": label, "actualExit": ret.returncode, "observational": True})
            return report
        strict=probe(p.stem+"_strict", [])
        legacy=probe(p.stem+"_legacy", old)
        candidate=probe(p.stem+"_candidate", new)
        control_counts[p.stem]=[strict["strict"]["errorCount"],legacy["compatibility"]["unwaivedErrorCount"],
                                candidate["compatibility"]["unwaivedErrorCount"]]
assert {"GD-016b"} == set(control_counts), control_counts

original = json.loads((controls/"GD-026-2.json").read_bytes())["result"]
s, t = next((i,j) for i,row in enumerate(original["scopeResults"]) for j,task in enumerate(row["tasks"])
            if task["scopeMembership"]=="OutOfScope")
idx = next(j for j,task in enumerate(original["scopeResults"][s]["tasks"]) if task["scopeMembership"]=="InScope")
def mutate(label, func, rc=2, kind="ScopeFloatSemantics"):
    data=deepcopy(original)
    scope = data["scopeResults"][s]
    func(data,scope,scope["tasks"][t],scope["tasks"][idx])
    return invoke(label, write(output/(label+".json"), data), new, rc, kind=kind)
for name in fields:
    mutate("fake_zero_"+name, lambda d,s,o,i:o.update({name:0}))
    mutate("missing_"+name, lambda d,s,o,i:o.pop(name),kind="required")
    mutate("in_null_"+name, lambda d,s,o,i:i.update({name:None}))
    mutate("nonintegral_"+name, lambda d,s,o,i:i.update({name:1.5}),kind="type")
    mutate("integer_zero_"+name, lambda d,s,o,i:i.update({name:0}),0,None)
    mutate("integer_negative_"+name, lambda d,s,o,i:i.update({name:-42}),0,None)
    mutate("no_reason_"+name,lambda d,s,o,i:o.update(nullReasons=[n for n in o["nullReasons"] if n["field"]!=name]))
    mutate("duplicate_reason_"+name,lambda d,s,o,i:o["nullReasons"].append({"field":name,"code":"OutOfScope"}))
    mutate("wrong_reason_"+name,lambda d,s,o,i:next(n for n in o["nullReasons"] if n["field"]==name).update(code="ComputationUnavailable"))
    mutate("conflict_reason_"+name,lambda d,s,o,i:o["nullReasons"].append({"field":name,"code":"ComputationUnavailable"}))
    mutate("in_spurious_reason_"+name,lambda d,s,o,i:i["nullReasons"].append({"field":name,"code":"OutOfScope"}))
mutate("membership_flipped",lambda d,s,o,i:o.update(scopeMembership="InScope"))
mutate("outside_missing_list",lambda d,s,o,i:s["outOfScopeTaskIds"].remove(o["taskId"]))
mutate("overlap",lambda d,s,o,i:s["scopeMembershipTaskIds"].append(o["taskId"]))
mutate("duplicate_task",lambda d,s,o,i:s["tasks"].append(deepcopy(o)))
mutate("duplicate_scope",lambda d,s,o,i:d["scopeResults"].append(deepcopy(s)))
mutate("false_status",lambda d,s,o,i:d.update(calculationStatus="Blocked"))
mutate("no_scopes",lambda d,s,o,i:d.update(scopeResults=[]))
mutate("unrelated_duration_null",lambda d,s,o,i:o.update(durationSeconds=None),kind="type")
mutate("unrelated_extra",lambda d,s,o,i:o.update(otherFloatSeconds=None),kind="additionalProperties")
invoke("wrong_declaration",pilot,["--profile",new[1],"--scope",old[3]],3)
invoke("request_candidate",request,["--document","request",*new],3)
dup = output / "Duplicate_Property.json"
dup.write_bytes(b'{"a":1,"a":2}')
invoke("duplicate_json",dup,new,3)
assert [sha(p) for p in protected] == before
summary={"calls":len(tests),"passed":True,"unchangedBytes":True,"otherFrozenCases":control_counts,"cases":tests}
write(output/"Summary.json",summary)
print(json.dumps({k:v for k,v in summary.items() if k!="cases"},indent=2))
