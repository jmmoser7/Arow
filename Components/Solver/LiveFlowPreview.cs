using System;
using System.Collections.Generic;
using System.Drawing;
using Grasshopper.Kernel;
using Rhino;
using Rhino.Display;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Components.Results;
using AeroGH.Components.Visualization;

namespace AeroGH.Components.Solver
{
    /// <summary>
    /// Draws a running solve in the Rhino viewport. Frames arrive on the solver thread
    /// and are parked; a Rhino idle tick picks up the newest one, rebuilds the coloured
    /// section, walks tracer particles through the velocity field, and asks for a redraw.
    /// Particles are advected on wall-clock time rather than one hop per frame, so the
    /// flow keeps moving smoothly even when the engine only exports a few frames a second.
    /// </summary>
    internal sealed class LiveFlowPreview : ILiveFrameSink
    {
        public enum DisplayMode
        {
            Slice = 0,
            Particles = 1,
            Both = 2,
        }

        private const int TrailLength = 8;
        private const int ColorBins = 16;
        private const double MaxTickSeconds = 0.1;
        private const double MinTickSeconds = 1.0 / 60.0;

        private readonly object _gate = new object();
        private readonly Random _random = new Random(20240819);
        private readonly List<Tracer> _tracers = new List<Tracer>();
        private static readonly Color[] Palette = BuildPalette();

        private TransientFrame _pending;
        private TransientFrame _current;
        private Mesh _sliceMesh;
        private Vector3d _flowDirection = -Vector3d.YAxis;
        private double _colorMax = 1.0;
        private DateTime _lastTick = DateTime.UtcNow;
        private bool _idleHooked;
        private object _session;

        // ---- configuration (set from the UI thread before a run starts) ------

        public bool Enabled { get; set; } = true;
        public DisplayMode Mode { get; set; } = DisplayMode.Both;
        public Plane? SlicePlane { get; set; }
        public int SliceResolution { get; set; } = 90;
        public int ParticleCount { get; set; } = 2000;

        /// <summary>Upper end of the colour ramp in m/s. 0 tracks the frame's peak speed.</summary>
        public double SpeedScale { get; set; }

        /// <summary>Multiplier on wall-clock particle advection; 1 is real time.</summary>
        public double TraceSpeed { get; set; } = 1.0;

        // ---- state read by the component -------------------------------------

        public bool IsRunning { get; private set; }

        public TransientFrame LatestFrame
        {
            get { lock (_gate) return _current ?? _pending; }
        }

        public Mesh SliceMesh
        {
            get { lock (_gate) return _sliceMesh; }
        }

        public BoundingBox ClippingBox
        {
            get
            {
                var frame = LatestFrame;
                return frame != null && frame.HasData ? frame.Bounds : BoundingBox.Empty;
            }
        }

        // ---- ILiveFrameSink ---------------------------------------------------

        public bool WantsFrames => Enabled;

        /// <summary>Called from the solver thread: park the frame and get out of the way.</summary>
        public void Publish(TransientFrame frame)
        {
            if (frame == null || !frame.HasData)
                return;

            lock (_gate)
                _pending = frame;
        }

        // ---- lifecycle --------------------------------------------------------

        /// <summary>
        /// Begin drawing a run. The returned token identifies this session: a cancelled
        /// solve keeps running until its engine process exits, so the old worker must not
        /// be able to tear down a preview a newer run has already taken over.
        /// </summary>
        public object Start()
        {
            var session = new object();
            lock (_gate)
                _session = session;

            IsRunning = true;
            _lastTick = DateTime.UtcNow;
            HookIdle();
            return session;
        }

        /// <summary>Stop drawing. Pass the token from <see cref="Start"/>; null forces a stop.</summary>
        public void Stop(object session = null)
        {
            lock (_gate)
            {
                if (session != null && !ReferenceEquals(session, _session))
                    return;
                _session = null;
            }

            IsRunning = false;
            UnhookIdle();
            RequestRedraw();
        }

        public void Clear()
        {
            Stop();
            lock (_gate)
            {
                _pending = null;
                _current = null;
                _sliceMesh = null;
                _tracers.Clear();
            }
        }

