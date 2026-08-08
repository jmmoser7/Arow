# A command channel into a live Rhino + Grasshopper session.
#
# Launched once at Rhino startup via /runscript. It loads Grasshopper, optionally
# opens a definition, then watches a directory for Python snippets and runs them
# on the Rhino UI thread, writing each result back as JSON.
#
# Why a file queue and not HTTP: Grasshopper's object model may only be touched on
# the UI thread, and RhinoApp.Idle already fires there, so draining a queue from
# the idle handler needs no marshalling and no locks. Snippets also arrive as real
# files, so they can contain quotes, backslashes and newlines - none of which
# survive a JSON "code" field.
#
# A snippet runs with `doc` (GH_Document), `gh`, `Rhino`, `canvas` and `bridge`
# already bound, and returns a value by assigning to `result`.

import os
import sys
import json
import time
import traceback

import Rhino
import clr
import System

clr.AddReference("System.Drawing")
clr.AddReference("System.Windows.Forms")
import System.Drawing
import System.Windows.Forms
from System.Collections.Generic import List

ROOT = os.path.join(os.environ["LOCALAPPDATA"], "AeroGH_TestBench", "bridge")
IN_DIR = os.path.join(ROOT, "in")
OUT_DIR = os.path.join(ROOT, "out")
LOG_PATH = os.path.join(ROOT, "bridge.log")
TARGET_PATH = os.path.join(ROOT, "target.txt")

GH_GUID = "b45a29b1-4343-4035-989e-044e8580d9cf"


def log(message):
    stamp = time.strftime("%H:%M:%S")
    line = "%s  %s" % (stamp, message)
    try:
        with open(LOG_PATH, "a") as handle:
            handle.write(line + "\n")
    except Exception:
        pass
    try:
        Rhino.RhinoApp.WriteLine("[ghbridge] " + message)
    except Exception:
        pass


def load_grasshopper():
    plugin = Rhino.PlugIns.PlugIn.GetPlugInInfo(System.Guid(GH_GUID))
    if plugin is not None and not plugin.IsLoaded:
        Rhino.PlugIns.PlugIn.LoadPlugIn(System.Guid(GH_GUID))
    clr.AddReference("Grasshopper")
    clr.AddReference("GH_IO")
    import Grasshopper
    return Grasshopper


def pump(seconds):
    """Let Rhino process messages so async components and layout can settle."""
    deadline = time.time() + seconds
    while time.time() < deadline:
        Rhino.RhinoApp.Wait()
        time.sleep(0.01)


def open_editor(gh):
    """Bring up the Grasshopper editor so a canvas exists to capture from."""
    if gh.Instances.ActiveCanvas is not None:
        return True
    try:
        Rhino.RhinoApp.RunScript("_Grasshopper", False)
    except Exception as exc:
        log("could not open editor: %s" % exc)
    pump(3.0)
    return gh.Instances.ActiveCanvas is not None


def open_document(gh, path):
    io = gh.Kernel.GH_DocumentIO()
    if not io.Open(path):
        raise RuntimeError("GH_DocumentIO.Open failed for " + path)
    ghdoc = io.Document
    if ghdoc is None:
        raise RuntimeError("No document after Open for " + path)

    server = gh.Instances.DocumentServer
    try:
        server.AddDocument(ghdoc)
    except TypeError:
        # AddDocument's second parameter is by-ref in some builds; the
        # single-argument overload is the one IronPython can bind.
        server.AddDocument(ghdoc, clr.StrongBox[bool](True))

    # Show the document in the editor when one is available, so captures and
    # manual inspection see the same thing the snippets are manipulating.
    canvas = gh.Instances.ActiveCanvas
    if canvas is not None:
        canvas.Document = ghdoc

    pump(1.0)
    return ghdoc


