// Grasshopper Script Instance
#region Usings
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Rhino;
using Rhino.Geometry;
using Grasshopper;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;
#endregion

public class Script_Instance : GH_ScriptInstance
{
  Assembly _aero;
  readonly List<string> _results = new List<string>();
  int _pass;
  int _fail;
  Stopwatch _sw;

  Assembly Aero()
  {
    if (_aero != null) return _aero;
    foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
      if (a.GetName().Name == "AeroGH") { _aero = a; break; }
    return _aero;
  }

  Type T(string fullName)
  {
    var a = Aero();
    if (a == null) throw new InvalidOperationException("AeroGH not loaded");
    var t = a.GetType(fullName, false);
    if (t == null) throw new InvalidOperationException("Type missing: " + fullName);
    return t;
  }

  object InvokeStatic(string typeName, string method, Type[] argTypes, params object[] args)
  {
    var t = T(typeName);
    var flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    MethodInfo mi = null;
    if (argTypes != null)
      mi = t.GetMethod(method, flags, null, argTypes, null);
    if (mi == null)
    {
      foreach (var m in t.GetMethods(flags))
      {
        if (m.Name != method) continue;
        var ps = m.GetParameters();
        if (args == null && ps.Length == 0) { mi = m; break; }
        if (args != null && ps.Length == args.Length) { mi = m; break; }
      }
    }
    if (mi == null) throw new MissingMethodException(typeName + "." + method);
    return mi.Invoke(null, args);
  }

  object GetEnum(string typeName, string name)
  {
    var t = T(typeName);
    return Enum.Parse(t, name, true);
  }

  void Check(string name, bool condition, string detail)
  {
    if (condition) { _pass++; _results.Add("PASS|" + name + "|" + detail); }
    else { _fail++; _results.Add("FAIL|" + name + "|" + detail); }
  }

  void CheckClose(string name, double actual, double expected, double tol)
  {
    bool ok = Math.Abs(actual - expected) <= tol;
    Check(name, ok, "actual=" + actual.ToString(CultureInfo.InvariantCulture)
      + " expected=" + expected.ToString(CultureInfo.InvariantCulture)
      + " tol=" + tol.ToString(CultureInfo.InvariantCulture));
  }

  /// <summary>The "type" keyword of one patch inside a 0/ field's boundaryField.</summary>
  string PatchType(string field, string patch)
  {
    int at = field.IndexOf("\n    " + patch + "\n", StringComparison.Ordinal);
    if (at < 0) return "(missing)";
    int typeAt = field.IndexOf("type", at, StringComparison.Ordinal);
    if (typeAt < 0) return "(no type)";
    int end = field.IndexOf(';', typeAt);
    if (end < 0) return "(unterminated)";
    return field.Substring(typeAt + 4, end - typeAt - 4).Trim();
  }

