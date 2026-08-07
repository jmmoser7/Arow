# Discoveries â€” AeroGH Overnight Live Validation

Read this BEFORE starting work. Append new discoveries immediately.

## Discovery: Overnight campaign sandbox layout
**Date:** 2026-08-06
**Problem:** Need a confined write root so autonomous agents cannot destroy Rhino/user files.
**Root Cause:** CFD and test harnesses write freely by default.
**Solution:** All agent disk I/O goes under `%LOCALAPPDATA%\AeroGH_TestBench\` with `cases\`, `fixtures\`, `results\`, `logs\`, `backups\`. Assert absolute path prefix before any write/delete.
**Rule:** Never `Remove-Item -Recurse` outside the sandbox root.

## Discovery: GH document backup via GH_Archive
**Date:** 2026-08-06
**Problem:** doc.Write(string) and GH_DocumentIO.Write do not exist / wrong signature.
**Root Cause:** GH_Document.Write expects GH_IWriter; GH_DocumentIO has no Write(string).
**Solution:** Use GH_Archive: CreateTopLevelNode returns GH_IWriter; doc.Write(root); archive.WriteToFile(path, true, false).
**Rule:** Prefer GH_Archive for autonomous GH document backups. Always write under sandbox.

## Discovery: Reliable Rhino+GH restart for Remote Control
**Date:** 2026-08-06
**Problem:** /runscript and RunPythonScript failed to reopen TestCaseOne.gh with Remote Control after Rhino kill.
**Root Cause:** Command-line Grasshopper open scripts are brittle; .gh file association works.
**Solution:** Stop-Process Rhino, then Start-Process the .gh path so Windows launches Rhino8.Grasshopper.Document association. Poll GET /status up to 3 minutes.
**Rule:** Prefer shell-executing the .gh file over /runscript for unsupervised restarts. Never reboot the machine.

## Discovery: Prefer Start-Process on .gh for Rhino restart
**Date:** 2026-08-06
**Problem:** /runscript and RunPythonScript failed to restore Remote Control after Rhino kill.
**Root Cause:** Grasshopper open scripts are brittle on Rhino 8.24.
**Solution:** Stop-Process Rhino; Start-Process the .gh path (Rhino8.Grasshopper.Document association); poll GET /status.
**Rule:** Never reboot the machine overnight. Save LiveBench.gh with runner to sandbox backups after setup.

## Discovery: Enums live in AeroGH.Core not Core.Model
**Date:** 2026-08-06
**Problem:** Reflection type lookups for StudyType/SolverEngine/CaseSetup failed.
**Root Cause:** Enums and CaseSetup are in namespace AeroGH.Core; CaseHandle.Directory (not CaseDirectory); Times (not AvailableTimes); BoundaryConditions is get-only.
**Solution:** Use correct type names/properties; never SetValue get-only list props — mutate the existing list.
**Rule:** Probe types via AppDomain before writing suites.

## Discovery: Results must not call IsAvailable
**Date:** 2026-08-06
**Problem:** TryResolveProvider blocked field reads when OpenFOAM absent / WSL missing.
**Root Cause:** IsAvailable probes WSL on UI thread.
**Solution:** Resolve provider from registry only for ReadField paths.
**Rule:** Never call IsAvailable/TryDetect/Mesh/Solve from LiveBench suites or results helpers.
