using System.Diagnostics;
using System.Text.Json;
using System.Windows.Forms;

namespace LumeConsole.Services;

public sealed class HandheldStatusDto
{
    public bool AutoDetected { get; set; }
    public bool Enabled { get; set; }
    public string DeviceName { get; set; } = "PC Desktop";
    public string DeviceFamily { get; set; } = "desktop"; // legion_go | rog_ally | steam_deck | msi_claw | handheld | laptop | desktop
    public bool HasBattery { get; set; }
    public int BatteryPercent { get; set; } = 100;
    public bool IsCharging { get; set; }
    public string PowerProfile { get; set; } = "balanced"; // eco | balanced | turbo
    public bool ReducedBlurOnBattery { get; set; } = true;
}

/// <summary>
/// Auto-detects Windows gaming handhelds (Lenovo Legion Go, ASUS ROG Ally / Ally X, Steam Deck, MSI Claw,
/// Ayaneo, GPD, OneXPlayer) and provides handheld-specific battery telemetry, Windows power/TDP profiles
/// (Eco / Balanced / Turbo), touch/small-screen UI optimization and battery-saving compositor mode.
/// </summary>
public sealed class HandheldOptimizerService
{
    private static readonly Guid SchemePowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid SchemeBalanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid SchemeHighPerf = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    private bool _autoDetected;
    private string _deviceName = "PC Desktop";
    private string _deviceFamily = "desktop";
    private string _powerProfile = "balanced";
    private bool _userEnabled;
    private bool _userOverride;

    public HandheldOptimizerService(SystemInfoService sysInfo)
    {
        DetectHardware(sysInfo);
    }

    private void DetectHardware(SystemInfoService sysInfo)
    {
        try
        {
            var cached = sysInfo.LoadCachedOrQuick();
            var combined = $"{cached.Board} {cached.Cpu} {cached.Gpu}".ToUpperInvariant();

            if (combined.Contains("LEGION GO") || combined.Contains("83E1") || combined.Contains("8APU1"))
            {
                _autoDetected = true;
                _deviceFamily = "legion_go";
                _deviceName = "Lenovo Legion Go";
                return;
            }
            if (combined.Contains("ROG ALLY") || combined.Contains("RC71L") || combined.Contains("RC72LA"))
            {
                _autoDetected = true;
                _deviceFamily = "rog_ally";
                _deviceName = combined.Contains("RC72LA") ? "ASUS ROG Ally X" : "ASUS ROG Ally";
                return;
            }
            if (combined.Contains("JUPITER") || combined.Contains("GALILEO") || combined.Contains("STEAM DECK") || combined.Contains("CUSTOM APU 0405"))
            {
                _autoDetected = true;
                _deviceFamily = "steam_deck";
                _deviceName = "Steam Deck (Windows)";
                return;
            }
            if (combined.Contains("CLAW") && combined.Contains("MSI"))
            {
                _autoDetected = true;
                _deviceFamily = "msi_claw";
                _deviceName = "MSI Claw";
                return;
            }
            if (combined.Contains("AYANEO") || combined.Contains("GPD WIN") || combined.Contains("ONEXPLAYER") ||
                combined.Contains("RYZEN Z1") || combined.Contains("RYZEN Z2"))
            {
                _autoDetected = true;
                _deviceFamily = "handheld";
                _deviceName = combined.Contains("Z1") ? "PC Portátil (Ryzen Z1)" : "PC Portátil Gamer";
                return;
            }

            var ps = SystemInformation.PowerStatus;
            if ((ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 &&
                ps.BatteryChargeStatus != BatteryChargeStatus.Unknown)
            {
                _deviceFamily = "laptop";
                _deviceName = "Notebook / Portátil";
            }
        }
        catch { }
    }

    public void ApplyPreference(bool? userModeEnabled, string? savedProfile)
    {
        if (userModeEnabled.HasValue)
        {
            _userOverride = true;
            _userEnabled = userModeEnabled.Value;
        }
        if (!string.IsNullOrWhiteSpace(savedProfile))
            _powerProfile = savedProfile;
    }

    public HandheldStatusDto GetStatus()
    {
        bool hasBattery = false;
        int pct = 100;
        bool charging = true;
        try
        {
            var ps = SystemInformation.PowerStatus;
            hasBattery = (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 &&
                         ps.BatteryChargeStatus != BatteryChargeStatus.Unknown;
            if (hasBattery)
            {
                pct = Math.Clamp((int)Math.Round(ps.BatteryLifePercent * 100), 0, 100);
                charging = ps.PowerLineStatus == PowerLineStatus.Online;
            }
        }
        catch { }

        bool active = _userOverride ? _userEnabled : _autoDetected;
        return new HandheldStatusDto
        {
            AutoDetected = _autoDetected,
            Enabled = active,
            DeviceName = _deviceName,
            DeviceFamily = _deviceFamily,
            HasBattery = hasBattery,
            BatteryPercent = pct,
            IsCharging = charging,
            PowerProfile = _powerProfile,
            ReducedBlurOnBattery = active && hasBattery && !charging
        };
    }

    public async Task<(bool Ok, string Message, HandheldStatusDto Status)> SetPowerProfileAsync(string profile)
    {
        profile = (profile ?? "balanced").Trim().ToLowerInvariant();
        Guid target = profile switch
        {
            "eco" => SchemePowerSaver,
            "turbo" => SchemeHighPerf,
            _ => SchemeBalanced
        };

        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "powercfg.exe",
                Arguments = $"/setactive {target}",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (p != null) await p.WaitForExitAsync();

            _powerProfile = profile;
            string label = profile switch
            {
                "eco" => "Economia de Bateria (Silencioso / Máx. Autonomia)",
                "turbo" => "Turbo / Alto Desempenho (Máximo FPS)",
                _ => "Equilibrado (Padrão Portátil)"
            };
            return (true, $"Perfil de energia aplicado: {label}", GetStatus());
        }
        catch (Exception ex)
        {
            return (false, $"Não foi possível alterar o perfil de energia: {ex.Message}", GetStatus());
        }
    }
}
