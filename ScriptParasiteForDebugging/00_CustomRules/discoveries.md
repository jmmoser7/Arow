# Discoveries — AeroGH Overnight Live Validation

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
