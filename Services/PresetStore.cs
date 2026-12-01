using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using LogiGroupManager.Interop;
using Microsoft.Win32;

namespace LogiGroupManager.Services;

[DataContract]
public sealed class CameraPreset
{
    [DataMember] public int Slot { get; set; }
    [DataMember] public string Title { get; set; } = string.Empty;
    [DataMember] public bool HasSavedData { get; set; }
    [DataMember] public int PowerLineFrequency { get; set; } = (int)PowerLineFreqValue.Hz50;

    [DataMember] public int? Pan { get; set; }
    [DataMember] public int? Tilt { get; set; }
    [DataMember] public int? RelPanMs { get; set; }
    [DataMember] public int? RelTiltMs { get; set; }
    [DataMember] public int? Zoom { get; set; }
    [DataMember] public int? Focus { get; set; }
    [DataMember] public bool FocusAuto { get; set; } = true;

    [DataMember] public int? Exposure { get; set; }
    [DataMember] public bool ExposureAuto { get; set; } = true;
    [DataMember] public int? Brightness { get; set; }
    [DataMember] public int? Contrast { get; set; }
    [DataMember] public int? Saturation { get; set; }
    [DataMember] public int? Sharpness { get; set; }
    [DataMember] public int? WhiteBalance { get; set; }
    [DataMember] public bool WhiteBalanceAuto { get; set; } = true;
    [DataMember] public int? Backlight { get; set; }
    [DataMember] public int? Gain { get; set; }
}

[DataContract]
public sealed class AppConfigData
{
    [DataMember] public string LastCameraPath { get; set; } = string.Empty;
    [DataMember] public string LastCameraName { get; set; } = string.Empty;
    [DataMember] public int PreferredPowerLineHz { get; set; } = (int)PowerLineFreqValue.Hz50;
    [DataMember] public string LastMicId { get; set; } = string.Empty;
    [DataMember] public string LastSpeakerId { get; set; } = string.Empty;
    [DataMember] public List<CameraPreset> Presets { get; set; } = new();
}

public static class PresetStore
{
    private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "LogiGroupManager_AntiFlicker";

    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LogiGroupManager");

    private static readonly string ConfigFile = Path.Combine(ConfigDir, "config.json");

    public static AppConfigData Load()
    {
        try
        {
            if (File.Exists(ConfigFile))
            {
                byte[] bytes = File.ReadAllBytes(ConfigFile);
                using var ms = new MemoryStream(bytes);
                var serializer = new DataContractJsonSerializer(typeof(AppConfigData));
                if (serializer.ReadObject(ms) is AppConfigData data)
                {
                    EnsureDefaultPresets(data);
                    return data;
                }
            }
        }
        catch
        {
            // Fallback to defaults if corrupted
        }

        var fresh = new AppConfigData();
        EnsureDefaultPresets(fresh);
        return fresh;
    }

    public static void Save(AppConfigData data)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            using var ms = new MemoryStream();
            var serializer = new DataContractJsonSerializer(typeof(AppConfigData));
            serializer.WriteObject(ms, data);
            File.WriteAllText(ConfigFile, Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8);
        }
        catch
        {
            // Ignore write lock errors
        }
    }

    private static void EnsureDefaultPresets(AppConfigData data)
    {
        string[] defaultNames =
        {
            "มุมกว้างทั้งห้อง",
            "หัวโต๊ะประธาน",
            "กระดานไวท์บอร์ด",
            "ฝั่งซ้ายของโต๊ะ",
            "ฝั่งขวาของโต๊ะ"
        };

        if (data.Presets == null)
            data.Presets = new List<CameraPreset>();

        for (int i = 1; i <= 5; i++)
        {
            if (!data.Presets.Exists(p => p.Slot == i))
            {
                data.Presets.Add(new CameraPreset
                {
                    Slot = i,
                    Title = defaultNames[i - 1],
                    HasSavedData = false,
                    PowerLineFrequency = (int)PowerLineFreqValue.Hz50
                });
            }
        }
        data.Presets.Sort((a, b) => a.Slot.CompareTo(b.Slot));
    }

    public static bool IsAutoApplyStartupEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, writable: false);
            return key?.GetValue(RunValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetAutoApplyStartup(bool enable)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, writable: true);
            if (key == null) return false;

            if (enable)
            {
                string exePath = Assembly.GetExecutingAssembly().Location;
                key.SetValue(RunValueName, $"\"{exePath}\" --apply-startup");
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
