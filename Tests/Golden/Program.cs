using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Rhino.Geometry;

namespace AeroGH.Tests.Golden
{
    /// <summary>
    /// Regression gate for the multi-engine refactor.
    ///
    /// "golden" writes the OpenFOAM case text for a set of representative setups into a
    /// directory tree that can be diffed between builds. "equiv" checks the neutral
    /// boundary resolver against the patch-assignment algorithm it was lifted out of,
    /// across a sweep of wind directions and domain orientations, so the lift can be shown
    /// faithful without needing the old binary to compare against.
    /// </summary>
    internal static class Program
    {
        private static Assembly _aero;
        private static string _probeDir;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string path);

        /// <summary>
        /// Even the plain geometry structs call into Rhino's native library, so the loader
        /// has to be able to find an installed Rhino before the first Unitize.
        /// </summary>
        private static bool LocateRhinoNatives()
        {
            var candidates = new[]
            {
                Environment.GetEnvironmentVariable("RHINO_SYSTEM_DIR"),
                @"C:\Program Files\Rhino 8\System",
                @"C:\Program Files\Rhino 7\System",
            };

            foreach (var dir in candidates)
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                if (!File.Exists(Path.Combine(dir, "rhcommon_c.dll"))) continue;

                SetDllDirectory(dir);
                Environment.SetEnvironmentVariable("PATH",
                    dir + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
                return true;
            }

            return false;
        }

        private static int Main(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: GoldenHarness <golden|equiv|unit|fx3d|probe> <path-to-AeroGH.gha> [output-dir]");
                return 2;
            }

            var mode = args[0].Trim().ToLowerInvariant();
            var ghaPath = Path.GetFullPath(args[1]);
            var outDir = args.Length > 2 ? Path.GetFullPath(args[2]) : null;

            if (!File.Exists(ghaPath))
            {
                Console.Error.WriteLine("not found: " + ghaPath);
                return 2;
            }

            if (!LocateRhinoNatives())
            {
                Console.Error.WriteLine(
                    "no Rhino installation found; set RHINO_SYSTEM_DIR to a folder containing rhcommon_c.dll");
                return 2;
            }

            _probeDir = Path.GetDirectoryName(ghaPath);
            AppDomain.CurrentDomain.AssemblyResolve += ResolveDependency;
            _aero = Assembly.LoadFrom(ghaPath);

