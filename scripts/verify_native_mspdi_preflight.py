"""Verify the opt-in observer against an unedited Project export, plus negative controls."""
import collections
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import xml.etree.ElementTree as ET

NS = "{http://schemas.microsoft.com/project}"
ET.register_namespace("", NS[1:-1])
hash_bytes = lambda b: hashlib.sha256(b).hexdigest()
def req(value, message):
    if not value:
        raise AssertionError(message)

def main():
    cli, old, source, out = [Path(p).resolve() for p in sys.argv[1:]]
    out.mkdir()
    fixtures = out / "Controls"; fixtures.mkdir()
    logs = out / "Runs"; logs.mkdir()
    data = source.read_bytes()
    digest = hash_bytes(data)
    report = []
    field_count = 0

    def run(case, binary, args, expected):
        inputs = {x: hash_bytes(x.read_bytes()) for x in args if isinstance(x, Path) and x.is_file()}
        result = subprocess.run(["dotnet", str(binary), *map(str, args)], cwd=fixtures,
                                capture_output=True, timeout=60)
        (logs / (case + ".json")).write_bytes(result.stdout)
        (logs / (case + ".stderr.txt")).write_bytes(result.stderr)
        req(result.returncode == expected, (case, result.returncode, result.stderr[:300]))
        req(all(hash_bytes(x.read_bytes()) == h for x, h in inputs.items()), (case, "input changed"))
        report.append({"case": case, "exit": result.returncode, "inputs": {p.name:h for p,h in inputs.items()}})
        return result.stdout

    def expose(case, path, code=None):
        obj = json.loads(run(case, cli, ["native-preflight", path], 2 if code else 0))
        req(all(obj[k] is False for k in ["executable", "production", "scheduleImportReady", "a2RequestProduced"]), case)
        if code:
            req(obj["status"] == "Refused" and obj["observations"] is None and obj["diagnostic"]["code"] == code, (case,obj))
        else:
            req(obj["status"] == "Observed" and obj["timestampBasis"] == "SourceLocalUnresolved", case)
        return obj

    observed = expose("native_original", source)
    req(observed == expose("native_repeat", source), "non-deterministic output")
    req(observed["sha256"] == digest and digest == "fa27ecd3db4ef589fc7b81927abf1285e178be832c421636a445df6ed07d301d", "archived source mismatch")
    req(observed["counts"]["readerNodes"] == 169353 and observed["counts"]["significantNodes"] == 125920, "budget counts")
    o = observed["observations"]
    req([o[k] for k in ("taskCount","linkCount","projectSummaryCount","unusedCalendarCount","placeholderAssignmentCount")]
        == [304,410,1,1,304], "inventory")
    root = ET.fromstring(data)
    def field(node, key): return node.findtext(NS + key)
    cal = next(c for c in root.findall(f"{NS}Calendars/{NS}Calendar") if field(c,"UID")==field(root,"CalendarUID"))
    expected_week = []
    for w in cal.findall(f"{NS}WeekDays/{NS}WeekDay"):
        expected_week.append((int(field(w,"DayType")), field(w,"DayWorking")=="1",
            [(field(a,"FromTime"),field(a,"ToTime")) for a in w.findall(f"{NS}WorkingTimes/{NS}WorkingTime")]))
    req([(w["dayType"],w["working"],[(t["from"],t["to"]) for t in w["periods"]]) for w in o["projectCalendar"]["week"]]
        == expected_week, "calendar")
    req((o["projectBuild"],o["projectStart"],o["projectFinish"])==
        tuple(field(root,k) for k in ("BuildNumber","StartDate","FinishDate")), "header")
    by_uid = {int(field(t,"UID")):t for t in root.findall(f"{NS}Tasks/{NS}Task") if field(t,"UID")!="0"}
    req(len(by_uid) == 304 and len({t["uid"] for t in o["tasks"]}) == 304, "UID set")
    for task in o["tasks"]:
        source_task = by_uid[task["uid"]]
        for dest,raw,convert in [("id","ID",int),("name","Name",str),("wbs","WBS",str),("calendarUid","CalendarUID",int),
            ("start","Start",str),("finish","Finish",str),("rawDuration","Duration",str),("earlyStart","EarlyStart",str),
            ("earlyFinish","EarlyFinish",str),("lateStart","LateStart",str),("lateFinish","LateFinish",str),
            ("totalSlackTenthMinute","TotalSlack",int),("freeSlackTenthMinute","FreeSlack",int),("critical","Critical",lambda s:s=="1")]:
            req(task[dest]==convert(field(source_task,raw)), (task["uid"],dest))
            field_count += 1
        expected = [(int(field(p,"PredecessorUID")),"FS",field(p,"LinkLag"),field(p,"LagFormat"))
                    for p in source_task.findall(NS+"PredecessorLink")]
        req([(e["predecessorUid"],e["type"],e["rawLag"],e["rawLagFormat"]) for e in task["predecessors"]]==expected,("links",task["uid"]))
        req(all("@" in e["source"] for e in task["predecessors"]) and "@" in task["source"], "source locations")
        field_count += 4*len(expected)
    req(sum(t["critical"] for t in o["tasks"])==78, "critical count")

    def variant(case, change, code):
        r = ET.fromstring(data)
        tasks = r.find(NS+"Tasks"); one = tasks[1]; two = tasks[2]
        rel = two.find(NS+"PredecessorLink")
        cal = r.find(NS+"Calendars")[0]
        change(r,tasks,one,two,rel,cal)
        p = fixtures / (case + ".xml")
        ET.ElementTree(r).write(p, encoding="utf-8", xml_declaration=True)
        expose(case,p,code)

    def setfield(which,key,value):
        def change(*nodes): nodes[which].find(NS+key).text=value
        return change
    variant("reject_SS",setfield(4,"Type","3"),"UNSUPPORTED_VALUE")
    variant("reject_nonzero_lag",setfield(4,"LinkLag","480"),"UNSUPPORTED_VALUE")
    variant("reject_cross_project",setfield(4,"CrossProject","1"),"UNSUPPORTED_VALUE")
    variant("reject_unknown_lag_units",setfield(4,"LagFormat","99"),"LAG_FORMAT")
    variant("reject_dangling_uid",setfield(4,"PredecessorUID","9999"),"MISSING_PREDECESSOR")
    variant("reject_self_link",setfield(4,"PredecessorUID","2"),"INVALID_LINK")
    variant("reject_duplicate_uid",setfield(3,"UID","1"),"DUPLICATE_TASK_ID")
    variant("reject_manual",setfield(2,"Manual","1"),"UNSUPPORTED_VALUE")
    variant("reject_actual",setfield(2,"PercentComplete","5"),"UNSUPPORTED_VALUE")
    variant("reject_constraint",setfield(2,"ConstraintType","2"),"UNSUPPORTED_VALUE")
    variant("reject_resolved_date_claim",setfield(2,"Start","2026-01-01T08:00:00+08:00"),"INVALID_SOURCE_LOCAL_DATE")
    variant("reject_unmapped_calendar",setfield(2,"CalendarUID","18"),"TASK_CALENDAR_REFERENCE")
    variant("reject_real_resource",lambda *a: ET.SubElement(a[0].find(NS+"Resources"), NS+"Resource"),"ACTIVE_RESOURCES")
    variant("reject_real_assignment",lambda *a: setattr(a[0].find(f"{NS}Assignments/{NS}Assignment/{NS}ResourceUID"),"text","1"),"UNSUPPORTED_VALUE")
    variant("reject_calendar_exception",lambda *a: ET.SubElement(a[5],NS+"Exceptions"),"UNSUPPORTED_CHILD")
    variant("reject_duplicate_name",lambda *a: ET.SubElement(a[2],NS+"Name"),"DUPLICATE_TASK_FIELD")
    variant("reject_unknown_namespace",lambda *a: ET.SubElement(a[2],"{urn:unrecognized}Note"),"FOREIGN_ELEMENT")
    variant("reject_nested_scalar",lambda *a: ET.SubElement(a[2].find(NS+"Name"),NS+"Note"),"INVALID_SCALAR")
    variant("reject_backward_link",setfield(4,"PredecessorUID","3"),"FS_DATE_ORDER")
    variant("reject_summary_relationship",lambda *a: a[1][0].append(ET.fromstring(ET.tostring(a[4]))),"SUMMARY_ROW")

    bare_doctype=fixtures/"Plain_Doctype.xml"
    bare_doctype.write_text('<!DOCTYPE Project><Project xmlns="http://schemas.microsoft.com/project"/>',encoding="utf-8")
    expose("reject_doctype",bare_doctype,"XML_REJECTED")
    wrong=fixtures/"Not_MSProject.xml"; wrong.write_text("<Plan/>",encoding="utf-8")
    expose("reject_wrong_root",wrong,"FOREIGN_ELEMENT")
    oversize=fixtures/"Oversize.xml"
    with oversize.open("wb") as stream: stream.truncate(8*1024*1024+1)
    expose("reject_file_budget",oversize,"FILE_LIMIT")
    import re
    top=fixtures/"Formatting_Budget.xml"
    top.write_bytes(re.sub(br"(?<=>)\s+(?=<)",b"",data).replace(b"</Project>",b"<Views>"+b"\n<!--note-->"*180000+b"\n</Views></Project>"))
    expose("reject_significant_node_budget",top,"SIGNIFICANT_NODE_LIMIT")
    cap=fixtures/"Reader_Node_Budget.xml"
    cap.write_bytes(b'<Project xmlns="http://schemas.microsoft.com/project">' + b"\n<!--padding-->"*152000 + b"\n</Project>")
    expose("reject_reader_node_budget",cap,"READER_NODE_LIMIT")
    req(run("legacy_inspect_old",old,["inspect",source],2)==run("legacy_inspect_new",cli,["inspect",source],2),"legacy inspect changed")
    req(run("legacy_dossier_old",old,["dossier",source],0)==run("legacy_dossier_new",cli,["dossier",source],0),"legacy dossier changed")
    cfg=fixtures/"Legacy_Config.json";cfg.write_text(json.dumps(dict(offset="+08:00",calendar="C24",calendarUid=17,
        coverageStart="2025-12-01T00:00:00+08:00",coverageEnd="2027-03-01T00:00:00+08:00")))
    req(run("legacy_plan_old",old,["plan-inspect",source,cfg],2)==run("legacy_plan_new",cli,["plan-inspect",source,cfg],2),"legacy plan changed")
    req(hash_bytes(source.read_bytes())==digest,"source digest drift")
    req(not any(x.suffix in {".sqlite",".sqlite3",".db",".mpp"} for x in out.rglob("*")),"unexpected write")
    summary=dict(sha256=digest,caseCount=len(report),fieldComparisons=field_count,activities=304,links=410,
        critical=78,sourceUnchanged=True,legacyByteExact=True,production=False,cases=report)
    (out/"Matrix_Summary.json").write_text(json.dumps(summary,indent=2),encoding="utf-8")
    print(f"NATIVE PREFLIGHT PASS {len(report)} invocations, {field_count} task/link field comparisons")

if __name__=="__main__": main()
