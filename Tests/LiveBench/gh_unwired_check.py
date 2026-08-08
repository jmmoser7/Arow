"""Place every AeroGH component on a blank canvas with nothing wired and solve.

A half-built definition is not a mistake, so an unwired component must stay grey
and label itself with what it is waiting for. Anything that turns red here is a
component reporting a missing input as an error.

Run from Rhino:  _-RunPythonScript "<this file>"
Writes %LOCALAPPDATA%\\AeroGH_TestBench\\results\\unwired_check.json
"""

import json
import os
import time
import traceback

import clr
import System
import Rhino

Rhino.PlugIns.PlugIn.LoadPlugIn(System.Guid("b45a29b1-4343-4035-989e-044e8580d9cf"))
clr.AddReference("Grasshopper")
import Grasshopper as gh

OUT_DIR = os.path.join(os.environ["LOCALAPPDATA"], "AeroGH_TestBench", "results")
OUT_PATH = os.path.join(OUT_DIR, "unwired_check.json")
TAB = "AeroGH"


def main():
    result = {"ok": False, "placed": 0, "offenders": [], "components": [], "error": None}
    try:
        doc = gh.Kernel.GH_Document()
        doc.Enabled = True
        try:
            gh.Instances.DocumentServer.AddDocument(doc)
        except TypeError:
            gh.Instances.DocumentServer.AddDocument(doc, clr.StrongBox[bool](True))

        for proxy in gh.Instances.ComponentServer.ObjectProxies:
            if proxy.Desc.Category != TAB or proxy.Obsolete:
                continue
            obj = proxy.CreateInstance()
            if obj is None:
                continue
            doc.AddObject(obj, False)

        result["placed"] = doc.ObjectCount
        doc.NewSolution(True)

        # Let anything that went asynchronous come back before reading messages.
        end = time.time() + 30
        while time.time() < end:
            Rhino.RhinoApp.Wait()
            time.sleep(0.05)

        for obj in doc.Objects:
            errors = []
            warnings = []
            try:
                errors = list(obj.RuntimeMessages(gh.Kernel.GH_RuntimeMessageLevel.Error))
                warnings = list(obj.RuntimeMessages(gh.Kernel.GH_RuntimeMessageLevel.Warning))
            except Exception:
                pass

            entry = {
                "name": obj.Name,
                "message": getattr(obj, "Message", None),
                "solved": getattr(obj, "Phase", None) is not None
                          and str(getattr(obj, "Phase", "")) or None,
                "remarks": list(obj.RuntimeMessages(gh.Kernel.GH_RuntimeMessageLevel.Remark))
                           if hasattr(obj, "RuntimeMessages") else [],
                "errors": errors,
                "warnings": warnings,
            }
            result["components"].append(entry)
            if errors:
                result["offenders"].append(entry)

        result["ok"] = True
    except Exception:
        result["error"] = traceback.format_exc()

    if not os.path.isdir(OUT_DIR):
        os.makedirs(OUT_DIR)
    with open(OUT_PATH, "w") as handle:
        json.dump(result, handle, indent=2)
    print("unwired check written to %s" % OUT_PATH)


main()
