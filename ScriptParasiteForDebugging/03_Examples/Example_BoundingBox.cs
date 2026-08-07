// Grasshopper Script Instance
// Example: Minimum Bounding Box
// This demonstrates the signature-based I/O configuration pattern.
// The RunScript signature defines the component's inputs and outputs automatically.

#region Usings
using System;
using System.Collections.Generic;
using System.Drawing;
using Rhino;
using Rhino.Geometry;
using Grasshopper;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;
#endregion

public class Script_Instance : GH_ScriptInstance
{
  private void RunScript(List<Point3d> Points, ref object BoxOut)
  {
    if (Points == null || Points.Count == 0)
    {
      BoxOut = Box.Unset;
      return;
    }

    BoundingBox bbox = new BoundingBox(Points);
    if (!bbox.IsValid)
    {
      BoxOut = Box.Unset;
      return;
    }

    Box box = new Box(Plane.WorldXY, bbox);
    BoxOut = box;
  }
  // J M
}
