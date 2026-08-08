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
      string suiteName = string.IsNullOrWhiteSpace(Suite) ? "W3_Dictionary" : Suite.Trim();
      if (!Run) { Report = "Idle|" + suiteName; return; }
      if (Aero() == null) { Report = "FATAL|AeroGH not loaded"; return; }

      // === SUITE BODY ===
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
