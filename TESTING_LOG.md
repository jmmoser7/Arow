# AeroGH Overnight Live Validation — TESTING LOG

**Branch:** `overnight/live-validation`  
**Started:** 2026-08-06  
**Sandbox:** `%LOCALAPPDATA%\AeroGH_TestBench\`

## Final summary

| Metric | Value |
| --- | --- |
| Suites run | 11 (W0 + W1–W10) |
| Tests passed | **76** |
| Tests failed | **0** (final verification) |
| Bugs found | 3 confirmed (+ 1 compile-gate harness issue) |
| Bugs fixed + committed | 4 commits (csproj exclude + 3 logic/doc fixes) |
| NEEDS-REVIEW / NEEDS-HUMAN | WSL install (needs elevated prompt) |
| Rhino crashes / forced restarts | 2 controlled restarts (install + Phase 7 verify) |
| Plan B used | No — real AeroGH.gha loaded |

### Final suite tally (Phase 7, fixed assembly)

| Suite | Result |
| --- | --- |
| W0_SelfTest | pass=3 fail=0 |
| W1_Domain | pass=12 fail=0 |
| W2_Boundary | pass=9 fail=0 |
| W3_Dictionary | pass=8 fail=0 |
| W4_SolverConfig | pass=9 fail=0 |
| W5_Residuals | pass=7 fail=0 |
| W6_FieldRead | pass=2 fail=0 |
| W7_VizMath | pass=10 fail=0 |
| W8_Climate | pass=4 fail=0 |
| W9_MockPipeline | pass=5 fail=0 |
| W10_PathTranslate | pass=7 fail=0 |

Rhino left alive; Remote Control responding; canvas = Remote Control + AeroGH Test Runner.

---

## Phase log

### Phase 0 — Setup
- Read `ScriptParasiteForDebugging\.cursorrules`
- `00_CustomRules\discoveries.md` created
- Sandbox dirs under `%LOCALAPPDATA%\AeroGH_TestBench\`
- Repo-local git identity: `AeroGH Overnight Agent` / `agent@localhost`
- Branch `overnight/live-validation`
- `*.rhl` gitignored; ScriptParasite folder committed

### Phase 1 — .NET SDK + compile gate
- Installed `Microsoft.DotNet.SDK.8` 8.0.423 via winget
- Compile gate: `dotnet build -f net7.0-windows` → GREEN
- Fixed csproj glob picking up ScriptParasite example

### Phase 2 — Load plugin
- Document backed up via GH_Archive
- AeroGH.gha → `%APPDATA%\Grasshopper\Libraries\`
- Restart: prefer `Start-Process` on the `.gh` file (file association)
- AeroGH loaded (53 proxies)

### Phase 3 — Test runner
- RhinoCode `CSharpComponent` with `RunScript(bool Run, string Suite, ref object Report)`
- `Tests/LiveBench/Set-Suite.ps1` + W0 self-test green

### Phase 4 — Fixtures
- Synthetic OF case, logs, tiny.epw
- Suites generated via `Build-Suites.ps1`

### Phase 5 — Suites W1–W10
- All suites executed; initial failures were test harness namespace/property mistakes, then fixed and re-run green

### Phase 6 — Fixes (committed)
1. `ResultsHelpers.TryResolveProvider` — stop gating field reads on `IsAvailable` (UI hang + false refusal)
2. `GeometryHelpers.FlowDirection` — correct XML docs + Unitize fallback to −Y
3. `DomainInspectorComponent.ComputeClearances` — measure wind-aligned clearances (was tautological with PaddingFactors)

### Phase 7 — Final verification
- Restarted Rhino, reinstalled fixed `.gha`, recreated runner, re-ran all suites → **76/76 pass**
- Saved `LiveBench.gh` under sandbox backups

### Phase 8 — WSL stretch
- `wsl --install -d Ubuntu --no-launch` **failed: requires elevation**
- Did **not** reboot (per safety contract)
- Rhino still alive after attempt
- **Remaining for human:**
  1. Open elevated PowerShell
  2. `wsl --install -d Ubuntu`
  3. Reboot if Windows requires it
  4. Inside Ubuntu: install OpenFOAM (`sudo apt update && sudo apt install -y openfoam`)
  5. From PowerShell only (never from a GH component), run a tiny `blockMesh` + short `simpleFoam` under `%LOCALAPPDATA%\AeroGH_TestBench\cases\` with a 10-minute kill timeout

---

## Bugs / findings

### Bug: Results gated on IsAvailable
**Fix commit:** `791458f`  
Results components called `provider.IsAvailable`, probing WSL on the UI thread and refusing valid case folders when OpenFOAM is absent.

### Bug: FlowDirection documentation / fallback
**Fix commit:** `33a3638`  
Docs said `0 = +Y`; implementation yields flow toward −Y. Fallback after failed Unitize now matches.

### Bug: Domain Inspector clearances tautological
**Fix commit:** `0982310`  
Clearances echoed `PaddingFactors`, so validation never warned. Now measured in the wind-aligned frame.

### Finding: WSL install needs elevation
Logged as NEEDS-HUMAN (Phase 8).

---

## How to resume the harness

1. Ensure Rhino + Grasshopper open with Remote Control on canvas (or open `%LOCALAPPDATA%\AeroGH_TestBench\backups\LiveBench.gh`)
2. Runner guid is stored in `%LOCALAPPDATA%\AeroGH_TestBench\runner_guid.txt` (recreate via Section 14 if missing)
3. `.\Tests\LiveBench\Set-Suite.ps1 -SuiteName W1_Domain -RunnerGuid <guid>`
