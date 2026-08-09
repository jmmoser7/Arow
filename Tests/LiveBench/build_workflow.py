# Build a complete AeroGH workflow definition from scratch, for either engine.
#
# Run through the Grasshopper bridge:
#   . .\Tests\LiveBench\Gh-Bridge.ps1
#   Start-GhBridge
#   Build-AeroWorkflow -Engine OpenFOAM -Path <out.gh>
#
# The two engines get different graphs, because the engines are shaped
# differently. OpenFOAM keeps meshing and solving apart: snappyHexMesh writes
# constant/polyMesh, which survives a re-written dictionary set, so a solve can
# be re-run against new boundaries without paying for the mesh again. FluidX3D
# compiles its case - geometry and boundary conditions are baked into setup.cpp
# before the binary exists - so write, compile and run cannot be split across
# capsules without leaving a stale binary behind.
#
# Configuration arrives as JSON on disk rather than as substituted text, so the
# snippet stays a plain file that can be read and edited on its own.
#
# The building geometry is set as persistent data rather than wired from a Rhino
# object, so the definition is self-contained and an automated run does not
# depend on what happens to be in the 3dm.

import os
import json

import System
import Rhino
import Grasshopper

CONFIG_PATH = os.path.join(
    os.environ["LOCALAPPDATA"], "AeroGH_TestBench", "bridge", "workflow.json")

with open(CONFIG_PATH) as _handle:
    CFG = json.load(_handle)

ENGINE = CFG.get("engine", "OpenFOAM")
SAVE_PATH = CFG["savePath"]
BUILDING = CFG.get("building", [20.0, 15.0, 12.0])
SPEED = CFG.get("speed", 8.0)

IS_LATTICE = ENGINE.lower().startswith("fluid")

GUIDS = {
    "WindDomainBox":        "300bfcb8-5e75-49e7-9bee-547b74213910",
    "DomainInspector":      "a38c2a77-f0ba-4d2e-bf23-8db1ba687dce",
    "UniformInflow":        "95ea0f11-f65d-45de-a13e-acfba5302649",
    "ProbePoints":          "3e5df510-553a-4dc7-9841-3deb6f75fbd9",
    "ConvergenceInspector": "5f57e515-f153-43d9-ae85-d9ab16062db4",
    "SectionPlaneField":    "b77ec867-7c53-4431-956b-18339ebd218c",
    "ResultLegend":         "407dc3c7-8cc2-443d-af7a-8b5d42fa48c7",
    "OpenFoamMesh":         "9b1f58f3-ee90-4387-ab34-4e1e0f7c475f",
    "OpenFoamSolve":        "e8bafe3b-235c-46a7-9e6f-39bb025eeec7",
    "FluidX3dSimulation":   "17971dd4-f3fa-4b42-b6a0-322902494156",
}

# Left to right in solve order. Capsules are tall once optional parameters are
# disclosed, so vertical gaps are sized for a 13-input component.
LAYOUT_OPENFOAM = {
    "UniformInflow":        (40, 40),
    "WindDomainBox":        (440, 40),
    "DomainInspector":      (440, 760),
    "OpenFoamMesh":         (900, 40),
    "OpenFoamSolve":        (1380, 40),
    "ProbePoints":          (1860, 40),
    "ConvergenceInspector": (1860, 460),
    "SectionPlaneField":    (1860, 800),
    "ResultLegend":         (2300, 800),
}

LAYOUT_FLUIDX3D = {
    "UniformInflow":        (40, 40),
    "WindDomainBox":        (440, 40),
    "DomainInspector":      (440, 760),
    "FluidX3dSimulation":   (900, 40),
    "ProbePoints":          (1420, 40),
    "SectionPlaneField":    (1420, 460),
    "ResultLegend":         (1860, 460),
}

# (source component, output name) -> (target component, input name)
WIRES_OPENFOAM = [
    ("WindDomainBox",  "Domain",    "OpenFoamMesh",         "Domain"),
    ("WindDomainBox",  "Domain",    "DomainInspector",      "Domain"),
    ("OpenFoamMesh",   "Mesh",      "OpenFoamSolve",        "Mesh"),
    ("UniformInflow",  "Boundary",  "OpenFoamSolve",        "Boundary Condition"),
    ("OpenFoamSolve",  "Case",      "ProbePoints",          "Case"),
    ("OpenFoamSolve",  "Case",      "SectionPlaneField",    "Case"),
    ("OpenFoamSolve",  "Residuals", "ConvergenceInspector", "Residuals"),
    ("SectionPlaneField", "Values", "ResultLegend",         "Values"),
]

