# AeroGH Overnight Live Validation — TESTING LOG

**Branch:** `overnight/live-validation`  
**Started:** 2026-08-06  
**Sandbox:** `%LOCALAPPDATA%\AeroGH_TestBench\`

## Final summary

*(filled at end of campaign)*

| Metric | Value |
| --- | --- |
| Suites run | |
| Tests passed | |
| Tests failed | |
| Bugs found | |
| Bugs fixed + committed | |
| NEEDS-REVIEW / NEEDS-HUMAN | |
| Rhino crashes | |
| Plan B used | |

---

## Phase log

### Phase 0 — Setup
- Read `ScriptParasiteForDebugging\.cursorrules`
- `00_CustomRules\discoveries.md` created (did not exist)
- Sandbox dirs created under `%LOCALAPPDATA%\AeroGH_TestBench\`
- Repo-local git identity set: `AeroGH Overnight Agent` / `agent@localhost`
- Branch `overnight/live-validation` created from `main` @ `af4eb2c`
- `*.rhl` added to `.gitignore`
- `ScriptParasiteForDebugging/` committed

### Phase 1 — .NET SDK + compile gate
- Installed `Microsoft.DotNet.SDK.8` 8.0.423 via winget
- Compile gate: `dotnet build -f net7.0-windows AeroGH.csproj` → **GREEN**
- Bug fixed: `ScriptParasiteForDebugging\03_Examples\Example_BoundingBox.cs` was glob-compiled into the .gha; excluded via `Compile Remove` in `AeroGH.csproj` (commit on this branch)
- Output: `bin\Debug\net7.0-windows\AeroGH.gha`

### Phase 2 — Load plugin
*(pending)*

### Phase 3 — Test runner
*(pending)*

### Phase 4 — Fixtures
*(pending)*

### Phase 5 — Suites W1–W10
*(pending)*

### Phase 6 — Fixes
*(pending)*

### Phase 7 — Final verification
*(pending)*

### Phase 8 — WSL stretch
*(pending)*

---

## Suite results

*(appended per suite)*

---

## Bugs / findings

*(appended as found)*
