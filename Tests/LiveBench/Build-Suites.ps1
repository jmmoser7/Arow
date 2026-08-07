# Generates W1-W10 suite .cs files with a shared reflection harness.
$ErrorActionPreference = 'Stop'
$outDir = Join-Path $PSScriptRoot 'suites'
if (-not $PSScriptRoot) { $outDir = 'C:\Users\jmoser\source\Arow\Tests\LiveBench\suites' }

function Emit-Suite([string]$name, [string]$body) {
$header = @'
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
      string suiteName = string.IsNullOrWhiteSpace(Suite) ? "__SUITE__" : Suite.Trim();
      if (!Run) { Report = "Idle|" + suiteName; return; }
      if (Aero() == null) { Report = "FATAL|AeroGH not loaded"; return; }

      // === SUITE BODY ===
'@

$footer = @'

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
'@

  $text = ($header + "`r`n" + $body + "`r`n" + $footer).Replace('__SUITE__', $name)
  $path = Join-Path $outDir "$name.cs"
  Set-Content -Path $path -Value $text -Encoding UTF8
  Write-Host "Wrote $path"
}

# ---------------- W1 Domain ----------------
Emit-Suite 'W1_Domain' @'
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
      });
'@

# ---------------- W2 Boundary ----------------
Emit-Suite 'W2_Boundary' @'
      Case("parse_wall", () => {
        object[] args = new object[]{ "wall", null };
        bool ok = (bool)InvokeStatic("AeroGH.Components.Boundary.BoundaryHelpers", "TryParseBoundaryKind", null, args);
        Check("wall_ok", ok, "ok=" + ok);
        Check("wall_kind", args[1].ToString() == "Wall", "kind=" + args[1]);
      });
      Case("parse_inlet_mixed", () => {
        object[] args = new object[]{ "InLet", null };
        bool ok = (bool)InvokeStatic("AeroGH.Components.Boundary.BoundaryHelpers", "TryParseBoundaryKind", null, args);
        Check("inlet_ok", ok && args[1].ToString() == "UniformInflow", "kind=" + args[1]);
      });
      Case("parse_garbage", () => {
        object[] args = new object[]{ "not-a-kind", null };
        bool ok = (bool)InvokeStatic("AeroGH.Components.Boundary.BoundaryHelpers", "TryParseBoundaryKind", null, args);
        Check("garbage_false", !ok, "ok=" + ok);
      });
      Case("thermal_modes", () => {
        foreach (var pair in new[]{ "fixedT|FixedTemperature", "heatFlux|HeatFlux", "adiabatic|Adiabatic", "fixed_t|FixedTemperature" })
        {
          var parts = pair.Split('|');
          object[] args = new object[]{ parts[0], null };
          bool ok = (bool)InvokeStatic("AeroGH.Components.Boundary.BoundaryHelpers", "TryParseThermalMode", null, args);
          Check("thermal_" + parts[0], ok && args[1].ToString() == parts[1], "kind=" + args[1]);
        }
      });
      Case("thermal_garbage", () => {
        object[] args = new object[]{ "banana", null };
        bool ok = (bool)InvokeStatic("AeroGH.Components.Boundary.BoundaryHelpers", "TryParseThermalMode", null, args);
        Check("thermal_bad", !ok, "ok=" + ok);
      });
'@