class Bridge(object):
    def __init__(self, gh):
        self.gh = gh
        self.document = None
        self.busy = False
        self.served = 0

    # -- helpers a snippet can call -------------------------------------

    def active_document(self):
        if self.document is not None:
            return self.document
        canvas = self.gh.Instances.ActiveCanvas
        if canvas is not None and canvas.Document is not None:
            return canvas.Document
        server = self.gh.Instances.DocumentServer
        if server.DocumentCount > 0:
            return server.Document(0)
        return None

    def open(self, path):
        self.document = open_document(self.gh, path)
        return self.document

    def begin_solve(self):
        """
        Kick off a solution and return immediately.

        Snippets run inside the RhinoApp.Idle handler, which is the UI thread. A
        blocking wait here starves the very message loop that async components
        marshal their completion callbacks onto, so the solve never starts and the
        queue stops being drained. Poll `settled()` from the caller instead.
        """
        ghdoc = self.active_document()
        if ghdoc is None:
            raise RuntimeError("No document to solve.")
        ghdoc.NewSolution(True)
        return True

    def settled(self):
        """Whether the document has finished solving, plus what is still busy."""
        ghdoc = self.active_document()
        if ghdoc is None:
            return {"settled": True, "busy": []}
        busy = self._busy_components(ghdoc)
        running = str(ghdoc.SolutionState) == "Process"
        return {
            "settled": (not running) and len(busy) == 0,
            "state": str(ghdoc.SolutionState),
            "busy": busy,
        }

    def _busy_components(self, ghdoc):
        out = []
        for obj in ghdoc.Objects:
            if not hasattr(obj, "Params"):
                continue
            message = getattr(obj, "Message", None)
            if message and ("%" in message or "Running" in message
                            or "Solving" in message or "Meshing" in message
                            or "..." in message):
                out.append("%s (%s)" % (obj.NickName, message))
        return out

    def _any_running(self, ghdoc):
        for obj in ghdoc.Objects:
            comp = obj if hasattr(obj, "Params") else None
            if comp is None:
                continue
            phase = getattr(comp, "PhaseForColour", None)
            if phase is not None and str(phase) == "Process":
                return True
            message = getattr(comp, "Message", None)
            if message and ("%" in message or "Running" in message
                            or "Solving" in message or "Meshing" in message):
                return True
        return False

    def place_editor(self, width=2200, height=1200):
        """
        Park the Grasshopper window on the primary display at a known size.

        Captures come from the live canvas control, so wherever the editor happens
        to sit decides what a screenshot contains. This machine has a second
        monitor below the primary one and Grasshopper opens there by default,
        which produced captures with large dead margins.
        """
        editor = self.gh.Instances.DocumentEditor
        if editor is None:
            return False
        area = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea
        editor.WindowState = System.Windows.Forms.FormWindowState.Normal
        editor.Bounds = System.Drawing.Rectangle(
            area.X + 20, area.Y + 20,
            min(width, area.Width - 40), min(height, area.Height - 40))
        editor.BringToFront()
        pump(0.5)
        return True

    def zoom_extents(self):
        """
        Frame the whole definition. GH_Canvas has no ZoomExtents, and setting
        Viewport.Zoom/Target directly does not move the projection; Viewport.Focus
        over every object's attributes is what actually reframes the canvas.
        """
        canvas = self.gh.Instances.ActiveCanvas
        ghdoc = self.active_document()
        if canvas is None or ghdoc is None or ghdoc.ObjectCount == 0:
            return False

        attributes = List[self.gh.Kernel.IGH_Attributes]()
        for obj in ghdoc.Objects:
            attributes.Add(obj.Attributes)
        canvas.Viewport.Focus(attributes)
        pump(0.4)
        return True

    def capture(self, path, mode="Export", frame=True):
        """Write a PNG of the canvas. Returns the path, or raises if no canvas."""
        canvas = self.gh.Instances.ActiveCanvas
        if canvas is None:
            raise RuntimeError(
                "No active canvas. The Grasshopper editor is not open, so there "
                "is nothing to capture.")
        ghdoc = self.active_document()
        if ghdoc is not None and canvas.Document is not ghdoc:
            canvas.Document = ghdoc
        if frame:
            self.place_editor()
            self.zoom_extents()
        canvas.Refresh()
        pump(0.4)

        canvas_mode = getattr(self.gh.GUI.Canvas.GH_CanvasMode, mode)
        bitmap = canvas.GetCanvasScreenBuffer(canvas_mode)
        if bitmap is None:
            raise RuntimeError("GetCanvasScreenBuffer returned nothing.")
        folder = os.path.dirname(path)
        if folder and not os.path.isdir(folder):
            os.makedirs(folder)
        bitmap.Save(path)
        bitmap.Dispose()
        return path

    def describe(self):
        """Every component with its messages, inputs and outputs."""
        ghdoc = self.active_document()
        if ghdoc is None:
            return None
        items = []
        for obj in ghdoc.Objects:
            items.append(describe_object(self.gh, obj))
        return {
            "document": ghdoc.DisplayName,
            "filePath": ghdoc.FilePath,
            "objectCount": ghdoc.ObjectCount,
            "components": items,
        }