WIRES_FLUIDX3D = [
    ("WindDomainBox",      "Domain",   "FluidX3dSimulation", "Domain"),
    ("WindDomainBox",      "Domain",   "DomainInspector",    "Domain"),
    ("UniformInflow",      "Boundary", "FluidX3dSimulation", "Boundary Condition"),
    ("FluidX3dSimulation", "Case",     "ProbePoints",        "Case"),
    ("FluidX3dSimulation", "Case",     "SectionPlaneField",  "Case"),
    ("SectionPlaneField",  "Values",   "ResultLegend",       "Values"),
]

LAYOUT = LAYOUT_FLUIDX3D if IS_LATTICE else LAYOUT_OPENFOAM
WIRES = WIRES_FLUIDX3D if IS_LATTICE else WIRES_OPENFOAM
SOLVER = "FluidX3dSimulation" if IS_LATTICE else "OpenFoamSolve"

# The component that receives the building. On the lattice track the solve node
# voxelizes the geometry itself; on the OpenFOAM track the mesher does.
GEOMETRY_TARGETS = ["WindDomainBox", "DomainInspector",
                    "FluidX3dSimulation" if IS_LATTICE else "OpenFoamMesh"]

placed = {}
notes = []


def emit(key):
    guid = System.Guid(GUIDS[key])
    obj = Grasshopper.Instances.ComponentServer.EmitObject(guid)
    if obj is None:
        raise RuntimeError("Could not emit %s (%s)" % (key, GUIDS[key]))
    obj.CreateAttributes()
    x, y = LAYOUT[key]
    obj.Attributes.Pivot = System.Drawing.PointF(float(x), float(y))
    return obj


def find_input(comp, name):
    for p in comp.Params.Input:
        if p.Name == name:
            return p
    return None


def find_output(comp, name):
    for p in comp.Params.Output:
        if p.Name == name:
            return p
    return None


def reveal_input(key, name):
    """Disclose a collapsed optional input; a wire needs a parameter to land on."""
    comp = placed[key]
    if find_input(comp, name) is not None:
        return True
    try:
        comp.RevealInput(name)
    except Exception as exc:
        notes.append("could not reveal input %s.%s: %s" % (key, name, exc))
        return False
    if find_input(comp, name) is None:
        notes.append("reveal did not produce input %s.%s" % (key, name))
        return False
    return True


def reveal_output(key, name):
    comp = placed[key]
    if find_output(comp, name) is not None:
        return True
    try:
        comp.RevealOutput(name)
    except Exception as exc:
        notes.append("could not reveal output %s.%s: %s" % (key, name, exc))
        return False
    if find_output(comp, name) is None:
        notes.append("reveal did not produce output %s.%s" % (key, name))
        return False
    return True


def set_value(key, input_name, value):
    """Type the value into the component the way a user would."""
    comp = placed[key]
    if not reveal_input(key, input_name):
        return False
    param = find_input(comp, input_name)
    if param is None:
        notes.append("MISSING INPUT %s.%s" % (key, input_name))
        return False
    try:
        param.PersistentData.Clear()
        param.SetPersistentData(value)
        return True
    except Exception as exc:
        notes.append("could not set %s.%s: %s" % (key, input_name, exc))
        return False


