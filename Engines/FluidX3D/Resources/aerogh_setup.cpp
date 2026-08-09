// ---------------------------------------------------------------------------------
// AeroGH <-> FluidX3D bridge  (setup.cpp)
//
// Drop this file into FluidX3D/src/setup.cpp, enable the defines listed in
// Engines/FluidX3D/README.md, and rebuild. The resulting executable is a generic
// AeroGH runner: it reads a case folder written by Grasshopper, voxelises the scene,
// runs the lattice-Boltzmann solve, and streams velocity frames back to disk so the
// Transient Simulation component can draw the flow while it develops.
//
// The case folder is passed in the AEROGH_CASE environment variable (argv is not used,
// so this works across FluidX3D versions). With AEROGH_PROBE set the executable only
// prints its bridge banner and exits, which is how AeroGH detects a compatible build.
//
// Frame format (AFX1), little-endian, matches Engines/FluidX3D/FluidX3dFrameCodec.cs:
//   off  size  meaning
//     0     4  magic "AFX1"
//     4     4  uint32 header length (64)
//     8     4  uint32 step
//    12     4  float  simulated time [s]
//    16    12  float  origin x,y,z of sample (0,0,0) [model units]
//    28     4  float  spacing between samples [model units]
//    32    12  uint32 nx, ny, nz
//    44     4  uint32 flags (bit0 solid mask, bit1 pressure)
//    48     4  float  u_max [m/s]
//    52     4  float  u_mean [m/s]
//    56     8  reserved
//    64     -  float  velocity[3*nx*ny*nz] interleaved xyz, x fastest
//     -     -  float  pressure[nx*ny*nz]   (only if bit1)
//     -     -  uchar  solid[nx*ny*nz]      (only if bit0)
// ---------------------------------------------------------------------------------

#include "setup.hpp"

#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <vector>

#define AEROGH_BRIDGE_VERSION 1

// -----------------------------------------------------------------------------
// small helpers
// -----------------------------------------------------------------------------

static void aerogh_print(const string& line) {
	// The console thread prints its own status updates; take the same lock so our
	// machine-readable lines never end up interleaved mid-token.
	info.allow_printing.lock();
	println(line);
	info.allow_printing.unlock();
}

static string aerogh_env(const char* name) {
	const char* value = std::getenv(name);
	return value == nullptr ? string("") : string(value);
}

static bool aerogh_file_exists(const string& path) {
	std::ifstream file(path, std::ios::in);
	return file.good();
}

static string aerogh_frame_name(const string& directory, const uint index) {
	string number = to_string(index);
	while(number.length() < 6u) number = "0" + number;
	return directory + "/frame_" + number + ".afx";
}

static void aerogh_delete(const string& path) {
	std::remove(path.c_str());
}

// -----------------------------------------------------------------------------
// frame writer
// -----------------------------------------------------------------------------

struct AeroGhFrame {
	uint nx = 0u, ny = 0u, nz = 0u;
	float origin[3] = { 0.0f, 0.0f, 0.0f };
	float spacing = 1.0f;
	bool with_solid = false;
	bool with_pressure = false;
	std::vector<float> velocity;
	std::vector<float> pressure;
	std::vector<unsigned char> solid;
	float u_max = 0.0f, u_mean = 0.0f;

	inline ulong count() const { return (ulong)nx * (ulong)ny * (ulong)nz; }

	inline void allocate() {
		velocity.resize(3ull * count());
		if(with_pressure) pressure.resize(count());
		if(with_solid) solid.resize(count());
	}

	// Writes to a temporary name and renames afterwards, so the reader on the
	// Grasshopper side never opens a half-written frame.
	inline bool write(const string& path, const uint step, const float time) const {
		const string temporary = path + ".tmp";
		std::ofstream file(temporary, std::ios::out | std::ios::binary);
		if(!file.good()) return false;

		char header[64];
		std::memset(header, 0, sizeof(header));
		std::memcpy(header + 0, "AFX1", 4);
		const uint header_length = 64u;
		const uint flags = (with_solid ? 1u : 0u) | (with_pressure ? 2u : 0u);
		std::memcpy(header + 4, &header_length, 4);
		std::memcpy(header + 8, &step, 4);
		std::memcpy(header + 12, &time, 4);
		std::memcpy(header + 16, &origin[0], 4);
		std::memcpy(header + 20, &origin[1], 4);
		std::memcpy(header + 24, &origin[2], 4);
		std::memcpy(header + 28, &spacing, 4);
		std::memcpy(header + 32, &nx, 4);
		std::memcpy(header + 36, &ny, 4);
		std::memcpy(header + 40, &nz, 4);
		std::memcpy(header + 44, &flags, 4);
		std::memcpy(header + 48, &u_max, 4);
		std::memcpy(header + 52, &u_mean, 4);
		file.write(header, sizeof(header));

		file.write((const char*)velocity.data(), (std::streamsize)(velocity.size() * sizeof(float)));
		if(with_pressure) file.write((const char*)pressure.data(), (std::streamsize)(pressure.size() * sizeof(float)));
		if(with_solid) file.write((const char*)solid.data(), (std::streamsize)solid.size());
		file.close();

		std::remove(path.c_str());
		return std::rename(temporary.c_str(), path.c_str()) == 0;
	}
};

