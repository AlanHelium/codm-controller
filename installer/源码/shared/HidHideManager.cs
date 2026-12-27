using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Diagnostics;
using System.Text.Json.Serialization;

namespace CODMControllerProbe;

/// <summary>
/// HidHide 驱动配置封装（官方 IOCTL 协议）。
/// 控制设备：\\.\HidHide（无需管理员权限）；同一时刻仅一个句柄，用完即关。
/// 功能号（docs.nefarius.at/projects/HidHide/API-Documentation + DEVELOPER.md）：
///   2048/2049 whitelist get/set；2050/2051 blacklist get/set；
///   2052/2053 active get/set；2054/2055 whitelist-inverse get/set；
///   2056/2057 session-blacklist add/clear（仅新驱动支持，老驱动 1.4.181 返回错误 87，不可用）。
/// 列表 payload 为 MULTI_SZ（宽字符、双重 \0 结尾，字节数必须为偶数）。
/// 隐藏方案：持久黑名单（2050/2051，官方客户端同款，老驱动支持）；启动时备份原值，退出时恢复。
/// </summary>
public static class HidHideManager
{
    /// <summary>最近一次 HideDevices 的失败环节（空=成功/未执行），用于真实环境定位双输入根因。</summary>
    public static string LastError = "";

    private const uint FN_GET_WHITELIST = 2048, FN_SET_WHITELIST = 2049;
    private const uint FN_GET_BLACKLIST = 2050, FN_SET_BLACKLIST = 2051;
    private const uint FN_GET_ACTIVE = 2052, FN_SET_ACTIVE = 2053;
    private const uint FN_GET_WHITELIST_INVERSE = 2054, FN_SET_WHITELIST_INVERSE = 2055;
    private const uint FN_ADD_SESSION_BLACKLIST = 2056, FN_CLR_SESSION_BLACKLIST = 2057;

    // A session is not considered installed until a durable journal exists.
    private static bool _saved;
    private static readonly object Gate = new();
    private const string RecoveryLock = @"Global\CODMControllerProbe_HidHideJournal";
    private static string SnapshotPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CODMControllerProbe", "hidhide-session.json");

    private sealed class PersistedSnapshot
    {
        public PersistedSnapshot() { }
        [JsonRequired] public int OwnerPid { get; set; }
        [JsonRequired] public long OwnerStartTicks { get; set; }
        [JsonRequired] public List<string> AppliedBlacklist { get; set; } = new();
        [JsonRequired] public List<string> AppliedWhitelist { get; set; } = new();
        [JsonRequired] public bool Active { get; set; }
        [JsonRequired] public bool Inverse { get; set; }
        [JsonRequired] public List<string> Blacklist { get; set; } = new();
        [JsonRequired] public List<string> Whitelist { get; set; } = new();
        public bool PreserveActive { get; set; }
    }

    public sealed class SnapshotResult
    {
        public bool Success;
        public string Error = "";
        public bool Active;
        public bool Inverse;
        public List<string> Blacklist = new();
        public List<string> Whitelist = new();
    }

    /// <summary>读取当前 active/持久黑名单/白名单快照。</summary>
    public static SnapshotResult TakeSnapshot()
    {
        var result = new SnapshotResult();
        if (!TryGetActive(out result.Active))
        {
            result.Error = "读取 HidHide 启用状态失败";
            return result;
        }
        if (!TryGetInverse(out result.Inverse))
        {
            result.Error = "读取 HidHide 反向白名单状态失败";
            return result;
        }

        var black = QueryList(FN_GET_BLACKLIST, out bool blackOk);
        if (!blackOk || black == null)
        {
            result.Error = "读取 HidHide 黑名单失败";
            return result;
        }

        var white = QueryList(FN_GET_WHITELIST, out bool whiteOk);
        if (!whiteOk || white == null)
        {
            result.Error = "读取 HidHide 白名单失败";
            return result;
        }

        result.Blacklist = DecodeMultiSz(black);
        result.Whitelist = DecodeMultiSz(white);
        result.Success = true;
        return result;
    }

