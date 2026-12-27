using System.Runtime.InteropServices;

namespace CODMControllerProbe;

/// <summary>
/// Xbox One / Xbox Series S|X 手柄（VID 045E）HID 直读回退通道。
/// 微软原装 One/Series 手柄在 Windows 下通常走 XInput（xinput1_4，有线/接收器/蓝牙经 HidBthGip），
/// 但部分第三方"Xbox One 协议"手柄没有 XInput 驱动、XInputGetState 枚举不到，
/// 此时从 HID 输入报告直读（有线报告 ID 0x07，布局与微软手柄一致）。
/// 键位归一化为 XInput 语义位后进既有转发管线，与 Sony/XInput 通道完全统一。
/// </summary>
public static class XboxHidPad
{
    // A pending read must own its handle, buffer and cancellation token. A reader
    // retiring after replug cannot write to or close the replacement session.
    private sealed class Session(Stream input, string path, string name, int length)
    {
        internal readonly Stream Input=input;
        internal readonly string Path=path, Name=name;
        internal readonly CancellationTokenSource Cancellation=new();
        internal readonly int Length=length;
        internal long LastInput;
        internal XInputNative.XInputGamepad Frame;
    }
    private static readonly object Gate=new();
    private static Session? _session;
    public static bool IsOpen {get{lock(Gate)return _session!=null;}}
    public static string DeviceName {get{lock(Gate)return _session?.Name??"";}}
    public static string DevicePath {get{lock(Gate)return _session?.Path??"";}}

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr sec,uint disp,uint flags,IntPtr tmpl);
    [DllImport("hid.dll",SetLastError=true)]
    private static extern bool HidD_SetOutputReport(Microsoft.Win32.SafeHandles.SafeFileHandle handle,byte[] report,uint length);
    [DllImport("hid.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool HidD_GetProductString(Microsoft.Win32.SafeHandles.SafeFileHandle handle,System.Text.StringBuilder text,uint size);

    public static void SetRumble(byte large,byte small)
    {
        FileStream? stream;
        lock(Gate)stream=_session?.Input as FileStream;
        if(stream==null)return;
        var buf=new byte[13];buf[0]=0x03;buf[3]=large;buf[4]=small;
        try{HidD_SetOutputReport(stream.SafeFileHandle,buf,(uint)buf.Length);}
        catch(ObjectDisposedException){} // Unplugged between lookup and dispatch.
    }

    internal static bool Supported(ControllerDevice d)
    {
        if(!d.Gamepad||d.Virtual||d.Protected||!d.Path.StartsWith(@"\\?\hid#",StringComparison.OrdinalIgnoreCase))return false;
        var id=d.Path.Split('#')[1];
        return id.StartsWith("vid_045e&pid_",StringComparison.OrdinalIgnoreCase) && id.Contains("&ig_",StringComparison.OrdinalIgnoreCase);
    }
    public static string FindPath()=>DeviceCatalog.Enumerate().FirstOrDefault(Supported)?.Path??"";

    public static bool Open(IEnumerable<ControllerDevice>? known=null)
    {
        Close();
        var d=(known??DeviceCatalog.Enumerate()).FirstOrDefault(Supported);
        if(d==null)return false;
        var handle=CreateFile(d.Path,0xc0000000,7,IntPtr.Zero,3,0x40000000,IntPtr.Zero);
        if(handle.IsInvalid){handle.Dispose();return false;}
        try{
            var sb=new System.Text.StringBuilder(256);
            var name=HidD_GetProductString(handle,sb,512)&&sb.Length>0?sb.ToString().Trim():d.Path.Split('#')[1].ToUpperInvariant();
            var session=new Session(new FileStream(handle,FileAccess.Read,1,true),d.Path,name,Math.Max(64,(int)d.ReportLength));
            lock(Gate){
                if(_session!=null){session.Input.Dispose();session.Cancellation.Dispose();return false;}
                _session=session;
            }
            _=Task.Run(()=>ReadLoop(session));
            return true;
        }catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException){
            handle.Dispose();return false;
        }
    }

    public static void Close()
    {
        Session? s;
        lock(Gate){s=_session;_session=null;}
        if(s==null)return;
        try{s.Cancellation.Cancel();}catch(ObjectDisposedException){}
        // ReadLoop disposes its own FileStream, including reads cancelled during a replug.
    }

    private static async Task ReadLoop(Session s)
    {
        var buf=new byte[s.Length];
        try{
            while(!s.Cancellation.IsCancellationRequested){
                int count=await s.Input.ReadAsync(buf.AsMemory(),s.Cancellation.Token).ConfigureAwait(false);
                if(count==0)break;
                if(count<9||buf[0]!=0x07)continue;
                var frame=ParseReport(buf);
                lock(Gate){
                    if(_session!=s)break;
                    s.Frame=frame;s.LastInput=Environment.TickCount64;
                }
            }
        }
        catch(OperationCanceledException){}
        catch(ObjectDisposedException){}
        catch(IOException e){TestLog.Add("Xbox HID 输入已断开："+e.Message);}
        finally{
            lock(Gate){if(_session==s)_session=null;}
            s.Input.Dispose();s.Cancellation.Dispose();
        }
    }

    /// <summary>
    /// 解析 Xbox One 有线输入报告（report ID 0x07，64 字节）：
    /// [0]=0x07
    /// [1]=buttons1: bit0=Up bit1=Down bit2=Left bit3=Right bit4=Start bit5=Back bit6=LS bit7=RS
    /// [2]=buttons2: bit0=LB bit1=RB bit2=Logo bit3=A bit4=B bit5=X bit6=Y bit7=Share(Series)
    /// [3..6]=LX LY RX RY（0..255 中心 128）
    /// [7]=LT [8]=RT
    /// </summary>
    private static XInputNative.XInputGamepad ParseReport(byte[] buf)
    {
        int b1 = buf[1], b2 = buf[2];
        ushort wButtons = 0;
        // buttons1
        if ((b1 & 0x01) != 0) wButtons |= 0x0001; // Up
        if ((b1 & 0x02) != 0) wButtons |= 0x0002; // Down
        if ((b1 & 0x04) != 0) wButtons |= 0x0004; // Left
        if ((b1 & 0x08) != 0) wButtons |= 0x0008; // Right
        if ((b1 & 0x10) != 0) wButtons |= 0x0010; // Start
        if ((b1 & 0x20) != 0) wButtons |= 0x0020; // Back
        if ((b1 & 0x40) != 0) wButtons |= 0x0040; // LS → LeftThumb
        if ((b1 & 0x80) != 0) wButtons |= 0x0080; // RS → RightThumb
        // buttons2
        if ((b2 & 0x01) != 0) wButtons |= 0x0100; // LB → LeftShoulder
        if ((b2 & 0x02) != 0) wButtons |= 0x0200; // RB → RightShoulder
        if ((b2 & 0x04) != 0) wButtons |= 0x0400; // Logo(Home 西瓜键) → 切光标/按键映射触发位
        if ((b2 & 0x08) != 0) wButtons |= 0x1000; // A
        if ((b2 & 0x10) != 0) wButtons |= 0x2000; // B
        if ((b2 & 0x20) != 0) wButtons |= 0x4000; // X
        if ((b2 & 0x40) != 0) wButtons |= 0x8000; // Y

        // 摇杆/扳机：0..255（中心 128）→ XInput -32768..32767；Y 反转（Xbox 下=0 → XInput 上=+32767）
        short sLX = ClampShort((buf[3] - 128) * 257);
        short sLY = ClampShort((128 - buf[4]) * 257);
        short sRX = ClampShort((buf[5] - 128) * 257);
        short sRY = ClampShort((128 - buf[6]) * 257);

        var g = new XInputNative.XInputGamepad
        {
            wButtons = wButtons,
            bLeftTrigger = buf[7],
            bRightTrigger = buf[8],
            sThumbLX = sLX,
            sThumbLY = sLY,
            sThumbRX = sRX,
            sThumbRY = sRY,
        };

        return g;
    }

    private static short ClampShort(int v) => (short)Math.Clamp(v, short.MinValue, short.MaxValue);

    public static bool Read(out XInputNative.XInputGamepad g)
    {
        lock(Gate){
            g=default;
            if(_session==null||_session.LastInput==0||Environment.TickCount64-_session.LastInput>600)return false;
            g=_session.Frame;return true;
        }
    }
    public static string KindName()=>DeviceName;
}
