"""Solve a Grasshopper definition without the Grasshopper editor and report what
every component did.

Run from Rhino:  _-RunPythonScript "<this file>"

The definition to open is read from
%LOCALAPPDATA%\\AeroGH_TestBench\\results\\workflow_target.txt (written by
Run-Workflow.ps1); if that file is absent the active canvas document is used.

Results are written to workflow_probe.json next to it, and a running commentary to
workflow_probe.log. The log is flushed after every step because the interesting
failures are the ones where Rhino never gets to the end.

Grasshopper is loaded as a plug-in and the document is added to the document
server directly. The editor window is never shown, so no splash screen or canvas
dialog can block the run. Async AeroGH components still deliver their results:
they re-expire through GH_Document.NewSolution, which does not need a canvas, and
RhinoApp.Wait() below pumps the UI thread their callbacks marshal onto.
"""

import json
import os
import time
import traceback

OUT_DIR = os.path.join(os.environ["LOCALAPPDATA"], "AeroGH_TestBench", "results")
OUT_PATH = os.path.join(OUT_DIR, "workflow_probe.json")
LOG_PATH = os.path.join(OUT_DIR, "workflow_probe.log")
TARGET_PATH = os.path.join(OUT_DIR, "workflow_target.txt")

GRASSHOPPER_PLUGIN_ID = "b45a29b1-4343-4035-989e-044e8580d9cf"

# Components run their engine work on a background thread and re-expire themselves
# when it lands, so "the solution finished" is not the same as "the work finished".
SETTLE_TIMEOUT_SEC = 1800
BUSY_MARKERS = ("Running", "%", "Solving", "Meshing", "Writing", "Preparing")

_log_handle = None


def log(text):
    global _log_handle
    if _log_handle is None:
        if not os.path.isdir(OUT_DIR):
            os.makedirs(OUT_DIR)
        _log_handle = open(LOG_PATH, "w")
    _log_handle.write("%s  %s\n" % (time.strftime("%H:%M:%S"), text))
    _log_handle.flush()


def load_grasshopper():
    import System
    import Rhino

    if not Rhino.PlugIns.PlugIn.LoadPlugIn(System.Guid(GRASSHOPPER_PLUGIN_ID)):
        raise RuntimeError("Grasshopper plug-in failed to load.")

    import clr
    clr.AddReference("Grasshopper")
    import Grasshopper
    return Rhino, Grasshopper


def pump(Rhino, seconds):
    end = time.time() + seconds
    while time.time() < end:
        Rhino.RhinoApp.Wait()
        time.sleep(0.05)


def busy_components(ghdoc):
    busy = []
    for obj in ghdoc.Objects:
        message = getattr(obj, "Message", None)
        if not message:
            continue
        if any(marker in message for marker in BUSY_MARKERS):
            busy.append("%s (%s)" % (obj.NickName, message))
    return busy


def wait_until_settled(Rhino, gh, ghdoc):
    deadline = time.time() + SETTLE_TIMEOUT_SEC
    quiet_since = None
    last_note = 0.0
    while time.time() < deadline:
        pump(Rhino, 0.5)
        busy = busy_components(ghdoc)
        if busy or ghdoc.SolutionState == gh.Kernel.GH_ProcessStep.Process:
            quiet_since = None
            if time.time() - last_note > 10.0:
                last_note = time.time()
                log("busy: %s" % (", ".join(busy) or "solution in progress"))
            continue
        # Require a short quiet window: an async component that just finished will
        # schedule one more solution to publish its outputs.
        if quiet_since is None:
            quiet_since = time.time()
        elif time.time() - quiet_since > 4.0:
            return True
    return False


def describe_data(param, max_items=8):
    items = []
    try:
        for path in param.VolatileData.Paths:
            for goo in param.VolatileData.get_Branch(path):
                items.append("null" if goo is None else str(goo))
                if len(items) >= max_items:
                    return items
    except Exception as exc:
        items.append("<unreadable: %s>" % exc)
    return items


