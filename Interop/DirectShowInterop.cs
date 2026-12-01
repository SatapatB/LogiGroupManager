using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace LogiGroupManager.Interop;

public enum VideoProcAmpProperty
{
    Brightness = 0,
    Contrast = 1,
    Hue = 2,
    Saturation = 3,
    Sharpness = 4,
    Gamma = 5,
    ColorEnable = 6,
    WhiteBalance = 7,
    BacklightCompensation = 8,
    Gain = 9,
    PowerLineFrequency = 13 // KSPROPERTY_VIDEOPROCAMP_POWERLINE_FREQUENCY
}

public enum CameraControlProperty
{
    Pan = 0,
    Tilt = 1,
    Roll = 2,
    Zoom = 3,
    Exposure = 4,
    Iris = 5,
    Focus = 6,
    PanRelative = 10,   // KSPROPERTY_CAMERACONTROL_PAN_RELATIVE
    TiltRelative = 11,  // KSPROPERTY_CAMERACONTROL_TILT_RELATIVE
    ZoomRelative = 13   // KSPROPERTY_CAMERACONTROL_ZOOM_RELATIVE
}

[Flags]
public enum ControlFlags
{
    None = 0,
    Auto = 0x0001,
    Manual = 0x0002,
    Relative = 0x0010   // KSPROPERTY_CAMERACONTROL_FLAGS_RELATIVE
}

public enum PowerLineFreqValue
{
    Disabled = 0,
    Hz50 = 1,
    Hz60 = 2,
    Auto = 3
}

public sealed class CameraPropertyRange
{
    public bool Supported { get; set; }
    public int Min { get; set; }
    public int Max { get; set; }
    public int Step { get; set; } = 1;
    public int Default { get; set; }
    public ControlFlags CapsFlags { get; set; }
    public int CurrentValue { get; set; }
    public bool IsAuto { get; set; }
    public bool SupportsAuto => (CapsFlags & ControlFlags.Auto) != 0;
    public bool SupportsManual => (CapsFlags & ControlFlags.Manual) != 0 || Supported;
}

public sealed class CameraDeviceInfo
{
    public string Name { get; set; } = string.Empty;
    public string DevicePath { get; set; } = string.Empty;
    public int MonikerIndex { get; set; }
    public bool IsLogitechGroup =>
        Name.IndexOf("GROUP", StringComparison.OrdinalIgnoreCase) >= 0 ||
        Name.IndexOf("Logi", StringComparison.OrdinalIgnoreCase) >= 0 ||
        Name.IndexOf("ConferenceCam", StringComparison.OrdinalIgnoreCase) >= 0;

    public override string ToString() => IsLogitechGroup ? $"{Name}  ★" : Name;
}