        private void HookIdle()
        {
            OnUiThread(() =>
            {
                if (_idleHooked) return;
                RhinoApp.Idle += OnIdle;
                _idleHooked = true;
            });
        }

        private void UnhookIdle()
        {
            OnUiThread(() =>
            {
                if (!_idleHooked) return;
                RhinoApp.Idle -= OnIdle;
                _idleHooked = false;
            });
        }

        /// <summary>
        /// The idle event and view redraws are UI-thread only, and the solver thread is
        /// what tells us a run has ended, so every touch of them goes through here.
        /// </summary>
        private static void OnUiThread(Action action)
        {
            if (RhinoApp.InvokeRequired)
                RhinoApp.InvokeOnUiThread(action);
            else
                action();
        }

        private void OnIdle(object sender, EventArgs e)
        {
            if (!IsRunning || !Enabled)
                return;

            var now = DateTime.UtcNow;
            var elapsed = (now - _lastTick).TotalSeconds;
            if (elapsed < MinTickSeconds)
                return;

            _lastTick = now;
            var step = Math.Min(elapsed, MaxTickSeconds) * Math.Max(TraceSpeed, 0.0);

            var refreshed = AdoptPendingFrame();
            var moved = AdvanceTracers(step);

            if (refreshed || moved)
                RequestRedraw();
        }

        private static void RequestRedraw() => OnUiThread(() => RhinoDoc.ActiveDoc?.Views.Redraw());

        // ---- frame handling ---------------------------------------------------

        private bool AdoptPendingFrame()
        {
            TransientFrame frame;
            lock (_gate)
            {
                if (_pending == null)
                    return false;

                frame = _pending;
                _pending = null;
                _current = frame;
            }

            _colorMax = SpeedScale > 0
                ? SpeedScale
                : Math.Max(frame.MaxSpeed > 0 ? frame.MaxSpeed : EstimatePeak(frame), 0.1);

            _flowDirection = EstimateFlowDirection(frame);

            var mesh = Mode == DisplayMode.Particles ? null : BuildSliceMesh(frame);
            lock (_gate)
                _sliceMesh = mesh;

            SeedTracers(frame);
            return true;
        }

        /// <summary>Rebuild the section as a false-coloured grid over the frame bounds.</summary>
        private Mesh BuildSliceMesh(TransientFrame frame)
        {
            var plane = SlicePlane ?? DefaultSlicePlane(frame);
            var resolution = Math.Max(8, Math.Min(SliceResolution, 400));

            var points = ResultsHelpers.BuildPlaneGrid(plane, frame.Bounds, resolution, out var cols, out var rows);
            var mesh = ResultsHelpers.BuildGridMesh(points, cols, rows);
            if (mesh == null || mesh.Vertices.Count == 0)
                return null;

            var inside = new bool[points.Count];
            mesh.VertexColors.Clear();

            for (var i = 0; i < points.Count; i++)
            {
                var covered = frame.TrySampleVelocity(points[i], out var velocity) && !frame.IsInsideSolid(points[i]);
                inside[i] = covered;
                mesh.VertexColors.Add(covered ? ColorFor(velocity.Length) : Color.FromArgb(0, 0, 0));
            }

            // Cut the section where it leaves the lattice or runs through a building, so
            // solids read as holes instead of a smear of near-zero velocity.
            var drop = new List<int>();
            for (var f = 0; f < mesh.Faces.Count; f++)
            {
                var face = mesh.Faces[f];
                var keep = inside[face.A] || inside[face.B] || inside[face.C] ||
                           (face.IsQuad && inside[face.D]);
                if (!keep)
                    drop.Add(f);
            }

            if (drop.Count > 0)
            {
                mesh.Faces.DeleteFaces(drop);
                mesh.Compact();
            }

            return mesh.Faces.Count > 0 ? mesh : null;
        }

        /// <summary>Pedestrian level above the lattice floor is the useful default section.</summary>
        private static Plane DefaultSlicePlane(TransientFrame frame)
        {
            var bounds = frame.Bounds;
            var origin = new Point3d(
                0.5 * (bounds.Min.X + bounds.Max.X),
                0.5 * (bounds.Min.Y + bounds.Max.Y),
                Math.Min(bounds.Min.Z + 1.5, bounds.Max.Z));
            return new Plane(origin, Vector3d.ZAxis);
        }

