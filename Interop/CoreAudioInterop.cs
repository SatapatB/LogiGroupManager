using System;
using System.Collections.Generic;
using System.Media;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace LogiGroupManager.Interop;

public enum AudioFlow
{
    Render = 0,  // Speakers
    Capture = 1  // Microphones
}

public sealed class AudioEndpointInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public AudioFlow Flow { get; set; }
    public bool IsDefault { get; set; }
    public bool IsLogitechGroup =>
        Name.IndexOf("GROUP", StringComparison.OrdinalIgnoreCase) >= 0 ||
        Name.IndexOf("Logi", StringComparison.OrdinalIgnoreCase) >= 0 ||
        Name.IndexOf("Echo Cancelling Speakerphone", StringComparison.OrdinalIgnoreCase) >= 0;

    public override string ToString()
    {
        string prefix = IsLogitechGroup ? "★ " : string.Empty;
        string suffix = IsDefault ? " (ค่าเริ่มต้น)" : string.Empty;
        return $"{prefix}{Name}{suffix}";
    }
}

#region CoreAudio COM Interop

[StructLayout(LayoutKind.Sequential)]
internal struct PROPERTYKEY
{
    public Guid fmtid;
    public uint pid;
}

[StructLayout(LayoutKind.Explicit)]
internal struct PROPVARIANT
{
    [FieldOffset(0)] public ushort vt;
    [FieldOffset(8)] public IntPtr pwszVal;
}

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint cProps);
    [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
    [PreserveSig] int GetValue([In] ref PROPERTYKEY key, out PROPVARIANT pv);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate([In] ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);
    [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore? ppProperties);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
    [PreserveSig] int GetState(out uint pdwState);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint pcDevices);
    [PreserveSig] int Item(uint nDevice, out IMMDevice? ppDevice);
}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection? ppDevices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? ppEndpoint);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice? ppDevice);
    [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
    [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
    [PreserveSig] int GetChannelCount(out uint pnChannelCount);
    [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
    [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
    [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
    [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
    [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
    [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
    [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
    [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
}

[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioMeterInformation
{
    [PreserveSig] int GetPeakValue(out float pfPeak);
}

#endregion

public sealed class CoreAudioController : IDisposable
{
    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Guid IID_IAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
    private static readonly PROPERTYKEY PKEY_Device_FriendlyName = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 14
    };

    private const uint DEVICE_STATE_ACTIVE = 0x00000001;
    private const uint CLSCTX_ALL = 23;

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    private IMMDevice? _micDevice;
    private IAudioEndpointVolume? _micVolume;
    private IAudioMeterInformation? _micMeter;

    private IMMDevice? _speakerDevice;
    private IAudioEndpointVolume? _speakerVolume;
    private IAudioMeterInformation? _speakerMeter;

    public static List<AudioEndpointInfo> EnumerateEndpoints(AudioFlow flow)
    {
        var result = new List<AudioEndpointInfo>();
        var enumType = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
        if (enumType == null) return result;

        object? enumObj = null;
        IMMDeviceCollection? collection = null;
        try
        {
            enumObj = Activator.CreateInstance(enumType);
            if (enumObj is not IMMDeviceEnumerator enumerator) return result;

            string defaultId = string.Empty;
            if (enumerator.GetDefaultAudioEndpoint((int)flow, 1 /* eCommunications */, out IMMDevice? defDev) == 0 && defDev != null)
            {
                defDev.GetId(out defaultId);
                Marshal.ReleaseComObject(defDev);
            }

            if (enumerator.EnumAudioEndpoints((int)flow, DEVICE_STATE_ACTIVE, out collection) != 0 || collection == null)
                return result;

            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out IMMDevice? dev) != 0 || dev == null) continue;
                try
                {
                    dev.GetId(out string id);
                    string name = ReadFriendlyName(dev) ?? $"Audio {i + 1}";
                    result.Add(new AudioEndpointInfo
                    {
                        Id = id,
                        Name = name,
                        Flow = flow,
                        IsDefault = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)
                    });
                }
                finally
                {
                    Marshal.ReleaseComObject(dev);
                }
            }
        }
        catch
        {
            // Ignore audio enumeration failures on headless systems
        }
        finally
        {
            if (collection != null) Marshal.ReleaseComObject(collection);
            if (enumObj != null) Marshal.ReleaseComObject(enumObj);
        }

        return result;
    }

    public bool AttachMicrophone(string deviceId)
    {
        ReleaseMic();
        return BindEndpoint(deviceId, out _micDevice, out _micVolume, out _micMeter);
    }

    public bool AttachSpeaker(string deviceId)
    {
        ReleaseSpeaker();
        return BindEndpoint(deviceId, out _speakerDevice, out _speakerVolume, out _speakerMeter);
    }

    public (float volumePercent, bool muted) GetMicState()
    {
        if (_micVolume == null) return (0f, false);
        _micVolume.GetMasterVolumeLevelScalar(out float vol);
        _micVolume.GetMute(out bool mute);
        return (vol * 100f, mute);
    }

    public void SetMicVolume(float percent)
    {
        if (_micVolume == null) return;
        Guid ctx = Guid.Empty;
        float scalar = Math.Max(0f, Math.Min(1f, percent / 100f));
        _micVolume.SetMasterVolumeLevelScalar(scalar, ref ctx);
    }

    public void SetMicMute(bool mute)
    {
        if (_micVolume == null) return;
        Guid ctx = Guid.Empty;
        _micVolume.SetMute(mute, ref ctx);
    }

    public float GetMicPeak()
    {
        if (_micMeter == null) return 0f;
        return _micMeter.GetPeakValue(out float peak) == 0 ? peak : 0f;
    }

    public (float volumePercent, bool muted) GetSpeakerState()
    {
        if (_speakerVolume == null) return (0f, false);
        _speakerVolume.GetMasterVolumeLevelScalar(out float vol);
        _speakerVolume.GetMute(out bool mute);
        return (vol * 100f, mute);
    }

    public void SetSpeakerVolume(float percent)
    {
        if (_speakerVolume == null) return;
        Guid ctx = Guid.Empty;
        float scalar = Math.Max(0f, Math.Min(1f, percent / 100f));
        _speakerVolume.SetMasterVolumeLevelScalar(scalar, ref ctx);
    }

    public void SetSpeakerMute(bool mute)
    {
        if (_speakerVolume == null) return;
        Guid ctx = Guid.Empty;
        _speakerVolume.SetMute(mute, ref ctx);
    }

    public float GetSpeakerPeak()
    {
        if (_speakerMeter == null) return 0f;
        return _speakerMeter.GetPeakValue(out float peak) == 0 ? peak : 0f;
    }

    public static void PlayConferenceTestChime()
    {
        Task.Run(() =>
        {
            try
            {
                const int sampleRate = 44100;
                const double durationSec = 0.65;
                int samples = (int)(sampleRate * durationSec);
                using var ms = new MemoryStream();
                using var bw = new BinaryWriter(ms);

                int dataBytes = samples * 2;
                bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + dataBytes);
                bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
                bw.Write(16);
                bw.Write((short)1); // PCM
                bw.Write((short)1); // Mono
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
                bw.Write(dataBytes);

                for (int i = 0; i < samples; i++)
                {
                    double t = (double)i / sampleRate;
                    double freq = t < 0.28 ? 523.25 : 659.25; // C5 -> E5 pleasant chime
                    double localT = t < 0.28 ? t : t - 0.28;
                    double env = Math.Exp(-localT * 8.5) * Math.Min(1.0, localT * 80.0);
                    short pcm = (short)(Math.Sin(2.0 * Math.PI * freq * t) * env * 12000);
                    bw.Write(pcm);
                }

                ms.Position = 0;
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            }
            catch
            {
                // Ignore if sound output unavailable
            }
        });
    }

    private static bool BindEndpoint(string deviceId, out IMMDevice? dev, out IAudioEndpointVolume? vol, out IAudioMeterInformation? meter)
    {
        dev = null;
        vol = null;
        meter = null;
        if (string.IsNullOrWhiteSpace(deviceId)) return false;

        var enumType = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
        if (enumType == null) return false;

        object? enumObj = null;
        try
        {
            enumObj = Activator.CreateInstance(enumType);
            if (enumObj is not IMMDeviceEnumerator enumerator) return false;

            if (enumerator.GetDevice(deviceId, out dev) != 0 || dev == null)
                return false;

            Guid volIid = IID_IAudioEndpointVolume;
            if (dev.Activate(ref volIid, CLSCTX_ALL, IntPtr.Zero, out object? volObj) == 0)
                vol = volObj as IAudioEndpointVolume;

            Guid meterIid = IID_IAudioMeterInformation;
            if (dev.Activate(ref meterIid, CLSCTX_ALL, IntPtr.Zero, out object? meterObj) == 0)
                meter = meterObj as IAudioMeterInformation;

            return vol != null;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (enumObj != null) Marshal.ReleaseComObject(enumObj);
        }
    }

    private static string? ReadFriendlyName(IMMDevice dev)
    {
        if (dev.OpenPropertyStore(0 /* STGM_READ */, out IPropertyStore? store) != 0 || store == null)
            return null;

        try
        {
            PROPERTYKEY key = PKEY_Device_FriendlyName;
            if (store.GetValue(ref key, out PROPVARIANT pv) == 0)
            {
                try
                {
                    if (pv.vt == 31 && pv.pwszVal != IntPtr.Zero) // VT_LPWSTR
                        return Marshal.PtrToStringUni(pv.pwszVal);
                }
                finally
                {
                    PropVariantClear(ref pv);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
        return null;
    }

    private void ReleaseMic()
    {
        if (_micMeter != null) { Marshal.ReleaseComObject(_micMeter); _micMeter = null; }
        if (_micVolume != null) { Marshal.ReleaseComObject(_micVolume); _micVolume = null; }
        if (_micDevice != null) { Marshal.ReleaseComObject(_micDevice); _micDevice = null; }
    }

    private void ReleaseSpeaker()
    {
        if (_speakerMeter != null) { Marshal.ReleaseComObject(_speakerMeter); _speakerMeter = null; }
        if (_speakerVolume != null) { Marshal.ReleaseComObject(_speakerVolume); _speakerVolume = null; }
        if (_speakerDevice != null) { Marshal.ReleaseComObject(_speakerDevice); _speakerDevice = null; }
    }

    public void Dispose()
    {
        ReleaseMic();
        ReleaseSpeaker();
    }
}