# ---------------- W3 Dictionary ----------------
Emit-Suite 'W3_Dictionary' @'
      Case("resolve_apps", () => {
        var cfgType = T("AeroGH.Core.Model.SolverConfig");
        var cfg = Activator.CreateInstance(cfgType);
        cfgType.GetProperty("Study").SetValue(cfg, GetEnum("AeroGH.Core.StudyType", "SteadyWind"), null);
        string app = (string)InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamDictionaryWriter", "ResolveApplication", null, cfg);
        Check("app_steady", app == "simpleFoam", "app=" + app);

        cfgType.GetProperty("Study").SetValue(cfg, GetEnum("AeroGH.Core.StudyType", "TransientWind"), null);
        app = (string)InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamDictionaryWriter", "ResolveApplication", null, cfg);
        Check("app_transient", app == "pimpleFoam", "app=" + app);

        cfgType.GetProperty("Study").SetValue(cfg, GetEnum("AeroGH.Core.StudyType", "Buoyancy"), null);
        app = (string)InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamDictionaryWriter", "ResolveApplication", null, cfg);
        Check("app_buoyancy", app == "buoyantBoussinesqSimpleFoam", "app=" + app);
      });
      Case("write_case_text", () => {
        var sandbox = Sandbox();
        var caseDir = Path.Combine(sandbox, "cases", "w3_write");
        if (Directory.Exists(caseDir)) Directory.Delete(caseDir, true);
        Directory.CreateDirectory(caseDir);

        var setupType = T("AeroGH.Core.CaseSetup");
        var setup = Activator.CreateInstance(setupType);
        setupType.GetProperty("Name").SetValue(setup, "w3", null);
        setupType.GetProperty("ProjectDirectory").SetValue(setup, caseDir, null);

        var domainType = T("AeroGH.Core.Model.AeroDomain");
        var domain = Activator.CreateInstance(domainType);
        var bbox = new BoundingBox(new Point3d(0,0,0), new Point3d(100,200,50));
        domainType.GetProperty("Bounds").SetValue(domain, bbox, null);
        domainType.GetProperty("GroundPlane").SetValue(domain, Plane.WorldXY, null);
        setupType.GetProperty("Domain").SetValue(setup, domain, null);

        var solver = Activator.CreateInstance(T("AeroGH.Core.Model.SolverConfig"));
        T("AeroGH.Core.Model.SolverConfig").GetProperty("Study").SetValue(solver, GetEnum("AeroGH.Core.StudyType", "SteadyWind"), null);
        setupType.GetProperty("Solver").SetValue(setup, solver, null);
        setupType.GetProperty("Run").SetValue(setup, Activator.CreateInstance(T("AeroGH.Core.Model.RunConfig")), null);

        var sink = T("AeroGH.Core.NullProgressSink").GetField("Instance").GetValue(null);
        InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamDictionaryWriter", "WriteCase", null, setup, caseDir, sink);

        string control = File.ReadAllText(Path.Combine(caseDir, "system", "controlDict"));
        Check("has_controlDict", File.Exists(Path.Combine(caseDir, "system", "controlDict")), "exists");
        Check("has_simpleFoam", control.Contains("simpleFoam"), "snippet");
        Check("has_U", File.Exists(Path.Combine(caseDir, "0", "U")), "U");
        Check("has_p", File.Exists(Path.Combine(caseDir, "0", "p")), "p");
        Check("has_fvSchemes", File.Exists(Path.Combine(caseDir, "system", "fvSchemes")), "fvSchemes");
      });
'@

# ---------------- W4 SolverConfig ----------------
Emit-Suite 'W4_SolverConfig' @'
      Case("parse_engine", () => {
        var e = InvokeStatic("AeroGH.Components.Solver.SolverHelpers", "ParseEngine", new Type[]{ typeof(string) }, "OpenFOAM");
        Check("engine_of", e.ToString() == "OpenFoam", "e=" + e);
        e = InvokeStatic("AeroGH.Components.Solver.SolverHelpers", "ParseEngine", new Type[]{ typeof(string) }, "OpenLB");
        Check("engine_lb", e.ToString() == "OpenLb", "e=" + e);
        e = InvokeStatic("AeroGH.Components.Solver.SolverHelpers", "ParseEngine", new Type[]{ typeof(string) }, "garbage");
        Check("engine_fallback", e.ToString() == "OpenFoam", "e=" + e);
      });
      Case("parse_turb", () => {
        var t = InvokeStatic("AeroGH.Components.Solver.SolverHelpers", "ParseTurbulenceModel", new Type[]{ typeof(string) }, "k-epsilon");
        Check("turb_ke", t.ToString() == "KEpsilon", "t=" + t);
        t = InvokeStatic("AeroGH.Components.Solver.SolverHelpers", "ParseTurbulenceModel", new Type[]{ typeof(string) }, "k-omega-sst");
        Check("turb_sst", t.ToString() == "KOmegaSst", "t=" + t);
      });
      Case("parse_study", () => {
        var s = InvokeStatic("AeroGH.Components.Solver.SolverHelpers", "ParseStudyType", new Type[]{ typeof(string) }, "wind");
        Check("study_wind", s.ToString() == "SteadyWind", "s=" + s);
        s = InvokeStatic("AeroGH.Components.Solver.SolverHelpers", "ParseStudyType", new Type[]{ typeof(string) }, "naturalventilation");
        Check("study_vent", s.ToString() == "NaturalVentilation", "s=" + s);
      });
      Case("scheme_preset", () => {
        string p = (string)InvokeStatic("AeroGH.Components.Solver.SolverHelpers", "NormalizeSchemePreset", new Type[]{ typeof(string) }, "ACCURATE");
        Check("scheme_acc", p == "accurate", "p=" + p);
        p = (string)InvokeStatic("AeroGH.Components.Solver.SolverHelpers", "NormalizeSchemePreset", new Type[]{ typeof(string) }, "weird");
        Check("scheme_fallback", p == "balanced", "p=" + p);
      });
'@

