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
      string suiteName = string.IsNullOrWhiteSpace(Suite) ? "W1_Domain" : Suite.Trim();
      if (!Run) { Report = "Idle|" + suiteName; return; }
      if (Aero() == null) { Report = "FATAL|AeroGH not loaded"; return; }

      // === SUITE BODY ===
      Case("flow_0", () => {
        var v = (Vector3d)InvokeStatic("AeroGH.Components.Geometry.GeometryHelpers", "FlowDirection",
          new Type[]{ typeof(double) }, 0.0);
        CheckClose("flow0_x", v.X, 0.0, 1e-9);
        CheckClose("flow0_y", v.Y, -1.0, 1e-9);
      });
      Case("flow_90", () => {
        var v = (Vector3d)InvokeStatic("AeroGH.Components.Geometry.GeometryHelpers", "FlowDirection",
          new Type[]{ typeof(double) }, 90.0);
        CheckClose("flow90_x", v.X, -1.0, 1e-9);
        CheckClose("flow90_y", v.Y, 0.0, 1e-9);
      });
      Case("flow_180", () => {
        var v = (Vector3d)InvokeStatic("AeroGH.Components.Geometry.GeometryHelpers", "FlowDirection",
          new Type[]{ typeof(double) }, 180.0);
        CheckClose("flow180_x", v.X, 0.0, 1e-9);
        CheckClose("flow180_y", v.Y, 1.0, 1e-9);
      });
      Case("flow_270", () => {
        var v = (Vector3d)InvokeStatic("AeroGH.Components.Geometry.GeometryHelpers", "FlowDirection",
          new Type[]{ typeof(double) }, 270.0);
        CheckClose("flow270_x", v.X, 1.0, 1e-9);
        CheckClose("flow270_y", v.Y, 0.0, 1e-9);
      });
      Case("blockage_simple", () => {
        // Building 10x10 footprint, height 20; flow +Y; inlet area 100*40=4000
        var box = new BoundingBox(new Point3d(0,0,0), new Point3d(10,10,20));
        var flow = new Vector3d(0,1,0);
        double ratio = (double)InvokeStatic("AeroGH.Components.Geometry.GeometryHelpers", "ComputeBlockageRatio",
          new Type[]{ typeof(BoundingBox), typeof(double), typeof(Vector3d), typeof(double) },
          box, 0.0, flow, 4000.0);
        // frontal = width(10)*height(20)=200; 200/4000=0.05
        CheckClose("blockage", ratio, 0.05, 1e-9);
      });
      Case("origin_warning", () => {
        var warnings = new List<string>();
        var far = new BoundingBox(new Point3d(20000,0,0), new Point3d(20010,10,10));
        InvokeStatic("AeroGH.Components.Geometry.GeometryHelpers", "AppendOriginWarning",
          new Type[]{ typeof(BoundingBox), typeof(ICollection<string>), typeof(double) },
          far, warnings, 10000.0);
        Check("origin_warn", warnings.Count > 0, "count=" + warnings.Count);
      });
      Case("blockage_warning", () => {
        var warnings = new List<string>();
        InvokeStatic("AeroGH.Components.Geometry.GeometryHelpers", "AppendBlockageWarning",
          new Type[]{ typeof(double), typeof(ICollection<string>), typeof(double) },
          0.05, warnings, 0.03);
        Check("blockage_warn", warnings.Count > 0, "count=" + warnings.Count);
      });
      Case("build_oriented_box", () => {
        var flow = new Vector3d(0,1,0);
        var lateral = new Vector3d(1,0,0);
        var brep = (Brep)InvokeStatic("AeroGH.Components.Geometry.GeometryHelpers", "BuildOrientedBox",
          null, Point3d.Origin, flow, lateral, 0.0, 10.0, -5.0, 5.0, 0.0, 8.0);
        Check("oriented_box", brep != null && brep.IsValid, brep == null ? "null" : "valid=" + brep.IsValid);
        var bb = brep.GetBoundingBox(true);
        CheckClose("box_zmin", bb.Min.Z, 0.0, 1e-6);
        CheckClose("box_zmax", bb.Max.Z, 8.0, 1e-6);
        Check("box_above_ground", bb.Min.Z >= -1e-6 && bb.Max.Z > bb.Min.Z + 1e-6, "z=" + bb.Min.Z + ".." + bb.Max.Z);
      });
      Case("oriented_box_north_wind", () => {
        // Meteorological 0Â° => flow âˆ’Y; lateral = ZÃ—flow = +X. Domain must rise +Z, not bury below ground.
        var flow = (Vector3d)InvokeStatic("AeroGH.Components.Geometry.GeometryHelpers", "FlowDirection",
          new Type[]{ typeof(double) }, 0.0);
        var lateral = Vector3d.CrossProduct(Vector3d.ZAxis, flow);
        lateral.Unitize();
        var geom = new BoundingBox(new Point3d(0,0,0), new Point3d(20,15,40));
        var brep = (Brep)InvokeStatic("AeroGH.Components.Geometry.GeometryHelpers", "BuildOrientedBox",
          null, Point3d.Origin, flow, lateral, -60.0, 240.0, -100.0, 120.0, 0.0, 240.0);
        var bb = brep.GetBoundingBox(true);
        Check("north_above", bb.Min.Z >= -1e-6, "zmin=" + bb.Min.Z);
        Check("north_top", bb.Max.Z > 40.0, "zmax=" + bb.Max.Z);
        bool contains = (bool)InvokeStatic("AeroGH.Components.Geometry.GeometryHelpers", "BoundsContain",
          new Type[]{ typeof(BoundingBox), typeof(BoundingBox), typeof(double) }, bb, geom, 1e-6);
        Check("north_encloses", contains, "domain=" + bb.Min + ".." + bb.Max);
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
