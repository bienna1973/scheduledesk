from __future__ import annotations
import copy, json, pathlib, subprocess, tempfile

ROOT = pathlib.Path(__file__).resolve().parents[1]
CLI = ROOT / 'tools/ScheduleDesk.Scheduling.Cli/bin/Release/net10.0/ScheduleDesk.Scheduling.Cli.dll'
REGISTRY = ROOT / 'docs/contracts/a2-1.1.0/CORE-CANONICAL-1.1.0-REGISTRY.json'
FIXTURE = ROOT / 'docs/golden-fixtures/frozen-1.1.0/GD-016b/fixture.json'

def run_case(name: str, kind: str, lag: int, expected_exit: int) -> None:
    fixture = json.loads(FIXTURE.read_text(encoding='utf-8'))
    fixture['request']['relationships'][0]['kind'] = kind
    fixture['request']['relationships'][0]['lagSeconds'] = lag
    with tempfile.TemporaryDirectory(prefix='a2-cli-align-') as td:
        folder = pathlib.Path(td)
        input_path, output_path = folder / 'input.json', folder / 'result.json'
        input_path.write_text(json.dumps(fixture, ensure_ascii=False), encoding='utf-8')
        proc = subprocess.run(['dotnet', str(CLI), '--a2-fixture', str(input_path), '--registry', str(REGISTRY), '--output', str(output_path)], text=True, capture_output=True)
        if proc.returncode != expected_exit:
            raise SystemExit(f'FAIL {name}: expected exit {expected_exit}, got {proc.returncode}; stderr={proc.stderr}')
        if expected_exit == 3:
            if output_path.exists() or 'INPUT REJECTED:' not in proc.stderr:
                raise SystemExit(f'FAIL {name}: InputRejected must emit no Result file; stderr={proc.stderr}')
        else:
            if not output_path.is_file(): raise SystemExit(f'FAIL {name}: expected Result output')
            result = json.loads(output_path.read_text(encoding='utf-8'))
            if expected_exit == 2:
                r = result['result']
                if r['calculationStatus'] != 'Blocked' or r['scopeResults'] or not any(d['severity']=='Error' for d in r['diagnostics']) or not result['inputHash'] or not result['coreOutputHash']:
                    raise SystemExit(f'FAIL {name}: invalid Blocked result envelope')
            elif result['result']['calculationStatus'] != 'Computed':
                raise SystemExit(f'FAIL {name}: expected Computed')
    print(f'PASS {name}: exit={expected_exit}')

if not CLI.is_file(): raise SystemExit(f'Missing Release CLI: {CLI}')
run_case('FS+0 supported', 'FS', 0, 0)
run_case('FS+positive Lag supported', 'FS', 7200, 0)
run_case('FS negative Lag normalized then Blocked+Error+Hash', 'FS', -1, 2)
for relation in ('SS', 'FF', 'SF'):
    run_case(f'{relation} outside 1.1.0 enum => InputRejected/no Result', relation, 0, 3)
print('CLI_STATUS_ALIGN: 6 passed, 0 failed')
