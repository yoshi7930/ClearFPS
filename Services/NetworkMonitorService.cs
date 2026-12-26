using System.Diagnostics;
using System.Net.NetworkInformation;

namespace ClearFPS.Services;

/// <summary>
/// OS標準の NetworkInterface API を用いた完全読み取り専用のネットワーク監視サービス
/// リアルタイム通信速度（下り/上り）と Wi-Fi リンク速度を取得する
/// </summary>
public sealed class NetworkMonitorService
{
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private long _lastBytesReceived = -1;
    private long _lastBytesSent = -1;
    private double _lastSampleSeconds;

    public (double DownloadBps, double UploadBps, bool HasSpeed, double? WifiLinkMbps, string AdapterName) Update()
    {
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces();

            long totalReceived = 0;
            long totalSent = 0;
            double? wifiLinkMbps = null;
            string adapterName = string.Empty;
            bool foundActive = false;

            foreach (var ni in interfaces)
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                // 仮想・疑似アダプタを簡易除外
                string desc = ni.Description;
                if (desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Pseudo", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    var stats = ni.GetIPStatistics();
                    totalReceived += stats.BytesReceived;
                    totalSent += stats.BytesSent;
                    foundActive = true;

                    bool isWifi = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                                  ni.Name.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) ||
                                  desc.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) ||
                                  desc.Contains("Wireless", StringComparison.OrdinalIgnoreCase);

                    if (isWifi && ni.Speed > 0)
                    {
                        double mbps = ni.Speed / 1_000_000.0;
                        if (!wifiLinkMbps.HasValue || mbps > wifiLinkMbps.Value)
                        {
                            wifiLinkMbps = Math.Round(mbps, 0);
                            adapterName = ni.Name;
                        }
                    }
                    else if (string.IsNullOrEmpty(adapterName))
                    {
                        adapterName = ni.Name;
                    }
                }
                catch
                {
                    // 個別アダプタ読み取り失敗時はスキップ
                }
            }

            if (!foundActive)
            {
                return (0, 0, false, null, "未接続");
            }

            double nowSec = _stopwatch.Elapsed.TotalSeconds;
            if (_lastBytesReceived < 0)
            {
                _lastBytesReceived = totalReceived;
                _lastBytesSent = totalSent;
                _lastSampleSeconds = nowSec;
                return (0, 0, true, wifiLinkMbps, adapterName);
            }

            double elapsed = Math.Max(nowSec - _lastSampleSeconds, 0.1);
            long diffRx = Math.Max(0, totalReceived - _lastBytesReceived);
            long diffTx = Math.Max(0, totalSent - _lastBytesSent);

            _lastBytesReceived = totalReceived;
            _lastBytesSent = totalSent;
            _lastSampleSeconds = nowSec;

            // bits per second (bps) へ変換
            double downBps = (diffRx * 8.0) / elapsed;
            double upBps = (diffTx * 8.0) / elapsed;

            return (downBps, upBps, true, wifiLinkMbps, adapterName);
        }
        catch
        {
            return (0, 0, false, null, "取得不可");
        }
    }

    /// <summary>bps を Mbps / Kbps の見やすい文字列に整形する</summary>
    public static string FormatBitrate(double bps)
    {
        if (bps >= 1_000_000.0)
        {
            return $"{bps / 1_000_000.0:0.0}M";
        }

        if (bps >= 1_000.0)
        {
            return $"{bps / 1_000.0:0}K";
        }

        return "0K";
    }
}