def build():
    # DisplayName is read-only and follows the file path, so naming happens on save.
    ghdoc = Grasshopper.Kernel.GH_Document()

    for key in LAYOUT:
        obj = emit(key)
        placed[key] = obj
        ghdoc.AddObject(obj, False)

    # --- the building, and the domain built around it --------------------
    lx, ly, lz = BUILDING
    box = Rhino.Geometry.Box(
        Rhino.Geometry.Plane.WorldXY,
        Rhino.Geometry.Interval(-lx / 2.0, lx / 2.0),
        Rhino.Geometry.Interval(-ly / 2.0, ly / 2.0),
        Rhino.Geometry.Interval(0.0, lz))
    brep = box.ToBrep()

    for key in GEOMETRY_TARGETS:
        if not reveal_input(key, "Geometry"):
            continue
        param = find_input(placed[key], "Geometry")
        param.PersistentData.Clear()
        param.PersistentData.Append(Grasshopper.Kernel.Types.GH_Brep(brep))

    # --- inflow -----------------------------------------------------------
    set_value("UniformInflow", "Speed", float(SPEED))
    set_value("UniformInflow", "Direction", 0.0)

    # --- the engine-specific solve ----------------------------------------
    if IS_LATTICE:
        # Target Cell Size is the resolution dial. Preserve CellsAcross in the config by
        # translating it against the building plan dimensions when cellSize is omitted.
        cells_across = float(CFG.get("cellsAcross", 8))
        narrowest = min(float(BUILDING[0]), float(BUILDING[1]))
        cell_size = float(CFG.get("cellSize", narrowest / max(cells_across, 1.0)))
        set_value("FluidX3dSimulation", "Target Cell Size", cell_size)
        set_value("FluidX3dSimulation", "Physical Duration",
                  float(CFG.get("duration", 30.0)))
        set_value("FluidX3dSimulation", "Memory Budget",
                  float(CFG.get("memoryBudgetGb", 4.0)))
        set_value("FluidX3dSimulation", "Washout Fraction",
                  float(CFG.get("washout", 0.5)))
        set_value("FluidX3dSimulation", "Lattice Velocity",
                  float(CFG.get("latticeVelocity", 0.05)))
        set_value("FluidX3dSimulation", "GPU Device", CFG.get("gpuDevice", 0))
        set_value("FluidX3dSimulation", "Kinematic Viscosity",
                  float(CFG.get("viscosity", 1.5e-5)))
    else:
        set_value("OpenFoamMesh", "Quality Preset", CFG.get("preset", "draft"))
        set_value("OpenFoamMesh", "Cells Across Building",
                  CFG.get("cellsAcross", 10))
        set_value("OpenFoamMesh", "Boundary Layers", CFG.get("layers", 0))

        set_value("OpenFoamSolve", "Turbulence", CFG.get("turbulence", "kOmegaSST"))
        set_value("OpenFoamSolve", "Iterations", CFG.get("iterations", 400))
        set_value("OpenFoamSolve", "Convergence", float(CFG.get("criterion", 0.001)))
        set_value("OpenFoamSolve", "Cores", CFG.get("cores", 4))
        set_value("OpenFoamSolve", "Scheme", CFG.get("scheme", "balanced"))
        set_value("OpenFoamSolve", "Study", CFG.get("study", "wind"))

    # --- probes at pedestrian height --------------------------------------
    reveal_input("ProbePoints", "Points")
    probe_param = find_input(placed["ProbePoints"], "Points")
    probe_param.PersistentData.Clear()
    step = 4.0
    y = -ly
    n = 0
    while y <= ly * 3.0:
        x = -lx
        while x <= lx:
            probe_param.PersistentData.Append(
                Grasshopper.Kernel.Types.GH_Point(
                    Rhino.Geometry.Point3d(x, y, 1.75)))
            n += 1
            x += step
        y += step
    notes.append("%d probe points" % n)
    set_value("ProbePoints", "Field", "U")

    # --- horizontal slice at pedestrian height ----------------------------
    plane = Rhino.Geometry.Plane(
        Rhino.Geometry.Point3d(0.0, 0.0, 1.75), Rhino.Geometry.Vector3d.ZAxis)
    reveal_input("SectionPlaneField", "Plane")
    plane_param = find_input(placed["SectionPlaneField"], "Plane")
    plane_param.PersistentData.Clear()
    plane_param.PersistentData.Append(Grasshopper.Kernel.Types.GH_Plane(plane))
    set_value("SectionPlaneField", "Field", "U")

    # --- wiring ------------------------------------------------------------
    for src_key, src_name, dst_key, dst_name in WIRES:
        reveal_output(src_key, src_name)
        reveal_input(dst_key, dst_name)
        src = find_output(placed[src_key], src_name)
        dst = find_input(placed[dst_key], dst_name)
        if src is None:
            notes.append("MISSING OUTPUT %s.%s" % (src_key, src_name))
            continue
        if dst is None:
            notes.append("MISSING INPUT %s.%s" % (dst_key, dst_name))
            continue
        dst.AddSource(src)

    folder = os.path.dirname(SAVE_PATH)
    if folder and not os.path.isdir(folder):
        os.makedirs(folder)

    # SaveAs() with no arguments is the interactive dialog; SaveQuiet takes a path.
    io = Grasshopper.Kernel.GH_DocumentIO(ghdoc)
    saved = io.SaveQuiet(SAVE_PATH)

    return {
        "engine": ENGINE,
        "solver": SOLVER,
        "placed": sorted(placed.keys()),
        "wires": len(WIRES),
        "saved": saved,
        "path": SAVE_PATH,
        "notes": notes,
    }


result = build()