def describe(gh, obj):
    entry = {
        "guid": str(obj.InstanceGuid),
        "name": obj.Name,
        "nickname": obj.NickName,
        "message": getattr(obj, "Message", None),
        "messages": {},
        "inputs": [],
        "outputs": [],
    }

    levels = [
        ("error", gh.Kernel.GH_RuntimeMessageLevel.Error),
        ("warning", gh.Kernel.GH_RuntimeMessageLevel.Warning),
        ("remark", gh.Kernel.GH_RuntimeMessageLevel.Remark),
    ]
    for label, level in levels:
        try:
            texts = list(obj.RuntimeMessages(level))
        except Exception:
            texts = []
        if texts:
            entry["messages"][label] = texts

    params = getattr(obj, "Params", None)
    if params is None:
        return entry

    for p in params.Input:
        sources = []
        try:
            for s in p.Sources:
                owner = getattr(s, "Attributes", None)
                owner = owner.GetTopLevel.DocObject if owner else None
                sources.append("%s.%s" % (owner.NickName if owner else "?", s.Name))
        except Exception as exc:
            sources.append("<unreadable: %s>" % exc)

        entry["inputs"].append({
            "name": p.Name,
            "sources": p.SourceCount,
            "from": sources,
            "count": p.VolatileDataCount,
            "sample": describe_data(p, 3),
        })
    for p in params.Output:
        entry["outputs"].append({
            "name": p.Name,
            "count": p.VolatileDataCount,
            "sample": describe_data(p),
        })
    return entry


def open_document(Rhino, gh, path):
    io = gh.Kernel.GH_DocumentIO()
    if not io.Open(path):
        raise RuntimeError("GH_DocumentIO could not open %s" % path)

    ghdoc = io.Document
    ghdoc.Enabled = True

    # AddDocument's second parameter is by-reference in this Grasshopper build, so
    # IronPython will not accept a plain bool for it.
    server = gh.Instances.DocumentServer
    try:
        server.AddDocument(ghdoc)
    except TypeError:
        import clr
        server.AddDocument(ghdoc, clr.StrongBox[bool](True))

    pump(Rhino, 1.0)
    return ghdoc


def main():
    result = {"ok": False, "components": [], "error": None}
    Rhino = None
    try:
        log("probe start")
        Rhino, gh = load_grasshopper()
        log("Grasshopper loaded")

        target = None
        if os.path.isfile(TARGET_PATH):
            with open(TARGET_PATH) as handle:
                target = handle.read().strip()

        if target:
            log("opening %s" % target)
            ghdoc = open_document(Rhino, gh, target)
        else:
            canvas = gh.Instances.ActiveCanvas
            if canvas is None or canvas.Document is None:
                raise RuntimeError("No target file and no active Grasshopper document.")
            ghdoc = canvas.Document

        result["document"] = ghdoc.DisplayName
        result["filePath"] = ghdoc.FilePath
        result["objectCount"] = ghdoc.ObjectCount
        log("document %s with %d objects" % (ghdoc.DisplayName, ghdoc.ObjectCount))

        if os.environ.get("AEROGH_PROBE_NOSOLVE") == "1":
            # Inspect the wiring of a definition without paying for a full solve.
            log("skipping solve (AEROGH_PROBE_NOSOLVE=1)")
            result["settled"] = None
        else:
            ghdoc.NewSolution(True)
            log("solution requested")
            result["settled"] = wait_until_settled(Rhino, gh, ghdoc)
            log("settled=%s" % result["settled"])

        for obj in ghdoc.Objects:
            result["components"].append(describe(gh, obj))
        result["ok"] = True
        log("described %d objects" % len(result["components"]))

        if os.environ.get("AEROGH_PROBE_SAVE") == "1" and ghdoc.FilePath:
            # Rewrite the definition so it carries the current component shape. Inputs
            # added since the file was last written only exist in the saved state once
            # a build that knows about them has round-tripped it.
            io = gh.Kernel.GH_DocumentIO(ghdoc)
            if io.SaveQuiet(ghdoc.FilePath):
                result["saved"] = ghdoc.FilePath
                log("saved %s" % ghdoc.FilePath)
            else:
                log("SAVE FAILED for %s" % ghdoc.FilePath)
    except Exception:
        result["error"] = traceback.format_exc()
        try:
            log("EXCEPTION\n%s" % result["error"])
        except Exception:
            pass

    if not os.path.isdir(OUT_DIR):
        os.makedirs(OUT_DIR)
    with open(OUT_PATH, "w") as handle:
        json.dump(result, handle, indent=2)
    log("report written to %s" % OUT_PATH)
    print("workflow probe written to %s" % OUT_PATH)


main()