        private static double EstimatePeak(TransientFrame frame)
        {
            var peak = 0.0;
            var stride = Math.Max(1, frame.Count / 20000);
            for (var n = 0; n < frame.Count; n += stride)
            {
                var i = 3 * n;
                var speed = Math.Sqrt(
                    frame.Velocity[i] * frame.Velocity[i] +
                    frame.Velocity[i + 1] * frame.Velocity[i + 1] +
                    frame.Velocity[i + 2] * frame.Velocity[i + 2]);
                if (speed > peak) peak = speed;
            }

            return peak;
        }

        private static Vector3d EstimateFlowDirection(TransientFrame frame)
        {
            var sum = Vector3d.Zero;
            var stride = Math.Max(1, frame.Count / 5000);
            for (var n = 0; n < frame.Count; n += stride)
            {
                var i = 3 * n;
                sum += new Vector3d(frame.Velocity[i], frame.Velocity[i + 1], frame.Velocity[i + 2]);
            }

            return sum.Unitize() ? sum : -Vector3d.YAxis;
        }

        // ---- tracer particles -------------------------------------------------

        private sealed class Tracer
        {
            public Point3d Position;
            public readonly List<Point3d> Trail = new List<Point3d>(TrailLength);
            public double Speed;
            public double Age;
            public double Lifetime;
            public double Stalled;
        }

        private void SeedTracers(TransientFrame frame)
        {
            var target = Mode == DisplayMode.Slice ? 0 : Math.Max(0, Math.Min(ParticleCount, 20000));

            lock (_gate)
            {
                while (_tracers.Count > target)
                    _tracers.RemoveAt(_tracers.Count - 1);

                while (_tracers.Count < target)
                {
                    var tracer = new Tracer();
                    // Fill the whole volume on the first frame so the view reads
                    // immediately instead of waiting for particles to blow through.
                    Respawn(tracer, frame, anywhere: true);
                    _tracers.Add(tracer);
                }
            }
        }

        private bool AdvanceTracers(double seconds)
        {
            if (seconds <= 0 || Mode == DisplayMode.Slice)
                return false;

            TransientFrame frame;
            lock (_gate)
                frame = _current;

            if (frame == null || !frame.HasData)
                return false;

            // A particle must not skip over a cell in one tick or it will tunnel through
            // walls and miss recirculation entirely.
            var maxStep = frame.Spacing;
            var reference = Math.Max(_colorMax, 0.1);
            var substeps = Math.Max(1, (int)Math.Ceiling(reference * seconds / Math.Max(maxStep, 1e-6)));
            substeps = Math.Min(substeps, 8);
            var dt = seconds / substeps;

            lock (_gate)
            {
                foreach (var tracer in _tracers)
                {
                    var respawned = false;
                    for (var s = 0; s < substeps; s++)
                    {
                        if (!frame.TrySampleVelocity(tracer.Position, out var velocity))
                        {
                            Respawn(tracer, frame, anywhere: false);
                            respawned = true;
                            break;
                        }

                        var speed = velocity.Length;
                        tracer.Speed = speed;
                        tracer.Position += velocity * dt;
                        tracer.Age += dt;

                        tracer.Stalled = speed < 0.02 * reference ? tracer.Stalled + dt : 0.0;

                        if (tracer.Age > tracer.Lifetime || tracer.Stalled > 1.5 ||
                            frame.IsInsideSolid(tracer.Position))
                        {
                            Respawn(tracer, frame, anywhere: false);
                            respawned = true;
                            break;
                        }
                    }

                    // Respawn already started the trail at the new position.
                    if (respawned)
                        continue;

                    tracer.Trail.Add(tracer.Position);
                    if (tracer.Trail.Count > TrailLength)
                        tracer.Trail.RemoveAt(0);
                }
            }

            return _tracers.Count > 0;
        }