// -----------------------------------------------------------------------------
// main setup
// -----------------------------------------------------------------------------

void main_setup() {
	if(aerogh_env("AEROGH_PROBE") != "") { // capability probe: report and exit before touching the GPU
		aerogh_print("AEROGH-BRIDGE v" + to_string((uint)AEROGH_BRIDGE_VERSION));
		return;
	}

	const string case_directory = aerogh_env("AEROGH_CASE");
	if(case_directory == "") {
		aerogh_print("AEROGH ERROR message=AEROGH_CASE environment variable is not set");
		return;
	}

	const string case_file = case_directory + "/case.cfg";
	if(!aerogh_file_exists(case_file)) {
		aerogh_print("AEROGH ERROR message=case.cfg not found in " + case_directory);
		return;
	}

	const Configuration_File cfg(case_file);

	// ---- lattice -------------------------------------------------------------
	const uint Nx = cfg.value<uint>("resolution_x", 128u);
	const uint Ny = cfg.value<uint>("resolution_y", 128u);
	const uint Nz = cfg.value<uint>("resolution_z", 128u);
	const float si_dx = cfg.value<float>("cell_size", 1.0f); // metres per cell
	const float domain_min_x = cfg.value<float>("domain_min_x", 0.0f);
	const float domain_min_y = cfg.value<float>("domain_min_y", 0.0f);
	const float domain_min_z = cfg.value<float>("domain_min_z", 0.0f);

	// ---- flow ----------------------------------------------------------------
	const float si_ux = cfg.value<float>("velocity_x", 0.0f);
	const float si_uy = cfg.value<float>("velocity_y", 0.0f);
	const float si_uz = cfg.value<float>("velocity_z", 0.0f);
	const float si_nu = cfg.value<float>("kinematic_viscosity", 1.5E-5f);
	const float si_rho = cfg.value<float>("air_density", 1.225f);
	const uint profile = cfg.value<uint>("inflow_profile", 0u); // 0 uniform, 1 log-law ABL
	const float reference_height = cfg.value<float>("reference_height", 10.0f);
	const float roughness_z0 = cfg.value<float>("roughness_z0", 0.03f);
	const bool ground_solid = cfg.value<bool>("ground_solid", true);
	const float lbm_u = cfg.value<float>("lattice_velocity", 0.075f); // Mach-safe lattice speed

	// ---- run control ---------------------------------------------------------
	const float end_time = cfg.value<float>("end_time", 0.0f); // seconds, 0 = until stopped
	const ulong max_steps = cfg.value<ulong>("max_steps", 0ull);
	const string stop_file = case_directory + "/" + cfg.value<string>("stop_file", string("stop.txt"));

	// ---- live output ---------------------------------------------------------
	const bool live = cfg.value<bool>("live_enabled", true);
	const float live_interval_ms = cfg.value<float>("live_interval_ms", 125.0f);
	const uint stride = cfg.value<uint>("live_downsample", 1u) < 1u ? 1u : cfg.value<uint>("live_downsample", 1u);
	const uint live_keep = cfg.value<uint>("live_keep", 4u) < 1u ? 1u : cfg.value<uint>("live_keep", 4u);
	const bool live_solid = cfg.value<bool>("live_solid", true);
	const bool live_pressure = cfg.value<bool>("live_pressure", false);
	const string live_directory = case_directory + "/" + cfg.value<string>("live_dir", string("live"));
	const string export_directory = case_directory + "/export";

	// ---- geometry ------------------------------------------------------------
	const string geometry_file = cfg.value<string>("geometry", string("geometry.stl"));
	const string geometry_path = case_directory + "/" + geometry_file;

	const float si_u = fmax(sqrt(si_ux * si_ux + si_uy * si_uy + si_uz * si_uz), 0.01f);

	// One lattice cell is si_dx metres and the free-stream is lbm_u lattice units,
	// which fixes the time step: 1 step = lbm_u*si_dx/si_u seconds.
	units.set_m_kg_s(1.0f, lbm_u, 1.0f, si_dx, si_u, si_rho);
	const float nu = units.nu(si_nu);

	LBM lbm(Nx, Ny, Nz, nu);

	// Voxelise the scene. The STL is exported in model units, so scaling by 1/dx and
	// shifting by the domain origin lands every triangle on its exact lattice cell
	// (lattice coordinates are cell indices; cell i spans [i-0.5, i+0.5]).
	//
	// The three epsilons are not cosmetic. Voxelisation casts a ray from every cell
	// centre and counts triangle crossings, and the crossing test treats a hit exactly
	// on a shared triangle edge as belonging to both triangles. An axis-aligned box —
	// which is what most buildings are — has its top and bottom quads split along a
	// diagonal, and if the box is square that diagonal runs straight through a line of
	// cell centres: those cells count two crossings instead of one and come out hollow,
	// slicing a slot through the building. Nudging the scene by a different fraction of
	// a cell on each axis (a few centimetres at any sane resolution, far below one
	// voxel) means no ray can land on an edge.
	if(aerogh_file_exists(geometry_path)) {
		const float scale = 1.0f / si_dx;
		const float3 offset = float3(
			-domain_min_x * scale - 0.5f + 0.0137f,
			-domain_min_y * scale - 0.5f + 0.0091f,
			-domain_min_z * scale - 0.5f + 0.0113f);
		Mesh* mesh = read_stl(geometry_path, scale, float3x3(1.0f), offset);
		lbm.voxelize_mesh_on_device(mesh, TYPE_S);
		delete mesh;
	} else {
		aerogh_print("AEROGH WARNING message=no geometry.stl, running an empty domain");
	}

	// Initial and boundary conditions: uniform or log-law inflow everywhere, the box
	// faces as equilibrium boundaries (open wind tunnel), optional solid ground.
	// voxelize_mesh_on_device() copies the solid flags back to the host before the
	// simulation is initialised, so lbm.flags already knows about the geometry here.
	const float ux = units.u(si_ux), uy = units.u(si_uy), uz = units.u(si_uz);
	const float reference_cells = fmax(units.x(reference_height), 1.0f);
	const float z0_cells = fmax(units.x(roughness_z0), 1E-4f);
	parallel_for(lbm.get_N(), [&](ulong n) {
		uint x = 0u, y = 0u, z = 0u;
		lbm.coordinates(n, x, y, z);

		float profile_scale = 1.0f;
		if(profile == 1u) { // log law normalised so u(reference_height) = free stream
			const float height = fmax((float)z + 0.5f, 1.0f);
			profile_scale = fmax(log(height / z0_cells) / log(reference_cells / z0_cells), 0.0f);
		}

		if((lbm.flags[n] & TYPE_S) == 0u) {
			lbm.u.x[n] = ux * profile_scale;
			lbm.u.y[n] = uy * profile_scale;
			lbm.u.z[n] = uz * profile_scale;
		}

		if(ground_solid && z == 0u) {
			lbm.flags[n] = TYPE_S; // no-slip ground plane
		} else if(x == 0u || x == Nx - 1u || y == 0u || y == Ny - 1u || z == 0u || z == Nz - 1u) {
			lbm.flags[n] = TYPE_E; // open boundary: hold the free-stream state
		}
	});

	// ---- prepare frame export -----------------------------------------------
	create_folder(live_directory + "/");
	create_folder(export_directory + "/");
	aerogh_delete(stop_file);

	AeroGhFrame frame;
	frame.nx = (Nx + stride - 1u) / stride;
	frame.ny = (Ny + stride - 1u) / stride;
	frame.nz = (Nz + stride - 1u) / stride;
	frame.spacing = si_dx * (float)stride;
	frame.origin[0] = domain_min_x + 0.5f * si_dx;
	frame.origin[1] = domain_min_y + 0.5f * si_dx;
	frame.origin[2] = domain_min_z + 0.5f * si_dx;
	frame.with_solid = live_solid;
	frame.with_pressure = live_pressure;
	frame.allocate();

	if(live_solid) { // the solid set is fixed for the whole run, so sample it once
		for(uint ez = 0u; ez < frame.nz; ez++) {
			for(uint ey = 0u; ey < frame.ny; ey++) {
				for(uint ex = 0u; ex < frame.nx; ex++) {
					const ulong source = lbm.index(min(ex * stride, Nx - 1u), min(ey * stride, Ny - 1u), min(ez * stride, Nz - 1u));
					frame.solid[(ulong)ex + (ulong)frame.nx * ((ulong)ey + (ulong)frame.ny * (ulong)ez)] =
						(unsigned char)((lbm.flags[source] & TYPE_S) ? 1u : 0u);
				}
			}
		}
	}

	lbm.run(0u); // compile kernels, upload fields and initialise before reporting ready

	const ulong total_steps = end_time > 0.0f ? units.t(end_time) : (max_steps > 0ull ? max_steps : max_ulong);

	aerogh_print("AEROGH READY nx=" + to_string(Nx) + " ny=" + to_string(Ny) + " nz=" + to_string(Nz)
		+ " cells=" + to_string(lbm.get_N())
		+ " dx=" + to_string(si_dx, 4u)
		+ " dt=" + to_string(units.si_t(1ull), 8u)
		+ " tau=" + to_string(lbm.get_tau(), 4u)
		+ " export=" + to_string(frame.nx) + "x" + to_string(frame.ny) + "x" + to_string(frame.nz));

	// ---- main loop -----------------------------------------------------------
	uint frame_index = 0u;
	ulong steps_per_batch = 8ull; // adapts below to hit the requested frame interval
	bool stopped = false;

	while(!stopped) {
		if(aerogh_file_exists(stop_file)) { stopped = true; break; }
		if(lbm.get_t() >= total_steps) break;

		const ulong remaining = total_steps - lbm.get_t();
		const ulong batch = steps_per_batch < remaining ? steps_per_batch : remaining;
		const auto t0 = std::chrono::steady_clock::now();
		lbm.run(batch, total_steps);
		const double batch_seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - t0).count();

		float u_max = 0.0f;
		double u_sum = 0.0;
		ulong fluid_samples = 0ull;

		if(live) {
			lbm.u.read_from_device();
			if(live_pressure) lbm.rho.read_from_device();

			for(uint ez = 0u; ez < frame.nz; ez++) {
				for(uint ey = 0u; ey < frame.ny; ey++) {
					for(uint ex = 0u; ex < frame.nx; ex++) {
						const ulong source = lbm.index(min(ex * stride, Nx - 1u), min(ey * stride, Ny - 1u), min(ez * stride, Nz - 1u));
						const ulong target = (ulong)ex + (ulong)frame.nx * ((ulong)ey + (ulong)frame.ny * (ulong)ez);
						const float vx = units.si_u(lbm.u.x[source]);
						const float vy = units.si_u(lbm.u.y[source]);
						const float vz = units.si_u(lbm.u.z[source]);
						frame.velocity[3ull * target + 0ull] = vx;
						frame.velocity[3ull * target + 1ull] = vy;
						frame.velocity[3ull * target + 2ull] = vz;
						if(live_pressure) frame.pressure[target] = units.si_p(units.p_from_rho(lbm.rho[source]));
						const float speed = sqrt(vx * vx + vy * vy + vz * vz);
						if(!(frame.with_solid && frame.solid[target] != 0u)) {
							if(speed > u_max) u_max = speed;
							u_sum += (double)speed;
							fluid_samples++;
						}
					}
				}
			}

			frame.u_max = u_max;
			frame.u_mean = fluid_samples > 0ull ? (float)(u_sum / (double)fluid_samples) : 0.0f;

			const string frame_path = aerogh_frame_name(live_directory, frame_index);
			if(frame.write(frame_path, (uint)lbm.get_t(), units.si_t(lbm.get_t()))) {
				if(frame_index >= live_keep) aerogh_delete(aerogh_frame_name(live_directory, frame_index - live_keep));
				frame_index++;
			}
		}

		const double mlups = batch_seconds > 0.0 ? (double)lbm.get_N() * (double)batch * 1E-6 / batch_seconds : 0.0;
		aerogh_print("AEROGH STEP step=" + to_string(lbm.get_t())
			+ " time=" + to_string(units.si_t(lbm.get_t()), 5u)
			+ " mlups=" + to_string((float)mlups, 1u)
			+ " umax=" + to_string(frame.u_max, 3u)
			+ " frames=" + to_string(frame_index));

		// Keep one batch close to the requested frame interval: too short and the
		// export dominates, too long and the viewport stutters.
		if(batch_seconds > 0.0) {
			const double target_seconds = (double)live_interval_ms * 1E-3;
			const double scaled = (double)batch * target_seconds / batch_seconds;
			steps_per_batch = (ulong)fmax(1.0, fmin(scaled, 100000.0));
		}
	}

	// ---- final state ---------------------------------------------------------
	if(live) {
		frame.write(export_directory + "/final.afx", (uint)lbm.get_t(), units.si_t(lbm.get_t()));
	}

	std::ofstream summary(export_directory + "/summary.txt", std::ios::out);
	if(summary.good()) {
		summary << "steps = " << lbm.get_t() << "\n";
		summary << "time = " << units.si_t(lbm.get_t()) << "\n";
		summary << "frames = " << frame_index << "\n";
		summary << "stopped = " << (stopped ? 1 : 0) << "\n";
		summary.close();
	}

	aerogh_print(string("AEROGH DONE steps=") + to_string(lbm.get_t())
		+ " time=" + to_string(units.si_t(lbm.get_t()), 5u)
		+ " stopped=" + to_string((uint)(stopped ? 1u : 0u)));
}
