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
      string suiteName = string.IsNullOrWhiteSpace(Suite) ? "W5_Residuals" : Suite.Trim();
      if (!Run) { Report = "Idle|" + suiteName; return; }
      if (Aero() == null) { Report = "FATAL|AeroGH not loaded"; return; }

      // === SUITE BODY ===
      Case("parse_residual_lines", () => {
        var resType = T("AeroGH.Core.Model.Residuals");
        var residuals = Activator.CreateInstance(resType);
        string log = File.ReadAllText(Path.Combine(Sandbox(), "fixtures", "logs", "converging.log"));
        foreach (var line in log.Split('\n'))
          InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamFieldReader", "ParseResidualLine", null, line.TrimEnd('\r'), residuals);
        var latest = resType.GetMethod("Latest").Invoke(residuals, new object[]{ "Ux" });
        Check("ux_latest_present", latest != null, "latest=" + latest);
        CheckClose("ux_latest", Convert.ToDouble(latest), 5e-5, 1e-12);
      });
      Case("verdict_converged", () => {
        var resType = T("AeroGH.Core.Model.Residuals");
        var residuals = Activator.CreateInstance(resType);
        for (int i = 0; i < 6; i++)
          resType.GetMethod("Append").Invoke(residuals, new object[]{ "Ux", 1e-6 });
        var verdict = InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamFieldReader", "EvaluateVerdict", null, residuals, 1e-4);
        Check("converged", verdict.ToString() == "Converged", "v=" + verdict);
      });
      Case("verdict_diverged", () => {
        var resType = T("AeroGH.Core.Model.Residuals");
        var residuals = Activator.CreateInstance(resType);
        resType.GetMethod("Append").Invoke(residuals, new object[]{ "Ux", 10.0 });
        var verdict = InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamFieldReader", "EvaluateVerdict", null, residuals, 1e-4);
        Check("diverged", verdict.ToString() == "Diverged", "v=" + verdict);
      });
      Case("parse_cell_count", () => {
        string log = File.ReadAllText(Path.Combine(Sandbox(), "fixtures", "logs", "mesh.log"));
        long n = (long)InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamFieldReader", "ParseCellCount", new Type[]{ typeof(string) }, log);
        Check("cells", n == 12345L, "n=" + n);
      });
      Case("diagnostics_snappy", () => {
        string log = File.ReadAllText(Path.Combine(Sandbox(), "fixtures", "logs", "snappy_fail.log"));
        var err = InvokeStatic("AeroGH.Core.AeroDiagnostics", "Translate", new Type[]{ typeof(string), T("AeroGH.Core.SolverEngine") },
          log, GetEnum("AeroGH.Core.SolverEngine", "OpenFoam"));
        string summary = (string)err.GetType().GetProperty("Summary").GetValue(err, null);
        Check("diag_mesh", summary != null && summary.IndexOf("Mesh", StringComparison.OrdinalIgnoreCase) >= 0
          || summary.IndexOf("snappy", StringComparison.OrdinalIgnoreCase) >= 0
          || summary.IndexOf("missing", StringComparison.OrdinalIgnoreCase) >= 0, "summary=" + summary);
      });
      Case("verdict_text", () => {
        var resType = T("AeroGH.Core.Model.Residuals");
        var residuals = Activator.CreateInstance(resType);
        resType.GetMethod("Append").Invoke(residuals, new object[]{ "p", 1e-6 });
        string text = (string)InvokeStatic("AeroGH.Components.Results.ResultsHelpers", "VerdictText", null,
          GetEnum("AeroGH.Core.ConvergenceVerdict", "Converged"), residuals);
        Check("verdict_text", !string.IsNullOrEmpty(text), "text=" + text);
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