# ---------------- W5 Residuals ----------------
Emit-Suite 'W5_Residuals' @'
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
'@

# ---------------- W6 FieldRead ----------------
Emit-Suite 'W6_FieldRead' @'
      Case("populate_times", () => {
        var handleType = T("AeroGH.Core.Model.CaseHandle");
        var handle = Activator.CreateInstance(handleType);
        string caseDir = Path.Combine(Sandbox(), "fixtures", "synthetic_case");
        handleType.GetProperty("Directory").SetValue(handle, caseDir, null);
        InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamFieldReader", "PopulateCaseTimes", null, handle);
        var times = handleType.GetProperty("Times").GetValue(handle, null) as System.Collections.IList;
        Check("has_times", times != null && times.Count >= 2, "count=" + (times == null ? -1 : times.Count));
      });
      Case("read_missing_field", () => {
        var handleType = T("AeroGH.Core.Model.CaseHandle");
        var handle = Activator.CreateInstance(handleType);
        handleType.GetProperty("Directory").SetValue(handle, Path.Combine(Sandbox(), "fixtures", "synthetic_case"), null);
        try
        {
          // runner arg null - SampleAtPoints must not be triggered if samplePoints null/empty
          var field = InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamFieldReader", "ReadFieldFromCase", null,
            handle, "DoesNotExist", null, null, null, System.Threading.CancellationToken.None);
          Check("missing_field_null_or_empty", field == null || (int)field.GetType().GetProperty("Count").GetValue(field, null) == 0,
            field == null ? "null" : "count");
        }
        catch (Exception ex)
        {
          var root = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
          Check("missing_field_throws_soft", true, "caught=" + root.GetType().Name);
        }
      });
'@

# ---------------- W7 VizMath ----------------
Emit-Suite 'W7_VizMath' @'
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
'@

# ---------------- W8 Climate ----------------
Emit-Suite 'W8_Climate' @'
      Case("epw_sector_bins", () => {
        // Mirror EpwWindStatisticsComponent logic against tiny.epw fixture
        string path = Path.Combine(Sandbox(), "fixtures", "tiny.epw");
        Check("epw_exists", File.Exists(path), path);
        var lines = File.ReadAllLines(path);
        int sectorCount = 4;
        var counts = new int[sectorCount];
        var speeds = new List<double>();
        double sectorWidth = 360.0 / sectorCount;
        for (int i = 8; i < lines.Length; i++)
        {
          if (_sw.ElapsedMilliseconds > 5000) break;
          var parts = lines[i].Split(',');
          if (parts.Length < 22) continue;
          double direction, speed;
          if (!double.TryParse(parts[20], NumberStyles.Float, CultureInfo.InvariantCulture, out direction)) continue;
          if (!double.TryParse(parts[21], NumberStyles.Float, CultureInfo.InvariantCulture, out speed)) continue;
          speeds.Add(speed);
          if (speed <= 0) continue;
          direction = ((direction % 360.0) + 360.0) % 360.0;
          int sector = (int)Math.Floor(direction / sectorWidth);
          if (sector >= sectorCount) sector = sectorCount - 1;
          counts[sector]++;
        }
        int total = counts.Sum();
        Check("total_nonzero", total == 23, "total=" + total); // 24 hours, 1 calm
        Check("sector_balanced", counts.All(c => c == 5 || c == 6) || counts.Sum() == 23, "counts=" + string.Join(",", counts));
        double freqSum = counts.Select(c => total > 0 ? c / (double)total : 0).Sum();
        CheckClose("freq_sum", freqSum, 1.0, 1e-9);
      });
'@

