using LibreHardwareMonitor.Hardware;

namespace ClearFPS.Services;

/// <summary>
/// LibreHardwareMonitorLib を用いて NVIDIA / AMD / Intel の GPU 温度を取得するサービス
/// GPUセンサーのみを有効化し、パフォーマンス負荷とシステム影響を最小化
/// </summary>
public sealed class HardwareMonitorService : IDisposable
{
    private readonly object _lock = new();
    private Computer? _computer;
    private bool _disposed;

    public string DetectedGpuName { get; private set; } = "未検出";
    public float? LastTemperatureC { get; private set; }
    public bool IsAvailable { get; private set; }

    public HardwareMonitorService()
    {
        Initialize();
    }

    private void Initialize()
    {
        try
        {
            _computer = new Computer
            {
                IsGpuEnabled = true,
                IsCpuEnabled = false,
                IsMotherboardEnabled = false,
                IsMemoryEnabled = false,
                IsStorageEnabled = false,
                IsNetworkEnabled = false,
                IsControllerEnabled = false,
                IsPsuEnabled = false,
                IsBatteryEnabled = false
            };

            _computer.Open();
            IsAvailable = true;
            Update();
        }
        catch
        {
            IsAvailable = false;
            DetectedGpuName = "取得不可";
        }
    }

    /// <summary>GPU温度を更新して取得する</summary>
    public (float? TemperatureC, string GpuName) Update()
    {
        lock (_lock)
        {
            if (_disposed || _computer is null || !IsAvailable)
            {
                return (null, DetectedGpuName);
            }

            try
            {
                float? bestTemp = null;
                string bestGpuName = "未検出";
                float bestScore = -1f;

                foreach (var hardware in _computer.Hardware)
                {
                    if (hardware.HardwareType is not (HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel))
                    {
                        continue;
                    }

                    hardware.Update();

                    float? coreTemp = null;
                    float gpuLoad = 0f;

                    foreach (var sensor in hardware.Sensors)
                    {
                        if (sensor.SensorType == SensorType.Temperature && sensor.Value.HasValue)
                        {
                            // GPU Core を最優先、なければ最初に見つかった温度センサーを使用
                            if (sensor.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                            {
                                coreTemp = sensor.Value.Value;
                            }
                            else coreTemp ??= sensor.Value.Value;
                        }
                        else if (sensor.SensorType == SensorType.Load &&
                                 sensor.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) &&
                                 sensor.Value.HasValue)
                        {
                            gpuLoad = sensor.Value.Value;
                        }
                    }

                    if (coreTemp.HasValue)
                    {
                        // マルチGPU環境ではディスクリートGPU・高負荷GPUを優先
                        float priority = hardware.HardwareType == HardwareType.GpuIntel ? 0f : 50f;
                        float score = priority + gpuLoad;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestTemp = coreTemp.Value;
                            bestGpuName = hardware.Name;
                        }
                    }
                    else if (bestGpuName == "未検出")
                    {
                        bestGpuName = hardware.Name;
                    }
                }

                LastTemperatureC = bestTemp;
                DetectedGpuName = bestGpuName;
                return (bestTemp, bestGpuName);
            }
            catch
            {
                return (LastTemperatureC, DetectedGpuName);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                _computer?.Close();
            }
            catch
            {
                // 終了時例外は無視
            }
            finally
            {
                _computer = null;
            }
        }
    }
}