        /// <summary>
        /// Put a particle back into the flow: on the upwind face for a steady supply of
        /// fresh streaks, or anywhere in the volume when first filling the scene.
        /// </summary>
        private void Respawn(Tracer tracer, TransientFrame frame, bool anywhere)
        {
            var bounds = frame.Bounds;
            var size = bounds.Diagonal;

            for (var attempt = 0; attempt < 12; attempt++)
            {
                Point3d candidate;
                if (anywhere)
                {
                    candidate = new Point3d(
                        bounds.Min.X + _random.NextDouble() * size.X,
                        bounds.Min.Y + _random.NextDouble() * size.Y,
                        bounds.Min.Z + _random.NextDouble() * size.Z);
                }
                else
                {
                    // Set in slightly from the upwind face so particles start in the
                    // developed flow rather than on the boundary condition itself.
                    var inset = 0.05;
                    var u = _random.NextDouble();
                    var v = _random.NextDouble();
                    candidate = new Point3d(
                        bounds.Min.X + size.X * (_flowDirection.X > 0 ? inset : (_flowDirection.X < 0 ? 1.0 - inset : u)),
                        bounds.Min.Y + size.Y * (_flowDirection.Y > 0 ? inset : (_flowDirection.Y < 0 ? 1.0 - inset : v)),
                        bounds.Min.Z + size.Z * (0.02 + 0.9 * _random.NextDouble()));

                    if (Math.Abs(_flowDirection.X) > Math.Abs(_flowDirection.Y))
                        candidate.Y = bounds.Min.Y + size.Y * u;
                    else
                        candidate.X = bounds.Min.X + size.X * v;
                }

                if (frame.IsInsideSolid(candidate))
                    continue;

                tracer.Position = candidate;
                tracer.Age = 0;
                tracer.Stalled = 0;
                tracer.Lifetime = 6.0 + 10.0 * _random.NextDouble();
                tracer.Trail.Clear();
                tracer.Trail.Add(candidate);
                return;
            }

            tracer.Position = bounds.Center;
            tracer.Age = 0;
            tracer.Lifetime = 1.0;
            tracer.Trail.Clear();
        }

        // ---- drawing ----------------------------------------------------------

        public void DrawMeshes(IGH_PreviewArgs args)
        {
            if (!Enabled || Mode == DisplayMode.Particles)
                return;

            var mesh = SliceMesh;
            if (mesh != null && mesh.Faces.Count > 0)
                args.Display.DrawMeshFalseColors(mesh);
        }

        public void DrawWires(IGH_PreviewArgs args)
        {
            if (!Enabled)
                return;

            var frame = LatestFrame;
            if (frame == null || !frame.HasData)
                return;

            args.Display.DrawBox(frame.Bounds, Color.FromArgb(90, 90, 90));

            if (Mode == DisplayMode.Slice)
                return;

            // Trails are bucketed by colour so the whole particle field costs a handful
            // of draw calls instead of one per particle.
            var buckets = new List<Line>[ColorBins];
            var heads = new PointCloud();

            lock (_gate)
            {
                foreach (var tracer in _tracers)
                {
                    var bin = BinFor(tracer.Speed);
                    if (buckets[bin] == null)
                        buckets[bin] = new List<Line>();

                    for (var i = 1; i < tracer.Trail.Count; i++)
                        buckets[bin].Add(new Line(tracer.Trail[i - 1], tracer.Trail[i]));

                    heads.Add(tracer.Position, Palette[bin]);
                }
            }

            for (var bin = 0; bin < ColorBins; bin++)
            {
                if (buckets[bin] != null && buckets[bin].Count > 0)
                    args.Display.DrawLines(buckets[bin], Palette[bin], 1);
            }

            if (heads.Count > 0)
                args.Display.DrawPointCloud(heads, 2);
        }

        private int BinFor(double speed)
        {
            var t = _colorMax > 0 ? speed / _colorMax : 0.0;
            var bin = (int)(t * (ColorBins - 1));
            return bin < 0 ? 0 : (bin > ColorBins - 1 ? ColorBins - 1 : bin);
        }

        private Color ColorFor(double speed)
            => VisualizationHelpers.SpeedColor(speed, 0.0, Math.Max(_colorMax, 1e-6));

        private static Color[] BuildPalette()
        {
            var palette = new Color[ColorBins];
            for (var i = 0; i < ColorBins; i++)
                palette[i] = VisualizationHelpers.SpeedColor(i / (double)(ColorBins - 1), 0.0, 1.0);
            return palette;
        }
    }
}
