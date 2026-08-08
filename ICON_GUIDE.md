# AeroGH Grasshopper Icon Guide

Visual briefs for all ribbon components, organized as **five 3×3 sheets** (9 icons each).  
Open the interactive canvas `aerogh-icon-guide` beside chat for motif sketches.

## Spec

| Item | Value |
| --- | --- |
| Size | 24×24 px source (Grasshopper standard) |
| Format | PNG with transparency (or embed as resource) |
| Style | Flat, single-weight line or solid silhouette; one accent family |
| Background | Transparent |
| Text in glyph | Avoid — unreadable at ribbon scale |
| Priority | **Live** components first; stubs can ship with lighter / shared chrome |

**Family rule:** One AeroGH look across all icons. Differentiate panels with a small corner cue or motif class (volume / patch / grid / play / heat / data / flow / rose / tools), not a rainbow of unrelated styles.

---

## Sheet 1 — Domain & Boundaries

`01 | Geometry` + start of `02 | Boundary`

| # | Component | Nick | Status | Icon motif |
| --- | --- | --- | --- | --- |
| 1 | Wind Domain (Box) | WindBox | live | Axis-aligned box around a building block; one bold tunnel arrow |
| 2 | Wind Domain (Cylindrical) | WindCyl | live | Vertical cylinder + rotation arc (turntable) |
| 3 | Domain Inspector | DomInspect | live | Domain outline + magnifier / check |
| 4 | Terrain Domain | Terrain | stub | Undulating ground + dashed domain lid |
| 5 | Boundary Tag | BTag | live | Face patch with label/tag fold |
| 6 | Uniform Inflow | UniIn | live | Parallel equal-length arrows into a plane |
| 7 | ABL Inflow | ABL | live | Vertical profile: short arrows near ground, longer aloft |
| 8 | Thermal Boundary | Thermal | live | Surface + heat-wave / thermometer mark |
| 9 | Opening / Vent | Opening | live | Wall with aperture + through-flow arrows |

---

## Sheet 2 — Mesh & Solve Setup

`02 | Boundary` close + `03 | Meshing` + `04 | Solver` setup

| # | Component | Nick | Status | Icon motif |
| --- | --- | --- | --- | --- |
| 1 | Porous Zone | Porous | live | Hatched volume / lattice fill in a box |
| 2 | Refinement Region | RefRegion | live | Coarse outer grid, fine nested box |
| 3 | Auto Mesh | AutoMesh | live | Hex/poly cells wrapping a building |
| 4 | Mesh Grading | MeshGrade | stub | Layers thickening away from a wall |
| 5 | Mesh Quality Check | MeshQC | live | Mesh fragment + pass checkmark |
| 6 | Solver Settings | SolverSet | live | Gear/dial + small turbulence swirl |
| 7 | Run Settings | RunSet | live | Play triangle + residual steps / stopwatch |
| 8 | Wind Simulation | Wind | live | Building + bold wind arrows (primary solve icon) |
| 9 | Multi-Direction Run | MultiDir | stub | Compass rose with several direction arrows |

---

## Sheet 3 — Advanced Solve & Results

`04 | Solver` close + `05 | Buoyancy` + `06 | Results` start

| # | Component | Nick | Status | Icon motif |
| --- | --- | --- | --- | --- |
| 1 | Transient Simulation | Transient | stub | Clock / timeline + flowing arrow |
| 2 | Cloud / Cluster Runner | CloudRun | stub | Cloud + upload arrow |
| 3 | Stack / Plume Setup | StackPlume | stub | Vertical stack + rising plume curves |
| 4 | Buoyancy Simulation | Buoyancy | stub | Convection loop (up / down) |
| 5 | Thermal Coupling | ThermCouple | stub | Linked nodes: wind + heat |
| 6 | Ventilation Metrics | VentMetrics | stub | Room box + ACH / exchange arrows |
| 7 | Load Results | LoadRes | live | Folder into field swatch |
| 8 | Probe Points | Probe | live | Crosshair / pin into a field |
| 9 | Section Plane Field | SecField | live | Cutting plane with color band |

---

## Sheet 4 — Results & Visualization

`06 | Results` close + `07 | Visualization` (+ EPW lead-in)

| # | Component | Nick | Status | Icon motif |
| --- | --- | --- | --- | --- |
| 1 | Surface Field | SurfField | live | Facade with false-color wash |
| 2 | Convergence Inspector | ConvInspect | live | Descending residual curve to threshold |
| 3 | Wind Factors | WindFac | stub | Amplification (U/Uref) mark |
| 4 | Streamlines | Stream | live | Three curves around a bluff body |
| 5 | Vector Glyphs | Glyphs | live | Grid of short arrows, varying length |
| 6 | Result Legend | Legend | live | Vertical color bar + min/max ticks |
| 7 | Isosurface | Iso | stub | Closed shell / blob in a volume |
| 8 | Pathline / Particle Trace | Pathline | stub | Dotted particle trail with time ticks |
| 9 | EPW Wind Statistics | EPWWind | live | Document corner + tiny wind rose |

---

## Sheet 5 — Climate & Utilities

`08 | Wind & Climate` close + `09 | Utilities`

| # | Component | Nick | Status | Icon motif |
| --- | --- | --- | --- | --- |
| 1 | Wind Rose Cluster | RoseCluster | stub | Wind rose with bold sector wedges |
| 2 | Pedestrian Wind Comfort | PedComfort | stub | Person at street level + comfort bands |
| 3 | UTCI / Outdoor Comfort | UTCI | stub | Sun + wind over a comfort dial |
| 4 | Case Manager | Cases | live | Folder stack / case directory |
| 5 | Diagnostics | Diag | live | Log lines + warning mark |
| 6 | Template Loader | Template | live | Blueprint of linked GH nodes |
| 7 | Export to ParaView | ParaView | stub | Export arrow out of a case box |
| 8 | Install Engines | Install | live | Download/box + gear (setup, not solve) |
| 9 | *(reserved)* | — | — | Future component slot |

---

## Panel motif classes

| Panel | Motif class |
| --- | --- |
| 01 Geometry | Domain / volume outlines |
| 02 Boundary | Patches, arrows into faces |
| 03 Meshing | Grid / cell density |
| 04 Solver | Play / process marks |
| 05 Buoyancy | Rising heat / loops |
| 06 Results | Data out of cases |
| 07 Visualization | Flow lines & color bars |
| 08 Climate | Rose / comfort / weather |
| 09 Utilities | Files, tools, install |

## Suggested delivery order

1. Sheet 1 live icons (WindBox, WindCyl, DomInspect, Boundary set)
2. Sheet 2 live (RefRegion, AutoMesh, MeshQC, SolverSet, RunSet, Wind)
3. Sheet 4 live viz (Stream, Glyphs, Legend) + Sheet 3 live results (LoadRes, Probe, SecField, SurfField, ConvInspect)
4. Sheet 5 live utilities (Cases, Diag, Template, Install) + EPWWind
5. Stub sheets with a consistent “scaffold” treatment until implemented
