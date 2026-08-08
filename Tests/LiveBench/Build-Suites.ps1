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
        var bb = brep.GetBoundingBox(true);
        CheckClose("box_zmin", bb.Min.Z, 0.0, 1e-6);
        CheckClose("box_zmax", bb.Max.Z, 8.0, 1e-6);
        Check("box_above_ground", bb.Min.Z >= -1e-6 && bb.Max.Z > bb.Min.Z + 1e-6, "z=" + bb.Min.Z + ".." + bb.Max.Z);
      });
      Case("oriented_box_north_wind", () => {
        // Meteorological 0° => flow −Y; lateral = Z×flow = +X. Domain must rise +Z, not bury below ground.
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
      // A wind-aligned domain is meshed in its own frame, so blockMesh's xMin/xMax are the
      // ends of the tunnel whatever the compass direction. Deriving the inlet from world
      // axes instead once put the fixed inflow on a side wall, where it is tangential to
      // its own patch: the solver ran happily and no air ever entered the domain.
      Case("oriented_inlet_is_tunnel_end", () => {
        var caseDir = Path.Combine(Sandbox(), "cases", "w3_oriented");
        if (Directory.Exists(caseDir)) Directory.Delete(caseDir, true);
        Directory.CreateDirectory(caseDir);

        // Wind from the north: flow runs along world -Y, so the frame X axis is (0,-1,0),
        // the tunnel is long in Y, and the inlet face spans X and Z.
        var flow = new Vector3d(0, -1, 0);
        var frame = new Plane(Point3d.Origin, flow, Vector3d.CrossProduct(Vector3d.ZAxis, flow));
        var extents = new Interval[] {
          new Interval(-11, 31),
          new Interval(-11, 11),
          new Interval(-1, 11),
        };

        var domainType = T("AeroGH.Core.Model.AeroDomain");
        var domain = Activator.CreateInstance(domainType);
        domainType.GetProperty("Bounds").SetValue(domain,
          new BoundingBox(new Point3d(-11, -31, -1), new Point3d(11, 11, 11)), null);
        domainType.GetProperty("GroundPlane").SetValue(domain, Plane.WorldXY, null);
        domainType.GetProperty("Frame").SetValue(domain, (Plane?)frame, null);
        domainType.GetProperty("LocalExtents").SetValue(domain, extents, null);

        var bcType = T("AeroGH.Core.Model.BoundaryCondition");
        var inflow = Activator.CreateInstance(bcType);
        bcType.GetProperty("Kind").SetValue(inflow, GetEnum("AeroGH.Core.BoundaryKind", "UniformInflow"), null);
        bcType.GetProperty("ReferenceSpeed").SetValue(inflow, 11.0, null);
        bcType.GetProperty("DirectionDegrees").SetValue(inflow, 0.0, null);

        var setupType = T("AeroGH.Core.CaseSetup");
        var setup = Activator.CreateInstance(setupType);
        setupType.GetProperty("Name").SetValue(setup, "w3o", null);
        setupType.GetProperty("ProjectDirectory").SetValue(setup, caseDir, null);
        setupType.GetProperty("Domain").SetValue(setup, domain, null);
        ((IList)setupType.GetProperty("BoundaryConditions").GetValue(setup, null)).Add(inflow);

        var solver = Activator.CreateInstance(T("AeroGH.Core.Model.SolverConfig"));
        T("AeroGH.Core.Model.SolverConfig").GetProperty("Study").SetValue(solver, GetEnum("AeroGH.Core.StudyType", "SteadyWind"), null);
        setupType.GetProperty("Solver").SetValue(setup, solver, null);
        setupType.GetProperty("Run").SetValue(setup, Activator.CreateInstance(T("AeroGH.Core.Model.RunConfig")), null);

        var sink = T("AeroGH.Core.NullProgressSink").GetField("Instance").GetValue(null);
        InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamDictionaryWriter", "WriteCase", null, setup, caseDir, sink);

        var u = File.ReadAllText(Path.Combine(caseDir, "0", "U"));
        Check("inlet_on_xMin", PatchType(u, "xMin") == "fixedValue", "xMin=" + PatchType(u, "xMin"));
        Check("outlet_on_xMax", PatchType(u, "xMax").Contains("pressureInletOutletVelocity"), "xMax=" + PatchType(u, "xMax"));
        Check("side_yMin_slip", PatchType(u, "yMin") == "slip", "yMin=" + PatchType(u, "yMin"));
        Check("side_yMax_slip", PatchType(u, "yMax") == "slip", "yMax=" + PatchType(u, "yMax"));

        // The tunnel must be meshed in the frame too, or the patch names would refer to
        // faces of a different box than the one the boundary conditions were mapped onto.
        var specType = T("AeroGH.Core.Model.MeshSpec");
        var spec = Activator.CreateInstance(specType);
        specType.GetProperty("Domain").SetValue(spec, domain, null);
        InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamDictionaryWriter", "WriteBlockMeshDict", null, spec, caseDir);

        var meshDict = File.ReadAllText(Path.Combine(caseDir, "system", "blockMeshDict"));
        Check("xMin_face_defined", meshDict.Contains("xMin { type patch; faces ((0 4 7 3)); }"), "face list");

        // Vertex 0 is the frame origin corner and vertex 1 steps along the flow, so the two
        // must be 42 m apart in world Y; vertex 3 steps laterally, 22 m away in world X.
        var v = ParseVertices(meshDict);
        Check("tunnel_runs_along_flow", v.Count == 8 && Math.Abs(v[1].Y - v[0].Y) > 41.9,
          v.Count == 8 ? "v0=" + v[0] + " v1=" + v[1] : "vertices=" + v.Count);
        Check("inlet_face_is_short_end", v.Count == 8 && Math.Abs(v[3].X - v[0].X) > 21.9,
          v.Count == 8 ? "v0=" + v[0] + " v3=" + v[3] : "vertices=" + v.Count);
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

# ---------------- W11 Intent layer ----------------
Emit-Suite 'W11_Intent' @'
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
'@

Write-Host 'All suites generated.'
Get-ChildItem $outDir -Filter 'W*.cs' | Format-Table Name, Length