            try
            {
                switch (mode)
                {
                    case "probe": return ProbeNativeGeometry();
                    case "golden": return WriteGolden(outDir);
                    case "equiv": return CheckResolverEquivalence();
                    case "fx3d": return EmitFluidX3d(outDir);
                    case "unit": return RunUnitChecks();
                    default:
                        Console.Error.WriteLine("unknown mode: " + mode);
                        return 2;
                }
            }
            catch (Exception ex)
            {
                var root = ex is TargetInvocationException tie ? (tie.InnerException ?? ex) : ex;
                Console.Error.WriteLine("FATAL " + root.GetType().Name + ": " + root.Message);
                Console.Error.WriteLine(root.StackTrace);
                return 3;
            }
        }

        /// <summary>
        /// The .gha is built against Grasshopper and RhinoCommon. Only the engine and model
        /// types are touched here, but the loader still has to be able to find those
        /// assemblies if a signature mentions them.
        /// </summary>
        private static Assembly ResolveDependency(object sender, ResolveEventArgs e)
        {
            var simple = new AssemblyName(e.Name).Name;

            var candidates = new List<string>();
            if (_probeDir != null)
                candidates.Add(Path.Combine(_probeDir, simple + ".dll"));

            var nuget = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
            foreach (var pkg in new[] { "grasshopper", "rhinocommon" })
            {
                var root = Path.Combine(nuget, pkg);
                if (!Directory.Exists(root)) continue;
                foreach (var version in Directory.GetDirectories(root))
                    candidates.Add(Path.Combine(version, "lib", "net48", simple + ".dll"));
            }

            foreach (var candidate in candidates)
                if (File.Exists(candidate))
                    return Assembly.LoadFrom(candidate);

            return null;
        }

        /// <summary>
        /// Which geometry operations survive without a running Rhino. Anything that drops
        /// into rhcommon_c is unavailable here, so the code under test has to stay on the
        /// managed side of RhinoCommon if it is to be checkable headlessly.
        /// </summary>
        private static int ProbeNativeGeometry()
        {
            void Try(string label, Action action)
            {
                try
                {
                    action();
                    Console.WriteLine("  managed  " + label);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("  NATIVE   " + label + "  (" + ex.GetType().Name + ")");
                }
            }

            Console.WriteLine("geometry operation availability without Rhino:");
            Try("Vector3d.Length", () => { var _ = new Vector3d(3, 4, 0).Length; });
            Try("Vector3d operator /", () => { var _ = new Vector3d(3, 4, 0) / 5.0; });
            Try("Vector3d dot product", () => { var _ = new Vector3d(1, 0, 0) * new Vector3d(0, 1, 0); });
            Try("Vector3d.Unitize", () => { var v = new Vector3d(3, 4, 0); v.Unitize(); });
            Try("Vector3d.CrossProduct", () => Vector3d.CrossProduct(Vector3d.ZAxis, Vector3d.XAxis));
            Try("new Plane(origin, x, y)", () => new Plane(Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis));
            Try("Plane.PointAt", () => Plane.WorldXY.PointAt(1, 2, 3));
            Try("Interval.Length", () => { var _ = new Interval(0, 5).Length; });
            Try("BoundingBox.GetCorners", () => new BoundingBox(Point3d.Origin, new Point3d(1, 1, 1)).GetCorners());
            Try("BoundingBox.Center", () => { var _ = new BoundingBox(Point3d.Origin, new Point3d(1, 1, 1)).Center; });
            Try("Transform.ChangeBasis", () => Transform.ChangeBasis(Plane.WorldXY, Plane.WorldXY));
            return 0;
        }

        // ---- reflection helpers ------------------------------------------------

        private static Type T(string fullName)
        {
            var t = _aero.GetType(fullName, false);
            if (t == null) throw new InvalidOperationException("type missing: " + fullName);
            return t;
        }

        private static object New(string fullName) => Activator.CreateInstance(T(fullName));

        private static object Enum_(string typeName, string name) => Enum.Parse(T(typeName), name, true);

        private static void Set(object target, string property, object value)
            => target.GetType().GetProperty(property).SetValue(target, value, null);

        private static object Get(object target, string property)
            => target.GetType().GetProperty(property).GetValue(target, null);

        private static void AddTo(object target, string listProperty, object item)
            => ((IList)Get(target, listProperty)).Add(item);

        private static object InvokeStatic(string typeName, string method, params object[] args)
        {
            var t = T(typeName);
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var mi = t.GetMethods(flags).FirstOrDefault(
                m => m.Name == method && m.GetParameters().Length == (args?.Length ?? 0));
            if (mi == null) throw new MissingMethodException(typeName + "." + method);
            return mi.Invoke(null, args);
        }

        // ---- case construction -------------------------------------------------

        private static object MakeDomain(BoundingBox bounds, Plane? frame, Interval[] extents, BoundingBox geometryBounds)
        {
            var domain = New("AeroGH.Core.Model.AeroDomain");
            Set(domain, "Bounds", bounds);
            Set(domain, "GroundPlane", Plane.WorldXY);
            if (frame.HasValue)
            {
                Set(domain, "Frame", frame);
                Set(domain, "LocalExtents", extents);
            }
            if (geometryBounds.IsValid)
                Set(domain, "GeometryBounds", geometryBounds);
            return domain;
        }

        private static object MakeBc(string kind, Action<object> configure = null)
        {
            var bc = New("AeroGH.Core.Model.BoundaryCondition");
            Set(bc, "Kind", Enum_("AeroGH.Core.BoundaryKind", kind));
            configure?.Invoke(bc);
            return bc;
        }

        /// <summary>
        /// A rotated wind tunnel: frame X runs along the flow, Y laterally, Z up. Assembled
        /// by mutating a copy of WorldXY, because Plane's frame constructor is native and
        /// the point of this harness is to run without Rhino.
        /// </summary>
        private static Plane FrameFor(double directionDegrees)
        {
            var rad = directionDegrees * Math.PI / 180.0;
            var flow = new Vector3d(-Math.Sin(rad), -Math.Cos(rad), 0);
            var lateral = Vector3d.CrossProduct(Vector3d.ZAxis, flow);

            var plane = Plane.WorldXY;
            plane.Origin = Point3d.Origin;
            plane.XAxis = flow;
            plane.YAxis = lateral;
            plane.ZAxis = Vector3d.ZAxis;
            return plane;
        }

        private sealed class CaseDef
        {
            public string Name;
            public Func<object> Build;
        }

        private static List<CaseDef> Cases()
        {
            var geometryBounds = new BoundingBox(new Point3d(-10, -10, 0), new Point3d(10, 10, 20));

            return new List<CaseDef>
            {
                new CaseDef
                {
                    Name = "axis_uniform_steady",
                    Build = () =>
                    {
                        var setup = New("AeroGH.Core.CaseSetup");
                        Set(setup, "Name", "golden");
                        Set(setup, "Domain", MakeDomain(
                            new BoundingBox(new Point3d(0, 0, 0), new Point3d(100, 200, 50)),
                            null, null, geometryBounds));
                        AddTo(setup, "BoundaryConditions", MakeBc("UniformInflow", bc =>
                        {
                            Set(bc, "ReferenceSpeed", 11.0);
                            Set(bc, "DirectionDegrees", 0.0);
                        }));
                        var solver = New("AeroGH.Core.Model.SolverConfig");
                        Set(solver, "Study", Enum_("AeroGH.Core.StudyType", "SteadyWind"));
                        Set(setup, "Solver", solver);
                        Set(setup, "Run", New("AeroGH.Core.Model.RunConfig"));
                        return setup;
                    },
                },
                new CaseDef
                {
                    Name = "oriented_abl_kepsilon",
                    Build = () =>
                    {
                        var setup = New("AeroGH.Core.CaseSetup");
                        Set(setup, "Name", "golden");
                        Set(setup, "Domain", MakeDomain(
                            new BoundingBox(new Point3d(-60, -60, -1), new Point3d(60, 60, 40)),
                            FrameFor(30.0),
                            new[] { new Interval(-40, 90), new Interval(-35, 35), new Interval(-1, 40) },
                            geometryBounds));
                        // DirectionDegrees deliberately disagrees with the domain frame: the
                        // domain's upstream face (Frame.X at 30°) must win so rotating a Base
                        // Plane rotates the written flowDirection even when the ABL bearing
                        // is left at its default.
                        AddTo(setup, "BoundaryConditions", MakeBc("AblInflow", bc =>
                        {
                            Set(bc, "ReferenceSpeed", 8.0);
                            Set(bc, "ReferenceHeight", 10.0);
                            Set(bc, "RoughnessZ0", 0.3);
                            Set(bc, "DirectionDegrees", 0.0);
                        }));
                        AddTo(setup, "BoundaryConditions", MakeBc("Ground"));
                        AddTo(setup, "BoundaryConditions", MakeBc("Wall"));
                        var solver = New("AeroGH.Core.Model.SolverConfig");
                        Set(solver, "Study", Enum_("AeroGH.Core.StudyType", "SteadyWind"));
                        Set(solver, "Turbulence", Enum_("AeroGH.Core.TurbulenceModel", "KEpsilon"));
                        Set(solver, "SchemePreset", "accurate");
                        Set(setup, "Solver", solver);
                        Set(setup, "Run", New("AeroGH.Core.Model.RunConfig"));
                        return setup;
                    },
                },
                new CaseDef
                {
                    Name = "buoyancy_thermal",
                    Build = () =>
                    {
                        var setup = New("AeroGH.Core.CaseSetup");
                        Set(setup, "Name", "golden");
                        Set(setup, "Domain", MakeDomain(
                            new BoundingBox(new Point3d(0, 0, 0), new Point3d(80, 80, 40)),
                            null, null, geometryBounds));
                        AddTo(setup, "BoundaryConditions", MakeBc("AblInflow", bc =>
                        {
                            Set(bc, "ReferenceSpeed", 4.0);
                            Set(bc, "DirectionDegrees", 180.0);
                        }));
                        AddTo(setup, "BoundaryConditions", MakeBc("Ground", bc =>
                        {
                            Set(bc, "Temperature", 300.0);
                        }));
                        AddTo(setup, "BoundaryConditions", MakeBc("Thermal", bc =>
                        {
                            Set(bc, "Temperature", 310.0);
                        }));
                        var solver = New("AeroGH.Core.Model.SolverConfig");
                        Set(solver, "Study", Enum_("AeroGH.Core.StudyType", "Buoyancy"));
                        Set(setup, "Solver", solver);
                        Set(setup, "Run", New("AeroGH.Core.Model.RunConfig"));
                        return setup;
                    },
                },
                new CaseDef
                {
                    Name = "all_boundary_kinds",
                    Build = () =>
                    {
                        var setup = New("AeroGH.Core.CaseSetup");
                        Set(setup, "Name", "golden");
                        Set(setup, "Domain", MakeDomain(
                            new BoundingBox(new Point3d(0, 0, 0), new Point3d(120, 90, 45)),
                            null, null, geometryBounds));
                        AddTo(setup, "BoundaryConditions", MakeBc("AblInflow", bc =>
                        {
                            Set(bc, "ReferenceSpeed", 6.5);
                            Set(bc, "DirectionDegrees", 270.0);
                        }));
                        AddTo(setup, "BoundaryConditions", MakeBc("Outlet"));
                        AddTo(setup, "BoundaryConditions", MakeBc("Ground"));
                        AddTo(setup, "BoundaryConditions", MakeBc("Wall"));
                        AddTo(setup, "BoundaryConditions", MakeBc("Opening", bc =>
                        {
                            Set(bc, "OpeningType", "outlet");
                        }));
                        AddTo(setup, "BoundaryConditions", MakeBc("Porous", bc =>
                        {
                            Set(bc, "LeafAreaDensity", 1.2);
                            Set(bc, "PorousResistance", 0.8);
                        }));
                        AddTo(setup, "BoundaryConditions", MakeBc("Slip"));
                        AddTo(setup, "BoundaryConditions", MakeBc("Symmetry"));
                        var solver = New("AeroGH.Core.Model.SolverConfig");
                        Set(solver, "Study", Enum_("AeroGH.Core.StudyType", "SteadyWind"));
                        Set(setup, "Solver", solver);
                        Set(setup, "Run", New("AeroGH.Core.Model.RunConfig"));
                        return setup;
                    },
                },
            };
        }

        // ---- golden output -----------------------------------------------------

        private static int WriteGolden(string outDir)
        {
            if (string.IsNullOrWhiteSpace(outDir))
            {
                Console.Error.WriteLine("golden mode needs an output directory");
                return 2;
            }

            if (Directory.Exists(outDir))
                Directory.Delete(outDir, true);
            Directory.CreateDirectory(outDir);

            var sink = T("AeroGH.Core.NullProgressSink").GetField("Instance").GetValue(null);
            var written = 0;

            foreach (var def in Cases())
            {
                var caseDir = Path.Combine(outDir, def.Name);
                Directory.CreateDirectory(caseDir);

                var setup = def.Build();
                Set(setup, "ProjectDirectory", caseDir);

                InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamDictionaryWriter", "WriteCase", setup, caseDir, sink);

                // The mesh dictionaries are written separately during meshing, and they are
                // the other half of what the domain drives, so they belong in the snapshot.
                var spec = New("AeroGH.Core.Model.MeshSpec");
                Set(spec, "Domain", Get(setup, "Domain"));
                InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamDictionaryWriter", "WriteBlockMeshDict", spec, caseDir);
                InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamDictionaryWriter", "WriteSnappyHexMeshDict", spec, caseDir);
                InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamDictionaryWriter", "WriteSurfaceFeatureExtractDict", caseDir);

                written += Directory.GetFiles(caseDir, "*", SearchOption.AllDirectories).Length;
                Console.WriteLine("wrote " + def.Name);
            }

            Console.WriteLine("golden: " + Cases().Count + " cases, " + written + " files -> " + outDir);
            return 0;
        }

        // ---- FluidX3D code generation ------------------------------------------

        /// <summary>
        /// Generate a FluidX3D case and print the C++ it produced.
        ///
        /// The generated setup cannot be compiled from here - that needs the user's
        /// FluidX3D checkout and a Unix toolchain - so the next best gate is being able to
        /// read it. Every number in it comes from the planner and the scaling, and a wrong
        /// one is far easier to spot in the source than in a flow field.
        /// </summary>
        private static int EmitFluidX3d(string outDir)
        {
            outDir = outDir ?? Path.Combine(Path.GetTempPath(), "aerogh-fx3d-emit");
            if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
            Directory.CreateDirectory(outDir);

            var sink = T("AeroGH.Core.NullProgressSink").GetField("Instance").GetValue(null);
            var failures = 0;

            foreach (var def in Cases())
            {
                Console.WriteLine();
                Console.WriteLine("======== " + def.Name + " ========");

                var caseDir = Path.Combine(outDir, def.Name);
                Directory.CreateDirectory(caseDir);

                var setup = def.Build();
                var intent = Invoke(setup, "ToIntent");
                Set(intent, "Engine", Enum_("AeroGH.Core.SolverEngine", "FluidX3D"));

                var study = Get(intent, "Study");
                Set(study, "SteadyStrategy", Enum_("AeroGH.Core.SteadyStrategy", "TimeAveraged"));

                var boundaries = InvokeStatic(
                    "AeroGH.Core.BoundaryResolver", "Resolve", Get(intent, "Domain"), Get(intent, "Boundaries"));

                var planner = Construct("AeroGH.Engines.FluidX3D.FluidX3dPlanner");
                var plan = Invoke(planner, "Plan", intent);

                Console.WriteLine("plan: " + plan);
                foreach (var warning in (IEnumerable)Get(plan, "Warnings"))
                    Console.WriteLine("  warn: " + warning);

                var toolchain = Construct("AeroGH.Engines.FluidX3D.FluidX3dToolchain");
                var emitter = Construct("AeroGH.Engines.FluidX3D.FluidX3dSetupEmitter", toolchain);

                try
                {
                    var artifacts = Invoke(emitter, "Emit", intent, plan, boundaries, caseDir, sink);

                    foreach (var warning in (IEnumerable)Get(artifacts, "Warnings"))
                        Console.WriteLine("  warn: " + warning);

                    Console.WriteLine("fingerprint: " + Get(artifacts, "Fingerprint"));
                    Console.WriteLine();
                    Console.WriteLine(File.ReadAllText(Path.Combine(caseDir, "setup.cpp")));
                }
                catch (Exception ex)
                {
                    failures++;
                    var root = ex is TargetInvocationException tie ? (tie.InnerException ?? ex) : ex;
                    Console.Error.WriteLine("FAILED " + def.Name + ": " + root.Message);
                }
            }

            Console.WriteLine("fx3d: " + Cases().Count + " cases, " + failures + " failed -> " + outDir);
            return failures == 0 ? 0 : 1;
        }

        private static object Construct(string typeName, params object[] args)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var ctor = T(typeName).GetConstructors(flags)
                .FirstOrDefault(c => c.GetParameters().Length == (args?.Length ?? 0));
            if (ctor == null) throw new MissingMethodException(typeName + " constructor");
            return ctor.Invoke(args);
        }

        private static object Invoke(object target, string method, params object[] args)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var mi = target.GetType().GetMethods(flags)
                .FirstOrDefault(m => m.Name == method && m.GetParameters().Length == (args?.Length ?? 0));
            if (mi == null) throw new MissingMethodException(target.GetType().Name + "." + method);
            return mi.Invoke(target, args);
        }

        // ---- resolver equivalence ---------------------------------------------

        /// <summary>
        /// The patch assignment as it stood before the neutral resolver existed, kept here
        /// verbatim as the oracle. If the two ever disagree the lift changed behaviour.
        /// </summary>
        private static List<string> LegacyPatchMap(object domain, IList conditions)
        {
            object inflow = null, outflow = null, ground = null, wall = null;
            foreach (var bc in conditions)
            {
                var kind = Get(bc, "Kind").ToString();
                if (inflow == null && (kind == "AblInflow" || kind == "UniformInflow")) inflow = bc;
                if (outflow == null && (kind == "Outlet" || kind == "Opening")) outflow = bc;
                if (ground == null && kind == "Ground") ground = bc;
                if (wall == null && kind == "Wall") wall = bc;
            }

            // Mirror BoundaryResolver: a domain wind frame is authoritative for both the
            // travel vector and the face axes. Compass bearings apply only without a frame.
            var frameNullable = (Plane?)Get(domain, "Frame");
            var hasFrame = frameNullable.HasValue;
            Vector3d flow;
            if (hasFrame)
            {
                flow = frameNullable.Value.XAxis;
            }
            else
            {
                flow = inflow != null ? LegacyFlowDirection(inflow) : new Vector3d(0, -1, 0);
                flow.Z = 0;
            }
            var length = Math.Sqrt(flow.X * flow.X + flow.Y * flow.Y + flow.Z * flow.Z);
            flow = length < 1e-12 ? new Vector3d(0, -1, 0) : flow / length;

            var frame = hasFrame ? frameNullable.Value : Plane.WorldXY;
            var axisX = hasFrame ? frame.XAxis : Vector3d.XAxis;
            var axisY = hasFrame ? frame.YAxis : Vector3d.YAxis;

            var sides = new[]
            {
                new { Name = "xMin", Normal = -axisX },
                new { Name = "xMax", Normal = axisX },
                new { Name = "yMin", Normal = -axisY },
                new { Name = "yMax", Normal = axisY },
            };

            var inletName = sides.OrderBy(s => s.Normal * flow).First().Name;
            var outletName = sides.OrderByDescending(s => s.Normal * flow).First().Name;

            var list = new List<string>();
            foreach (var side in sides)
            {
                var isInlet = side.Name == inletName;
                var isOutlet = side.Name == outletName;
                list.Add(Describe(side.Name, isInlet, isOutlet, false, false, false, !isInlet && !isOutlet,
                                  isInlet ? inflow : (isOutlet ? outflow : null)));
            }

            list.Add(Describe("zMin", false, false, true, true, false, false, ground));
            list.Add(Describe("zMax", false, false, false, false, false, true, null));
            list.Add(Describe("geometry", false, false, true, false, false, false, wall));
            return list;
        }

        private static Vector3d LegacyFlowDirection(object bc)
        {
            var explicitDir = (Vector3d?)Get(bc, "Direction");
            if (explicitDir.HasValue && explicitDir.Value.Length > 1e-9)
                return explicitDir.Value;
            var rad = (double)Get(bc, "DirectionDegrees") * Math.PI / 180.0;
            return new Vector3d(-Math.Sin(rad), -Math.Cos(rad), 0);
        }

        private static string Describe(string name, bool inlet, bool outlet, bool wall, bool ground,
                                       bool symmetry, bool slip, object condition)
        {
            var conditionKind = condition == null ? "-" : Get(condition, "Kind").ToString();
            return string.Join("|", name,
                inlet ? "in" : "", outlet ? "out" : "", wall ? "wall" : "",
                ground ? "ground" : "", symmetry ? "sym" : "", slip ? "slip" : "", conditionKind);
        }

        private static List<string> CurrentPatchMap(object domain, IList conditions)
        {
            // BuildPatchMap takes IReadOnlyList<BoundaryCondition>; build the typed list.
            var bcType = T("AeroGH.Core.Model.BoundaryCondition");
            var typedList = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(bcType));
            foreach (var bc in conditions) typedList.Add(bc);

            var patches = (IEnumerable)InvokeStatic(
                "AeroGH.Engines.OpenFoam.OpenFoamDictionaryWriter", "BuildPatchMap", typedList, domain);

            var list = new List<string>();
            foreach (var patch in patches)
            {
                list.Add(Describe(
                    (string)Get(patch, "Name"),
                    (bool)Get(patch, "IsInlet"),
                    (bool)Get(patch, "IsOutlet"),
                    (bool)Get(patch, "IsWall"),
                    (bool)Get(patch, "IsGround"),
                    (bool)Get(patch, "IsSymmetry"),
                    (bool)Get(patch, "IsSlip"),
                    Get(patch, "Condition")));
            }
            return list;
        }

        private static int CheckResolverEquivalence()
        {
            var pass = 0;
            var fail = 0;
            var bcType = T("AeroGH.Core.Model.BoundaryCondition");

            // Every 15 degrees, both as an axis-aligned box and as a tunnel built in the
            // matching frame, with and without the optional ground and wall tags.
            foreach (var direction in Enumerable.Range(0, 24).Select(i => i * 15.0))
            foreach (var oriented in new[] { false, true })
            foreach (var tagged in new[] { false, true })
            {
                var domain = MakeDomain(
                    new BoundingBox(new Point3d(-50, -50, 0), new Point3d(50, 50, 30)),
                    oriented ? (Plane?)FrameFor(direction) : null,
                    oriented ? new[] { new Interval(-40, 80), new Interval(-35, 35), new Interval(0, 30) } : null,
                    BoundingBox.Unset);

                var conditions = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(bcType));
                conditions.Add(MakeBc("AblInflow", bc =>
                {
                    Set(bc, "ReferenceSpeed", 7.0);
                    Set(bc, "DirectionDegrees", direction);
                }));
                if (tagged)
                {
                    conditions.Add(MakeBc("Outlet"));
                    conditions.Add(MakeBc("Ground"));
                    conditions.Add(MakeBc("Wall"));
                    conditions.Add(MakeBc("Thermal"));
                }

                var expected = LegacyPatchMap(domain, conditions);
                var actual = CurrentPatchMap(domain, conditions);

                var label = $"dir={direction} oriented={oriented} tagged={tagged}";
                if (expected.SequenceEqual(actual))
                {
                    pass++;
                }
                else
                {
                    fail++;
                    Console.Error.WriteLine("MISMATCH " + label);
                    Console.Error.WriteLine("  legacy : " + string.Join("  ,  ", expected));
                    Console.Error.WriteLine("  current: " + string.Join("  ,  ", actual));
                }
            }

            Console.WriteLine($"resolver equivalence: {pass} pass, {fail} fail");
            return fail == 0 ? 0 : 1;
        }

        // ---- unit checks -------------------------------------------------------

        private static int _pass;
        private static int _fail;

        private static void Ok(string name, bool condition, string detail = null)
        {
            if (condition)
            {
                _pass++;
                return;
            }

            _fail++;
            Console.Error.WriteLine("FAIL " + name + (detail == null ? string.Empty : ": " + detail));
        }

        private static void Close(string name, double actual, double expected, double tolerance)
            => Ok(name, Math.Abs(actual - expected) <= tolerance,
                  $"actual={actual:R} expected={expected:R} tol={tolerance:R}");

        private static void Group(string name, Action body)
        {
            var before = _fail;
            try
            {
                body();
            }
            catch (Exception ex)
            {
                var root = ex is TargetInvocationException tie ? (tie.InnerException ?? ex) : ex;
                _fail++;
                Console.Error.WriteLine("FAIL " + name + ": " + root.GetType().Name + ": " + root.Message);
            }

            Console.WriteLine("  " + (_fail == before ? "ok   " : "FAIL ") + name);
        }

        /// <summary>
        /// The pure functions the intent layer rests on, checked against arithmetic that can
        /// be done by hand. None of these need an engine installed, which is the point: the
        /// scaling, the boundary placement and the VTK decode are where a silent error would
        /// be least visible in a finished flow field and most expensive to find.
        /// </summary>
        private static int RunUnitChecks()
        {
            Console.WriteLine("unit checks:");

            Group("scaling", CheckScaling);
            Group("boundary regions", CheckBoundaryRegions);
            Group("lattice placement", CheckLattice);
            Group("vtk reader", CheckVtkReader);
            Group("defines patcher", CheckDefines);
            Group("case metadata", CheckMetadata);
            Group("intent plumbing", CheckIntentPlumbing);
            Group("capability notes", CheckCapabilityNotes);

            Console.WriteLine($"unit: {_pass} pass, {_fail} fail");
            return _fail == 0 ? 0 : 1;
        }

        private static bool NoteContains(IEnumerable notes, string fragment, string severity = null)
        {
            foreach (var note in notes)
            {
                var message = (string)Get(note, "Message") ?? string.Empty;
                if (message.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (severity != null && Get(note, "Severity").ToString() != severity)
                    continue;
                return true;
            }
            return false;
        }

        private static bool AnyWarningNote(IEnumerable notes)
        {
            foreach (var note in notes)
            {
                if (Get(note, "Severity").ToString() == "Warning")
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Permanent engine traits must not produce Warning notes on every solve. A FluidX3D
        /// case with uniform inflow is fully representable for what that engine claims to do;
        /// ABL roughness that it cannot impose is the kind of case mismatch that may warn.
        /// </summary>
        private static void CheckCapabilityNotes()
        {
            var caps = Construct("AeroGH.Engines.FluidX3D.FluidX3dProvider");
            caps = Get(caps, "Capabilities");

            var uniform = MakeIntent(8.0, 1.5e-5);
            var uniformNotes = (IEnumerable)Invoke(caps, "Explain", uniform);

            Ok("uniform_no_wall_function_warning",
               !NoteContains(uniformNotes, "wall functions", "Warning"));
            Ok("uniform_no_warning_balloons", !AnyWarningNote(uniformNotes));
            Ok("uniform_preview_info",
               NoteContains(uniformNotes, "preview tier", "Info"));

            var abl = New("AeroGH.Core.Model.CaseIntent");
            Set(Get(abl, "Fluid"), "KinematicViscosity", 1.5e-5);
            AddTo(abl, "Boundaries", MakeBc("AblInflow", bc =>
            {
                Set(bc, "ReferenceSpeed", 8.0);
                Set(bc, "DirectionDegrees", 0.0);
                Set(bc, "RoughnessZ0", 0.03);
            }));

            var ablNotes = (IEnumerable)Invoke(caps, "Explain", abl);
            Ok("abl_warns_on_roughness", NoteContains(ablNotes, "roughness", "Warning"));
            Ok("abl_still_no_wall_function_warning",
               !NoteContains(ablNotes, "wall functions", "Warning"));
        }

        private static object MakeIntent(double referenceSpeed, double viscosity)
        {
            var intent = New("AeroGH.Core.Model.CaseIntent");
            Set(Get(intent, "Fluid"), "KinematicViscosity", viscosity);
            AddTo(intent, "Boundaries", MakeBc("UniformInflow", bc =>
            {
                Set(bc, "ReferenceSpeed", referenceSpeed);
                Set(bc, "DirectionDegrees", 0.0);
            }));
            return intent;
        }

        private static bool AnyWarning(object carrier, string fragment)
        {
            foreach (string warning in (IEnumerable)Get(carrier, "Warnings"))
                if (warning.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        private static void CheckScaling()
        {
            var intent = MakeIntent(10.0, 1.5e-5);

            var identity = Invoke(Construct("AeroGH.Core.Model.IdentityScaling"), "Resolve", intent, 2.0);
            Ok("identity_is_si", (bool)Get(identity, "IsIdentity"));
            Close("identity_dx", (double)Get(identity, "Dx"), 2.0, 0);
            Close("identity_no_dt", (double)Get(identity, "Dt"), 0.0, 0);
            Close("identity_passthrough", (double)Invoke(identity, "ToLatticeVelocity", 7.5), 7.5, 0);

            // dx = 1 m, u = 10 m/s, target lattice velocity 0.05:
            //   dt  = 0.05 / 10 * 1                = 5e-3 s
            //   nuL = 1.5e-5 * 5e-3 / 1            = 7.5e-8
            //   tau = 3 * 7.5e-8 + 0.5             = 0.500000225
            //   Ma  = 0.05 / (1/sqrt(3))           = 0.0866025...
            var policy = Construct("AeroGH.Core.Model.LatticeScaling");
            var lattice = Invoke(policy, "Resolve", intent, 1.0);

            Ok("lattice_not_identity", !(bool)Get(lattice, "IsIdentity"));
            Close("lattice_dt", (double)Get(lattice, "Dt"), 5e-3, 1e-15);
            Close("lattice_nu", (double)Get(lattice, "LatticeViscosity"), 7.5e-8, 1e-20);
            Close("lattice_tau", (double)Get(lattice, "Tau"), 0.500000225, 1e-12);
            Close("lattice_mach", (double)Get(lattice, "Mach"), 0.08660254037844387, 1e-15);

            Ok("lattice_tau_warned", AnyWarning(lattice, "stability limit"));
            Ok("lattice_cell_reynolds_warned", AnyWarning(lattice, "Cell Reynolds"));
            Ok("lattice_no_mach_warning", !AnyWarning(lattice, "Mach number"));

            Close("lattice_steps_for_10s", (long)Invoke(lattice, "StepsFor", 10.0), 2000, 0);
            Close("lattice_time_at_2000", (double)Invoke(lattice, "PhysicalTime", 2000L), 10.0, 1e-12);
            Close("lattice_to_physical", (double)Invoke(lattice, "ToPhysicalVelocity", 0.05), 10.0, 1e-12);
            Close("lattice_to_lattice", (double)Invoke(lattice, "ToLatticeVelocity", 10.0), 0.05, 1e-15);

            // Compressibility error shows up above Ma 0.17; 0.2 lattice units is 0.346.
            var fast = Construct("AeroGH.Core.Model.LatticeScaling");
            Set(fast, "TargetLatticeVelocity", 0.2);
            var fastScaling = Invoke(fast, "Resolve", intent, 1.0);
            Ok("mach_warning_above_threshold", AnyWarning(fastScaling, "Mach number"));

            // A viscous fluid on a fine grid runs into the opposite bound: nuL = 5, tau = 15.5.
            var syrup = Invoke(policy, "Resolve", MakeIntent(1.0, 1.0), 0.01);
            Close("syrup_tau", (double)Get(syrup, "Tau"), 15.5, 1e-9);
            Ok("syrup_over_damped_warned", AnyWarning(syrup, "over-damped"));
            Ok("syrup_no_cell_reynolds_warning", !AnyWarning(syrup, "Cell Reynolds"));

            // Without an inflow there is nothing to anchor lattice units to, and guessing
            // would produce a run whose physical time meant nothing.
            var unanchored = Invoke(policy, "Resolve", New("AeroGH.Core.Model.CaseIntent"), 1.0);
            Close("unanchored_no_dt", (double)Get(unanchored, "Dt"), 0.0, 0);
            Ok("unanchored_warned", AnyWarning(unanchored, "could not be anchored"));
        }

        private static object ResolveFor(double direction, bool oriented, params object[] extraConditions)
        {
            var bcType = T("AeroGH.Core.Model.BoundaryCondition");
            var conditions = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(bcType));
            conditions.Add(MakeBc("AblInflow", bc =>
            {
                Set(bc, "ReferenceSpeed", 7.0);
                Set(bc, "DirectionDegrees", direction);
            }));
            foreach (var extra in extraConditions) conditions.Add(extra);

            var domain = MakeDomain(
                new BoundingBox(new Point3d(-50, -50, 0), new Point3d(50, 50, 30)),
                oriented ? (Plane?)FrameFor(direction) : null,
                oriented ? new[] { new Interval(-40, 80), new Interval(-35, 35), new Interval(0, 30) } : null,
                BoundingBox.Unset);

            return InvokeStatic("AeroGH.Core.BoundaryResolver", "Resolve", domain, conditions);
        }

        private static string RegionOf(object layout, string face)
        {
            var resolved = Invoke(layout, "ForFace", Enum_("AeroGH.Core.DomainFace", face));
            return resolved == null ? "(none)" : Get(Get(resolved, "Region"), "Kind").ToString();
        }

        private static void CheckBoundaryRegions()
        {
            // Meteorological 0 degrees is wind *from* the north, travelling along -Y, so it
            // enters through the +Y wall of an axis-aligned box.
            var north = ResolveFor(0.0, false);
            Ok("north_inlet", Get(north, "InletFace").ToString() == "YMax", Get(north, "InletFace").ToString());
            Ok("north_outlet", Get(north, "OutletFace").ToString() == "YMin", Get(north, "OutletFace").ToString());
            Ok("north_inflow_region", RegionOf(north, "YMax") == "InflowFace", RegionOf(north, "YMax"));
            Ok("north_outflow_region", RegionOf(north, "YMin") == "OutflowFace", RegionOf(north, "YMin"));
            Ok("north_lateral_xmin", RegionOf(north, "XMin") == "LateralFace", RegionOf(north, "XMin"));
            Ok("north_lateral_xmax", RegionOf(north, "XMax") == "LateralFace", RegionOf(north, "XMax"));
            Ok("north_ground", RegionOf(north, "ZMin") == "Ground", RegionOf(north, "ZMin"));
            Ok("north_top", RegionOf(north, "ZMax") == "TopFace", RegionOf(north, "ZMax"));

            var east = ResolveFor(90.0, false);
            Ok("east_inlet", Get(east, "InletFace").ToString() == "XMax", Get(east, "InletFace").ToString());
            Ok("east_outlet", Get(east, "OutletFace").ToString() == "XMin", Get(east, "OutletFace").ToString());

            // In a wind-aligned frame the tunnel runs along frame X whatever the compass
            // bearing, so the inlet is the frame's low end every time. Reading the normals
            // off world axes instead puts the fixed inflow on a side wall, tangential to its
            // own patch, and no air enters the domain.
            foreach (var direction in new[] { 0.0, 30.0, 137.0, 250.0, 315.0 })
            {
                var layout = ResolveFor(direction, true);
                Ok($"oriented_{direction}_inlet", Get(layout, "InletFace").ToString() == "XMin",
                   Get(layout, "InletFace").ToString());
                Ok($"oriented_{direction}_outlet", Get(layout, "OutletFace").ToString() == "XMax",
                   Get(layout, "OutletFace").ToString());
            }

            // Domain frame at 90° (flow -X) must win over an ABL that still says north (0°).
            var conflicting = MakeDomain(
                new BoundingBox(new Point3d(-50, -50, 0), new Point3d(50, 50, 30)),
                FrameFor(90.0),
                new[] { new Interval(-40, 80), new Interval(-35, 35), new Interval(0, 30) },
                BoundingBox.Unset);
            var conflictBcs = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(T("AeroGH.Core.Model.BoundaryCondition")));
            conflictBcs.Add(MakeBc("AblInflow", bc =>
            {
                Set(bc, "ReferenceSpeed", 7.0);
                Set(bc, "DirectionDegrees", 0.0);
            }));
            var conflictLayout = InvokeStatic("AeroGH.Core.BoundaryResolver", "Resolve", conflicting, conflictBcs);
            var conflictFlow = (Vector3d)Get(conflictLayout, "FlowDirection");
            Close("domain_wins_flow_x", conflictFlow.X, -1.0, 1e-12);
            Close("domain_wins_flow_y", conflictFlow.Y, 0.0, 1e-12);
            Ok("domain_wins_inlet", Get(conflictLayout, "InletFace").ToString() == "XMin",
               Get(conflictLayout, "InletFace").ToString());

            // A cylindrical domain with only a Frame (no LocalExtents) still drives wind.
            var cyl = MakeDomain(
                new BoundingBox(new Point3d(-40, -40, 0), new Point3d(40, 40, 30)),
                FrameFor(180.0), null, BoundingBox.Unset);
            Ok("cyl_not_oriented_box", !(bool)Get(cyl, "IsOriented"));
            var cylLayout = InvokeStatic("AeroGH.Core.BoundaryResolver", "Resolve", cyl, conflictBcs);
            var cylFlow = (Vector3d)Get(cylLayout, "FlowDirection");
            Close("cyl_frame_flow_x", cylFlow.X, 0.0, 1e-12);
            Close("cyl_frame_flow_y", cylFlow.Y, 1.0, 1e-12);

            // A lateral wall nobody asked about still has to have a role, and it must be one
            // that does not inject or remove momentum.
            var lateral = Invoke(north, "ForFace", Enum_("AeroGH.Core.DomainFace", "XMin"));
            Ok("lateral_defaulted", Get(lateral, "Source") == null);
            Ok("lateral_role_slip", Get(lateral, "Role").ToString() == "Slip", Get(lateral, "Role").ToString());

            var geometry = Invoke(north, "ForKind", Enum_("AeroGH.Core.RegionKind", "GeometrySurface"));
            Ok("geometry_region_exists", geometry != null);
            Ok("geometry_role_wall", Get(geometry, "Role").ToString() == "Wall", Get(geometry, "Role").ToString());

            var flow = (Vector3d)Get(north, "FlowDirection");
            Close("flow_x", flow.X, 0.0, 1e-12);
            Close("flow_y", flow.Y, -1.0, 1e-12);

            // A porous zone is a volume, not a surface, and an engine that cannot do volumes
            // has to be able to tell the difference in order to say so.
            var tagged = ResolveFor(0.0, false,
                MakeBc("Porous", bc => Set(bc, "LeafAreaDensity", 1.2)),
                MakeBc("Thermal", bc => Set(bc, "Temperature", 305.0)));

            var kinds = new List<string>();
            foreach (var region in (IEnumerable)Get(tagged, "Regions"))
                kinds.Add(Get(Get(region, "Region"), "Kind").ToString());

            Ok("porous_is_volume", kinds.Contains("Volume"), string.Join(",", kinds));
            Ok("thermal_is_explicit", kinds.Contains("ExplicitSurfaces"), string.Join(",", kinds));

            // Every case gets the six faces plus the immersed geometry, whether or not the
            // user tagged them, so an engine never has to guess what an untagged face means.
            var bare = InvokeStatic("AeroGH.Core.BoundaryResolver", "Resolve",
                MakeDomain(new BoundingBox(Point3d.Origin, new Point3d(10, 10, 10)), null, null, BoundingBox.Unset),
                null);
            Ok("bare_region_count", ((IList)Get(bare, "Regions")).Count == 7,
               ((IList)Get(bare, "Regions")).Count.ToString());
            Ok("bare_inflow_defaults_uniform",
               Get(Invoke(bare, "ForKind", Enum_("AeroGH.Core.RegionKind", "InflowFace")), "Role").ToString()
                   == "UniformInflow");
        }

        private static object MakeLattice(object domain, Vector3d flow, double cellSize)
            => InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dLattice", "Create", domain, flow, cellSize);

        private static void LatticeCoordinates(object lattice, Point3d world, out double x, out double y, out double z)
        {
            var args = new object[] { world, 0.0, 0.0, 0.0 };
            Invoke(lattice, "WorldToLattice", args);
            x = (double)args[1];
            y = (double)args[2];
            z = (double)args[3];
        }

        private static void CheckLattice()
        {
            var box = MakeDomain(
                new BoundingBox(new Point3d(0, 0, 0), new Point3d(100, 200, 50)), null, null, BoundingBox.Unset);
            var aligned = MakeLattice(box, new Vector3d(0, -1, 0), 2.0);

            Ok("aligned_nx", (int)Get(aligned, "Nx") == 50, Get(aligned, "Nx").ToString());
            Ok("aligned_ny", (int)Get(aligned, "Ny") == 100, Get(aligned, "Ny").ToString());
            Ok("aligned_nz", (int)Get(aligned, "Nz") == 25, Get(aligned, "Nz").ToString());
            Ok("aligned_cells", (long)Get(aligned, "CellCount") == 125000L, Get(aligned, "CellCount").ToString());

            var centre = (Point3d)Invoke(aligned, "CellCentre", 0, 0, 0);
            Close("aligned_first_centre_x", centre.X, 1.0, 1e-12);
            Close("aligned_first_centre_y", centre.Y, 1.0, 1e-12);
            Close("aligned_first_centre_z", centre.Z, 1.0, 1e-12);

            LatticeCoordinates(aligned, new Point3d(7, 9, 11), out var lx, out var ly, out var lz);
            Close("aligned_to_lattice_x", lx, 3.5, 1e-12);
            Close("aligned_to_lattice_y", ly, 4.5, 1e-12);
            Close("aligned_to_lattice_z", lz, 5.5, 1e-12);

            var flowLattice = (Vector3d)Get(aligned, "FlowLattice");
            Close("aligned_flow_y", flowLattice.Y, -1.0, 1e-12);
            Close("aligned_height_row0", (double)Invoke(aligned, "HeightAboveGround", 0), 1.0, 1e-12);

            // A domain that is not a whole number of cells across rounds up; truncating
            // would quietly shrink the tunnel.
            var ragged = MakeLattice(box, new Vector3d(0, -1, 0), 3.0);
            Ok("ragged_rounds_up", (int)Get(ragged, "Nx") == 34, Get(ragged, "Nx").ToString());

            // Wind from the east: frame X is the flow (-1,0,0) and frame Y is Z cross flow,
            // which puts the lattice origin at the +X +Y corner of the extents.
            var tunnel = MakeDomain(
                new BoundingBox(new Point3d(-50, -50, 0), new Point3d(50, 50, 30)),
                FrameFor(90.0),
                new[] { new Interval(-40, 80), new Interval(-35, 35), new Interval(0, 30) },
                BoundingBox.Unset);
            var oriented = MakeLattice(tunnel, new Vector3d(-1, 0, 0), 5.0);

            Ok("oriented_nx", (int)Get(oriented, "Nx") == 24, Get(oriented, "Nx").ToString());
            Ok("oriented_ny", (int)Get(oriented, "Ny") == 14, Get(oriented, "Ny").ToString());
            Ok("oriented_nz", (int)Get(oriented, "Nz") == 6, Get(oriented, "Nz").ToString());

            var origin = (Point3d)Get(oriented, "Origin");
            Close("oriented_origin_x", origin.X, 40.0, 1e-9);
            Close("oriented_origin_y", origin.Y, 35.0, 1e-9);
            Close("oriented_origin_z", origin.Z, 0.0, 1e-9);

            // The whole reason for adopting the frame is that the flow then runs down the
            // grid's first axis, square to the inlet face.
            var orientedFlow = (Vector3d)Get(oriented, "FlowLattice");
            Close("oriented_flow_x", orientedFlow.X, 1.0, 1e-9);
            Close("oriented_flow_y", orientedFlow.Y, 0.0, 1e-9);

            var world = (Point3d)Invoke(oriented, "CellCentre", 5, 7, 3);
            LatticeCoordinates(oriented, world, out var rx, out var ry, out var rz);
            Close("oriented_roundtrip_x", rx, 5.5, 1e-9);
            Close("oriented_roundtrip_y", ry, 7.5, 1e-9);
            Close("oriented_roundtrip_z", rz, 3.5, 1e-9);

            // The transform is what the geometry is baked through on its way to the STL, so
            // it has to agree with the point mapping exactly.
            var transform = (Transform)Invoke(oriented, "WorldToLatticeTransform");
            var mapped = transform * world;
            Close("transform_matches_x", mapped.X, 5.5, 1e-9);
            Close("transform_matches_y", mapped.Y, 7.5, 1e-9);
            Close("transform_matches_z", mapped.Z, 3.5, 1e-9);
        }

        /// <summary>
        /// A legacy VTK in FluidX3D's dialect: structured points, big-endian binary, the
        /// component count riding on the SCALARS line.
        /// </summary>
        private static void WriteSyntheticVtk(
            string path, int nx, int ny, int nz, int components, Func<int, int, int, int, double> value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));

            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                var header =
                    "# vtk DataFile Version 3.0\n" +
                    "AeroGH synthetic\n" +
                    "BINARY\n" +
                    "DATASET STRUCTURED_POINTS\n" +
                    $"DIMENSIONS {nx} {ny} {nz}\n" +
                    "ORIGIN 0 0 0\n" +
                    "SPACING 1 1 1\n" +
                    $"POINT_DATA {(long)nx * ny * nz}\n" +
                    $"SCALARS data float {components}\n" +
                    "LOOKUP_TABLE default\n";

                var ascii = Encoding.ASCII.GetBytes(header);
                stream.Write(ascii, 0, ascii.Length);

                var swapped = new byte[4];
                for (var z = 0; z < nz; z++)
                for (var y = 0; y < ny; y++)
                for (var x = 0; x < nx; x++)
                for (var c = 0; c < components; c++)
                {
                    var raw = BitConverter.GetBytes((float)value(x, y, z, c));
                    swapped[0] = raw[3];
                    swapped[1] = raw[2];
                    swapped[2] = raw[1];
                    swapped[3] = raw[0];
                    stream.Write(swapped, 0, 4);
                }
            }
        }

        private static object OpenFrame(string path, long step)
        {
            var snapshot = New("AeroGH.Engines.FluidX3D.FluidX3dSnapshot");
            Set(snapshot, "Path", path);
            Set(snapshot, "Step", step);
            Set(snapshot, "FieldPrefix", "u");
            return InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dVtkFrame", "Open", snapshot);
        }

        private static void CheckVtkReader()
        {
            var dir = Path.Combine(Path.GetTempPath(), "aerogh-vtk-check");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);

            // Each cell carries its own index, scaled per component, so a transposed axis or
            // a byte-order slip shows up as a wrong number rather than as plausible noise.
            var vector = Path.Combine(dir, "export", "u-000100.vtk");
            WriteSyntheticVtk(vector, 4, 3, 2, 3, (x, y, z, c) => c == 0 ? x : c == 1 ? y * 10 : z * 100);

            var frame = OpenFrame(vector, 100);
            try
            {
                Ok("vtk_nx", (int)Get(frame, "Nx") == 4, Get(frame, "Nx").ToString());
                Ok("vtk_ny", (int)Get(frame, "Ny") == 3, Get(frame, "Ny").ToString());
                Ok("vtk_nz", (int)Get(frame, "Nz") == 2, Get(frame, "Nz").ToString());
                Ok("vtk_components", (int)Get(frame, "Components") == 3, Get(frame, "Components").ToString());
                Ok("vtk_is_vector", (bool)Get(frame, "IsVector"));
                Ok("vtk_step", (long)Get(frame, "Step") == 100L);

                var cell = new double[3];
                Ok("vtk_read_far_cell", (bool)Invoke(frame, "TryReadCell", 3, 2, 1, cell));
                Close("vtk_cell_x", cell[0], 3.0, 1e-6);
                Close("vtk_cell_y", cell[1], 20.0, 1e-6);
                Close("vtk_cell_z", cell[2], 100.0, 1e-6);

                Ok("vtk_rejects_off_lattice", !(bool)Invoke(frame, "TryReadCell", 4, 0, 0, cell));

                // Cell centres sit at the half-integers, so a sample there must reproduce the
                // stored value exactly rather than smear it with a neighbour.
                var sample = new double[3];
                Ok("vtk_sample_centre", (bool)Invoke(frame, "TrySample", 1.5, 1.5, 0.5, sample));
                Close("vtk_centre_x", sample[0], 1.0, 1e-6);
                Close("vtk_centre_y", sample[1], 10.0, 1e-6);
                Close("vtk_centre_z", sample[2], 0.0, 1e-6);

                Invoke(frame, "TrySample", 2.0, 1.5, 0.5, sample);
                Close("vtk_midpoint_x", sample[0], 1.5, 1e-6);
                Close("vtk_midpoint_y", sample[1], 10.0, 1e-6);

                Invoke(frame, "TrySample", 1.5, 1.5, 1.5, sample);
                Close("vtk_second_layer_z", sample[2], 100.0, 1e-6);

                // A section plane that grazes the domain edge should return the boundary cell
                // rather than fail the whole read.
                Invoke(frame, "TrySample", -5.0, 1.5, 0.5, sample);
                Close("vtk_clamp_low_x", sample[0], 0.0, 1e-6);
                Invoke(frame, "TrySample", 1.5, 1.5, 20.0, sample);
                Close("vtk_clamp_high_z", sample[2], 100.0, 1e-6);
            }
            finally
            {
                ((IDisposable)frame).Dispose();
            }

            var scalar = Path.Combine(dir, "export", "rho-000100.vtk");
            WriteSyntheticVtk(scalar, 2, 2, 2, 1, (x, y, z, c) => 1.0 + x * 0.25);

            var scalarFrame = OpenFrame(scalar, 100);
            try
            {
                Ok("vtk_scalar_components", (int)Get(scalarFrame, "Components") == 1);
                Ok("vtk_scalar_not_vector", !(bool)Get(scalarFrame, "IsVector"));

                var one = new double[1];
                Invoke(scalarFrame, "TrySample", 1.5, 0.5, 0.5, one);
                Close("vtk_scalar_value", one[0], 1.25, 1e-6);
            }
            finally
            {
                ((IDisposable)scalarFrame).Dispose();
            }

            // Steps are ordered numerically, not lexically: "u-20" comes before "u-100".
            WriteSyntheticVtk(Path.Combine(dir, "export", "u-000020.vtk"), 2, 2, 2, 3, (x, y, z, c) => 0);

            var found = (IList)InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dVtkReader", "Discover", dir, "u");
            Ok("discover_count", found.Count == 2, found.Count.ToString());
            Ok("discover_sorted", found.Count == 2 && (long)Get(found[0], "Step") == 20L
                                  && (long)Get(found[1], "Step") == 100L);

            var other = (IList)InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dVtkReader", "Discover", dir, "rho");
            Ok("discover_by_prefix", other.Count == 1, other.Count.ToString());

            InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dVtkReader", "ClearExports", dir);
            Ok("clear_exports", Directory.GetFiles(dir, "*.vtk", SearchOption.AllDirectories).Length == 0);

            Directory.Delete(dir, true);
        }

        private static string DefineLine(string text, string name)
        {
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.EndsWith(" " + name, StringComparison.Ordinal) && line.Contains("#define"))
                    return line;
            }
            return "(missing)";
        }

        private static void CheckDefines()
        {
            var set = InvokeStatic(
                "AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Choose", MakeIntent(10.0, 1.5e-5));

            // A checkout where some options are on, some off, and one carries a trailing
            // comment. EQUILIBRIUM_BOUNDARIES is deliberately absent.
            var header =
                "//#define SUBGRID\n" +
                "#define GRAPHICS\n" +
                "#define D3Q19 // lattice\n" +
                "//#define FP16S\n" +
                "#define INTERACTIVE_GRAPHICS\n";

            var patched = (string)InvokeStatic(
                "AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Patch", header, set);

            Ok("defines_enables_subgrid", DefineLine(patched, "SUBGRID") == "#define SUBGRID",
               DefineLine(patched, "SUBGRID"));
            Ok("defines_disables_graphics", DefineLine(patched, "GRAPHICS") == "//#define GRAPHICS",
               DefineLine(patched, "GRAPHICS"));
            Ok("defines_disables_interactive",
               DefineLine(patched, "INTERACTIVE_GRAPHICS") == "//#define INTERACTIVE_GRAPHICS",
               DefineLine(patched, "INTERACTIVE_GRAPHICS"));
            Ok("defines_keeps_d3q19", DefineLine(patched, "D3Q19") == "#define D3Q19",
               DefineLine(patched, "D3Q19"));
            Ok("defines_keeps_fp16s_off", DefineLine(patched, "FP16S") == "//#define FP16S",
               DefineLine(patched, "FP16S"));

            // An option the checkout has never heard of is appended rather than dropped, so
            // the set stays correct against an older tree.
            Ok("defines_appends_missing",
               DefineLine(patched, "EQUILIBRIUM_BOUNDARIES") == "#define EQUILIBRIUM_BOUNDARIES",
               DefineLine(patched, "EQUILIBRIUM_BOUNDARIES"));

            // Buoyancy is not generated on this path, so its extensions must stay out of the
            // binary rather than costing memory for physics the setup never invokes.
            Ok("defines_no_temperature", !(bool)Invoke(set, "IsEnabled", "TEMPERATURE"));
            Ok("defines_no_volume_force", !(bool)Invoke(set, "IsEnabled", "VOLUME_FORCE"));

            // Patching is idempotent: a second pass over an already-correct header must not
            // append the option again. Re-emitting a case is routine, and a header that grew
            // a duplicate block every time would eventually stop compiling.
            var twice = (string)InvokeStatic(
                "AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Patch", patched, set);
            Ok("defines_idempotent", twice == patched);

            // FluidX3D cloned on Windows has CRLF endings. Matching only LF would leave every
            // option untouched and append the whole set below the real ones, where the
            // originals still win.
            var crlf = (string)InvokeStatic(
                "AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Patch", header.Replace("\n", "\r\n"), set);

            Ok("crlf_enables_subgrid", DefineLine(crlf, "SUBGRID") == "#define SUBGRID",
               DefineLine(crlf, "SUBGRID"));
            Ok("crlf_disables_graphics", DefineLine(crlf, "GRAPHICS") == "//#define GRAPHICS",
               DefineLine(crlf, "GRAPHICS"));
            Ok("crlf_no_duplicate_subgrid", crlf.Split(new[] { "SUBGRID" }, StringSplitOptions.None).Length == 2,
               crlf);
            Ok("crlf_preserved", !crlf.Replace("\r\n", string.Empty).Contains("\n"), crlf);

            var crlfTwice = (string)InvokeStatic(
                "AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Patch", crlf, set);
            Ok("crlf_idempotent", crlfTwice == crlf);

            var a = (string)InvokeStatic(
                "AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Fingerprint", new object[] { new[] { "one", "two" } });
            var b = (string)InvokeStatic(
                "AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Fingerprint", new object[] { new[] { "one", "two" } });
            var c = (string)InvokeStatic(
                "AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Fingerprint", new object[] { new[] { "one", "three" } });

            Ok("fingerprint_stable", a == b, a + " vs " + b);
            Ok("fingerprint_discriminates", a != c, a + " vs " + c);
            Ok("fingerprint_length", a.Length == 16, a.Length.ToString());

            // Concatenation must not alias: {"ab","c"} and {"a","bc"} are different builds.
            var left = (string)InvokeStatic(
                "AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Fingerprint", new object[] { new[] { "ab", "c" } });
            var right = (string)InvokeStatic(
                "AeroGH.Engines.FluidX3D.FluidX3dDefinesPatcher", "Fingerprint", new object[] { new[] { "a", "bc" } });
            Ok("fingerprint_no_aliasing", left != right, left + " vs " + right);
        }

        private static void CheckMetadata()
        {
            var dir = Path.Combine(Path.GetTempPath(), "aerogh-metadata-check");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);

            var tunnel = MakeDomain(
                new BoundingBox(new Point3d(-50, -50, 0), new Point3d(50, 50, 30)),
                FrameFor(137.0),
                new[] { new Interval(-40, 80), new Interval(-35, 35), new Interval(0, 30) },
                BoundingBox.Unset);
            var lattice = MakeLattice(tunnel, new Vector3d(-0.6819983601, 0.7313537016, 0), 2.5);

            var metadata = New("AeroGH.Engines.FluidX3D.FluidX3dCaseMetadata");
            Set(metadata, "Lattice", lattice);
            Set(metadata, "Dt", 1.234e-4);
            Set(metadata, "StepCount", 81234L);
            Set(metadata, "SnapshotInterval", 4061L);
            Set(metadata, "PhysicalDuration", 10.024);
            Set(metadata, "WashoutFraction", 0.6);
            Set(metadata, "ReferenceSpeed", 7.5);
            Set(metadata, "ReferenceDensity", 1.2);
            Set(metadata, "Fingerprint", "deadbeefcafe0001");

            Invoke(metadata, "Save", dir);

            var loaded = InvokeStatic("AeroGH.Engines.FluidX3D.FluidX3dCaseMetadata", "Load", dir);
            Ok("metadata_loads", loaded != null);

            Close("metadata_dt", (double)Get(loaded, "Dt"), 1.234e-4, 0);
            Ok("metadata_steps", (long)Get(loaded, "StepCount") == 81234L);
            Ok("metadata_interval", (long)Get(loaded, "SnapshotInterval") == 4061L);
            Close("metadata_duration", (double)Get(loaded, "PhysicalDuration"), 10.024, 0);
            Close("metadata_washout", (double)Get(loaded, "WashoutFraction"), 0.6, 0);
            Close("metadata_speed", (double)Get(loaded, "ReferenceSpeed"), 7.5, 0);
            Close("metadata_density", (double)Get(loaded, "ReferenceDensity"), 1.2, 0);
            Ok("metadata_fingerprint", (string)Get(loaded, "Fingerprint") == "deadbeefcafe0001");
            Close("metadata_averaging_start", (double)Get(loaded, "AveragingStart"), 10.024 * 0.6, 1e-12);

            // The lattice placement is what turns a cell index back into a point in the
            // model, and the component that reads results only has this file to go on. A
            // rounded axis here would put every sampled value in the wrong place.
            var reloaded = Get(loaded, "Lattice");
            Ok("metadata_lattice_nx", (int)Get(reloaded, "Nx") == (int)Get(lattice, "Nx"));
            Ok("metadata_lattice_ny", (int)Get(reloaded, "Ny") == (int)Get(lattice, "Ny"));
            Ok("metadata_lattice_nz", (int)Get(reloaded, "Nz") == (int)Get(lattice, "Nz"));
            Close("metadata_lattice_dx", (double)Get(reloaded, "Dx"), (double)Get(lattice, "Dx"), 0);

            var savedOrigin = (Point3d)Get(lattice, "Origin");
            var loadedOrigin = (Point3d)Get(reloaded, "Origin");
            Close("metadata_origin_x", loadedOrigin.X, savedOrigin.X, 0);
            Close("metadata_origin_y", loadedOrigin.Y, savedOrigin.Y, 0);
            Close("metadata_origin_z", loadedOrigin.Z, savedOrigin.Z, 0);

            var savedAxis = (Vector3d)Get(lattice, "AxisY");
            var loadedAxis = (Vector3d)Get(reloaded, "AxisY");
            Close("metadata_axis_x", loadedAxis.X, savedAxis.X, 0);
            Close("metadata_axis_y", loadedAxis.Y, savedAxis.Y, 0);

            var probe = (Point3d)Invoke(lattice, "CellCentre", 9, 4, 2);
            LatticeCoordinates(reloaded, probe, out var px, out var py, out var pz);
            Close("metadata_placement_x", px, 9.5, 1e-9);
            Close("metadata_placement_y", py, 4.5, 1e-9);
            Close("metadata_placement_z", pz, 2.5, 1e-9);

            Directory.Delete(dir, true);
        }

        /// <summary>
        /// What the canvas sets has to arrive at the engine. The fluid used to be a constant
        /// inside the OpenFOAM writer and the lattice dials did not exist, so these are the
        /// paths most likely to be wired up on one side only - which would show as a
        /// component whose input visibly does nothing.
        /// </summary>
        private static void CheckIntentPlumbing()
        {
            var setup = Cases()[0].Build();

            var solver = Get(setup, "Solver");
            Set(solver, "KinematicViscosity", 1.0e-3);
            Set(solver, "Density", 1.4);

            var run = Get(setup, "Run");
            Set(run, "WashoutFraction", 0.65);
            Set(run, "TargetLatticeVelocity", 0.03);
            Set(run, "EndTime", (double?)45.0);

            var intent = Invoke(setup, "ToIntent");

            Close("fluid_viscosity", (double)Get(Get(intent, "Fluid"), "KinematicViscosity"), 1.0e-3, 0);
            Close("fluid_density", (double)Get(Get(intent, "Fluid"), "Density"), 1.4, 0);
            Close("study_washout", (double)Get(Get(intent, "Study"), "WashoutFraction"), 0.65, 0);
            Close("study_duration", (double)((double?)Get(Get(intent, "Study"), "PhysicalDuration")).Value, 45.0, 0);

            // The lattice-velocity target is a run dial on the canvas and a settings entry
            // underneath, and only the planner's copy affects the answer.
            var planner = Construct("AeroGH.Engines.FluidX3D.FluidX3dPlanner");
            var plan = Invoke(planner, "Plan", intent);
            Close("planner_reads_lattice_velocity",
                  (double)Get(Get(plan, "Scaling"), "LatticeVelocity"), 0.03, 1e-15);

            // The scaling is anchored to the case's own viscosity, not to air.
            var expectedTau = 3.0 * 1.0e-3 * (double)Get(Get(plan, "Scaling"), "Dt")
                              / Math.Pow((double)Get(plan, "SurfaceCellSize"), 2) + 0.5;
            Close("planner_reads_viscosity", (double)Get(Get(plan, "Scaling"), "Tau"), expectedTau, 1e-12);

            // The user's own settings bag must survive having the run dial folded into it.
            var bag = New("AeroGH.Core.Model.AeroSettings");
            Invoke(bag, "Set", "memoryBudgetGb", 8.0);
            Set(solver, "Advanced", bag);

            var merged = Get(Invoke(setup, "ToIntent"), "Advanced");
            Ok("settings_bag_not_mutated", ((IDictionary)Get(bag, "Values")).Count == 1,
               ((IDictionary)Get(bag, "Values")).Count.ToString());
            Ok("settings_bag_keeps_budget", ((IDictionary)Get(merged, "Values")).Contains("memoryBudgetGb"));
            Ok("settings_bag_gains_velocity", ((IDictionary)Get(merged, "Values")).Contains("targetLatticeVelocity"));

            // And the same viscosity has to reach the other engine, or the two would answer
            // questions about different fluids from one definition.
            var caseDir = Path.Combine(Path.GetTempPath(), "aerogh-plumbing-check");
            if (Directory.Exists(caseDir)) Directory.Delete(caseDir, true);
            Directory.CreateDirectory(caseDir);

            Set(setup, "ProjectDirectory", caseDir);
            var sink = T("AeroGH.Core.NullProgressSink").GetField("Instance").GetValue(null);
            InvokeStatic("AeroGH.Engines.OpenFoam.OpenFoamDictionaryWriter", "WriteCase", setup, caseDir, sink);

            var transport = File.ReadAllText(Path.Combine(caseDir, "constant", "transportProperties"));
            Ok("openfoam_writes_viscosity", transport.Contains("nu              1E-3;"), transport);

            Directory.Delete(caseDir, true);
        }
    }
}
