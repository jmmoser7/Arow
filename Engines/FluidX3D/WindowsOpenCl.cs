using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// Asks the Windows OpenCL loader what it can see.
    ///
    /// On Unix the toolchain answers this by running clinfo, which is a separate package the
    /// user may not have installed. Windows has no equivalent to install and no equivalent to
    /// miss: the loader sits at a known name, put there by the GPU driver, and listing devices
    /// takes the first two calls in the API. Asking it directly is both cheaper than shipping a
    /// probe program and more honest than inferring device presence from a driver version.
    /// </summary>
    internal static class WindowsOpenCl
    {
        private const uint PlatformName = 0x0902;
        private const uint DeviceName = 0x102B;
        private const ulong DeviceTypeAll = 0xFFFFFFFF;

        private const int Success = 0;

        [DllImport("OpenCL.dll")]
        private static extern int clGetPlatformIDs(uint count, [Out] IntPtr[] platforms, out uint found);

        [DllImport("OpenCL.dll")]
        private static extern int clGetPlatformInfo(
            IntPtr platform, uint parameter, IntPtr size, StringBuilder value, out IntPtr written);

        [DllImport("OpenCL.dll")]
        private static extern int clGetDeviceIDs(
            IntPtr platform, ulong type, uint count, [Out] IntPtr[] devices, out uint found);

        [DllImport("OpenCL.dll")]
        private static extern int clGetDeviceInfo(
            IntPtr device, uint parameter, IntPtr size, StringBuilder value, out IntPtr written);

        /// <summary>
        /// Every device the loader reports, each as "platform - device".
        ///
        /// An empty list and a null are different answers to different questions: empty means
        /// the loader ran and has nothing registered, which a driver install fixes, while null
        /// means there is no loader to ask, which means no OpenCL at all. They need different
        /// advice, so they are not collapsed into one.
        /// </summary>
        public static List<string> TryListDevices()
        {
            try
            {
                var devices = new List<string>();

                var platforms = new IntPtr[16];
                if (clGetPlatformIDs((uint)platforms.Length, platforms, out var platformCount) != Success)
                    return devices;

                for (var p = 0; p < Math.Min((int)platformCount, platforms.Length); p++)
                {
                    var platformLabel = Describe(size => 
                    {
                        var value = new StringBuilder(size);
                        var code = clGetPlatformInfo(platforms[p], PlatformName, (IntPtr)size, value, out _);
                        return code == Success ? value.ToString() : null;
                    }) ?? "OpenCL platform";

                    var handles = new IntPtr[16];
                    if (clGetDeviceIDs(platforms[p], DeviceTypeAll, (uint)handles.Length, handles, out var deviceCount) != Success)
                        continue;

                    for (var d = 0; d < Math.Min((int)deviceCount, handles.Length); d++)
                    {
                        var handle = handles[d];
                        var deviceLabel = Describe(size =>
                        {
                            var value = new StringBuilder(size);
                            var code = clGetDeviceInfo(handle, DeviceName, (IntPtr)size, value, out _);
                            return code == Success ? value.ToString() : null;
                        });

                        if (!string.IsNullOrWhiteSpace(deviceLabel))
                            devices.Add($"{platformLabel} - {deviceLabel.Trim()}");
                    }
                }

                return devices;
            }
            catch (DllNotFoundException)
            {
                return null;
            }
            catch (EntryPointNotFoundException)
            {
                return null;
            }
            catch (BadImageFormatException)
            {
                return null;
            }
        }

        private static string Describe(Func<int, string> read)
        {
            var text = read(1024);
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
    }
}
