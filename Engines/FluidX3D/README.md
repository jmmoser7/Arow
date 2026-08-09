# FluidX3D engine

FluidX3D is a GPU lattice-Boltzmann solver. AeroGH does not link it: the engine runs
as a child process, reads a case folder Grasshopper wrote, and streams velocity frames
back to disk while it solves. That is what lets **Transient Simulation** draw the flow
as it develops instead of waiting for a converged result.

The one thing you have to do by hand is compile FluidX3D with the AeroGH bridge in it.
FluidX3D has no plugin system — a "setup" is a C++ file compiled into the binary — so
the bridge is a `setup.cpp` that turns the executable into a generic AeroGH runner.

## Build it once

1. **Install a GPU driver with OpenCL.** Any recent NVIDIA, AMD, Intel, or Apple
   driver ships one. FluidX3D also runs on CPU through an OpenCL runtime, slowly.

2. **Get the source.**

```bash
git clone https://github.com/ProjectPhysX/FluidX3D
```

3. **Drop in the bridge.** AeroGH writes the exact source revision it speaks to into
   every case folder, and the **Install Engines** component will write it anywhere you
   ask. Copy that file over `FluidX3D/src/setup.cpp`:

```bash
cp <case>/aerogh/setup.cpp FluidX3D/src/setup.cpp
```

4. **Edit `FluidX3D/src/defines.hpp`.** Three changes matter:

| Line | Change | Why |
| --- | --- | --- |
| `#define BENCHMARK` | comment out | While it is on, FluidX3D ignores `main_setup()` entirely and undefines the extensions below. |
| `//#define EQUILIBRIUM_BOUNDARIES` | uncomment | The bridge marks the domain faces `TYPE_E` to hold the free stream — an open wind tunnel rather than a sealed box. |
| `//#define SUBGRID` | uncomment | Smagorinsky–Lilly LES. Building-scale flow is far above the Reynolds number a plain LBM stays stable at. |

   Leave `D3Q19` and `FP16S` as they are; the VRAM estimate AeroGH reports assumes
   them. Leave `INTERACTIVE_GRAPHICS` off — AeroGH needs the console build, and the
   viewport is where the picture belongs anyway.

5. **Compile.**

```bash
cd FluidX3D && ./make.sh          # Linux / macOS
```

   On Windows, open `FluidX3D.sln` in Visual Studio and build Release x64.

## Point AeroGH at it

AeroGH looks for `FluidX3D` / `FluidX3D.exe` in, in order: `AEROGH_FLUIDX3D_EXE`,
`AEROGH_FLUIDX3D_HOME`, `%LOCALAPPDATA%\AeroGH\engines\FluidX3D`, `~/FluidX3D`,
`C:\FluidX3D`, `/opt/FluidX3D`, and everything on `PATH`. The simplest setup is:

```bash
setx AEROGH_FLUIDX3D_EXE "C:\FluidX3D\bin\FluidX3D.exe"    # Windows
export AEROGH_FLUIDX3D_EXE=/opt/FluidX3D/bin/FluidX3D      # Linux / macOS
```

Detection is not just a file check. AeroGH starts each candidate with `AEROGH_PROBE`
set; the bridge prints `AEROGH-BRIDGE v<n>` and exits before it touches the GPU. A
stock FluidX3D build prints nothing of the sort, so AeroGH reports that the binary is
missing the bridge instead of quietly launching somebody's benchmark demo. The same
banner carries the protocol version, which is how a stale `setup.cpp` gets caught after
an AeroGH update.

Run **Install Engines** with `Engine` set to `FluidX3D` to see what AeroGH currently
finds, and set `Install` to true for these instructions in the panel.

## What a case folder looks like

```
case/
  case.cfg        flat key = value run configuration, read by the bridge
  lattice.cfg     the grid AeroGH planned (written by Auto Mesh)
  geometry.stl    the scene in model units, binary STL
  live/           frames streamed while solving; AeroGH consumes and deletes them
  export/         final.afx and summary.txt, written when the run ends
  stop.txt        create it to ask a running solve to stop cleanly
  aerogh/setup.cpp  the bridge source this build of AeroGH expects
```

The case folder is handed over in the `AEROGH_CASE` environment variable rather than on
the command line, because FluidX3D's `main()` does not forward `argv` to the setup. You
can replay any case outside Grasshopper:

