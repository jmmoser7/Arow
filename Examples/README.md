# AeroGH examples

| File | What it is |
|------|------------|
| **`01_WindStudy_MVP.ghx`** | MVP wind-study skeleton (open this) |
| `SimpleExample.ghx` | Blank starter (single Box) |
| `BuildMvpExample.py` | Optional Python regenerator |

## Open the MVP example

1. Rhino 8 + Grasshopper with **AeroGH** loaded  
2. File → Open → `Examples\01_WindStudy_MVP.ghx`

### Pipeline on the canvas

```
Building (20×30×40 m box)
    ├─→ Wind Domain (Box) ─→ Domain Inspector
    │                      └─→ Auto Mesh ─┐
    └─────────────────────────────────────┘
Uref slider ─→ ABL Inflow ──────────────→ Wind Simulation ─→ Convergence Inspector
Solver Settings (optional; reveal Solver input on Wind Simulation to connect)
```

### What works without OpenFOAM

- Building → Wind Domain → **Domain Inspector** (clearances / blockage / remark balloon)

### What needs OpenFOAM

- Auto Mesh → Wind Simulation → Convergence Inspector

## Regenerate the definition

In Rhino (Grasshopper open, AeroGH loaded):

```
GhHotReloadBuildAeroExample
```

That rewrites `01_WindStudy_MVP.ghx` and opens it on the canvas.
