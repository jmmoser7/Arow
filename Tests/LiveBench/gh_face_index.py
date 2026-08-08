"""One-off helper: report the Deconstruct Brep face order of the domain box.

Locks the meshing/solving components so the definition can be solved in a second,
then prints each face centroid so a face can be chosen by position rather than by
guessing an index.
"""

import os
import clr
import System
import Rhino

Rhino.PlugIns.PlugIn.LoadPlugIn(System.Guid("b45a29b1-4343-4035-989e-044e8580d9cf"))
clr.AddReference("Grasshopper")
import Grasshopper as gh

OUT = os.path.join(os.environ["LOCALAPPDATA"], "AeroGH_TestBench", "results", "face_index.txt")
TARGET = os.path.join(os.environ["LOCALAPPDATA"], "AeroGH_TestBench", "results", "workflow_target.txt")

with open(TARGET) as handle:
    path = handle.read().strip()

io = gh.Kernel.GH_DocumentIO()
io.Open(path)
doc = io.Document
doc.Enabled = True
try:
    gh.Instances.DocumentServer.AddDocument(doc)
except TypeError:
    gh.Instances.DocumentServer.AddDocument(doc, clr.StrongBox[bool](True))

for obj in doc.Objects:
    if obj.NickName in ("AutoMesh", "Wind", "Probe"):
        obj.Locked = True

doc.NewSolution(True)
Rhino.RhinoApp.Wait()

lines = []
for obj in doc.Objects:
    if obj.NickName != "DeBrep":
        continue
    for p in obj.Params.Output:
        if p.Name != "Faces":
            continue
        idx = 0
        for pth in p.VolatileData.Paths:
            for goo in p.VolatileData.get_Branch(pth):
                bb = goo.Value.GetBoundingBox(True)
                c = bb.Center
                lines.append("face %d centre (%.2f %.2f %.2f) bbox %s .. %s"
                             % (idx, c.X, c.Y, c.Z, bb.Min, bb.Max))
                idx += 1

with open(OUT, "w") as handle:
    handle.write("\n".join(lines) if lines else "no DeBrep faces found")
print("wrote %s" % OUT)
