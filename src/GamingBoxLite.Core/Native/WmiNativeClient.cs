using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace GamingBoxLite.Core.Native;

/// <summary>
/// Native x64 COM vtable client for root\wmi MICommonInterface.MiInterface and HID_EVENT20.
/// All calls run on a dedicated MTA thread so STA WPF UI threads stay responsive and free of reentrancy.
/// </summary>
public sealed unsafe class WmiNativeClient : IDisposable
{
    private const uint CLSCTX_INPROC_SERVER = 1;
    private const uint RPC_C_AUTHN_WINNT = 10;
    private const uint RPC_C_AUTHZ_NONE = 0;
    private const uint RPC_C_AUTHN_LEVEL_CALL = 3;
    private const uint RPC_C_IMP_LEVEL_IMPERSONATE = 3;
    private const uint EOAC_NONE = 0;

    private const int WBEM_FLAG_RETURN_IMMEDIATELY = 0x10;
    private const int WBEM_FLAG_FORWARD_ONLY = 0x20;
    private const int WBEM_S_NO_ERROR = 0;
    private const int WBEM_S_FALSE = 1;
    private const int WBEM_S_TIMEDOUT = 0x40004;
    private const int WBEM_E_NOT_FOUND = unchecked((int)0x80041002);
    private const int WBEM_E_INVALID_CLASS = unchecked((int)0x80041010);
    private const int WBEM_E_INVALID_OBJECT_PATH = unchecked((int)0x8004103A);

    private const ushort VT_EMPTY = 0;
    private const ushort VT_BSTR = 8;
    private const ushort VT_UI1 = 17;
    private const ushort VT_ARRAY = 0x2000;
    private const ushort VT_ARRAY_UI1 = VT_ARRAY | VT_UI1;

    private const string DefaultInstancePath = @"MICommonInterface.InstanceName='ACPI\PNP0C14\MIFS_0'";

    private static readonly string[] HidEventClasses =
    [
        "HID_EVENT20",
        "HID_EVENT21",
        "HID_EVENT22",
        "HID_EVENT23"
    ];

    private static readonly Guid CLSID_WbemLocator = new("4590F811-1D3A-11D0-891F-00AA004B2E24");
    private static readonly Guid IID_IWbemLocator = new("DC12A687-737F-11CF-884D-00AA004B2E24");

    private readonly BlockingCollection<Action> _workQueue = new();
    private readonly Thread _workerThread;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly TaskCompletionSource<bool> _listenerStartTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? _eventThread;
    private string _instancePath = DefaultInstancePath;
    private bool _disposed;

    public event Action<byte[]>? HidEventReceived;
    public event Action<string, byte[]>? RawWmiEventReceived;
    public event Action<string>? EventListenerError;

