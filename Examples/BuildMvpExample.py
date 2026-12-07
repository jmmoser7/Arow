#! python 3
"""Build Examples/01_WindStudy_MVP.ghx from AeroGH component GUIDs.

Run inside Rhino 8 with Grasshopper loaded:
  _-RunPythonScript \"...\\Examples\\BuildMvpExample.py\"
"""

from __future__ import annotations

import os
import clr

clr.AddReference("Grasshopper")
clr.AddReference("GH_IO")

import Rhino
import Grasshopper as gh
from Grasshopper.Kernel import GH_Document, GH_DocumentIO, IGH_Component, IGH_Param
from Grasshopper.Kernel.Special import GH_Panel, GH_NumberSlider
from Grasshopper.Kernel.Parameters import Param_Box
from Grasshopper.Kernel.Types import GH_Box, GH_Number
from Rhino.Geometry import Box, Plane, Interval, Point3d
from System import Guid, Decimal
from System.Drawing import PointF, RectangleF, Color

OUT_PATH = os.path.join(
    os.path.dirname(os.path.abspath(__file__)),
    "01_WindStudy_MVP.ghx",
)

# Frozen AeroGH ComponentGuids (Core/GuidRegistry.cs)
GUIDS = {
    "WindDomainBox": Guid("300bfcb8-5e75-49e7-9bee-547b74213910"),
    "DomainInspector": Guid("a38c2a77-f0ba-4d2e-bf23-8db1ba687dce"),
    "AblInflow": Guid("96de8a6d-3652-4023-a87a-602f32de4f80"),
    "AutoMesh": Guid("bcc76307-78f1-46ae-9583-7cb0ce66614f"),
    "SolverSettings": Guid("70e1f3dc-6035-43dd-860a-c4a9eb1cd25d"),
    "WindSimulation": Guid("3843ea60-6f7c-4951-96e7-3b093dcc51b2"),
    "ConvergenceInspector": Guid("5f57e515-f153-43d9-ae85-d9ab16062db4"),
}


def emit(guid: Guid):
    obj = gh.Instances.ComponentServer.EmitObject(guid)
    if obj is None:
        raise RuntimeError("EmitObject failed for " + str(guid))
    return obj


def place(doc: GH_Document, obj, x: float, y: float):
    obj.Attributes.Pivot = PointF(x, y)
    obj.Attributes.ExpireLayout()
    doc.AddObject(obj, False)
    return obj


def find_input(comp: IGH_Component, name: str) -> IGH_Param:
    for p in comp.Params.Input:
        if p.Name == name or p.NickName == name:
            return p
    raise RuntimeError("Input not found: " + name + " on " + comp.Name)


def find_output(comp: IGH_Component, name: str) -> IGH_Param:
    for p in comp.Params.Output:
        if p.Name == name or p.NickName == name:
            return p
    raise RuntimeError("Output not found: " + name + " on " + comp.Name)


def wire(source: IGH_Param, target: IGH_Param):
    target.AddSource(source)


def make_panel(doc: GH_Document, text: str, x: float, y: float, w: float = 280, h: float = 120):
    panel = GH_Panel()
    panel.UserText = text
    panel.Properties.Colour = Color.FromArgb(255, 255, 250, 230)
    place(doc, panel, x, y)
    # Panel size via bounds after layout
    panel.Attributes.Bounds = RectangleF(x, y, w, h)
    panel.Attributes.ExpireLayout()
    return panel


def make_slider(doc: GH_Document, nickname: str, value: float, vmin: float, vmax: float, x: float, y: float):
    slider = GH_NumberSlider()
    slider.NickName = nickname
    slider.Slider.Minimum = Decimal(vmin)
    slider.Slider.Maximum = Decimal(vmax)
    slider.Slider.DecimalPlaces = 1
    slider.SetSliderValue(Decimal(value))
    place(doc, slider, x, y)
    return slider


