// Grasshopper Script Instance
#region Usings
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
  private void RunScript(bool Run, string Suite, ref object Report)
  {
    var sw = Stopwatch.StartNew();
    var results = new List<string>();
    int pass = 0;
    int fail = 0;

    void Check(string name, bool condition, string detail)
    {
      if (condition)
      {
        pass++;
        results.Add("PASS|" + name + "|" + detail);
      }
      else
      {
        fail++;
        results.Add("FAIL|" + name + "|" + detail);
      }
    }

    try
    {
      if (Component.Name == "C# Script" || Component.Name == "C# Script")
      {
        Component.Name = "AeroGH Test Runner";
        Component.NickName = "AGHTest";
        Component.Description = "Overnight live-validation runner for AeroGH backend logic.";
      }

      string suiteName = string.IsNullOrWhiteSpace(Suite) ? "W0_SelfTest" : Suite.Trim();
      string sandbox = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AeroGH_TestBench");
      string resultsDir = Path.Combine(sandbox, "results");
      Directory.CreateDirectory(resultsDir);

      if (!Run)
      {
        Report = "Idle|" + suiteName;
        return;
      }

      // --- W0 cases ---
      try { Check("arith_2p2", 2 + 2 == 4, "2+2==4"); }
      catch (Exception ex) { fail++; results.Add("FAIL|arith_2p2|" + ex.Message); }

      try
      {
        Assembly aero = null;
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
          if (sw.ElapsedMilliseconds > 5000) break;
          if (a.GetName().Name == "AeroGH") { aero = a; break; }
        }
        Check("aerogh_loaded", aero != null, aero == null ? "missing" : aero.Location);
      }
      catch (Exception ex) { fail++; results.Add("FAIL|aerogh_loaded|" + ex.Message); }

      try
      {
        Type reg = null;
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
          if (a.GetName().Name != "AeroGH") continue;
          reg = a.GetType("AeroGH.Core.SolverRegistry");
          break;
        }
        Check("solver_registry_type", reg != null, reg == null ? "null" : reg.FullName);
      }
      catch (Exception ex) { fail++; results.Add("FAIL|solver_registry_type|" + ex.Message); }

      // Write JSON results
      string outPath = Path.Combine(resultsDir, suiteName + ".json");
      if (!outPath.StartsWith(sandbox, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("refused write outside sandbox");

      var sb = new StringBuilder();
      sb.Append("{\"suite\":\"");
      sb.Append(suiteName);
      sb.Append("\",\"pass\":");
      sb.Append(pass);
      sb.Append(",\"fail\":");
      sb.Append(fail);
      sb.Append(",\"elapsedMs\":");
      sb.Append(sw.ElapsedMilliseconds);
      sb.Append(",\"results\":[");
      for (int i = 0; i < results.Count; i++)
      {
        if (i > 0) sb.Append(",");
        string r = results[i].Replace("\\", "\\\\").Replace("\"", "\\\"");
        sb.Append("\"");
        sb.Append(r);
        sb.Append("\"");
      }
      sb.Append("]}");
      File.WriteAllText(outPath, sb.ToString());

      Report = suiteName + "|pass=" + pass + "|fail=" + fail + "|ms=" + sw.ElapsedMilliseconds;
    }
    catch (Exception ex)
    {
      Report = "FATAL|" + ex.GetType().Name + "|" + ex.Message;
      try
      {
        Component.AddRuntimeMessage(GH_RuntimeMessageLevel.Error, ex.Message);
      }
      catch { }
    }
  }
  // J M
}