    /// <summary>
    /// 隐藏指定实体手柄：白名单追加本进程 + 黑名单合并设备 + 启用 active。
    /// 必须先于游戏启动调用；返回实际加入黑名单的设备数（0 表示无可隐藏设备或调用失败）。
    /// </summary>
    private static readonly HashSet<string> SessionIds = new(StringComparer.OrdinalIgnoreCase);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern uint QueryDosDevice(string drive,StringBuilder target,int count);
    public static string ToDriverImagePath(string path)
    {
        if(path.StartsWith(@"\Device\",StringComparison.OrdinalIgnoreCase)) return path;
        path=Path.GetFullPath(path);
        if(path.Length<3 || path[1]!=':') throw new IOException("不支持的程序路径："+path);
        var target=new StringBuilder(32768);
        if(QueryDosDevice(path[..2],target,target.Capacity)==0) throw new IOException("无法解析程序所在磁盘");
        return target.ToString().Split('\0')[0]+path[2..];
    }

    // The watchdog and the next process may both see the same orphan. Hold
    // this mutex for the entire read / reconcile / verify / delete operation.
    // Never wait for the owner process while holding the journal lock.
    private static T Exclusive<T>(Func<T> action, T failure)
    {
        lock(Gate)
        {
            try
            {
                using var mutex = new Mutex(false,RecoveryLock);
                bool held;
                try { held=mutex.WaitOne(1800); }
                catch(AbandonedMutexException) { held=true; }
                if(!held){LastError="其他进程正在恢复手柄，请稍后重试";return failure;}
                try { return action(); }
                finally { mutex.ReleaseMutex(); }
            }
            catch(Exception e)
            {
                LastError="无法安全处理手柄恢复记录，请稍后重试。"+e.Message;
                return failure;
            }
        }
    }
    private static readonly long ThisStart=StartTicks();
    private static long StartTicks()
    {
        using var owner=Process.GetCurrentProcess();
        return owner.StartTime.ToUniversalTime().Ticks;
    }
    private static bool Owns(PersistedSnapshot j)=>j.OwnerPid==Environment.ProcessId&&j.OwnerStartTicks==ThisStart;
    private static bool OtherOwnerAlive(PersistedSnapshot j)
    {
        if(Owns(j))return false;
        try
        {
            using var owner=Process.GetProcessById(j.OwnerPid);
            return !owner.HasExited&&owner.StartTime.ToUniversalTime().Ticks==j.OwnerStartTicks;
        }
        catch(ArgumentException) { return false; } // PID no longer present.
        // Access-denied and process-query errors do not prove the owner died.
    }
    public static int HideDevices(IEnumerable<string> deviceIds)
        => Exclusive(()=>HideDevicesCore(deviceIds),0);

    private static int HideDevicesCore(IEnumerable<string> deviceIds)
    {
        var ids=deviceIds.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        LastError="";
        if(ids.Count==0) { LastError="输入已连接，但没有找到对应的可隐藏实体设备节点"; return 0; }
        var path=Environment.ProcessPath??throw new IOException("无法读取程序路径");
        if(Path.GetFileName(path).Equals("dotnet.exe",StringComparison.OrdinalIgnoreCase)) throw new IOException("请使用发布版 EXE 启动转换，不能将共享 dotnet 宿主加入白名单");
        var self=ToDriverImagePath(path);
        var journal=ReadJournal();
        if((journal!=null&&(!_saved||!Owns(journal))) || (journal==null&&_saved))
        { LastError="上次会话尚待恢复";return 0; }

        var virtualIds=DeviceCatalog.Enumerate().Where(d=>d.Virtual).Select(d=>d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var snap=TakeSnapshot();
        if(!snap.Success){LastError=snap.Error;return 0;}
        if(snap.Inverse){LastError="HidHide 开启了反向白名单，请在配置客户端关闭该模式";return 0;}
        if(journal==null)
        {
            journal=new PersistedSnapshot {
                OwnerPid=Environment.ProcessId, OwnerStartTicks=ThisStart,
                Active=snap.Active, Inverse=snap.Inverse,
                Blacklist=snap.Blacklist, Whitelist=snap.Whitelist
            };
            SessionIds.Clear();
        }
        else
        {
            // Rebase on live rules, not an obsolete startup snapshot. Concurrent
            // additions must survive both replug and subsequent restoration.
            journal.PreserveActive|=HasOtherDevices(snap,journal);
            journal.Blacklist=MergeRestore(snap.Blacklist,journal.Blacklist,journal.AppliedBlacklist);
            journal.Whitelist=MergeRestore(snap.Whitelist,journal.Whitelist,journal.AppliedWhitelist);
        }
        var nextIds=SessionIds.Union(ids,StringComparer.OrdinalIgnoreCase).ToList();
        var white=journal.Whitelist.Append(self).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var black=journal.Blacklist.Where(id=>!virtualIds.Contains(id)).Concat(nextIds).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        journal.AppliedBlacklist=black;
        journal.AppliedWhitelist=white;
        // Save exactly one complete intended edit before the first driver write.
        WriteJournal(journal,_saved);
        _saved=true;
        SessionIds.UnionWith(ids);
        int Fail(string error)
        {
            bool restored=RestoreCore();
            LastError=error+(restored?"；已恢复原配置":"；恢复失败："+LastError);
            return 0;
        }
        try
        {
            if(!SameItems(snap.Whitelist,white)&&!SetWhitelist(white))return Fail("写入转换器白名单失败");
            if(!SameItems(snap.Blacklist,black)&&!SetBlacklist(black))return Fail("写入实体设备隐藏名单失败");
            if(!snap.Active&&!SetActive(true))return Fail("启用设备隐藏失败");
            var check=TakeSnapshot();
            if(!check.Success||!check.Active||check.Inverse||!check.Whitelist.Contains(self,StringComparer.OrdinalIgnoreCase)||
               SessionIds.Any(id=>!check.Blacklist.Contains(id,StringComparer.OrdinalIgnoreCase)))
                return Fail("隐藏规则写入后读回校验失败");
            return ids.Count;
        }
        catch(Exception e){ return Fail(e.Message); }
    }

    private static bool HasOtherDevices(SnapshotResult state,PersistedSnapshot j)
        =>state.Blacklist.Except(j.AppliedBlacklist,StringComparer.OrdinalIgnoreCase)
            .Except(j.Blacklist,StringComparer.OrdinalIgnoreCase).Any();

    public static bool Restore()=>Exclusive(()=>RestoreCore(),false);

    private static bool RestoreCore(int? expectedPid=null,long expectedTicks=0)
    {
        var journal=ReadJournal();
        if(journal==null)
        {
            if(_saved) {LastError="找不到当前手柄会话的恢复记录，无法确认原始设置";return false;}
            LastError="";return true;
        }
        if(expectedPid.HasValue&&(journal.OwnerPid!=expectedPid||journal.OwnerStartTicks!=expectedTicks))
            return true; // Late watchdog from a previous process must not touch a new session.
        if(OtherOwnerAlive(journal))
        {
            LastError="另一实例仍在使用手柄，未更改其配置";
            return false;
        }
        var current=TakeSnapshot();
        if(!current.Success){LastError=current.Error+"；恢复记录已保留";return false;}
        var targetBlack=MergeRestore(current.Blacklist,journal.Blacklist,journal.AppliedBlacklist);
        var targetWhite=MergeRestore(current.Whitelist,journal.Whitelist,journal.AppliedWhitelist);
        // Do not turn a now-inactive driver back on or discard another program's mode change.
        bool keepActive=journal.PreserveActive||HasOtherDevices(current,journal)||current.Inverse!=journal.Inverse;
        bool targetActive=current.Active&&(keepActive||journal.Active);
        // Preserve our access if restoring the device list failed. Do not
        // deactivate a shared driver until both lists were restored.
        if((!SameItems(current.Blacklist,targetBlack)&&!SetBlacklist(targetBlack))||
           (!SameItems(current.Whitelist,targetWhite)&&!SetWhitelist(targetWhite))||
           (current.Active!=targetActive&&!SetActive(targetActive)))
        {
            LastError="恢复 HidHide 原设置失败；恢复快照已保留";
            return false;
        }
        var verify=TakeSnapshot();
        if(!verify.Success||verify.Active!=targetActive||verify.Inverse!=current.Inverse||
           !SameItems(verify.Blacklist,targetBlack)||!SameItems(verify.Whitelist,targetWhite))
        {
            LastError="HidHide 原设置校验不一致；恢复快照已保留";
            return false;
        }
        try{File.Delete(SnapshotPath);}
        catch{LastError="HidHide 已恢复，但无法删除恢复快照；下次启动会再次校验";return false;}
        _saved=false;
        SessionIds.Clear();
        LastError="";
        return true;
    }

    public static bool RecoverPreviousSession(out bool recovered, out string error)
    {
        bool existed=false;
        bool ok=Exclusive(()=>{
            existed=File.Exists(SnapshotPath);
            return RestoreCore();
        },false);
        recovered=ok&&existed;
        error=ok?"":LastError;
        return ok;
    }

    private static PersistedSnapshot? ReadJournal()
    {
        try
        {
            using var file=new FileStream(SnapshotPath,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(file.Length==0||file.Length>4*1024*1024)throw new IOException("手柄恢复记录长度异常");
            var data=JsonSerializer.Deserialize<PersistedSnapshot>(file);
            static bool Valid(List<string>? values)=>values!=null&&values.All(x=>!string.IsNullOrWhiteSpace(x)&&!x.Contains('\0'));
            if(data==null||data.OwnerPid<=0||data.OwnerStartTicks<=0||
               !Valid(data.Blacklist)||!Valid(data.Whitelist)||!Valid(data.AppliedBlacklist)||!Valid(data.AppliedWhitelist))
                throw new IOException("手柄恢复记录不完整，已保留原文件");
            return data;
        }
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
        catch(JsonException e){throw new IOException("手柄恢复记录损坏，已保留原文件",e);}
    }
    private static void WriteJournal(PersistedSnapshot data,bool replacing)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SnapshotPath)!);
        var temp=SnapshotPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(file,data);
                file.Flush(flushToDisk:true);
            }
            File.Move(temp,SnapshotPath,replacing);
        }
        finally{try{File.Delete(temp);}catch{}}
    }

    public static bool RecoverOwner(int pid,long startTicks)
        => Exclusive(()=>RestoreCore(pid,startTicks),false);

    public static List<string> MergeRestore(List<string> current, List<string> original, List<string> applied)
        => current.Except(applied.Except(original, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase)
            .Concat(original.Except(applied, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static bool SameItems(List<string> a, List<string> b)
        => a.Count == b.Count && a.All(x => b.Contains(x, StringComparer.OrdinalIgnoreCase));

    // CTL_CODE(32769, fn, METHOD_BUFFERED(0), FILE_READ_DATA(1)) = (32769<<16)|(1<<14)|(fn<<2)
    private static uint Io(uint fn) => 0x80010000u | 0x4000u | (fn << 2);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr h, uint code, byte[]? inBuf, uint inSize, byte[]? outBuf, uint outSize, out uint ret, IntPtr ov);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, FILE_SHARE_DELETE = 4;
    private const uint OPEN_EXISTING = 3, FILE_ATTRIBUTE_NORMAL = 0x80;

    /// <summary>检测 HidHide 驱动是否已安装（服务注册表项存在）。</summary>
    public static bool IsInstalled()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\HidHide");
            return k != null;
        }
        catch { return false; }
    }

    private static IntPtr Open()
        => CreateFile(@"\\.\HidHide", GENERIC_READ,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            IntPtr.Zero, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);

    // ---------- 状态 ----------

    public static bool GetActive()
        => TryGetActive(out bool active) && active;

    public static bool TryGetActive(out bool active)
    {
        active = false;
        var h = Open();
        if (h == new IntPtr(-1)) return false;
        try
        {
            var buf = new byte[1];
            if (!DeviceIoControl(h, Io(FN_GET_ACTIVE), null, 0, buf, 1, out _, IntPtr.Zero)) return false;
            active = buf[0] == 1;
            return true;
        }
        finally { CloseHandle(h); }
    }

    public static bool SetActive(bool on)
    {
        var h = Open();
        if (h == new IntPtr(-1)) return false;
        try
        {
            var buf = new[] { (byte)(on ? 1 : 0) };
            return DeviceIoControl(h, Io(FN_SET_ACTIVE), buf, 1, null, 0, out _, IntPtr.Zero);
        }
        finally { CloseHandle(h); }
    }

    public static bool TryGetInverse(out bool inverse)
    {
        inverse = false;
        var h = Open();
        if (h == new IntPtr(-1)) return false;
        try
        {
            var buf = new byte[1];
            if (!DeviceIoControl(h, Io(FN_GET_WHITELIST_INVERSE), null, 0, buf, 1, out _, IntPtr.Zero)) return false;
            inverse = buf[0] != 0;
            return true;
        }
        finally { CloseHandle(h); }
    }

    public static bool SetInverse(bool inverse)
    {
        var h = Open();
        if (h == new IntPtr(-1)) return false;
        try
        {
            var buf = new[] { (byte)(inverse ? 1 : 0) };
            return DeviceIoControl(h, Io(FN_SET_WHITELIST_INVERSE), buf, 1, null, 0, out _, IntPtr.Zero);
        }
        finally { CloseHandle(h); }
    }

    // ---------- 列表 ----------

    private static byte[]? QueryList(uint fn, out bool ok)
    {
        var h = Open();
        ok = false;
        if (h == new IntPtr(-1)) return null;
        try
        {
            DeviceIoControl(h, Io(fn), null, 0, null, 0, out uint required, IntPtr.Zero);
            if (required == 0 || required > 1 << 20) return null;
            var buf = new byte[required];
            ok = DeviceIoControl(h, Io(fn), null, 0, buf, required, out _, IntPtr.Zero);
            return ok ? buf : null;
        }
        finally { CloseHandle(h); }
    }

    private static bool SetList(uint fn, IEnumerable<string> items)
    {
        var payload = EncodeMultiSz(items);
        var h = Open();
        if (h == new IntPtr(-1)) return false;
        try
        {
            return DeviceIoControl(h, Io(fn), payload, (uint)payload.Length, null, 0, out _, IntPtr.Zero);
        }
        finally { CloseHandle(h); }
    }

    public static List<string> GetWhitelist()
    {
        var buf = QueryList(FN_GET_WHITELIST, out _);
        return buf == null ? new List<string>() : DecodeMultiSz(buf);
    }

    public static bool SetWhitelist(IEnumerable<string> paths) => SetList(FN_SET_WHITELIST, paths);

    public static List<string> GetBlacklist()
    {
        var buf = QueryList(FN_GET_BLACKLIST, out _);
        return buf == null ? new List<string>() : DecodeMultiSz(buf);
    }

    public static bool SetBlacklist(IEnumerable<string> ids) => SetList(FN_SET_BLACKLIST, ids);

    /// <summary>会话级隐藏：进程退出（含崩溃）时驱动自动清理，无需回滚。</summary>
    public static bool AddSessionBlacklist(IEnumerable<string> ids) => SetList(FN_ADD_SESSION_BLACKLIST, ids);

    public static bool ClearSessionBlacklist() => SetList(FN_CLR_SESSION_BLACKLIST, Array.Empty<string>());

    // ---------- 编码 ----------

    private static byte[] EncodeMultiSz(IEnumerable<string> items)
    {
        var list = items.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var text = list.Count == 0 ? "\0\0" : string.Join("\0", list) + "\0\0";
        return Encoding.Unicode.GetBytes(text);
    }

    private static List<string> DecodeMultiSz(byte[] buf)
    {
        var text = Encoding.Unicode.GetString(buf);
        return text.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
    }
}
