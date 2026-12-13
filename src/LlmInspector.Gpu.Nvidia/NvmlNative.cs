using System.Runtime.InteropServices;

namespace LlmInspector.Gpu.Nvidia;

internal static unsafe class NvmlNative
{
    public const int NVML_SUCCESS = 0;
    public const int NVML_ERROR_INSUFFICIENT_SIZE = 7;
    public const int NVML_TEMPERATURE_GPU = 0;
    public const int NVML_CLOCK_GRAPHICS = 0;
    public const int NVML_CLOCK_MEM = 2;
    public const int NVML_PCIE_UTIL_TX_BYTES = 0;
    public const int NVML_PCIE_UTIL_RX_BYTES = 1;
    public const ulong NVML_VALUE_NOT_AVAILABLE = ulong.MaxValue;

    [StructLayout(LayoutKind.Sequential)]
    public struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NvmlProcessInfo
    {
        public uint Pid;
        public ulong UsedGpuMemory;
        public uint GpuInstanceId;
        public uint ComputeInstanceId;
    }

    private static IntPtr _libraryHandle;
    private static readonly object LoadLock = new();

    public static delegate* unmanaged[Cdecl]<int> InitV2 { get; private set; }
    public static delegate* unmanaged[Cdecl]<int> Shutdown { get; private set; }
    public static delegate* unmanaged[Cdecl]<uint*, int> DeviceGetCountV2 { get; private set; }
    public static delegate* unmanaged[Cdecl]<uint, IntPtr*, int> DeviceGetHandleByIndexV2 { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int> DeviceGetName { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int> DeviceGetUUID { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, NvmlUtilization*, int> DeviceGetUtilizationRates { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, NvmlMemory*, int> DeviceGetMemoryInfo { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int> DeviceGetTemperature { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, uint*, int> DeviceGetPowerUsage { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, uint*, int> DeviceGetEnforcedPowerLimit { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int> DeviceGetClockInfo { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int> DeviceGetPcieThroughput { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, uint*, int> DeviceGetCurrPcieLinkGeneration { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, uint*, int> DeviceGetCurrPcieLinkWidth { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, uint*, int> DeviceGetFanSpeed { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, uint*, NvmlProcessInfo*, int> DeviceGetComputeRunningProcessesV3 { get; private set; }
    public static delegate* unmanaged[Cdecl]<IntPtr, uint*, NvmlProcessInfo*, int> DeviceGetGraphicsRunningProcessesV3 { get; private set; }

    public static bool TryLoad()
    {
        lock (LoadLock)
        {
            if (_libraryHandle != IntPtr.Zero)
            {
                return true;
            }

            string[] candidates = OperatingSystem.IsWindows()
                ? [
                    "nvml.dll",
                    @"C:\Windows\System32\nvml.dll",
                    @"C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll"
                ]
                : ["libnvidia-ml.so.1", "libnvidia-ml.so"];

            foreach (string path in candidates)
            {
                if (NativeLibrary.TryLoad(path, out IntPtr handle))
                {
                    _libraryHandle = handle;
                    break;
                }
            }

            if (_libraryHandle == IntPtr.Zero)
            {
                return false;
            }

            InitV2 = (delegate* unmanaged[Cdecl]<int>)GetExport("nvmlInit_v2");
            Shutdown = (delegate* unmanaged[Cdecl]<int>)GetExport("nvmlShutdown");
            DeviceGetCountV2 = (delegate* unmanaged[Cdecl]<uint*, int>)GetExport("nvmlDeviceGetCount_v2");
            DeviceGetHandleByIndexV2 = (delegate* unmanaged[Cdecl]<uint, IntPtr*, int>)GetExport("nvmlDeviceGetHandleByIndex_v2");
            DeviceGetName = (delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int>)GetExport("nvmlDeviceGetName");
            DeviceGetUUID = (delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int>)GetExport("nvmlDeviceGetUUID");
            DeviceGetUtilizationRates = (delegate* unmanaged[Cdecl]<IntPtr, NvmlUtilization*, int>)GetExport("nvmlDeviceGetUtilizationRates");
            DeviceGetMemoryInfo = (delegate* unmanaged[Cdecl]<IntPtr, NvmlMemory*, int>)GetExport("nvmlDeviceGetMemoryInfo");
            DeviceGetTemperature = (delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int>)GetExport("nvmlDeviceGetTemperature");
            DeviceGetPowerUsage = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)GetExport("nvmlDeviceGetPowerUsage");
            DeviceGetEnforcedPowerLimit = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)GetExport("nvmlDeviceGetEnforcedPowerLimit");
            DeviceGetClockInfo = (delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int>)GetExport("nvmlDeviceGetClockInfo");
            DeviceGetPcieThroughput = (delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int>)GetExport("nvmlDeviceGetPcieThroughput");
            DeviceGetCurrPcieLinkGeneration = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)GetExport("nvmlDeviceGetCurrPcieLinkGeneration");
            DeviceGetCurrPcieLinkWidth = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)GetExport("nvmlDeviceGetCurrPcieLinkWidth");
            DeviceGetFanSpeed = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)GetExport("nvmlDeviceGetFanSpeed");
            DeviceGetComputeRunningProcessesV3 = (delegate* unmanaged[Cdecl]<IntPtr, uint*, NvmlProcessInfo*, int>)GetExport("nvmlDeviceGetComputeRunningProcesses_v3");
            DeviceGetGraphicsRunningProcessesV3 = (delegate* unmanaged[Cdecl]<IntPtr, uint*, NvmlProcessInfo*, int>)GetExport("nvmlDeviceGetGraphicsRunningProcesses_v3");

            return InitV2 != null && Shutdown != null && DeviceGetCountV2 != null && DeviceGetHandleByIndexV2 != null;
        }
    }

    private static IntPtr GetExport(string name) =>
        NativeLibrary.TryGetExport(_libraryHandle, name, out IntPtr addr) ? addr : IntPtr.Zero;
}
