namespace CODMControllerProbe;

public partial class MainForm
{
    private readonly object _inputSessionGate=new();
    private readonly HashSet<string> _isolatedPhysicalIds=new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _physicalSessionReady;
    private volatile bool _physicalSessionPreparing;
    private volatile bool _physicalXInputCandidate;
    private long _nextSourceProbe;
    private bool _startingConversion,_isolationApplied;
    private volatile bool _closingInputSession;
    private int _inputSessionGeneration;
    private volatile ControllerDevice[] _verifiedSources=Array.Empty<ControllerDevice>();
    private void PublishVerifiedSources(ControllerDevice[] devices)
    {
        _verifiedSources=devices;
        _physicalXInputCandidate=ControllerVisuals.HasPhysicalXInputCandidate(devices) &&
            !devices.Any(d=>d.Virtual && (d.Xbox || d.Id.Contains("&IG_",StringComparison.OrdinalIgnoreCase)));
    }
    private string _conversionError="";
    private long _nextIsolationRetry;
    private bool PreparePhysicalInputSession(ControllerDevice[]? discovered=null)
    {
        if(UiPreview.Enabled)return false;
        lock(_inputSessionGate)
        {
            _physicalSessionReady=false;
            bool changed=false;
            try
            {
                if(_closingInputSession)return false;
                var games=BlockingGameProcesses();
                if(games.Count>0)throw new IOException(Lang.T("请先退出游戏及模拟器，再启动转换：","Close the game and emulator before conversion: ")+string.Join(", ",games.Select(p=>$"{p.Name} (PID {p.Id})")));
                var components=ComponentProbe.Capture(AppContext.BaseDirectory);
                _componentReadyObserved=components.Ready;_componentWaiting=!components.Ready;
                if(!components.Ready)throw new IOException(components.Message);
                if(!_isolationApplied&&!HidHideManager.RecoverPreviousSession(out _,out string recoveryError))throw new IOException(recoveryError);
                var devices=discovered??DeviceCatalog.Enumerate().ToArray();

                var candidates=DeviceCatalog.HideCandidates(devices);
                if(candidates.Count>0)
                {
                    IsolationProbe.StartWatchdog();
                    changed=true;
                    if(HidHideManager.HideDevices(candidates)==0)throw new IOException(HidHideManager.LastError);
                    _isolationApplied=true;
                    var check=IsolationProbe.Verify(candidates,requireVirtual:false);
                    if(!check.Verified)throw new IOException(check.Message);
                    _isolatedPhysicalIds.UnionWith(candidates);
                }
                if(_closingInputSession){HidHideManager.Restore();return false;}
                PublishVerifiedSources(devices);
                _conversionError="";_physicalSessionReady=true;
                TestLog.Add("启动检查完成：物理设备已隔离或等待接入；输入循环不执行驱动配置调用");
                return true;
            }
            catch(Exception ex)
            {
                _conversionError=ex.Message;
                if(changed)
                {
                    _isolatedPhysicalIds.Clear();
                    _isolationApplied=false;
                    if(!HidHideManager.Restore())
                        _conversionError+=" · "+Lang.T("设备恢复待完成：","Device restoration incomplete: ")+HidHideManager.LastError;
                }
                TestLog.Add("转换准备失败："+ex.Message);return false;
            }
        }
    }
    private void CheckNewPhysicalDevices()
    {
        if(UiPreview.Enabled||!_running||_physicalSessionPreparing||_closingInputSession)return;
        var devices=_controllerDiscovery.Devices;
        var candidates=DeviceCatalog.HideCandidates(devices);
        if(!Monitor.TryEnter(_inputSessionGate))return;
        try
        {
            // Previously failed preparation may leave the old set unchanged. Do not
            // return forever in that state when the new controller is unplugged.
            if(_physicalSessionReady && candidates.All(_isolatedPhysicalIds.Contains))
            {
                PublishVerifiedSources(devices);
                return;
            }
            _physicalSessionReady=false;
            if(Environment.TickCount64<_nextIsolationRetry)return;
            _physicalSessionPreparing=true;
            int generation=_inputSessionGeneration;
            _=Task.Run(()=>
            {
                lock(_inputSessionGate)
                {
                    if(generation!=_inputSessionGeneration)return;
                    try
                    {
                        if(!_running||_closingInputSession)return;
                        bool ready=PreparePhysicalInputSession(devices);
                        _nextIsolationRetry=Environment.TickCount64+(ready?0:5000);
                        if(ready)Interlocked.Exchange(ref _nextSourceProbe,0);
                    }
                    finally{_physicalSessionPreparing=false;}
                }
            });
        }
        finally{Monitor.Exit(_inputSessionGate);}
    }
    private bool RestorePhysicalInputSession()
    {
        if(UiPreview.Enabled)return true;
        lock(_inputSessionGate)
        {
            // A scheduled re-check must not reapply driver settings after Stop.
            _inputSessionGeneration++;
            _physicalSessionPreparing=false;
            _physicalSessionReady=false;
            _nextIsolationRetry=0;
            PublishVerifiedSources(Array.Empty<ControllerDevice>());
            bool restored=HidHideManager.Restore();_isolatedPhysicalIds.Clear();
            // The next Start must retry recovery even if this Stop could not restore.
            _isolationApplied=false;
            if(restored)_conversionError="";
            if(!restored){_conversionError=Lang.T("停止后设备恢复待完成：","Device restoration incomplete: ")+HidHideManager.LastError;TestLog.Add(_conversionError);}
            return restored;
        }
    }
}