```bash
AEROGH_CASE="/path/to/case" /opt/FluidX3D/bin/FluidX3D
```

## Frames (AFX1)

Frames are a raw dump of the solver grid, optionally strided down, written to a `.tmp`
name and renamed into place so the reader never opens a half-written file. Little-endian
throughout; `FluidX3dFrameCodec.cs` is the other half of this table.

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 4 | magic `AFX1` |
| 4 | 4 | uint32 header length (64) |
| 8 | 4 | uint32 step |
| 12 | 4 | float simulated time, seconds |
| 16 | 12 | float origin x,y,z of sample (0,0,0), model units |
| 28 | 4 | float spacing between samples, model units |
| 32 | 12 | uint32 nx, ny, nz |
| 44 | 4 | uint32 flags: bit 0 solid mask, bit 1 pressure |
| 48 | 4 | float peak speed, m/s |
| 52 | 4 | float mean fluid speed, m/s |
| 56 | 8 | reserved |
| 64 | — | float velocity[3·nx·ny·nz], interleaved xyz, x fastest |
| — | — | float pressure[nx·ny·nz] (only when bit 1) |
| — | — | uchar solid[nx·ny·nz] (only when bit 0) |

The solid mask is sampled once and repeated in every frame: geometry does not move, and
it costs one byte per sample to let the viewport cut buildings out of the section
instead of colouring their interiors dark blue.

## Status lines

The bridge prints machine-readable lines that `FluidX3dStatus.cs` parses:

```
AEROGH-BRIDGE v1
AEROGH READY nx=… ny=… nz=… cells=… dx=… dt=… tau=… export=…x…x…
AEROGH STEP step=… time=… mlups=… umax=… frames=…
AEROGH DONE steps=… time=… stopped=…
AEROGH ERROR message=…
```

`umax` is the health signal worth watching. An explicit scheme diverges by blowing up,
not by stalling, so AeroGH records peak speed as the "residual" series: it should climb
and settle. If it runs away, the lattice is too coarse for the Reynolds number, or the
inflow is too fast for the free-stream lattice velocity.

## Units

Grasshopper works in SI, FluidX3D in lattice units. The bridge fixes the conversion with
one call:

```cpp
units.set_m_kg_s(1.0f, lbm_u, 1.0f, si_dx, si_u, si_rho);
```

One cell is `cell_size` metres and the free stream is `lattice_velocity` (0.075) lattice
units, which pins the time step at `0.075·dx/u` seconds. That number is the usual
wind-tunnel compromise: well below the lattice speed of sound `1/√3`, so compressibility
error stays small, but large enough that a second of simulated time does not cost tens of
thousands of steps.

Geometry is voxelised straight from the STL with an explicit scale and offset, so a
building at (120, 40, 0) in Rhino lands on the lattice cell that covers (120, 40, 0) —
no auto-fit, no silent recentring.

Two things to know about voxelisation. The bridge nudges the scene by a few centimetres,
a different fraction of a cell on each axis: FluidX3D counts triangle crossings along a
ray from each cell centre and double-counts a hit that lands exactly on the edge shared
by two triangles, which is precisely what happens to a square axis-aligned building whose
top quad is split along a diagonal that runs through a line of cell centres — the result
is a slot cut through the building. The nudge makes that impossible and is far below one
voxel. Separately, FluidX3D's own crossing test drops the last cell along each ray, so
solids come out about one cell short on one face. Neither is worth designing around; both
are inside the error you already accept by voxelising at all.

## Troubleshooting

**"does not carry the AeroGH bridge setup"** — the probe found the executable but no
banner. `BENCHMARK` is still defined in `defines.hpp`, or `setup.cpp` was not replaced.

**"carries bridge vN but AeroGH expects vM"** — AeroGH was updated. Re-copy
`<case>/aerogh/setup.cpp` and rebuild.

**Out of VRAM** — the lattice plan reports its estimate before the run. Lower the quality
preset or raise the target cell size on Auto Mesh; cell count scales as the cube of
resolution, so a 20% coarser cell nearly halves the footprint.

**The viewport stutters** — lower `Preview Cells` or `Frame Rate` on Transient
Simulation. Frames cost a device-to-host copy of the velocity field, and the engine
adapts its batch size to hit the interval you asked for, so asking for less makes the
solver itself faster too.