internal static class DsGuids
{
    public static readonly Guid CLSID_SystemDeviceEnum = new("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
    public static readonly Guid CLSID_VideoInputDeviceCategory = new("860BB310-5D01-11D0-BD3B-00A0C911CE86");
    public static readonly Guid CLSID_FilterGraph = new("E436EBB3-524F-11CE-9F53-0020AF0BA770");
    public static readonly Guid CLSID_CaptureGraphBuilder2 = new("BF87B6E1-8C27-11D0-B3F0-00AA003761C5");
    public static readonly Guid CLSID_SampleGrabber = new("C1F400A0-3F08-11D3-9F0B-006008039E37");
    public static readonly Guid CLSID_NullRenderer = new("C1F400A4-3F08-11D3-9F0B-006008039E37");

    public static readonly Guid IID_IBaseFilter = new("56A86895-0AD4-11CE-B03A-0020AF0BA770");
    public static readonly Guid IID_IPropertyBag = new("55272A00-42CB-11CE-8135-00AA004BB851");
    public static readonly Guid IID_IAMStreamConfig = new("C6E13340-30AC-11D0-A18C-00A0C9118956");
    public static readonly Guid IID_IAMVideoProcAmp = new("C6E13360-30AC-11D0-A18C-00A0C9118956");
    public static readonly Guid IID_IAMCameraControl = new("C6E13370-30AC-11D0-A18C-00A0C9118956");
    public static readonly Guid IID_IKsControl = new("28F54685-06FD-11D2-B27A-00A0C9223196");

    // Kernel Streaming Property Sets
    public static readonly Guid PROPSETID_VIDCAP_VIDEOPROCAMP = new("C6E13360-30AC-11D0-A18C-00A0C9118956");
    public static readonly Guid PROPSETID_VIDCAP_CAMERACONTROL = new("C6E13370-30AC-11D0-A18C-00A0C9118956");
    public static readonly Guid KSNODETYPE_VIDEO_PROCESSING = new("DFF229E5-F70F-11D0-B917-00A0C9223196");

    public static readonly Guid PIN_CATEGORY_PREVIEW = new("FB6C4282-0353-11D1-905F-0000C0CC16BA");
    public static readonly Guid PIN_CATEGORY_CAPTURE = new("FB6C4281-0353-11D1-905F-0000C0CC16BA");
    public static readonly Guid MEDIATYPE_Video = new("73646976-0000-0010-8000-00AA00389B71");
    public static readonly Guid MEDIASUBTYPE_RGB24 = new("E436EB7D-524F-11CE-9F53-0020AF0BA770");
    public static readonly Guid FORMAT_VideoInfo = new("05589F80-C356-11CE-BF01-00AA0055595A");
}

#region COM Interfaces & Structs

[ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ICreateDevEnum
{
    [PreserveSig]
    int CreateClassEnumerator([In] ref Guid pType, out IEnumMoniker? ppEnumMoniker, int dwFlags);
}

[ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyBag
{
    [PreserveSig]
    int Read([In, MarshalAs(UnmanagedType.LPWStr)] string pszPropName, [In, Out, MarshalAs(UnmanagedType.Struct)] ref object? pVar, IntPtr pErrorLog);
    [PreserveSig]
    int Write([In, MarshalAs(UnmanagedType.LPWStr)] string pszPropName, [In, MarshalAs(UnmanagedType.Struct)] ref object pVar);
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct FilterInfo
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    public string achName;
    public IntPtr pGraph;
}

[ComImport, Guid("56A86895-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IBaseFilter
{
    [PreserveSig] int GetClassID(out Guid pClassID);
    [PreserveSig] int Stop();
    [PreserveSig] int Pause();
    [PreserveSig] int Run(long tStart);
    [PreserveSig] int GetState(int dwMilliSecsTimeout, out int filtState);
    [PreserveSig] int SetSyncSource(IntPtr pClock);
    [PreserveSig] int GetSyncSource(out IntPtr pClock);
    [PreserveSig] int EnumPins(out IntPtr ppEnum);
    [PreserveSig] int FindPin([In, MarshalAs(UnmanagedType.LPWStr)] string Id, out IntPtr ppPin);
    [PreserveSig] int QueryFilterInfo(out FilterInfo pInfo);
    [PreserveSig] int JoinFilterGraph(IGraphBuilder? pGraph, [In, MarshalAs(UnmanagedType.LPWStr)] string? pName);
    [PreserveSig] int QueryVendorInfo([MarshalAs(UnmanagedType.LPWStr)] out string pVendorInfo);
}

[ComImport, Guid("C6E13340-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAMStreamConfig
{
    [PreserveSig] int SetFormat([In, MarshalAs(UnmanagedType.LPStruct)] AMMediaType pmt);
    [PreserveSig] int GetFormat([Out] out IntPtr ppmt);
    [PreserveSig] int GetNumberOfCapabilities(out int piCount, out int piSize);
    [PreserveSig] int GetStreamCaps(int iIndex, out IntPtr ppmt, IntPtr pSCC);
}

[ComImport, Guid("C6E13360-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAMVideoProcAmp
{
    [PreserveSig]
    int GetRange(int Property, out int pMin, out int pMax, out int pSteppingDelta, out int pDefault, out int pCapsFlags);
    [PreserveSig]
    int Set(int Property, int lValue, int Flags);
    [PreserveSig]
    int Get(int Property, out int lValue, out int Flags);
}

[ComImport, Guid("C6E13370-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAMCameraControl
{
    [PreserveSig]
    int GetRange(int Property, out int pMin, out int pMax, out int pSteppingDelta, out int pDefault, out int pCapsFlags);
    [PreserveSig]
    int Set(int Property, int lValue, int Flags);
    [PreserveSig]
    int Get(int Property, out int lValue, out int Flags);
}

[ComImport, Guid("31EFAC30-515C-11D0-A9AA-00AA0061BE93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IKsPropertySet
{
    [PreserveSig]
    int Set([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidPropSet, int dwPropID, IntPtr pInstanceData, int cbInstanceData, IntPtr pPropData, int cbPropData);
    [PreserveSig]
    int Get([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidPropSet, int dwPropID, IntPtr pInstanceData, int cbInstanceData, IntPtr pPropData, int cbPropData, out int pcbReturned);
    [PreserveSig]
    int QuerySupported([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidPropSet, int dwPropID, out int pTypeSupport);
}

[StructLayout(LayoutKind.Sequential)]
internal struct KSTOPOLOGY_CONNECTION
{
    public uint FromNode;
    public uint FromNodePin;
    public uint ToNode;
    public uint ToNodePin;
}

[ComImport, Guid("720D4AC0-7533-11D0-A5D6-28DB04C10000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IKsTopologyInfo
{
    [PreserveSig] int get_NumCategories(out uint pdwNumCategories);
    [PreserveSig] int get_Category(uint dwIndex, out Guid pCategory);
    [PreserveSig] int get_NumConnections(out uint pdwNumConnections);
    [PreserveSig] int get_ConnectionInfo(uint dwIndex, out KSTOPOLOGY_CONNECTION pConnectionInfo);
    [PreserveSig] int get_NodeName(uint dwNodeId, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwchNodeName, uint dwBufSize, out uint pdwNameLen);
    [PreserveSig] int get_NumNodes(out uint pdwNumNodes);
    [PreserveSig] int get_NodeType(uint dwNodeId, out Guid pNodeType);
    [PreserveSig] int CreateNodeInstance(uint dwNodeId, [In] ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? ppvObject);
}

[ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IKsControl
{
    [PreserveSig]
    int KsProperty(IntPtr Property, uint PropertyLength, IntPtr PropertyData, uint DataLength, out uint BytesReturned);
    [PreserveSig]
    int KsMethod(IntPtr Method, uint MethodLength, IntPtr MethodData, uint DataLength, out uint BytesReturned);
    [PreserveSig]
    int KsEvent(IntPtr Event, uint EventLength, IntPtr EventData, uint DataLength, out uint BytesReturned);
}

[StructLayout(LayoutKind.Sequential)]
internal struct KSPROPERTY
{
    public Guid Set;
    public uint Id;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct KSPROPERTY_VIDEOPROCAMP_S
{
    public KSPROPERTY Property;
    public int Value;
    public uint Flags;
    public uint Capabilities;
}

[StructLayout(LayoutKind.Sequential)]
internal struct KSPROPERTY_VIDEOPROCAMP_NODE_S
{
    public KSPROPERTY Property;
    public uint NodeId;
    public uint Reserved;
    public int Value;
    public uint Flags;
    public uint Capabilities;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CAUUID
{
    public int cElems;
    public IntPtr pElems;
}

[ComImport, Guid("B196B28B-BAB4-101A-B69C-00AA00341D07"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISpecifyPropertyPages
{
    [PreserveSig]
    int GetPages(out CAUUID pPages);
}

[ComImport, Guid("56A868A9-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IGraphBuilder
{
    [PreserveSig] int AddFilter(IBaseFilter pFilter, [MarshalAs(UnmanagedType.LPWStr)] string pName);
    [PreserveSig] int RemoveFilter(IBaseFilter pFilter);
    [PreserveSig] int EnumFilters(out IntPtr ppEnum);
    [PreserveSig] int FindFilterByName([MarshalAs(UnmanagedType.LPWStr)] string pName, out IBaseFilter ppFilter);
    [PreserveSig] int ConnectDirect(IntPtr ppinOut, IntPtr ppinIn, IntPtr pmt);
    [PreserveSig] int Reconnect(IntPtr ppin);
    [PreserveSig] int Disconnect(IntPtr ppin);
    [PreserveSig] int SetDefaultSyncSource();
    [PreserveSig] int Connect(IntPtr ppinOut, IntPtr ppinIn);
    [PreserveSig] int Render(IntPtr ppinOut);
    [PreserveSig] int RenderFile([MarshalAs(UnmanagedType.LPWStr)] string lpcwstrFile, [MarshalAs(UnmanagedType.LPWStr)] string? lpcwstrPlayList);
    [PreserveSig] int AddSourceFilter([MarshalAs(UnmanagedType.LPWStr)] string lpcwstrFileName, [MarshalAs(UnmanagedType.LPWStr)] string lpcwstrFilterName, out IBaseFilter ppFilter);
    [PreserveSig] int SetLogFile(IntPtr hFile);
    [PreserveSig] int Abort();
    [PreserveSig] int ShouldOperationContinue();
}

[ComImport, Guid("93E5A4E0-2D50-11D2-ABFA-00A0C9C6E38D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ICaptureGraphBuilder2
{
    [PreserveSig] int SetFiltergraph(IGraphBuilder pfg);
    [PreserveSig] int GetFiltergraph(out IGraphBuilder ppfg);
    [PreserveSig] int SetOutputFileName([In] ref Guid pType, [MarshalAs(UnmanagedType.LPWStr)] string lpstrFile, out IBaseFilter ppf, out IntPtr ppSink);
    [PreserveSig] int FindInterface(IntPtr pCategory, IntPtr pType, IBaseFilter pf, [In] ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppint);
    [PreserveSig] int RenderStream([In] ref Guid pCategory, [In] ref Guid pType, [MarshalAs(UnmanagedType.IUnknown)] object pSource, IBaseFilter? pfCompressor, IBaseFilter? pfRenderer);
    [PreserveSig] int ControlStream(IntPtr pCategory, IntPtr pType, IBaseFilter pFilter, IntPtr pstart, IntPtr pstop, short wStartCookie, short wStopCookie);
    [PreserveSig] int AllocCapFile([MarshalAs(UnmanagedType.LPWStr)] string lpstr, long dwlSize);
    [PreserveSig] int CopyCaptureFile([MarshalAs(UnmanagedType.LPWStr)] string lpwstrOld, [MarshalAs(UnmanagedType.LPWStr)] string lpwstrNew, int fAllowEscAbort, IntPtr pCallback);
    [PreserveSig] int FindPin([MarshalAs(UnmanagedType.IUnknown)] object pSource, int pindir, IntPtr pCategory, IntPtr pType, [MarshalAs(UnmanagedType.Bool)] bool fUnconnected, int num, out IntPtr ppPin);
}

[ComImport, Guid("56A868B1-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IMediaControl
{
    [PreserveSig] int Run();
    [PreserveSig] int Pause();
    [PreserveSig] int Stop();
    [PreserveSig] int GetState(int msTimeout, out int pfs);
    [PreserveSig] int RenderFile([MarshalAs(UnmanagedType.BStr)] string strFilename);
    [PreserveSig] int AddSourceFilter([MarshalAs(UnmanagedType.BStr)] string strFilename, [MarshalAs(UnmanagedType.IDispatch)] out object ppUnk);
    [PreserveSig] int get_FilterCollection([MarshalAs(UnmanagedType.IDispatch)] out object ppUnk);
    [PreserveSig] int get_RegFilterCollection([MarshalAs(UnmanagedType.IDispatch)] out object ppUnk);
    [PreserveSig] int StopWhenReady();
}

[StructLayout(LayoutKind.Sequential)]
internal class AMMediaType
{
    public Guid majorType;
    public Guid subType;
    [MarshalAs(UnmanagedType.Bool)]
    public bool fixedSizeSamples;
    [MarshalAs(UnmanagedType.Bool)]
    public bool temporalCompression;
    public int sampleSize;
    public Guid formatType;
    public IntPtr unkPtr;
    public int formatSize;
    public IntPtr formatPtr;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RECT
{
    public int Left, Top, Right, Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BITMAPINFOHEADER
{
    public uint biSize;
    public int biWidth;
    public int biHeight;
    public ushort biPlanes;
    public ushort biBitCount;
    public uint biCompression;
    public uint biSizeImage;
    public int biXPelsPerMeter;
    public int biYPelsPerMeter;
    public uint biClrUsed;
    public uint biClrImportant;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VIDEOINFOHEADER
{
    public RECT SrcRect;
    public RECT TargetRect;
    public uint BitRate;
    public uint BitErrorRate;
    public long AvgTimePerFrame;
    public BITMAPINFOHEADER BmiHeader;
}

[ComImport, Guid("0579154A-2B53-4994-B0D0-E773148EFF85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISampleGrabberCB
{
    [PreserveSig] int SampleCB(double SampleTime, IntPtr pSample);
    [PreserveSig] int BufferCB(double SampleTime, IntPtr pBuffer, int BufferLen);
}

[ComImport, Guid("6B652FFF-11FE-4FCE-92AD-0266B5D7C78F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISampleGrabber
{
    [PreserveSig] int SetOneShot([MarshalAs(UnmanagedType.Bool)] bool OneShot);
    [PreserveSig] int SetMediaType([In, MarshalAs(UnmanagedType.LPStruct)] AMMediaType pmt);
    [PreserveSig] int GetConnectedMediaType([Out, MarshalAs(UnmanagedType.LPStruct)] AMMediaType pmt);
    [PreserveSig] int SetBufferSamples([MarshalAs(UnmanagedType.Bool)] bool BufferThem);
    [PreserveSig] int GetCurrentBuffer(ref int pBufferSize, IntPtr pBuffer);
    [PreserveSig] int GetCurrentSample(out IntPtr ppSample);
    [PreserveSig] int SetCallback(ISampleGrabberCB? pCallback, int WhichMethodToCallback);
}

#endregion

public sealed class DirectShowCameraController : IDisposable, ISampleGrabberCB
{
    private const uint KSPROPERTY_TYPE_GET = 0x00000001;
    private const uint KSPROPERTY_TYPE_SET = 0x00000002;
    private const uint KSPROPERTY_TYPE_TOPOLOGY = 0x10000000;
    private const int KSPROPERTY_SUPPORT_GET = 1;
    private const int KSPROPERTY_SUPPORT_SET = 2;

    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int OleCreatePropertyFrame(
        IntPtr hwndOwner,
        int x,
        int y,
        [MarshalAs(UnmanagedType.LPWStr)] string lpszCaption,
        int cObjects,
        [In, MarshalAs(UnmanagedType.Interface)] ref object ppUnk,
        int cPages,
        IntPtr pPageClsID,
        int lcid,
        int dwReserved,
        IntPtr pvReserved);

    private IBaseFilter? _captureFilter;
    private IGraphBuilder? _graphBuilder;
    private ICaptureGraphBuilder2? _captureGraph;
    private IMediaControl? _mediaControl;
    private ISampleGrabber? _sampleGrabber;
    private IBaseFilter? _grabberFilter;
    private IBaseFilter? _nullRenderer;

    private int _frameWidth;
    private int _frameHeight;
    private bool _topDown;
    private bool _isPreviewRunning;

    public CameraDeviceInfo? CurrentDevice { get; private set; }
    public bool IsPreviewRunning => _isPreviewRunning;
    public int FrameWidth => _frameWidth;
    public int FrameHeight => _frameHeight;

    public event Action<byte[], int, int, bool>? FrameArrived;

    public static List<CameraDeviceInfo> EnumerateCameras()
    {
        var list = new List<CameraDeviceInfo>();
        var enumType = Type.GetTypeFromCLSID(DsGuids.CLSID_SystemDeviceEnum);
        if (enumType == null) return list;

        object? enumObj = null;
        IEnumMoniker? enumMoniker = null;
        try
        {
            enumObj = Activator.CreateInstance(enumType);
            if (enumObj is not ICreateDevEnum devEnum) return list;

            Guid cat = DsGuids.CLSID_VideoInputDeviceCategory;
            int hr = devEnum.CreateClassEnumerator(ref cat, out enumMoniker, 0);
            if (hr != 0 || enumMoniker == null) return list;

            IMoniker[] monikers = new IMoniker[1];
            int idx = 0;
            while (enumMoniker.Next(1, monikers, IntPtr.Zero) == 0 && monikers[0] != null)
            {
                IMoniker moniker = monikers[0];
                try
                {
                    Guid bagId = DsGuids.IID_IPropertyBag;
                    moniker.BindToStorage(null, null, ref bagId, out object bagObj);
                    if (bagObj is IPropertyBag bag)
                    {
                        object? nameVar = null;
                        bag.Read("FriendlyName", ref nameVar, IntPtr.Zero);
                        object? pathVar = null;
                        bag.Read("DevicePath", ref pathVar, IntPtr.Zero);

                        string name = nameVar as string ?? $"Camera {idx + 1}";
                        string path = pathVar as string ?? $"index:{idx}";

                        list.Add(new CameraDeviceInfo
                        {
                            Name = name,
                            DevicePath = path,
                            MonikerIndex = idx
                        });
                        Marshal.ReleaseComObject(bag);
                    }
                }
                catch
                {
                    // Ignore inaccessible virtual devices
                }
                finally
                {
                    Marshal.ReleaseComObject(moniker);
                    monikers[0] = null!;
                }
                idx++;
            }
        }
        finally
        {
            if (enumMoniker != null) Marshal.ReleaseComObject(enumMoniker);
            if (enumObj != null) Marshal.ReleaseComObject(enumObj);
        }

        return list;
    }

    public bool Connect(CameraDeviceInfo device)
    {
        StopPreview();
        ReleaseFilter();

        var enumType = Type.GetTypeFromCLSID(DsGuids.CLSID_SystemDeviceEnum);
        if (enumType == null) return false;

        object? enumObj = null;
        IEnumMoniker? enumMoniker = null;
        try
        {
            enumObj = Activator.CreateInstance(enumType);
            if (enumObj is not ICreateDevEnum devEnum) return false;

            Guid cat = DsGuids.CLSID_VideoInputDeviceCategory;
            int hr = devEnum.CreateClassEnumerator(ref cat, out enumMoniker, 0);
            if (hr != 0 || enumMoniker == null) return false;

            IMoniker[] monikers = new IMoniker[1];
            int idx = 0;
            while (enumMoniker.Next(1, monikers, IntPtr.Zero) == 0 && monikers[0] != null)
            {
                IMoniker moniker = monikers[0];
                try
                {
                    bool match = false;
                    Guid bagId = DsGuids.IID_IPropertyBag;
                    moniker.BindToStorage(null, null, ref bagId, out object bagObj);
                    if (bagObj is IPropertyBag bag)
                    {
                        object? pathVar = null;
                        bag.Read("DevicePath", ref pathVar, IntPtr.Zero);
                        object? nameVar = null;
                        bag.Read("FriendlyName", ref nameVar, IntPtr.Zero);

                        string path = pathVar as string ?? $"index:{idx}";
                        string name = nameVar as string ?? string.Empty;

                        match = (!string.IsNullOrEmpty(device.DevicePath) && string.Equals(path, device.DevicePath, StringComparison.OrdinalIgnoreCase))
                                || (idx == device.MonikerIndex && string.Equals(name, device.Name, StringComparison.OrdinalIgnoreCase));
                        Marshal.ReleaseComObject(bag);
                    }

                    if (match)
                    {
                        Guid filterIid = DsGuids.IID_IBaseFilter;
                        moniker.BindToObject(null, null, ref filterIid, out object filterObj);
                        _captureFilter = filterObj as IBaseFilter;
                        CurrentDevice = device;
                        return _captureFilter != null;
                    }
                }
                catch
                {
                    // Continue scanning
                }
                finally
                {
                    Marshal.ReleaseComObject(moniker);
                    monikers[0] = null!;
                }
                idx++;
            }
        }
        finally
        {
            if (enumMoniker != null) Marshal.ReleaseComObject(enumMoniker);
            if (enumObj != null) Marshal.ReleaseComObject(enumObj);
        }

        return false;
    }

    #region PowerLine Frequency (50Hz / 60Hz Anti-Flicker) Multi-Layer Engine

    public bool TryGetPowerLineFrequency(out PowerLineFreqValue freq, out string methodUsed)
    {
        freq = PowerLineFreqValue.Disabled;
        methodUsed = "Unsupported";
        if (_captureFilter == null) return false;

        // Layer 1: IAMVideoProcAmp index 13
        if (_captureFilter is IAMVideoProcAmp procAmp)
        {
            int hr = procAmp.Get((int)VideoProcAmpProperty.PowerLineFrequency, out int val, out int flags);
            if (hr == 0)
            {
                freq = ((ControlFlags)flags & ControlFlags.Auto) != 0 && val == 3
                    ? PowerLineFreqValue.Auto
                    : ClampFreq(val);
                methodUsed = "IAMVideoProcAmp";
                return true;
            }
        }

        // Layer 2: IKsPropertySet on Capture Filter (Chromium UVC method)
        if (_captureFilter is IKsPropertySet ksPropSet)
        {
            if (TryGetViaKsPropertySet(ksPropSet, out int val))
            {
                freq = ClampFreq(val);
                methodUsed = "IKsPropertySet (UVC)";
                return true;
            }
        }

        // Layer 3: IKsTopologyInfo Processing Unit Node -> IAMVideoProcAmp or IKsControl
        if (_captureFilter is IKsTopologyInfo topo)
        {
            if (TryGetViaTopologyNode(topo, out int val, out string nodeMethod))
            {
                freq = ClampFreq(val);
                methodUsed = nodeMethod;
                return true;
            }
        }

        // Layer 4: Direct IKsControl on Capture Filter
        if (_captureFilter is IKsControl ksControl)
        {
            if (TryGetViaKsControlFilter(ksControl, out int val))
            {
                freq = ClampFreq(val);
                methodUsed = "IKsControl";
                return true;
            }
        }

        return false;
    }

    public bool TrySetPowerLineFrequency(PowerLineFreqValue freq, out string statusMessage)
    {
        statusMessage = "ยังไม่ได้เชื่อมต่อกล้อง";
        if (_captureFilter == null) return false;

        int targetVal = (int)freq;
        int flags = freq == PowerLineFreqValue.Auto ? (int)ControlFlags.Auto : (int)ControlFlags.Manual;

        // Layer 1: IAMVideoProcAmp index 13
        if (_captureFilter is IAMVideoProcAmp procAmp)
        {
            int hr = procAmp.Set((int)VideoProcAmpProperty.PowerLineFrequency, targetVal, flags);
            if (hr == 0)
            {
                statusMessage = $"ตั้งค่า Anti-Flicker ({FormatFreq(freq)}) สำเร็จผ่าน IAMVideoProcAmp";
                return true;
            }
            // Retry with Manual flag even for Auto value if firmware expects Manual+3
            if (freq == PowerLineFreqValue.Auto)
            {
                hr = procAmp.Set((int)VideoProcAmpProperty.PowerLineFrequency, targetVal, (int)ControlFlags.Manual);
                if (hr == 0)
                {
                    statusMessage = $"ตั้งค่า Anti-Flicker ({FormatFreq(freq)}) สำเร็จผ่าน IAMVideoProcAmp";
                    return true;
                }
            }
        }

        // Layer 2: IKsPropertySet on Capture Filter (Chromium method)
        if (_captureFilter is IKsPropertySet ksPropSet)
        {
            if (TrySetViaKsPropertySet(ksPropSet, targetVal, (uint)flags))
            {
                statusMessage = $"ตั้งค่า Anti-Flicker ({FormatFreq(freq)}) สำเร็จผ่าน UVC IKsPropertySet";
                return true;
            }
        }

        // Layer 3: UVC Topology Processing Unit Node
        if (_captureFilter is IKsTopologyInfo topo)
        {
            if (TrySetViaTopologyNode(topo, targetVal, (uint)flags, out string nodeMethod))
            {
                statusMessage = $"ตั้งค่า Anti-Flicker ({FormatFreq(freq)}) สำเร็จผ่าน {nodeMethod}";
                return true;
            }
        }

        // Layer 4: Direct IKsControl on Capture Filter
        if (_captureFilter is IKsControl ksControl)
        {
            if (TrySetViaKsControlFilter(ksControl, targetVal, (uint)flags))
            {
                statusMessage = $"ตั้งค่า Anti-Flicker ({FormatFreq(freq)}) สำเร็จผ่าน UVC IKsControl";
                return true;
            }
        }

        statusMessage = "กล้องนี้ไม่รองรับการปรับ 50/60Hz ผ่าน UVC (อาจเป็นกล้องจำลอง หรือไดรเวอร์ล็อกค่าไว้ — ลองกดปุ่ม 'หน้าต่างไดรเวอร์ Windows')";
        return false;
    }

    private static PowerLineFreqValue ClampFreq(int v) => v switch
    {
        0 => PowerLineFreqValue.Disabled,
        1 => PowerLineFreqValue.Hz50,
        2 => PowerLineFreqValue.Hz60,
        3 => PowerLineFreqValue.Auto,
        _ => PowerLineFreqValue.Hz50
    };

    private static string FormatFreq(PowerLineFreqValue f) => f switch
    {
        PowerLineFreqValue.Hz50 => "50 Hz",
        PowerLineFreqValue.Hz60 => "60 Hz",
        PowerLineFreqValue.Auto => "Auto",
        _ => "Off"
    };

    private static bool TryGetViaKsPropertySet(IKsPropertySet ksPropSet, out int value)
    {
        value = 0;
        int propId = (int)VideoProcAmpProperty.PowerLineFrequency;
        if (ksPropSet.QuerySupported(DsGuids.PROPSETID_VIDCAP_VIDEOPROCAMP, propId, out int support) != 0 ||
            (support & KSPROPERTY_SUPPORT_GET) == 0)
        {
            return false;
        }

        var data = new KSPROPERTY_VIDEOPROCAMP_S
        {
            Property = new KSPROPERTY
            {
                Set = DsGuids.PROPSETID_VIDCAP_VIDEOPROCAMP,
                Id = (uint)propId,
                Flags = KSPROPERTY_TYPE_GET
            }
        };

        int size = Marshal.SizeOf<KSPROPERTY_VIDEOPROCAMP_S>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(data, ptr, false);
            int hr = ksPropSet.Get(DsGuids.PROPSETID_VIDCAP_VIDEOPROCAMP, propId, ptr, size, ptr, size, out _);
            if (hr != 0)
            {
                int instOffset = Marshal.SizeOf<KSPROPERTY>();
                int instSize = size - instOffset;
                IntPtr instPtr = IntPtr.Add(ptr, instOffset);
                hr = ksPropSet.Get(DsGuids.PROPSETID_VIDCAP_VIDEOPROCAMP, propId, instPtr, instSize, ptr, size, out _);
            }
            if (hr == 0)
            {
                var result = Marshal.PtrToStructure<KSPROPERTY_VIDEOPROCAMP_S>(ptr);
                value = result.Value;
                return true;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        return false;
    }

    private static bool TrySetViaKsPropertySet(IKsPropertySet ksPropSet, int value, uint flags)
    {
        int propId = (int)VideoProcAmpProperty.PowerLineFrequency;
        if (ksPropSet.QuerySupported(DsGuids.PROPSETID_VIDCAP_VIDEOPROCAMP, propId, out int support) == 0 &&
            (support & KSPROPERTY_SUPPORT_SET) == 0)
        {
            return false;
        }

        var data = new KSPROPERTY_VIDEOPROCAMP_S
        {
            Property = new KSPROPERTY
            {
                Set = DsGuids.PROPSETID_VIDCAP_VIDEOPROCAMP,
                Id = (uint)propId,
                Flags = KSPROPERTY_TYPE_SET
            },
            Value = value,
            Flags = flags,
            Capabilities = 0
        };

        int size = Marshal.SizeOf<KSPROPERTY_VIDEOPROCAMP_S>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(data, ptr, false);
            int hr = ksPropSet.Set(DsGuids.PROPSETID_VIDCAP_VIDEOPROCAMP, propId, ptr, size, ptr, size);
            if (hr != 0)
            {
                int instOffset = Marshal.SizeOf<KSPROPERTY>();
                int instSize = size - instOffset;
                IntPtr instPtr = IntPtr.Add(ptr, instOffset);
                hr = ksPropSet.Set(DsGuids.PROPSETID_VIDCAP_VIDEOPROCAMP, propId, instPtr, instSize, ptr, size);
            }
            return hr == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static bool TryGetViaTopologyNode(IKsTopologyInfo topo, out int value, out string method)
    {
        value = 0;
        method = string.Empty;
        if (topo.get_NumNodes(out uint numNodes) != 0 || numNodes == 0) return false;

        for (uint i = 0; i < numNodes; i++)
        {
            if (topo.get_NodeType(i, out Guid nodeType) != 0) continue;
            if (nodeType != DsGuids.KSNODETYPE_VIDEO_PROCESSING) continue;

            Guid procIid = DsGuids.IID_IAMVideoProcAmp;
            if (topo.CreateNodeInstance(i, ref procIid, out object? nodeObj) == 0 && nodeObj is IAMVideoProcAmp nodeProc)
            {
                try
                {
                    if (nodeProc.Get((int)VideoProcAmpProperty.PowerLineFrequency, out value, out _) == 0)
                    {
                        method = $"UVC Node #{i} (IAMVideoProcAmp)";
                        return true;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(nodeObj);
                }
            }

            Guid ksIid = DsGuids.IID_IKsControl;
            if (topo.CreateNodeInstance(i, ref ksIid, out object? ksObj) == 0 && ksObj is IKsControl ksCtrl)
            {
                try
                {
                    if (TryKsControlNode(ksCtrl, i, isSet: false, ref value, (uint)ControlFlags.Manual))
                    {
                        method = $"UVC Node #{i} (IKsControl)";
                        return true;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(ksObj);
                }
            }
        }
        return false;
    }

    private static bool TrySetViaTopologyNode(IKsTopologyInfo topo, int value, uint flags, out string method)
    {
        method = string.Empty;
        if (topo.get_NumNodes(out uint numNodes) != 0 || numNodes == 0) return false;

        for (uint i = 0; i < numNodes; i++)
        {
            if (topo.get_NodeType(i, out Guid nodeType) != 0) continue;
            if (nodeType != DsGuids.KSNODETYPE_VIDEO_PROCESSING) continue;

            Guid procIid = DsGuids.IID_IAMVideoProcAmp;
            if (topo.CreateNodeInstance(i, ref procIid, out object? nodeObj) == 0 && nodeObj is IAMVideoProcAmp nodeProc)
            {
                try
                {
                    if (nodeProc.Set((int)VideoProcAmpProperty.PowerLineFrequency, value, (int)flags) == 0)
                    {
                        method = $"UVC Node #{i}";
                        return true;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(nodeObj);
                }
            }

            Guid ksIid = DsGuids.IID_IKsControl;
            if (topo.CreateNodeInstance(i, ref ksIid, out object? ksObj) == 0 && ksObj is IKsControl ksCtrl)
            {
                try
                {
                    int v = value;
                    if (TryKsControlNode(ksCtrl, i, isSet: true, ref v, flags))
                    {
                        method = $"UVC Node #{i} (KS)";
                        return true;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(ksObj);
                }
            }
        }
        return false;
    }

    private static bool TryKsControlNode(IKsControl ksCtrl, uint nodeId, bool isSet, ref int value, uint flags)
    {
        var req = new KSPROPERTY_VIDEOPROCAMP_NODE_S
        {
            Property = new KSPROPERTY
            {
                Set = DsGuids.PROPSETID_VIDCAP_VIDEOPROCAMP,
                Id = (uint)VideoProcAmpProperty.PowerLineFrequency,
                Flags = (isSet ? KSPROPERTY_TYPE_SET : KSPROPERTY_TYPE_GET) | KSPROPERTY_TYPE_TOPOLOGY
            },
            NodeId = nodeId,
            Reserved = 0,
            Value = value,
            Flags = flags,
            Capabilities = 0
        };

        int size = Marshal.SizeOf<KSPROPERTY_VIDEOPROCAMP_NODE_S>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(req, ptr, false);
            int hr = ksCtrl.KsProperty(ptr, (uint)size, ptr, (uint)size, out _);
            if (hr == 0)
            {
                if (!isSet)
                {
                    var res = Marshal.PtrToStructure<KSPROPERTY_VIDEOPROCAMP_NODE_S>(ptr);
                    value = res.Value;
                }
                return true;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        return false;
    }

    private static bool TryGetViaKsControlFilter(IKsControl ksCtrl, out int value)
    {
        value = 0;
        var req = new KSPROPERTY_VIDEOPROCAMP_S
        {
            Property = new KSPROPERTY
            {
                Set = DsGuids.PROPSETID_VIDCAP_VIDEOPROCAMP,
                Id = (uint)VideoProcAmpProperty.PowerLineFrequency,
                Flags = KSPROPERTY_TYPE_GET
            }
        };
        int size = Marshal.SizeOf<KSPROPERTY_VIDEOPROCAMP_S>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(req, ptr, false);
            int hr = ksCtrl.KsProperty(ptr, (uint)size, ptr, (uint)size, out _);
            if (hr == 0)
            {
                value = Marshal.PtrToStructure<KSPROPERTY_VIDEOPROCAMP_S>(ptr).Value;
                return true;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        return false;
    }

    private static bool TrySetViaKsControlFilter(IKsControl ksCtrl, int value, uint flags)
    {
        var req = new KSPROPERTY_VIDEOPROCAMP_S
        {
            Property = new KSPROPERTY
            {
                Set = DsGuids.PROPSETID_VIDCAP_VIDEOPROCAMP,
                Id = (uint)VideoProcAmpProperty.PowerLineFrequency,
                Flags = KSPROPERTY_TYPE_SET
            },
            Value = value,
            Flags = flags
        };
        int size = Marshal.SizeOf<KSPROPERTY_VIDEOPROCAMP_S>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(req, ptr, false);
            return ksCtrl.KsProperty(ptr, (uint)size, ptr, (uint)size, out _) == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    #endregion

    #region VideoProcAmp & CameraControl (PTZ, Focus, Exposure, Image Quality)

    public CameraPropertyRange GetVideoProcAmpRange(VideoProcAmpProperty prop)
    {
        var info = new CameraPropertyRange();
        if (_captureFilter is not IAMVideoProcAmp amp) return info;

        int hr = amp.GetRange((int)prop, out int min, out int max, out int step, out int def, out int caps);
        if (hr != 0) return info;

        info.Supported = true;
        info.Min = min;
        info.Max = max;
        info.Step = step > 0 ? step : 1;
        info.Default = def;
        info.CapsFlags = (ControlFlags)caps;

        if (amp.Get((int)prop, out int cur, out int flags) == 0)
        {
            info.CurrentValue = cur;
            info.IsAuto = ((ControlFlags)flags & ControlFlags.Auto) != 0;
        }
        else
        {
            info.CurrentValue = def;
        }
        return info;
    }

    public bool SetVideoProcAmp(VideoProcAmpProperty prop, int value, bool auto)
    {
        if (_captureFilter is not IAMVideoProcAmp amp) return false;
        ControlFlags flag = auto ? ControlFlags.Auto : ControlFlags.Manual;
        return amp.Set((int)prop, value, (int)flag) == 0;
    }

    public CameraPropertyRange GetCameraControlRange(CameraControlProperty prop)
    {
        var info = new CameraPropertyRange();
        if (_captureFilter is not IAMCameraControl ctrl) return info;

        int hr = ctrl.GetRange((int)prop, out int min, out int max, out int step, out int def, out int caps);
        if (hr != 0) return info;

        info.Supported = true;
        info.Min = min;
        info.Max = max;
        info.Step = step > 0 ? step : 1;
        info.Default = def;
        info.CapsFlags = (ControlFlags)caps;

        if (ctrl.Get((int)prop, out int cur, out int flags) == 0)
        {
            info.CurrentValue = cur;
            info.IsAuto = ((ControlFlags)flags & ControlFlags.Auto) != 0;
        }
        else
        {
            info.CurrentValue = def;
        }
        return info;
    }

    public bool SetCameraControl(CameraControlProperty prop, int value, bool auto)
    {
        if (_captureFilter is not IAMCameraControl ctrl) return false;
        ControlFlags flag = auto ? ControlFlags.Auto : ControlFlags.Manual;
        return ctrl.Set((int)prop, value, (int)flag) == 0;
    }

    public bool SupportsRelativePan()
    {
        if (_captureFilter is IAMCameraControl ctrl &&
            ctrl.GetRange((int)CameraControlProperty.PanRelative, out _, out _, out _, out _, out _) == 0)
        {
            return true;
        }
        if (_captureFilter is IKsPropertySet ks &&
            ks.QuerySupported(DsGuids.PROPSETID_VIDCAP_CAMERACONTROL, (int)CameraControlProperty.PanRelative, out int sup) == 0 &&
            (sup & KSPROPERTY_SUPPORT_SET) != 0)
        {
            return true;
        }
        return false;
    }

    public bool SupportsRelativeTilt()
    {
        if (_captureFilter is IAMCameraControl ctrl &&
            ctrl.GetRange((int)CameraControlProperty.TiltRelative, out _, out _, out _, out _, out _) == 0)
        {
            return true;
        }
        if (_captureFilter is IKsPropertySet ks &&
            ks.QuerySupported(DsGuids.PROPSETID_VIDCAP_CAMERACONTROL, (int)CameraControlProperty.TiltRelative, out int sup) == 0 &&
            (sup & KSPROPERTY_SUPPORT_SET) != 0)
        {
            return true;
        }
        return false;
    }

    /// <summary>
    /// Drives UVC Relative Pan motor (-1 = Left, 0 = Stop, +1 = Right).
    /// </summary>
    public bool SetRelativePan(int direction)
    {
        if (_captureFilter is not IAMCameraControl ctrl) return false;
        int val = Math.Max(-1, Math.Min(1, direction));
        int hr = ctrl.Set((int)CameraControlProperty.PanRelative, val, (int)ControlFlags.Relative);
        if (hr != 0)
            hr = ctrl.Set((int)CameraControlProperty.PanRelative, val, (int)(ControlFlags.Relative | ControlFlags.Manual));
        return hr == 0;
    }

    /// <summary>
    /// Drives UVC Relative Tilt motor (+1 = Up, 0 = Stop, -1 = Down).
    /// </summary>
    public bool SetRelativeTilt(int direction)
    {
        if (_captureFilter is not IAMCameraControl ctrl) return false;
        int val = Math.Max(-1, Math.Min(1, direction));
        int hr = ctrl.Set((int)CameraControlProperty.TiltRelative, val, (int)ControlFlags.Relative);
        if (hr != 0)
            hr = ctrl.Set((int)CameraControlProperty.TiltRelative, val, (int)(ControlFlags.Relative | ControlFlags.Manual));
        return hr == 0;
    }

    public void StopAllRelativeMotors()
    {
        if (_captureFilter is not IAMCameraControl ctrl) return;
        try { ctrl.Set((int)CameraControlProperty.PanRelative, 0, (int)ControlFlags.Relative); } catch { }
        try { ctrl.Set((int)CameraControlProperty.TiltRelative, 0, (int)ControlFlags.Relative); } catch { }
    }

    #endregion

    #region Native Windows Driver Property Dialog (OleCreatePropertyFrame)

    public bool ShowNativeDriverDialog(IntPtr hwndOwner, out string message)
    {
        message = string.Empty;
        if (_captureFilter == null)
        {
            message = "ยังไม่ได้เลือกกล้อง";
            return false;
        }

        if (_captureFilter is not ISpecifyPropertyPages specPages)
        {
            message = "ไดรเวอร์ของกล้องนี้ไม่มีหน้าต่างตั้งค่ามาตรฐาน Windows";
            return false;
        }

        int hr = specPages.GetPages(out CAUUID pages);
        if (hr != 0 || pages.cElems <= 0 || pages.pElems == IntPtr.Zero)
        {
            message = "ไม่พบแท็บตั้งค่าในไดรเวอร์ของกล้องนี้";
            return false;
        }

        try
        {
            object unk = _captureFilter;
            string caption = CurrentDevice?.Name ?? "Camera UVC Settings";
            OleCreatePropertyFrame(hwndOwner, 40, 40, caption, 1, ref unk, pages.cElems, pages.pElems, 0, 0, IntPtr.Zero);
            message = "บันทึกและปิดหน้าต่างไดรเวอร์เรียบร้อย";
            return true;
        }
        finally
        {
            if (pages.pElems != IntPtr.Zero)
                Marshal.FreeCoTaskMem(pages.pElems);
        }
    }

    #endregion

    #region Live Camera Preview (SampleGrabber -> RGB24)

    public bool StartPreview(out string error)
    {
        error = string.Empty;
        if (_isPreviewRunning) return true;
        if (_captureFilter == null)
        {
            error = "ยังไม่ได้เลือกกล้อง";
            return false;
        }

        try
        {
            var fgType = Type.GetTypeFromCLSID(DsGuids.CLSID_FilterGraph);
            var cgbType = Type.GetTypeFromCLSID(DsGuids.CLSID_CaptureGraphBuilder2);
            var sgType = Type.GetTypeFromCLSID(DsGuids.CLSID_SampleGrabber);
            var nrType = Type.GetTypeFromCLSID(DsGuids.CLSID_NullRenderer);

            if (fgType == null || cgbType == null || sgType == null || nrType == null)
            {
                error = "องค์ประกอบ DirectShow บน Windows ไม่ครบถ้วน";
                return false;
            }

            _graphBuilder = (IGraphBuilder?)Activator.CreateInstance(fgType);
            _captureGraph = (ICaptureGraphBuilder2?)Activator.CreateInstance(cgbType);
            _grabberFilter = (IBaseFilter?)Activator.CreateInstance(sgType);
            _nullRenderer = (IBaseFilter?)Activator.CreateInstance(nrType);
            _sampleGrabber = _grabberFilter as ISampleGrabber;

            if (_graphBuilder == null || _captureGraph == null || _grabberFilter == null || _sampleGrabber == null || _nullRenderer == null)
            {
                StopPreview();
                error = "ไม่สามารถสร้างกราฟแสดงภาพสดได้";
                return false;
            }

            _captureGraph.SetFiltergraph(_graphBuilder);
            _graphBuilder.AddFilter(_captureFilter, "Video Capture");
            _graphBuilder.AddFilter(_grabberFilter, "Sample Grabber");
            _graphBuilder.AddFilter(_nullRenderer, "Null Renderer");

            TrySelectWidescreenHdFormat(_captureGraph, _captureFilter);

            var mt = new AMMediaType
            {
                majorType = DsGuids.MEDIATYPE_Video,
                subType = DsGuids.MEDIASUBTYPE_RGB24,
                formatType = DsGuids.FORMAT_VideoInfo
            };
            _sampleGrabber.SetMediaType(mt);
            _sampleGrabber.SetOneShot(false);
            _sampleGrabber.SetBufferSamples(false);
            _sampleGrabber.SetCallback(this, 1); // 1 = BufferCB

            Guid catPreview = DsGuids.PIN_CATEGORY_PREVIEW;
            Guid catCapture = DsGuids.PIN_CATEGORY_CAPTURE;
            Guid mediaVideo = DsGuids.MEDIATYPE_Video;

            int hr = _captureGraph.RenderStream(ref catPreview, ref mediaVideo, _captureFilter, _grabberFilter, _nullRenderer);
            if (hr < 0)
            {
                hr = _captureGraph.RenderStream(ref catCapture, ref mediaVideo, _captureFilter, _grabberFilter, _nullRenderer);
            }
            if (hr < 0)
            {
                StopPreview();
                error = $"ไม่สามารถเปิดภาพสดได้ (กล้องอาจถูกใช้งานอยู่โดย Zoom/Teams หรือไม่ส่งสัญญาณภาพ) [0x{hr:X8}]";
                return false;
            }

            var connectedMt = new AMMediaType();
            if (_sampleGrabber.GetConnectedMediaType(connectedMt) == 0 &&
                connectedMt.formatPtr != IntPtr.Zero &&
                connectedMt.formatType == DsGuids.FORMAT_VideoInfo)
            {
                var vih = Marshal.PtrToStructure<VIDEOINFOHEADER>(connectedMt.formatPtr);
                _frameWidth = vih.BmiHeader.biWidth;
                _frameHeight = Math.Abs(vih.BmiHeader.biHeight);
                _topDown = vih.BmiHeader.biHeight < 0;
                Marshal.FreeCoTaskMem(connectedMt.formatPtr);
                if (connectedMt.unkPtr != IntPtr.Zero) Marshal.Release(connectedMt.unkPtr);
            }

            _mediaControl = _graphBuilder as IMediaControl;
            if (_mediaControl == null || _mediaControl.Run() < 0)
            {
                StopPreview();
                error = "ไม่สามารถเริ่มสตรีมวิดีโอจากกล้องได้";
                return false;
            }

            _isPreviewRunning = true;
            return true;
        }
        catch (Exception ex)
        {
            StopPreview();
            error = $"ข้อผิดพลาดขณะเปิดภาพสด: {ex.Message}";
            return false;
        }
    }

    public void StopPreview()
    {
        _isPreviewRunning = false;

        try { _sampleGrabber?.SetCallback(null, 1); } catch { }
        try { _mediaControl?.Stop(); } catch { }

        if (_graphBuilder != null)
        {
            try
            {
                if (_nullRenderer != null) _graphBuilder.RemoveFilter(_nullRenderer);
                if (_grabberFilter != null) _graphBuilder.RemoveFilter(_grabberFilter);
                if (_captureFilter != null) _graphBuilder.RemoveFilter(_captureFilter);
            }
            catch { }
        }

        if (_nullRenderer != null) { Marshal.ReleaseComObject(_nullRenderer); _nullRenderer = null; }
        if (_grabberFilter != null) { Marshal.ReleaseComObject(_grabberFilter); _grabberFilter = null; }
        _sampleGrabber = null;
        _mediaControl = null;
        if (_captureGraph != null) { Marshal.ReleaseComObject(_captureGraph); _captureGraph = null; }
        if (_graphBuilder != null) { Marshal.ReleaseComObject(_graphBuilder); _graphBuilder = null; }
    }

    int ISampleGrabberCB.SampleCB(double SampleTime, IntPtr pSample) => 0;

    int ISampleGrabberCB.BufferCB(double SampleTime, IntPtr pBuffer, int BufferLen)
    {
        if (!_isPreviewRunning || pBuffer == IntPtr.Zero || BufferLen <= 0 || _frameWidth <= 0 || _frameHeight <= 0)
            return 0;

        int expected = _frameWidth * _frameHeight * 3;
        if (BufferLen < expected) return 0;

        byte[] copy = new byte[expected];
        Marshal.Copy(pBuffer, copy, 0, expected);
        FrameArrived?.Invoke(copy, _frameWidth, _frameHeight, _topDown);
        return 0;
    }

    #endregion

    private static void TrySelectWidescreenHdFormat(ICaptureGraphBuilder2 cgb, IBaseFilter captureFilter)
    {
        Guid iidSc = DsGuids.IID_IAMStreamConfig;
        Guid catCapture = DsGuids.PIN_CATEGORY_CAPTURE;
        Guid mediaVideo = DsGuids.MEDIATYPE_Video;

        IntPtr pCat = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
        IntPtr pMed = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
        try
        {
            Marshal.StructureToPtr(catCapture, pCat, false);
            Marshal.StructureToPtr(mediaVideo, pMed, false);

            if (cgb.FindInterface(pCat, pMed, captureFilter, ref iidSc, out object scObj) != 0 ||
                scObj is not IAMStreamConfig streamCfg)
            {
                return;
            }

            try
            {
                if (streamCfg.GetNumberOfCapabilities(out int count, out int capSize) != 0 || count <= 0 || capSize <= 0)
                    return;

                IntPtr sccBuf = Marshal.AllocHGlobal(capSize);
                IntPtr bestMtPtr = IntPtr.Zero;
                int bestScore = -1;

                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        if (streamCfg.GetStreamCaps(i, out IntPtr pmt, sccBuf) != 0 || pmt == IntPtr.Zero)
                            continue;

                        var candidate = Marshal.PtrToStructure<AMMediaType>(pmt);
                        int score = -1;
                        if (candidate != null &&
                            candidate.formatType == DsGuids.FORMAT_VideoInfo &&
                            candidate.formatPtr != IntPtr.Zero)
                        {
                            var vih = Marshal.PtrToStructure<VIDEOINFOHEADER>(candidate.formatPtr);
                            int w = vih.BmiHeader.biWidth;
                            int h = Math.Abs(vih.BmiHeader.biHeight);
                            bool is30Fps = vih.AvgTimePerFrame <= 420000; // >= ~24fps

                            // Prefer 1280x720 16:9 @30fps for fast, crisp conference preview, then 1920x1080, then 960x540
                            if (w == 1280 && h == 720) score = is30Fps ? 100 : 85;
                            else if (w == 1920 && h == 1080) score = is30Fps ? 90 : 70;
                            else if (w == 960 && h == 540) score = 80;
                            else if (w * 9 == h * 16 && w >= 640) score = 75;
                        }

                        if (score > bestScore)
                        {
                            if (bestMtPtr != IntPtr.Zero) FreeMediaTypePointer(bestMtPtr);
                            bestMtPtr = pmt;
                            bestScore = score;
                        }
                        else
                        {
                            FreeMediaTypePointer(pmt);
                        }
                    }

                    if (bestMtPtr != IntPtr.Zero)
                    {
                        var chosen = Marshal.PtrToStructure<AMMediaType>(bestMtPtr);
                        if (chosen != null)
                        {
                            streamCfg.SetFormat(chosen);
                        }
                        FreeMediaTypePointer(bestMtPtr);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(sccBuf);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(streamCfg);
            }
        }
        catch
        {
            // Keep default stream format if negotiation fails
        }
        finally
        {
            Marshal.FreeHGlobal(pCat);
            Marshal.FreeHGlobal(pMed);
        }
    }

    private static void FreeMediaTypePointer(IntPtr pmt)
    {
        if (pmt == IntPtr.Zero) return;
        var mt = Marshal.PtrToStructure<AMMediaType>(pmt);
        if (mt != null)
        {
            if (mt.formatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mt.formatPtr);
            if (mt.unkPtr != IntPtr.Zero) Marshal.Release(mt.unkPtr);
        }
        Marshal.FreeCoTaskMem(pmt);
    }

    private void ReleaseFilter()
    {
        StopAllRelativeMotors();
        if (_captureFilter != null)
        {
            try { Marshal.ReleaseComObject(_captureFilter); } catch { }
            _captureFilter = null;
        }
        CurrentDevice = null;
    }

    public void Dispose()
    {
        StopPreview();
        ReleaseFilter();
    }
}