def messages_of(gh, obj):
    out = {}
    for level in ("Error", "Warning", "Remark"):
        try:
            enum = getattr(gh.Kernel.GH_RuntimeMessageLevel, level)
            found = list(obj.RuntimeMessages(enum))
        except Exception:
            found = []
        if found:
            out[level.lower()] = found
    return out


def sample_of(param, limit=4):
    values = []
    try:
        for item in param.VolatileData.AllData(True):
            values.append(str(item))
            if len(values) >= limit:
                break
    except Exception:
        pass
    return values


def describe_object(gh, obj):
    info = {
        "name": obj.Name,
        "nickname": obj.NickName,
        "guid": str(obj.InstanceGuid),
        "message": getattr(obj, "Message", None),
        "messages": messages_of(gh, obj),
    }
    params = getattr(obj, "Params", None)
    if params is None:
        return info

    info["inputs"] = [{
        "name": p.Name,
        "nickname": p.NickName,
        "type": p.TypeName,
        "sources": p.SourceCount,
        "count": p.VolatileDataCount,
        "sample": sample_of(p),
    } for p in params.Input]

    info["outputs"] = [{
        "name": p.Name,
        "nickname": p.NickName,
        "type": p.TypeName,
        "count": p.VolatileDataCount,
        "sample": sample_of(p),
    } for p in params.Output]
    return info


def run_snippet(bridge, gh, path):
    name = os.path.splitext(os.path.basename(path))[0]
    out_path = os.path.join(OUT_DIR, name + ".json")
    payload = {"ok": False, "id": name}

    try:
        with open(path) as handle:
            code = handle.read()
    except Exception:
        return

    scope = {
        "Rhino": Rhino,
        "clr": clr,
        "gh": gh,
        "bridge": bridge,
        "doc": bridge.active_document(),
        "rhdoc": Rhino.RhinoDoc.ActiveDoc,
        "canvas": gh.Instances.ActiveCanvas,
        "result": None,
    }

    started = time.time()
    try:
        exec(code, scope)
        value = scope.get("result", None)
        payload["ok"] = True
        payload["result"] = jsonable(value)
    except Exception:
        payload["error"] = traceback.format_exc()
        log("snippet %s raised:\n%s" % (name, payload["error"]))

    payload["elapsedMs"] = int((time.time() - started) * 1000)

    try:
        with open(out_path, "w") as handle:
            json.dump(payload, handle, indent=2, default=str)
    except Exception:
        with open(out_path, "w") as handle:
            json.dump({"ok": False, "id": name,
                       "error": "result was not serialisable"}, handle)

    try:
        os.remove(path)
    except Exception:
        pass


def jsonable(value):
    """Best-effort conversion; anything exotic degrades to its string form."""
    if value is None or isinstance(value, (bool, int, long, float, str, unicode)):
        return value
    if isinstance(value, dict):
        return dict((str(k), jsonable(v)) for k, v in value.items())
    if isinstance(value, (list, tuple)):
        return [jsonable(v) for v in value]
    try:
        json.dumps(value)
        return value
    except Exception:
        return str(value)


def main():
    for folder in (ROOT, IN_DIR, OUT_DIR):
        if not os.path.isdir(folder):
            os.makedirs(folder)

    log("bridge starting")
    gh = load_grasshopper()
    log("Grasshopper loaded")

    if open_editor(gh):
        log("editor open, canvas available")
    else:
        log("no canvas; captures will fail but solving still works")

    bridge = Bridge(gh)

    if os.path.isfile(TARGET_PATH):
        with open(TARGET_PATH) as handle:
            target = handle.read().strip()
        if target and os.path.isfile(target):
            log("opening %s" % target)
            bridge.open(target)
            log("opened %s with %d objects"
                % (bridge.document.DisplayName, bridge.document.ObjectCount))

    def on_idle(sender, args):
        if bridge.busy:
            return
        try:
            pending = sorted(f for f in os.listdir(IN_DIR) if f.endswith(".py"))
        except Exception:
            return
        if not pending:
            return
        bridge.busy = True
        try:
            run_snippet(bridge, gh, os.path.join(IN_DIR, pending[0]))
            bridge.served += 1
        finally:
            bridge.busy = False

    Rhino.RhinoApp.Idle += on_idle
    log("ready - watching %s" % IN_DIR)

    with open(os.path.join(ROOT, "ready.txt"), "w") as handle:
        handle.write(str(os.getpid()))


main()
