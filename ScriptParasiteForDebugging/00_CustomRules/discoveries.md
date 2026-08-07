# Discoveries — AeroGH Overnight Live Validation

Read this BEFORE starting work. Append new discoveries immediately.

## Discovery: Overnight campaign sandbox layout
**Date:** 2026-08-06
**Problem:** Need a confined write root so autonomous agents cannot destroy Rhino/user files.
**Root Cause:** CFD and test harnesses write freely by default.
**Solution:** All agent disk I/O goes under `%LOCALAPPDATA%\AeroGH_TestBench\` with `cases\`, `fixtures\`, `results\`, `logs\`, `backups\`. Assert absolute path prefix before any write/delete.
**Rule:** Never `Remove-Item -Recurse` outside the sandbox root.