def make_building_box(doc: GH_Document, x: float, y: float):
    # Persistent box param: 20 x 30 x 40 m building at origin
    box_param = Param_Box()
    box_param.NickName = "Building"
    box_param.Name = "Building"
    building = Box(Plane.WorldXY, Interval(0, 20), Interval(0, 30), Interval(0, 40))
    box_param.PersistentData.Append(GH_Box(building))
    place(doc, box_param, x, y)
    return box_param


def build():
    if gh.Instances.DocumentServer is None:
        raise RuntimeError("Grasshopper is not loaded. Run _Grasshopper first.")

    doc = GH_Document()
    doc.Properties.Description = (
        "AeroGH MVP wind-study skeleton: geometry → domain → inspect → ABL → mesh → solve → convergence. "
        "Mesh/solve need OpenFOAM (WSL or blueCFD). Domain Inspector works without an engine."
    )

    # Layout columns
    x0, x1, x2, x3, x4, x5 = 80, 320, 560, 820, 1100, 1380
    y0, y1, y2 = 80, 280, 480

    make_panel(
        doc,
        "AeroGH — MVP Wind Study\n\n"
        "1) Building box is sample geometry (metres).\n"
        "2) Domain Inspector validates clearances/blockage (no engine).\n"
        "3) Auto Mesh / Wind Simulation need OpenFOAM installed.\n"
        "4) Right-click AeroGH components → show optional inputs as needed.\n"
        "5) Keep definitions saved when using GhHotReload.",
        x0,
        y0 - 20,
        220,
        200,
    )

    building = make_building_box(doc, x0, y1)
    speed = make_slider(doc, "Uref", 5.0, 0.5, 40.0, x2, y2)

    wind_box = place(doc, emit(GUIDS["WindDomainBox"]), x1, y1)
    inspector = place(doc, emit(GUIDS["DomainInspector"]), x2, y0)
    abl = place(doc, emit(GUIDS["AblInflow"]), x2, y1)
    mesh = place(doc, emit(GUIDS["AutoMesh"]), x3, y1)
    solver = place(doc, emit(GUIDS["SolverSettings"]), x3, y0)
    wind = place(doc, emit(GUIDS["WindSimulation"]), x4, y1)
    conv = place(doc, emit(GUIDS["ConvergenceInspector"]), x5, y1)

    # Primary-only wiring. Optional AeroGH inputs stay collapsed until revealed
    # via right-click → Show inputs (keeps the canvas compact).
    wire(building, find_input(wind_box, "Geometry"))
    wire(building, find_input(mesh, "Geometry"))
    wire(find_output(wind_box, "Domain"), find_input(inspector, "Domain"))
    wire(find_output(wind_box, "Domain"), find_input(mesh, "Domain"))
    wire(speed, find_input(abl, "Reference Speed"))
    wire(find_output(mesh, "Mesh"), find_input(wind, "Mesh"))
    wire(find_output(abl, "Boundary"), find_input(wind, "Boundaries"))
    wire(find_output(wind, "Residuals"), find_input(conv, "Residuals"))

    # Solver Settings sits beside the pipeline as an optional next step:
    # right-click Wind Simulation → Show inputs → Solver, then connect.

    make_panel(
        doc,
        "Engine note\n\n"
        "Install Engines component (Utilities) has setup hints.\n"
        "Until OpenFOAM is available, stop after Domain Inspector — "
        "that path is fully local.",
        x4,
        y0,
        240,
        140,
    )

    doc.NewSolution(True)

    io = GH_DocumentIO(doc)
    if not io.SaveQuiet(OUT_PATH):
        raise RuntimeError("SaveQuiet failed: " + OUT_PATH)

    # Open it in the canvas so you can see it immediately
    gh.Instances.DocumentServer.AddDocument(doc)
    print("Wrote " + OUT_PATH)


if __name__ == "__main__":
    try:
        build()
        Rhino.RhinoApp.WriteLine("AeroGH: wrote MVP example → " + OUT_PATH)
    except Exception as ex:
        Rhino.RhinoApp.WriteLine("AeroGH BuildMvpExample FAILED: " + str(ex))
        raise
