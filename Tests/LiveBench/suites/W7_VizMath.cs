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
      string suiteName = string.IsNullOrWhiteSpace(Suite) ? "W7_VizMath" : Suite.Trim();
      if (!Run) { Report = "Idle|" + suiteName; return; }
      if (Aero() == null) { Report = "FATAL|AeroGH not loaded"; return; }

      // === SUITE BODY ===
      Case("uniform_sample_and_rk4", () => {
        var frType = T("AeroGH.Core.Model.FieldResult");
        var field = Activator.CreateInstance(frType);
        frType.GetProperty("FieldName").SetValue(field, "U", null);
        frType.GetProperty("IsVector").SetValue(field, true, null);
        var points = (System.Collections.IList)frType.GetProperty("Points").GetValue(field, null);
        var vectors = (System.Collections.IList)frType.GetProperty("Vectors").GetValue(field, null);
        // 5x5x1 grid of uniform +X flow
        int n = 0;
        for (int i = 0; i < 5; i++)
        for (int j = 0; j < 5; j++)
        {
          if (n >= 5000) break;
          points.Add(new Point3d(i, j, 0));
          vectors.Add(new Vector3d(1, 0, 0));
          n++;
        }
        frType.GetProperty("Bounds").SetValue(field, new BoundingBox(new Point3d(-1,-1,-1), new Point3d(6,6,1)), null);

        var sample = (Vector3d)InvokeStatic("AeroGH.Components.Visualization.VisualizationHelpers", "SampleVector", null, field, new Point3d(2.5, 2.5, 0));
        CheckClose("sample_x", sample.X, 1.0, 1e-6);
        CheckClose("sample_y", sample.Y, 0.0, 1e-6);

        var step = (Point3d)InvokeStatic("AeroGH.Components.Visualization.VisualizationHelpers", "Rk4Step", null, field, new Point3d(1,1,0), 0.5);
        CheckClose("rk4_x", step.X, 1.5, 1e-3);

        object[] outs = new object[]{ null };
        // TraceStreamline(field, seed, stepSize, maxSteps, bounds, out speeds)
        var flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var mi = T("AeroGH.Components.Visualization.VisualizationHelpers").GetMethod("TraceStreamline", flags);
        var args = new object[]{ field, new Point3d(0.5, 2, 0), 0.25, 20, new BoundingBox(new Point3d(-1,-1,-1), new Point3d(6,6,1)), null };
        var poly = (Polyline)mi.Invoke(null, args);
        Check("streamline_pts", poly != null && poly.Count > 2, "count=" + (poly == null ? -1 : poly.Count));
      });
      Case("legend_and_colors", () => {
        var values = new List<double>{ 0.0, 0.5, 1.0 };
        object[] outs = new object[2];
        var mi = T("AeroGH.Components.Visualization.VisualizationHelpers").GetMethod("ComputeDomain",
          BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        var args = new object[]{ values, 0.0, 0.0 };
        mi.Invoke(null, args);
        CheckClose("domain_min", Convert.ToDouble(args[1]), 0.0, 1e-12);
        CheckClose("domain_max", Convert.ToDouble(args[2]), 1.0, 1e-12);
        var legend = InvokeStatic("AeroGH.Components.Visualization.VisualizationHelpers", "BuildLegend", null, "velocity", values, 5);
        Check("legend", legend != null, legend == null ? "null" : legend.ToString());
        var c = (System.Drawing.Color)InvokeStatic("AeroGH.Components.Results.ResultsHelpers", "ValueToBlueRed",
          new Type[]{ typeof(double), typeof(double), typeof(double) }, 0.5, 0.0, 1.0);
        Check("color_mid", c.R > 0 || c.B > 0, "R=" + c.R + " B=" + c.B);
      });
      Case("plane_grid", () => {
        object[] args = new object[]{ Plane.WorldXY, new BoundingBox(new Point3d(0,0,0), new Point3d(10,10,0)), 10, 0, 0 };
        var mi = T("AeroGH.Components.Results.ResultsHelpers").GetMethod("BuildPlaneGrid",
          BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        var pts = (List<Point3d>)mi.Invoke(null, args);
        Check("grid_count", pts != null && pts.Count == 100, "count=" + (pts == null ? -1 : pts.Count));
        Check("grid_cols", Convert.ToInt32(args[3]) == 10, "cols=" + args[3]);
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