    public WmiNativeClient()
    {
        _workerThread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "GamingBoxLite.WmiMtaWorker"
        };
        _workerThread.SetApartmentState(ApartmentState.MTA);
        _workerThread.Start();
    }

    public Task<byte[]> ExecuteMiInterfaceAsync(byte[] inData32, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inData32);
        if (inData32.Length != 32)
        {
            throw new ArgumentException("InData must be exactly 32 bytes.", nameof(inData32));
        }

        ObjectDisposedException.ThrowIf(_disposed, this);

        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var copy = (byte[])inData32.Clone();

        _workQueue.Add(() =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                tcs.TrySetCanceled(cancellationToken);
                return;
            }

            try
            {
                byte[] outData = ExecuteMiInterfaceInternal(copy);
                tcs.TrySetResult(outData);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }, _disposeCts.Token);

        return tcs.Task;
    }

    public byte[] ExecuteMiInterfaceSync(byte[] inData32)
    {
        return ExecuteMiInterfaceAsync(inData32).GetAwaiter().GetResult();
    }

    public void StartHidEventListener()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_eventThread is not null)
        {
            return;
        }

        _eventThread = new Thread(HidEventLoop)
        {
            IsBackground = true,
            Name = "GamingBoxLite.HidEvent20"
        };
        _eventThread.SetApartmentState(ApartmentState.MTA);
        _eventThread.Start();
    }

    public Task<bool> StartHidEventListenerAsync()
    {
        StartHidEventListener();
        return _listenerStartTcs.Task;
    }

    private void* _pServices;

    private void WorkerLoop()
    {
        bool comInitialized = CoInitializeEx(null, 0) >= 0;
        try
        {
            foreach (Action action in _workQueue.GetConsumingEnumerable(_disposeCts.Token))
            {
                action();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (_pServices != null)
            {
                ComRelease(_pServices);
                _pServices = null;
            }
            if (comInitialized)
            {
                CoUninitialize();
            }
        }
    }

    private void EnsureConnected()
    {
        if (_pServices != null)
        {
            return;
        }

        _pServices = ConnectToRootWmi();
    }

    private byte[] ExecuteMiInterfaceInternal(byte[] inData32)
    {
        EnsureConnected();

        try
        {
            return InvokeMiMethod(_pServices, _instancePath, inData32);
        }
        catch (COMException ex) when (ex.HResult == WBEM_E_NOT_FOUND || ex.HResult == WBEM_E_INVALID_OBJECT_PATH)
        {
            string? discovered = TryDiscoverInstancePath(_pServices);
            if (!string.IsNullOrWhiteSpace(discovered) && !string.Equals(discovered, _instancePath, StringComparison.Ordinal))
            {
                _instancePath = discovered;
                return InvokeMiMethod(_pServices, _instancePath, inData32);
            }

            throw;
        }
        catch (COMException ex) when (IsRpcReconnectable(ex.HResult))
        {
            if (_pServices != null)
            {
                ComRelease(_pServices);
                _pServices = null;
            }

            EnsureConnected();
            return InvokeMiMethod(_pServices, _instancePath, inData32);
        }
    }

    private static bool IsRpcReconnectable(int hr) =>
        hr == unchecked((int)0x800706BA) || // RPC_S_SERVER_UNAVAILABLE
        hr == unchecked((int)0x800706BE) || // RPC_S_CALL_FAILED
        hr == unchecked((int)0x80010108);   // RPC_E_DISCONNECTED

    private static void* ConnectToRootWmi()
    {
        Guid clsid = CLSID_WbemLocator;
        Guid iid = IID_IWbemLocator;
        void* pLocator = null;
        int hr = CoCreateInstance(&clsid, null, CLSCTX_INPROC_SERVER, &iid, &pLocator);
        ThrowIfFailed(hr, "CoCreateInstance(IWbemLocator)");

        nint bstrNamespace = SysAllocString(@"root\wmi");
        void* pServices = null;
        try
        {
            var connectServer = (delegate* unmanaged[Stdcall]<void*, nint, nint, nint, nint, int, nint, void*, void**, int>)GetVTableSlot(pLocator, 3);
            hr = connectServer(pLocator, bstrNamespace, 0, 0, 0, 0, 0, null, &pServices);
            ThrowIfFailed(hr, @"IWbemLocator::ConnectServer(root\wmi)");

            hr = CoSetProxyBlanket(
                pServices,
                RPC_C_AUTHN_WINNT,
                RPC_C_AUTHZ_NONE,
                null,
                RPC_C_AUTHN_LEVEL_CALL,
                RPC_C_IMP_LEVEL_IMPERSONATE,
                null,
                EOAC_NONE);
            ThrowIfFailed(hr, "CoSetProxyBlanket(IWbemServices)");

            void* result = pServices;
            pServices = null;
            return result;
        }
        finally
        {
            SysFreeString(bstrNamespace);
            if (pServices != null)
            {
                ComRelease(pServices);
            }
            ComRelease(pLocator);
        }
    }

    private static string? TryDiscoverInstancePath(void* pServices)
    {
        nint bstrWql = SysAllocString("WQL");
        nint bstrQuery = SysAllocString("SELECT __RELPATH FROM MICommonInterface");
        void* pEnum = null;
        void* pObj = null;

        try
        {
            var execQuery = (delegate* unmanaged[Stdcall]<void*, nint, nint, int, void*, void**, int>)GetVTableSlot(pServices, 20);
            int hr = execQuery(pServices, bstrWql, bstrQuery, WBEM_FLAG_FORWARD_ONLY | WBEM_FLAG_RETURN_IMMEDIATELY, null, &pEnum);
            if (hr < 0 || pEnum == null)
            {
                return null;
            }

            _ = CoSetProxyBlanket(pEnum, RPC_C_AUTHN_WINNT, RPC_C_AUTHZ_NONE, null, RPC_C_AUTHN_LEVEL_CALL, RPC_C_IMP_LEVEL_IMPERSONATE, null, EOAC_NONE);

            var next = (delegate* unmanaged[Stdcall]<void*, int, uint, void**, uint*, int>)GetVTableSlot(pEnum, 4);
            uint returned = 0;
            hr = next(pEnum, 2000, 1, &pObj, &returned);
            if (hr < 0 || returned == 0 || pObj == null)
            {
                return null;
            }

            VARIANT val = default;
            VariantInit(&val);
            try
            {
                var getProp = (delegate* unmanaged[Stdcall]<void*, char*, int, VARIANT*, int*, int*, int>)GetVTableSlot(pObj, 4);
                fixed (char* pPropName = "__RELPATH")
                {
                    hr = getProp(pObj, pPropName, 0, &val, null, null);
                }

                if (hr >= 0 && val.vt == VT_BSTR && val.ptrVal != 0)
                {
                    return Marshal.PtrToStringBSTR(val.ptrVal);
                }

                return null;
            }
            finally
            {
                _ = VariantClear(&val);
            }
        }
        finally
        {
            if (pObj != null) ComRelease(pObj);
            if (pEnum != null) ComRelease(pEnum);
            SysFreeString(bstrQuery);
            SysFreeString(bstrWql);
        }
    }

    private static byte[] InvokeMiMethod(void* pServices, string instancePath, byte[] inData32)
    {
        nint bstrClass = SysAllocString("MICommonInterface");
        nint bstrMethod = SysAllocString("MiInterface");
        nint bstrInstance = SysAllocString(instancePath);

        void* pClass = null;
        void* pInSignature = null;
        void* pInParams = null;
        void* pOutParams = null;

        try
        {
            var getObject = (delegate* unmanaged[Stdcall]<void*, nint, int, void*, void**, void**, int>)GetVTableSlot(pServices, 6);
            int hr = getObject(pServices, bstrClass, 0, null, &pClass, null);
            ThrowIfFailed(hr, "IWbemServices::GetObject(MICommonInterface)");

            var getMethod = (delegate* unmanaged[Stdcall]<void*, char*, int, void**, void**, int>)GetVTableSlot(pClass, 19);
            fixed (char* pMethodName = "MiInterface")
            {
                hr = getMethod(pClass, pMethodName, 0, &pInSignature, null);
            }
            ThrowIfFailed(hr, "IWbemClassObject::GetMethod(MiInterface)");

            if (pInSignature == null)
            {
                throw new InvalidOperationException("MiInterface returned null input parameter signature.");
            }

            var spawnInstance = (delegate* unmanaged[Stdcall]<void*, int, void**, int>)GetVTableSlot(pInSignature, 15);
            hr = spawnInstance(pInSignature, 0, &pInParams);
            ThrowIfFailed(hr, "IWbemClassObject::SpawnInstance(InParams)");

            VARIANT vIn = default;
            VariantInit(&vIn);
            try
            {
                nint psa = SafeArrayCreateVector(VT_UI1, 0, (uint)inData32.Length);
                if (psa == 0)
                {
                    throw new InvalidOperationException("SafeArrayCreateVector failed for InData.");
                }

                vIn.vt = VT_ARRAY_UI1;
                vIn.ptrVal = psa;

                byte* pRawData = null;
                hr = SafeArrayAccessData(psa, &pRawData);
                ThrowIfFailed(hr, "SafeArrayAccessData(InData)");
                try
                {
                    Marshal.Copy(inData32, 0, (nint)pRawData, inData32.Length);
                }
                finally
                {
                    _ = SafeArrayUnaccessData(psa);
                }

                var putProp = (delegate* unmanaged[Stdcall]<void*, char*, int, VARIANT*, int, int>)GetVTableSlot(pInParams, 5);
                fixed (char* pInName = "InData")
                {
                    hr = putProp(pInParams, pInName, 0, &vIn, 0);
                }
                ThrowIfFailed(hr, "IWbemClassObject::Put(InData)");
            }
            finally
            {
                _ = VariantClear(&vIn);
            }

            var execMethod = (delegate* unmanaged[Stdcall]<void*, nint, nint, int, void*, void*, void**, void**, int>)GetVTableSlot(pServices, 24);
            hr = execMethod(pServices, bstrInstance, bstrMethod, 0, null, pInParams, &pOutParams, null);
            ThrowIfFailed(hr, "IWbemServices::ExecMethod(MiInterface)");

            if (pOutParams == null)
            {
                throw new InvalidOperationException("MiInterface returned null output object.");
            }

            return ReadByteArrayProperty(pOutParams, "OutData");
        }
        finally
        {
            if (pOutParams != null) ComRelease(pOutParams);
            if (pInParams != null) ComRelease(pInParams);
            if (pInSignature != null) ComRelease(pInSignature);
            if (pClass != null) ComRelease(pClass);

            SysFreeString(bstrInstance);
            SysFreeString(bstrMethod);
            SysFreeString(bstrClass);
        }
    }

    private void HidEventLoop()
    {
        bool comInitialized = CoInitializeEx(null, 0) >= 0;
        void* pSvc = null;
        nint bstrWql = SysAllocString("WQL");
        var allocatedBstrs = new List<nint>(HidEventClasses.Length);
        var subscriptions = new List<(string ClassName, nint EnumPtr)>(HidEventClasses.Length);

        try
        {
            pSvc = ConnectToRootWmi();
            var execNotify = (delegate* unmanaged[Stdcall]<void*, nint, nint, int, void*, void**, int>)GetVTableSlot(pSvc, 22);

            for (int i = 0; i < HidEventClasses.Length; i++)
            {
                string className = HidEventClasses[i];
                nint bstrQuery = SysAllocString($"SELECT * FROM {className}");
                allocatedBstrs.Add(bstrQuery);

                void* pEnum = null;
                int hr = execNotify(
                    pSvc,
                    bstrWql,
                    bstrQuery,
                    WBEM_FLAG_FORWARD_ONLY | WBEM_FLAG_RETURN_IMMEDIATELY,
                    null,
                    &pEnum);

                if (hr < 0 || pEnum == null)
                {
                    if (pEnum != null)
                    {
                        ComRelease(pEnum);
                    }

                    if (i == 0)
                    {
                        ThrowIfFailed(hr < 0 ? hr : unchecked((int)0x80041002), $"ExecNotificationQuery({className})");
                    }

                    continue;
                }

                _ = CoSetProxyBlanket(pEnum, RPC_C_AUTHN_WINNT, RPC_C_AUTHZ_NONE, null, RPC_C_AUTHN_LEVEL_CALL, RPC_C_IMP_LEVEL_IMPERSONATE, null, EOAC_NONE);
                subscriptions.Add((className, (nint)pEnum));
            }

            _ = _listenerStartTcs.TrySetResult(subscriptions.Count > 0);

            while (!_disposeCts.IsCancellationRequested)
            {
                bool anyError = false;

                for (int i = 0; i < subscriptions.Count && !_disposeCts.IsCancellationRequested; i++)
                {
                    (string className, nint enumPtr) = subscriptions[i];
                    void* pCurEnum = (void*)enumPtr;
                    var next = (delegate* unmanaged[Stdcall]<void*, int, uint, void**, uint*, int>)GetVTableSlot(pCurEnum, 4);
                    bool firstPollOfPrimary = i == 0;

                    while (!_disposeCts.IsCancellationRequested)
                    {
                        void* pEvt = null;
                        uint returned = 0;
                        int timeoutMs = firstPollOfPrimary ? 150 : 0;
                        firstPollOfPrimary = false;
                        int hr = next(pCurEnum, timeoutMs, 1, &pEvt, &returned);
                        if (hr is WBEM_S_TIMEDOUT or WBEM_S_FALSE)
                        {
                            break;
                        }

                        if (hr < 0)
                        {
                            if (i > 0 && hr is WBEM_E_INVALID_CLASS or WBEM_E_NOT_FOUND)
                            {
                                ComRelease(pCurEnum);
                                subscriptions.RemoveAt(i);
                                i--;
                                break;
                            }

                            anyError = true;
                            EventListenerError?.Invoke($"{className} Next failed: 0x{hr:X8}");
                            break;
                        }

                        if (returned == 0 || pEvt == null)
                        {
                            break;
                        }

                        try
                        {
                            byte[] detail = ReadByteArrayProperty(pEvt, "EventDetail");
                            if (detail.Length > 0)
                            {
                                RawWmiEventReceived?.Invoke(className, detail);
                                HidEventReceived?.Invoke(detail);
                            }
                        }
                        catch (Exception ex)
                        {
                            EventListenerError?.Invoke(ex.Message);
                        }
                        finally
                        {
                            ComRelease(pEvt);
                        }
                    }
                }

                if (anyError || subscriptions.Count == 0)
                {
                    _ = _disposeCts.Token.WaitHandle.WaitOne(1500);
                }
            }
        }
        catch (Exception ex)
        {
            EventListenerError?.Invoke($"HID_EVENT listener stopped: {ex.Message}");
            _ = _listenerStartTcs.TrySetResult(false);
        }
        finally
        {
            _ = _listenerStartTcs.TrySetResult(false);
            foreach ((_, nint enumPtr) in subscriptions)
            {
                ComRelease((void*)enumPtr);
            }
            if (pSvc != null) ComRelease(pSvc);
            foreach (nint bstr in allocatedBstrs)
            {
                SysFreeString(bstr);
            }
            SysFreeString(bstrWql);
            if (comInitialized)
            {
                CoUninitialize();
            }
        }
    }

    private static byte[] ReadByteArrayProperty(void* pObj, string propertyName)
    {
        VARIANT vOut = default;
        VariantInit(&vOut);
        try
        {
            var getProp = (delegate* unmanaged[Stdcall]<void*, char*, int, VARIANT*, int*, int*, int>)GetVTableSlot(pObj, 4);
            int hr;
            fixed (char* pPropName = propertyName)
            {
                hr = getProp(pObj, pPropName, 0, &vOut, null, null);
            }
            ThrowIfFailed(hr, $"IWbemClassObject::Get({propertyName})");

            if (vOut.vt == VT_EMPTY || vOut.ptrVal == 0 || vOut.vt != VT_ARRAY_UI1)
            {
                return [];
            }

            nint psa = vOut.ptrVal;
            ThrowIfFailed(SafeArrayGetLBound(psa, 1, out int lBound), "SafeArrayGetLBound");
            ThrowIfFailed(SafeArrayGetUBound(psa, 1, out int uBound), "SafeArrayGetUBound");
            int length = uBound - lBound + 1;
            if (length <= 0)
            {
                return [];
            }

            var bytes = new byte[length];
            byte* pRaw = null;
            ThrowIfFailed(SafeArrayAccessData(psa, &pRaw), "SafeArrayAccessData(Out)");
            try
            {
                Marshal.Copy((nint)pRaw, bytes, 0, length);
            }
            finally
            {
                _ = SafeArrayUnaccessData(psa);
            }

            return bytes;
        }
        finally
        {
            _ = VariantClear(&vOut);
        }
    }

    private static void* GetVTableSlot(void* comPtr, int index)
    {
        void** vtable = *(void***)comPtr;
        return vtable[index];
    }

    private static void ComRelease(void* comPtr)
    {
        if (comPtr == null) return;
        var release = (delegate* unmanaged[Stdcall]<void*, uint>)GetVTableSlot(comPtr, 2);
        release(comPtr);
    }

    [SuppressMessage("Usage", "CA2201:Do not raise reserved exception types", Justification = "Custom COM vtable interop surfaces WMI HRESULTs with operation context as COMException.")]
    private static void ThrowIfFailed(int hr, string operation)
    {
        if (hr < 0)
        {
            throw new COMException($"{operation} failed with HRESULT 0x{hr:X8}", hr);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _disposeCts.Cancel();
        _workQueue.CompleteAdding();
        _workerThread.Join(1500);
        _eventThread?.Join(1500);
        _disposeCts.Dispose();
        _workQueue.Dispose();
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct VARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public nint ptrVal;
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(void* pvReserved, uint dwCoInit);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(Guid* rclsid, void* pUnkOuter, uint dwClsContext, Guid* riid, void** ppv);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoSetProxyBlanket(
        void* pProxy,
        uint dwAuthnSvc,
        uint dwAuthzSvc,
        void* pServerPrincName,
        uint dwAuthnLevel,
        uint dwImpLevel,
        void* pAuthInfo,
        uint dwCapabilities);

    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint SysAllocString([MarshalAs(UnmanagedType.LPWStr)] string psz);

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern void SysFreeString(nint bstrString);

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern nint SafeArrayCreateVector(ushort vt, int lLbound, uint cElements);

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int SafeArrayGetLBound(nint psa, uint nDim, out int plLbound);

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int SafeArrayGetUBound(nint psa, uint nDim, out int puBound);

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int SafeArrayAccessData(nint psa, byte** ppvData);

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int SafeArrayUnaccessData(nint psa);

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern void VariantInit(VARIANT* pvarg);

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int VariantClear(VARIANT* pvarg);
}