  List<Point3d> ParseVertices(string blockMeshDict)
  {
    var pts = new List<Point3d>();
    int open = blockMeshDict.IndexOf("vertices", StringComparison.Ordinal);
    int close = open < 0 ? -1 : blockMeshDict.IndexOf(");", open, StringComparison.Ordinal);
    if (open < 0 || close < 0) return pts;

    foreach (var line in blockMeshDict.Substring(open, close - open).Split('\n'))
    {
      var t = line.Trim();
      if (t.Length < 7 || t[0] != '(' || t[t.Length - 1] != ')') continue;
      var parts = t.Substring(1, t.Length - 2).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
      if (parts.Length != 3) continue;
      double x, y, z;
      if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
          double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y) &&
          double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out z))
        pts.Add(new Point3d(x, y, z));
    }
    return pts;
  }

  delegate void TestCase();
  void Case(string name, TestCase action)
  {
    if (_sw.ElapsedMilliseconds > 5000) { _fail++; _results.Add("FAIL|" + name + "|suite timeout"); return; }
    try { action(); }
    catch (Exception ex)
    {
      var root = ex is TargetInvocationException ? (((TargetInvocationException)ex).InnerException ?? ex) : ex;
      _fail++;
      _results.Add("FAIL|" + name + "|" + root.GetType().Name + ": " + root.Message);
    }
  }

  string Sandbox()
  {
    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AeroGH_TestBench");
  }

  void WriteJson(string suiteName)
  {
    var sandbox = Sandbox();
    var dir = Path.Combine(sandbox, "results");
    Directory.CreateDirectory(dir);
    var path = Path.Combine(dir, suiteName + ".json");
    if (!path.StartsWith(sandbox, StringComparison.OrdinalIgnoreCase))
      throw new InvalidOperationException("refused write outside sandbox");
    var sb = new StringBuilder();
    sb.Append("{\"suite\":\"").Append(suiteName).Append("\",\"pass\":").Append(_pass);
    sb.Append(",\"fail\":").Append(_fail).Append(",\"elapsedMs\":").Append(_sw.ElapsedMilliseconds);
    sb.Append(",\"results\":[");
    for (int i = 0; i < _results.Count; i++)
    {
      if (i > 0) sb.Append(",");
      sb.Append("\"").Append(_results[i].Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\"");
    }
    sb.Append("]}");
    File.WriteAllText(path, sb.ToString());
  }

  private void RunScript(bool Run, string Suite, ref object Report)
  {
    _sw = Stopwatch.StartNew();
    _results.Clear();
    _pass = 0;
    _fail = 0;
    try
    {
      if (Component.Name == "C# Script")
      {
        Component.Name = "AeroGH Test Runner";
        Component.NickName = "AGHTest";
        Component.Description = "Overnight live-validation runner for AeroGH backend logic.";
      }
      string suiteName = string.IsNullOrWhiteSpace(Suite) ? "W11_Intent" : Suite.Trim();
      if (!Run) { Report = "Idle|" + suiteName; return; }
      if (Aero() == null) { Report = "FATAL|AeroGH not loaded"; return; }

      // === SUITE BODY ===
      Func<string, object> Make = n => Activator.CreateInstance(T(n));
      Func<object, string, object> Read = (o, p) => o.GetType().GetProperty(p).GetValue(o, null);
      Action<object, string, object> Write = (o, p, v) => o.GetType().GetProperty(p).SetValue(o, v, null);
      Func<object, string, object[], object> Call = (o, m, a) =>
      {
        var mi = o.GetType()
          .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
          .First(x => x.Name == m && x.GetParameters().Length == (a == null ? 0 : a.Length));
        return mi.Invoke(o, a);
      };
      Func<object, string, bool> Warned = (o, fragment) =>
      {
        foreach (string w in (IEnumerable)Read(o, "Warnings"))
          if (w.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
      };
      Func<string, double, double, object> Bc = (kind, speed, degrees) =>
      {
        var bc = Make("AeroGH.Core.Model.BoundaryCondition");
        Write(bc, "Kind", GetEnum("AeroGH.Core.BoundaryKind", kind));
        Write(bc, "ReferenceSpeed", speed);
        Write(bc, "DirectionDegrees", degrees);
        return bc;
      };
      Func<double, double, object> Intent = (speed, nu) =>
      {
        var intent = Make("AeroGH.Core.Model.CaseIntent");
        Write(Read(intent, "Fluid"), "KinematicViscosity", nu);
        ((IList)Read(intent, "Boundaries")).Add(Bc("UniformInflow", speed, 0.0));
        return intent;
      };
      Func<double, bool, object> Domain = (degrees, oriented) =>
      {
        var domain = Make("AeroGH.Core.Model.AeroDomain");
        Write(domain, "Bounds", new BoundingBox(new Point3d(-50,-50,0), new Point3d(50,50,30)));
        Write(domain, "GroundPlane", Plane.WorldXY);
        if (oriented)
        {
          var rad = degrees * Math.PI / 180.0;
          var flow = new Vector3d(-Math.Sin(rad), -Math.Cos(rad), 0);
          var lateral = Vector3d.CrossProduct(Vector3d.ZAxis, flow);
          Write(domain, "Frame", (Plane?)new Plane(Point3d.Origin, flow, lateral));
          Write(domain, "LocalExtents", new Interval[]{
            new Interval(-40,80), new Interval(-35,35), new Interval(0,30) });
        }
        return domain;
      };
      Func<double, bool, object> Layout = (degrees, oriented) =>
      {
        var bcType = T("AeroGH.Core.Model.BoundaryCondition");
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(bcType));
        list.Add(Bc("AblInflow", 7.0, degrees));
        return InvokeStatic("AeroGH.Core.BoundaryResolver", "Resolve", null, Domain(degrees, oriented), list);
      };

      // dx 1 m, u 10 m/s, target lattice velocity 0.05: dt = 5e-3, nuL = 7.5e-8,
      // tau = 3*nuL + 1/2, Ma = 0.05*sqrt(3).
      Case("scaling_lattice_math", () => {
        var policy = Activator.CreateInstance(T("AeroGH.Core.Model.LatticeScaling"));
        var s = Call(policy, "Resolve", new object[]{ Intent(10.0, 1.5e-5), 1.0 });
        Check("not_identity", !(bool)Read(s, "IsIdentity"), "identity=" + Read(s, "IsIdentity"));
        CheckClose("dt", (double)Read(s, "Dt"), 5e-3, 1e-15);
        CheckClose("nu_lattice", (double)Read(s, "LatticeViscosity"), 7.5e-8, 1e-20);
        CheckClose("tau", (double)Read(s, "Tau"), 0.500000225, 1e-12);
        CheckClose("mach", (double)Read(s, "Mach"), 0.08660254037844387, 1e-15);
        CheckClose("steps_for_10s", (long)Call(s, "StepsFor", new object[]{ 10.0 }), 2000, 0);
        CheckClose("time_at_2000", (double)Call(s, "PhysicalTime", new object[]{ 2000L }), 10.0, 1e-12);
        CheckClose("to_physical", (double)Call(s, "ToPhysicalVelocity", new object[]{ 0.05 }), 10.0, 1e-12);
        CheckClose("to_lattice", (double)Call(s, "ToLatticeVelocity", new object[]{ 10.0 }), 0.05, 1e-15);
      });
      Case("scaling_identity_passthrough", () => {
        var policy = Activator.CreateInstance(T("AeroGH.Core.Model.IdentityScaling"));
        var s = Call(policy, "Resolve", new object[]{ Intent(10.0, 1.5e-5), 2.0 });
        Check("is_si", (bool)Read(s, "IsIdentity"), "identity=" + Read(s, "IsIdentity"));
        CheckClose("dx", (double)Read(s, "Dx"), 2.0, 0);
        CheckClose("no_dt", (double)Read(s, "Dt"), 0.0, 0);
        CheckClose("passthrough", (double)Call(s, "ToLatticeVelocity", new object[]{ 7.5 }), 7.5, 0);
      });
      // The stability bounds are the reason resolution and timestep cannot be dialled
      // independently on a lattice engine, so silence here would be the real failure.
      Case("scaling_stability_warnings", () => {
        var policy = Activator.CreateInstance(T("AeroGH.Core.Model.LatticeScaling"));
        var urban = Call(policy, "Resolve", new object[]{ Intent(10.0, 1.5e-5), 1.0 });
        Check("tau_at_limit", Warned(urban, "stability limit"), "warnings");
        Check("cell_reynolds", Warned(urban, "Cell Reynolds"), "warnings");
        Check("no_false_mach", !Warned(urban, "Mach number"), "warnings");

        var fast = Activator.CreateInstance(T("AeroGH.Core.Model.LatticeScaling"));
        Write(fast, "TargetLatticeVelocity", 0.2);
        Check("mach_warned", Warned(Call(fast, "Resolve", new object[]{ Intent(10.0, 1.5e-5), 1.0 }), "Mach number"), "warnings");

        // nu 1, u 1, dx 0.01 puts tau at 15.5: over-damped rather than under-resolved.
        var syrup = Call(policy, "Resolve", new object[]{ Intent(1.0, 1.0), 0.01 });
        CheckClose("syrup_tau", (double)Read(syrup, "Tau"), 15.5, 1e-9);
        Check("over_damped", Warned(syrup, "over-damped"), "warnings");

        var unanchored = Call(policy, "Resolve", new object[]{ Make("AeroGH.Core.Model.CaseIntent"), 1.0 });
        CheckClose("unanchored_dt", (double)Read(unanchored, "Dt"), 0.0, 0);
        Check("unanchored_warned", Warned(unanchored, "could not be anchored"), "warnings");
      });
      // Meteorological 0 degrees is wind from the north, travelling -Y, entering the +Y wall.
      Case("resolver_axis_aligned", () => {
        var north = Layout(0.0, false);
        Check("inlet", Read(north, "InletFace").ToString() == "YMax", "inlet=" + Read(north, "InletFace"));
        Check("outlet", Read(north, "OutletFace").ToString() == "YMin", "outlet=" + Read(north, "OutletFace"));

        Func<object, string, string> RegionAt = (layout, face) => {
          var r = Call(layout, "ForFace", new object[]{ GetEnum("AeroGH.Core.DomainFace", face) });
          return r == null ? "(none)" : Read(Read(r, "Region"), "Kind").ToString();
        };
        Check("inflow_region", RegionAt(north, "YMax") == "InflowFace", RegionAt(north, "YMax"));
        Check("outflow_region", RegionAt(north, "YMin") == "OutflowFace", RegionAt(north, "YMin"));
        Check("lateral_region", RegionAt(north, "XMin") == "LateralFace", RegionAt(north, "XMin"));
        Check("ground_region", RegionAt(north, "ZMin") == "Ground", RegionAt(north, "ZMin"));
        Check("top_region", RegionAt(north, "ZMax") == "TopFace", RegionAt(north, "ZMax"));

        var lateral = Call(north, "ForFace", new object[]{ GetEnum("AeroGH.Core.DomainFace", "XMin") });
        Check("lateral_defaulted", Read(lateral, "Source") == null, "source");
        Check("lateral_slip", Read(lateral, "Role").ToString() == "Slip", "role=" + Read(lateral, "Role"));

        var east = Layout(90.0, false);
        Check("east_inlet", Read(east, "InletFace").ToString() == "XMax", "inlet=" + Read(east, "InletFace"));
      });
      // A wind-aligned tunnel is meshed in its own frame, so the inlet is the frame's low
      // end whatever the compass bearing. Reading normals off world axes instead puts the
      // fixed inflow on a side wall, tangential to its own patch, and no air enters.
      Case("resolver_oriented_inlet", () => {
        foreach (var degrees in new double[]{ 0.0, 30.0, 137.0, 250.0, 315.0 })
        {
          var layout = Layout(degrees, true);
          Check("inlet_" + degrees, Read(layout, "InletFace").ToString() == "XMin",
            "inlet=" + Read(layout, "InletFace"));
          Check("outlet_" + degrees, Read(layout, "OutletFace").ToString() == "XMax",
            "outlet=" + Read(layout, "OutletFace"));
        }
      });
      Case("lattice_placement", () => {
        var domain = Make("AeroGH.Core.Model.AeroDomain");
        Write(domain, "Bounds", new BoundingBox(new Point3d(0,0,0), new Point3d(100,200,50)));
        Write(domain, "GroundPlane", Plane.WorldXY);

        var lattice = InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dLattice", "Create", null,
          domain, new Vector3d(0,-1,0), 2.0);

        Check("nx", (int)Read(lattice, "Nx") == 50, "nx=" + Read(lattice, "Nx"));
        Check("ny", (int)Read(lattice, "Ny") == 100, "ny=" + Read(lattice, "Ny"));
        Check("nz", (int)Read(lattice, "Nz") == 25, "nz=" + Read(lattice, "Nz"));
        Check("cells", (long)Read(lattice, "CellCount") == 125000L, "cells=" + Read(lattice, "CellCount"));

        var centre = (Point3d)Call(lattice, "CellCentre", new object[]{ 0, 0, 0 });
        CheckClose("first_centre", centre.X, 1.0, 1e-12);

        var args = new object[]{ new Point3d(7,9,11), 0.0, 0.0, 0.0 };
        Call(lattice, "WorldToLattice", args);
        CheckClose("to_lattice_x", Convert.ToDouble(args[1]), 3.5, 1e-12);
        CheckClose("to_lattice_y", Convert.ToDouble(args[2]), 4.5, 1e-12);
        CheckClose("to_lattice_z", Convert.ToDouble(args[3]), 5.5, 1e-12);
        CheckClose("height_row0", (double)Call(lattice, "HeightAboveGround", new object[]{ 0 }), 1.0, 1e-12);
      });
      // Binary legacy VTK is big-endian whatever wrote it, and the cell order is x fastest.
      // Each cell here carries its own index so a transposed axis or a byte-order slip is a
      // wrong number rather than plausible noise.
      Case("vtk_binary_read", () => {
        var dir = Path.Combine(Sandbox(), "fixtures", "vtk");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "u-000100.vtk");

        int nx = 4, ny = 3, nz = 2, comps = 3;
        using (var stream = new FileStream(file, FileMode.Create, FileAccess.Write))
        {
          var header = "# vtk DataFile Version 3.0\nAeroGH synthetic\nBINARY\n"
            + "DATASET STRUCTURED_POINTS\nDIMENSIONS " + nx + " " + ny + " " + nz + "\n"
            + "ORIGIN 0 0 0\nSPACING 1 1 1\nPOINT_DATA " + (nx*ny*nz) + "\n"
            + "SCALARS data float " + comps + "\nLOOKUP_TABLE default\n";
          var ascii = Encoding.ASCII.GetBytes(header);
          stream.Write(ascii, 0, ascii.Length);

          var swapped = new byte[4];
          for (int z = 0; z < nz; z++)
          for (int y = 0; y < ny; y++)
          for (int x = 0; x < nx; x++)
          for (int c = 0; c < comps; c++)
          {
            var raw = BitConverter.GetBytes((float)(c == 0 ? x : c == 1 ? y * 10 : z * 100));
            swapped[0] = raw[3]; swapped[1] = raw[2]; swapped[2] = raw[1]; swapped[3] = raw[0];
            stream.Write(swapped, 0, 4);
          }
        }

        var snapshot = Make("AeroGH.Engines.FluidX3D.FluidX3dSnapshot");
        Write(snapshot, "Path", file);
        Write(snapshot, "Step", 100L);
        Write(snapshot, "FieldPrefix", "u");

        var frame = InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dVtkFrame", "Open", null, snapshot);
        try
        {
          Check("dims", (int)Read(frame, "Nx") == 4 && (int)Read(frame, "Ny") == 3 && (int)Read(frame, "Nz") == 2,
            Read(frame, "Nx") + "x" + Read(frame, "Ny") + "x" + Read(frame, "Nz"));
          Check("components", (int)Read(frame, "Components") == 3, "c=" + Read(frame, "Components"));
          Check("is_vector", (bool)Read(frame, "IsVector"), "vector");

          var cell = new double[3];
          Check("read_far_cell", (bool)Call(frame, "TryReadCell", new object[]{ 3, 2, 1, cell }), "read");
          CheckClose("cell_x", cell[0], 3.0, 1e-6);
          CheckClose("cell_y", cell[1], 20.0, 1e-6);
          CheckClose("cell_z", cell[2], 100.0, 1e-6);
          Check("rejects_off_lattice", !(bool)Call(frame, "TryReadCell", new object[]{ 4, 0, 0, cell }), "reject");

          // Cell centres sit at the half-integers, so a sample there reproduces the stored
          // value exactly instead of smearing it with a neighbour.
          var sample = new double[3];
          Call(frame, "TrySample", new object[]{ 1.5, 1.5, 0.5, sample });
          CheckClose("centre_x", sample[0], 1.0, 1e-6);
          CheckClose("centre_y", sample[1], 10.0, 1e-6);

          Call(frame, "TrySample", new object[]{ 2.0, 1.5, 0.5, sample });
          CheckClose("midpoint_x", sample[0], 1.5, 1e-6);

          // A section plane grazing the domain edge returns the boundary cell instead of
          // failing the whole read.
          Call(frame, "TrySample", new object[]{ -5.0, 1.5, 0.5, sample });
          CheckClose("clamp_low", sample[0], 0.0, 1e-6);
          Call(frame, "TrySample", new object[]{ 1.5, 1.5, 20.0, sample });
          CheckClose("clamp_high", sample[2], 100.0, 1e-6);
        }
        finally { ((IDisposable)frame).Dispose(); }

        var found = (IList)InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dVtkReader", "Discover", null, dir, "u");
        Check("discovered", found.Count >= 1, "count=" + found.Count);
        Check("step_parsed", found.Count >= 1 && (long)Read(found[0], "Step") == 100L, "step");

        InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dVtkReader", "ClearExports", null, dir);
        Check("cleared", Directory.GetFiles(dir, "*.vtk", SearchOption.AllDirectories).Length == 0, "cleared");
      });
      // FluidX3D cloned on Windows has CRLF endings. Matching only LF would leave every
      // option untouched and append the whole set below the real ones, where the originals
      // still win and the case silently compiles with the wrong physics.
      Case("defines_crlf_toggle", () => {
        var set = InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Choose", null,
          Intent(10.0, 1.5e-5));
        var header = "//#define SUBGRID\r\n#define GRAPHICS\r\n#define D3Q19 // lattice\r\n";
        var patched = (string)InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Patch", null,
          header, set);

        Func<string, string, string> DefineLine = (text, name) => {
          foreach (var raw in text.Split('\n'))
          {
            var line = raw.Trim();
            if (line.EndsWith(" " + name, StringComparison.Ordinal) && line.Contains("#define")) return line;
          }
          return "(missing)";
        };

        Check("subgrid_on", DefineLine(patched, "SUBGRID") == "#define SUBGRID", DefineLine(patched, "SUBGRID"));
        Check("graphics_off", DefineLine(patched, "GRAPHICS") == "//#define GRAPHICS", DefineLine(patched, "GRAPHICS"));
        Check("d3q19_kept", DefineLine(patched, "D3Q19") == "#define D3Q19", DefineLine(patched, "D3Q19"));
        Check("no_duplicate", patched.Split(new string[]{ "SUBGRID" }, StringSplitOptions.None).Length == 2, "duplicates");

        var twice = (string)InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Patch", null,
          patched, set);
        Check("idempotent", twice == patched, "second pass differs");
      });

      // === END SUITE BODY ===
      WriteJson(suiteName);
      Report = suiteName + "|pass=" + _pass + "|fail=" + _fail + "|ms=" + _sw.ElapsedMilliseconds;
    }
    catch (Exception ex)
    {
      Report = "FATAL|" + ex.GetType().Name + "|" + ex.Message;
      try { Component.AddRuntimeMessage(GH_RuntimeMessageLevel.Error, ex.Message); } catch { }
    }
  }
  // J M
}