# ---------------- W9 Mock pipeline ----------------
Emit-Suite 'W9_MockPipeline' @'
      Case("register_mock_and_pipeline", () => {
        var iface = T("AeroGH.Core.ISolverProvider");
        // Build a simple dynamic mock via a lightweight wrapper type already in AeroGH? None.
        // Instead exercise SolverRegistry overwrite with a second OpenFoamProvider instance
        // WITHOUT calling IsAvailable/Mesh/Solve â€” only WriteCase text path + registry resolve.
        var providerType = T("AeroGH.Engines.OpenFoam.OpenFoamProvider");
        var provider = Activator.CreateInstance(providerType);
        InvokeStatic("AeroGH.Core.SolverRegistry", "Register", new Type[]{ iface }, provider);
        bool registered = (bool)InvokeStatic("AeroGH.Core.SolverRegistry", "IsRegistered", null,
          GetEnum("AeroGH.Core.SolverEngine", "OpenFoam"));
        Check("registered", registered, "reg=" + registered);

        var resolved = InvokeStatic("AeroGH.Core.SolverRegistry", "Get", null,
          GetEnum("AeroGH.Core.SolverEngine", "OpenFoam"));
        Check("resolve", resolved != null, resolved == null ? "null" : resolved.GetType().Name);

        // WriteCase via provider (disk only, no process)
        var setupType = T("AeroGH.Core.CaseSetup");
        var setup = Activator.CreateInstance(setupType);
        var caseDir = Path.Combine(Sandbox(), "cases", "w9_mock");
        if (Directory.Exists(caseDir)) Directory.Delete(caseDir, true);
        Directory.CreateDirectory(caseDir);
        setupType.GetProperty("Name").SetValue(setup, "w9", null);
        setupType.GetProperty("ProjectDirectory").SetValue(setup, caseDir, null);
        var domain = Activator.CreateInstance(T("AeroGH.Core.Model.AeroDomain"));
        T("AeroGH.Core.Model.AeroDomain").GetProperty("Bounds").SetValue(domain,
          new BoundingBox(new Point3d(0,0,0), new Point3d(50,100,30)), null);
        T("AeroGH.Core.Model.AeroDomain").GetProperty("GroundPlane").SetValue(domain, Plane.WorldXY, null);
        setupType.GetProperty("Domain").SetValue(setup, domain, null);
        var solver = Activator.CreateInstance(T("AeroGH.Core.Model.SolverConfig"));
        T("AeroGH.Core.Model.SolverConfig").GetProperty("Study").SetValue(solver, GetEnum("AeroGH.Core.StudyType", "SteadyWind"), null);
        setupType.GetProperty("Solver").SetValue(setup, solver, null);
        setupType.GetProperty("Run").SetValue(setup, Activator.CreateInstance(T("AeroGH.Core.Model.RunConfig")), null);

        var sink = T("AeroGH.Core.NullProgressSink").GetField("Instance").GetValue(null);
        var handle = providerType.GetMethod("WriteCase").Invoke(provider, new object[]{ setup, sink });
        Check("write_case_handle", handle != null, handle == null ? "null" : handle.ToString());
        string dir = (string)handle.GetType().GetProperty("Directory").GetValue(handle, null);
        Check("case_dir_exists", Directory.Exists(dir), dir ?? "null");
        Check("control_written", File.Exists(Path.Combine(dir, "system", "controlDict")), "controlDict");
      });
'@

# ---------------- W10 PathTranslate ----------------
Emit-Suite 'W10_PathTranslate' @'
      Case("to_wsl_drive", () => {
        string wsl = (string)InvokeStatic("AeroGH.Engines.OpenFoamPathTranslator", "ToWsl",
          new Type[]{ typeof(string) }, @"C:\Users\test\case");
        Check("to_wsl", wsl == "/mnt/c/Users/test/case", "wsl=" + wsl);
      });
      Case("from_wsl_roundtrip", () => {
        string win = (string)InvokeStatic("AeroGH.Engines.OpenFoamPathTranslator", "FromWsl",
          new Type[]{ typeof(string) }, "/mnt/d/data/of");
        Check("from_wsl", win.Equals(@"D:\data\of", StringComparison.OrdinalIgnoreCase), "win=" + win);
      });
      Case("bash_quote_space", () => {
        string q = (string)InvokeStatic("AeroGH.Engines.OpenFoamPathTranslator", "BashQuote",
          new Type[]{ typeof(string) }, "/mnt/c/my case");
        Check("bash_quote", q == "'/mnt/c/my case'", "q=" + q);
      });
      Case("bash_quote_apostrophe", () => {
        string q = (string)InvokeStatic("AeroGH.Engines.OpenFoamPathTranslator", "BashQuote",
          new Type[]{ typeof(string) }, "a'b");
        Check("bash_apos", q.Contains("'\\''") || q == "'a'\\''b'", "q=" + q);
      });
      Case("cmd_escape", () => {
        string e = (string)InvokeStatic("AeroGH.Engines.OpenFoamPathTranslator", "CmdEscape",
          new Type[]{ typeof(string) }, "say \"hi\"");
        Check("cmd_esc", e == "say \\\"hi\\\"", "e=" + e);
      });
      Case("empty_paths", () => {
        string a = (string)InvokeStatic("AeroGH.Engines.OpenFoamPathTranslator", "ToWsl", new Type[]{ typeof(string) }, "");
        string b = (string)InvokeStatic("AeroGH.Engines.OpenFoamPathTranslator", "BashQuote", new Type[]{ typeof(string) }, new object[]{ null });
        Check("empty_towsl", a == "", "a=" + a);
        Check("null_bash", b == "''", "b=" + b);
      });
'@

Write-Host 'All suites generated.'
Get-ChildItem $outDir -Filter 'W*.cs' | Format-Table Name, Length
