using Microsoft.Win32;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;

namespace Burrito.Installer;

public sealed record Driver(string Name,string File,string Hash);
public sealed record DriverState(string Name,bool Service,bool Enabled,bool SysFile,bool Filter,List<string> Products,List<string> InfPackages,bool DeviceReady=true,int DeviceNodes=0)
{
    public bool Ready=>Service&&Enabled&&SysFile&&(Name!="HidHide"||Filter)&&DeviceReady;
    public bool HasResidue=>Service||SysFile||Filter||Products.Count>0||InfPackages.Count>0||DeviceNodes>0;
    public string Summary=>$"服务{(Service?"在":"无")} / 文件{(SysFile?"在":"无")} / 过滤器{(Filter?"在":"无")} / 系统设备{(DeviceReady?"运行中":"未运行")}（节点{DeviceNodes}） / 安装项{Products.Count} / 驱动包{InfPackages.Count}";
}
public sealed class DriverOutcome
{
    public bool Success {get;set;}=true;
    public bool Reboot {get;set;}
    public List<string> Problems {get;set;}=[];
    public List<DriverState> States {get;set;}=[];
    public List<string> Pending {get;set;}=[];
    public List<string> Retained {get;set;}=[];
}
public static class Drivers
{
    public static readonly Driver[] Packages=[new("ViGEmBus","ViGEmBus_Setup.exe","89220A7865076B342892F98865F3499FB7C4CFD673159E89D352C360FD014C6A"),new("HidHide","HidHide_1.5.230_x64.exe","F4BBBCB82E6258641B887C74BC81C4C5F66E4AA811808DFC304347687B7605F6")];
    private static readonly string[] FilterClasses=["{745a17a0-74d3-11d0-b6fe-00a0c90f57da}","{d61ca365-5af4-4486-998b-9db4734c6ca3}","{05f5cfe2-4733-4950-a6bb-07aad01a3a84}"];
    public static bool IsTargetInf(string content,string service)=>Regex.IsMatch(content,@"(?im)^\s*AddService\s*=\s*"+Regex.Escape(service)+@"\s*,")&&content.Contains("Nefarius",StringComparison.OrdinalIgnoreCase);
    public static bool MatchesProduct(string name,string publisher,string driver)=>publisher.Contains("Nefarius",StringComparison.OrdinalIgnoreCase)&&(driver=="HidHide"?name.Equals("HidHide",StringComparison.OrdinalIgnoreCase):name.Equals("Nefarius Virtual Gamepad Emulation Bus Driver",StringComparison.OrdinalIgnoreCase)||name.Equals("ViGEm Bus Driver",StringComparison.OrdinalIgnoreCase));
    public static DriverState Inspect(string driver)
    {
        using var service=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+driver);
        bool enabled=service?.GetValue("Start") is int start&&start!=4;
        bool filter=false;if(driver=="HidHide")foreach(string cls in FilterClasses)
        {using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\"+cls);if(key?.GetValue("UpperFilters") is string[] filters&&filters.Contains("HidHide",StringComparer.OrdinalIgnoreCase))filter=true;}
        var products=new List<string>();
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
        {
            using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);using var root=machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");if(root==null)continue;
            foreach(string name in root.GetSubKeyNames())using(var entry=root.OpenSubKey(name))
            {if(entry==null)continue;string display=entry.GetValue("DisplayName") as string??"",publisher=entry.GetValue("Publisher") as string??"";
             if(MatchesProduct(display,publisher,driver)&&Guid.TryParse(name,out var id)&&Convert.ToInt32(entry.GetValue("WindowsInstaller",0))==1)products.Add(id.ToString("B"));}
        }
        var infs=new List<string>();string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"INF");
        foreach(string file in Directory.EnumerateFiles(folder,"oem*.inf"))
        {string content=File.ReadAllText(file);if(IsTargetInf(content,driver))infs.Add(Path.GetFileName(file));}
        var devices=CODMControllerProbe.DriverDevices.Enumerate(driver);
        bool deviceReady=CODMControllerProbe.DriverDevices.Inspect(driver).Started;
        return new(driver,service!=null,enabled,File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"drivers",driver+".sys")),filter,products.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),infs,deviceReady,devices.Count);
    }
    private static void VerifyVendor(string path,Driver d)
    {
        SafeFiles.NoLinks(path);using var stream=File.OpenRead(path);
        if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream))!=d.Hash)throw new IOException("官方驱动包校验失败："+d.Name);
    }
    private static bool PendingFileDeletion(string driver)
    {
        using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
        if(key?.GetValue("PendingFileRenameOperations") is not string[] paths)return false;
        string expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"drivers",driver+".sys");
        for(int i=0;i+1<paths.Length;i+=2)if(paths[i+1].Length==0&&paths[i].Replace(@"\??\","").Equals(expected,StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }
    public static bool RemovalPending(string driver)
    {
        using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+driver);
        return Convert.ToInt32(key?.GetValue("DeleteFlag",0)??0)!=0||PendingFileDeletion(driver);
    }
    public static bool NeedsRebootAfterRemoval(DriverState state,bool loaded)=>state.Products.Count==0&&state.InfPackages.Count==0&&state.DeviceNodes==0&&!state.Filter&&state.Service&&loaded;
    public static bool IsOrphanCandidate(DriverState state)=>state.Products.Count==0&&state.InfPackages.Count==0&&state.DeviceNodes==0&&!state.Filter&&(state.Service||state.SysFile);
    private static bool HasReference(string name)
    {
        bool Scan(RegistryKey key,bool devices,int depth,int maximum){
            foreach(string value in devices?new[]{"UpperFilters","LowerFilters","Service"}:new[]{"UpperFilters","LowerFilters","DependOnService"}) {
                object? item=key.GetValue(value);if(item is string text&&text.Equals(name,StringComparison.OrdinalIgnoreCase)||item is string[] list&&list.Contains(name,StringComparer.OrdinalIgnoreCase))return true;
            }
            if(depth<maximum)foreach(string sub in key.GetSubKeyNames()){
                if(devices&&sub.Equals("Properties",StringComparison.OrdinalIgnoreCase))continue;
                if(!devices&&maximum==1&&!Regex.IsMatch(sub,@"^\{[0-9A-Fa-f-]+\}$")&&key.Name.EndsWith(@"\Class",StringComparison.OrdinalIgnoreCase))continue;
                using var child=key.OpenSubKey(sub)??throw new IOException("无法完整核对驱动引用："+key.Name+"\\"+sub);
                if(Scan(child,devices,depth+1,maximum))return true;
            }return false;
        }
        foreach(var item in new[]{(@"SYSTEM\CurrentControlSet\Control\Class",false,1),(@"SYSTEM\CurrentControlSet\Enum",true,3),(@"SYSTEM\CurrentControlSet\Services",false,1)}) {
            using var key=Registry.LocalMachine.OpenSubKey(item.Item1)??throw new IOException("无法核对驱动引用");if(Scan(key,item.Item2,0,item.Item3))return true;
        }
        return false;
    }
    private static async Task<bool> CleanOrphan(DriverState state,DriverOutcome result,Action<string> log)
    {
        if(!IsOrphanCandidate(state)||HasReference(state.Name))return false;
        string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"drivers",state.Name+".sys");SafeFiles.NoLinks(file);
        if(state.SysFile) {
            using var stream=File.OpenRead(file);string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
            // Exact driver binaries observed after installing the hash-pinned,
            // signed vendor packages. Other versions need official repair first.
            string expected=state.Name switch{
                "HidHide"=>"E3BB8B6A4E4FF90290B34E710EDBEF88CF71CEC6BA0CADCB8E1685D5DD65DDB2",
                "ViGEmBus"=>"B6D6FA5CA8334368FC366A3E78552EFB74EEF657061371B2DE407AA158B0A11C",_=>""};
            if(hash!=expected)return false;
        }
        log(state.Name+" 已无官方安装项、驱动包、过滤器及设备引用，正常清理核验过的孤立组件");
        if(state.Service) {
            IntPtr manager=OpenSCManager(null,null,1);if(manager==IntPtr.Zero)throw new IOException("无法打开服务管理器");
            try {
                IntPtr service=OpenService(manager,state.Name,0x10024);
                if(service==IntPtr.Zero){int error=Marshal.GetLastWin32Error();if(error==1072){result.Reboot=true;log("服务已标记删除，等待重启复查");return true;}if(error!=1060)throw new IOException("无法正常维护孤立服务："+error);}
                else try {
                    using(var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+state.Name)) {
                        string image=key?.GetValue("ImagePath") as string??"";
                        if(!image.Equals(@"\SystemRoot\System32\drivers\"+state.Name+".sys",StringComparison.OrdinalIgnoreCase)&&!image.Equals(file,StringComparison.OrdinalIgnoreCase))throw new IOException("驱动服务路径不匹配，未清理");
                        if(Convert.ToInt32(key?.GetValue("Type",0))!=1)throw new IOException("目标不是内核驱动服务，未清理");
                    }
                    if(!QueryServiceStatus(service,out var status))throw new IOException("无法核对服务停止状态");
                    if(status.State!=1){if(!ControlService(service,1,out _)){int error=Marshal.GetLastWin32Error();result.Reboot=true;
                        if(!DeleteService(service)&&Marshal.GetLastWin32Error()!=1072)throw new IOException("驱动无法正常停止，且不能登记重启清理");
                        if(state.SysFile&&!MoveFileEx(file,null,4))log("系统管理的驱动文件将在重启释放后通过 Windows Installer 清理，不更改系统权限");
                        log("Windows 无法正常停止驱动（"+error+"），服务与已核验文件已安排重启释放后清理；尚未宣称完成");return true;}
                        for(int i=0;i<40;i++){await Task.Delay(100);if(!QueryServiceStatus(service,out status))throw new IOException("无法核对驱动停止结果");if(status.State==1)break;}}
                    if(status.State!=1){result.Reboot=true;log("驱动仍未停止，等待重启后复查");return true;}
                    if(!DeleteService(service)&&Marshal.GetLastWin32Error()!=1072)throw new IOException("停止后的服务登记移除失败");
                } finally{CloseServiceHandle(service);}
            } finally{CloseServiceHandle(manager);}
        }
        if(Loaded(state.Name)||HasReference(state.Name)){result.Reboot=true;log("组件仍被 Windows 引用，保留文件等待复查");return true;}
        if(File.Exists(file))try{File.Delete(file);}catch(UnauthorizedAccessException){int code=await OrphanFileCleanup.Remove(log,state.Name);result.Reboot|=ExitPolicy.Reboot(code);if(!ExitPolicy.Success(code))throw new IOException("Windows Installer 孤立文件清理未完成："+code);}
        log(state.Name+" 已停止，核验过的孤立驱动文件已移除");return true;
    }
    public static bool Loaded(string name)
    {
        IntPtr manager=OpenSCManager(null,null,1);if(manager==IntPtr.Zero)throw new IOException("无法核对驱动服务状态");
        try{IntPtr service=OpenService(manager,name,4);if(service==IntPtr.Zero){int error=Marshal.GetLastWin32Error();if(error is 1060 or 1072)return error==1072;throw new IOException("驱动服务状态查询失败："+error);}
        try{if(!QueryServiceStatus(service,out var status))throw new IOException("无法查询驱动运行状态");return status.State!=1;}finally{CloseServiceHandle(service);}}
        finally{CloseServiceHandle(manager);}
    }
    [StructLayout(LayoutKind.Sequential)]private struct ServiceStatus{public uint Type,State,Accepted,Win32Exit,ServiceExit,Checkpoint,WaitHint;}
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern IntPtr OpenSCManager(string? machine,string? database,uint access);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern IntPtr OpenService(IntPtr manager,string name,uint access);
    [DllImport("advapi32.dll",SetLastError=true)]private static extern bool QueryServiceStatus(IntPtr service,out ServiceStatus status);
    [DllImport("advapi32.dll",SetLastError=true)]private static extern bool ControlService(IntPtr service,uint control,out ServiceStatus status);
    [DllImport("advapi32.dll",SetLastError=true)]private static extern bool DeleteService(IntPtr service);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool MoveFileEx(string existing,string? target,uint flags);
    [DllImport("advapi32.dll")]private static extern bool CloseServiceHandle(IntPtr handle);
    private static InstallRecord? Receipt(string root)
    {
        var path=SafeFiles.Child(root,Product.RecordName);
        return File.Exists(path)?InstallRecord.Load(path):null;
    }
    public static async Task<DriverOutcome> Install(string root,Action<string> log,bool explicitRepair=false,InstallRecord? repairReceipt=null)
    {
        var result=new DriverOutcome();
        if(!RuntimePrerequisite.ClientOS()){
            result.Success=false;
            result.Problems.Add("ViGEmBus 不支持 Windows Server，请使用 Windows 10 或 11 x64 桌面系统。");
            log(result.Problems[0]);return result;
        }
        foreach(var d in Packages)
        {
            try
            {
            var before=Inspect(d.Name);
            var runtime=ReadRuntime(d.Name);
            if(RemovalPending(d.Name)||runtime.RestartPending||NeedsRebootAfterRemoval(before,before.Service&&Loaded(d.Name))){
                result.Reboot=true;result.States.Add(before);
                log(d.Name+" Windows 正在释放或替换驱动，请手动重启后再次运行修复工具。");continue;
            }
            // Windows may publish the service and device node before the control interface.
            // Do not repair a working installation during this interval.
            if(before.Ready&&!runtime.RuntimeReady&&!Blocked(runtime)){
                (before,runtime)=await WaitReady(d.Name,2000);
                if(runtime.RestartPending||RemovalPending(d.Name)){result.Reboot=true;result.States.Add(before);continue;}
            }
            if(Blocked(runtime)){result.Success=false;result.Problems.Add(d.Name+" 控制通道访问受阻："+runtime.Error);log(result.Problems[^1]);continue;}
            if(before.Ready&&runtime.RuntimeReady){log(d.Name+" 已安装，复用已有组件；稍后检查能否调用");result.States.Add(before);continue;}
            if(before.Products.Count>1)throw new IOException("发现多个安装记录，无法确定应修复的版本。请先使用对应组件的官方维护程序。");
            string vendor=SafeFiles.Child(root,"components/"+d.File);VerifyVendor(vendor,d);
            if(d.Name=="ViGEmBus"&&before.DeviceNodes<=1&&!before.DeviceReady&&before.Products.Count==1&&
                Receipt(repairReceipt?.Root??root) is { } owner &&
                (explicitRepair||Ownership.OwnedProduct(owner,before))&&!WindowsIntegration.OtherInstallationExists(owner)&&
                await BusRecovery.TryRestore(before,log))
            {
                var (restored,live)=await WaitReady(d.Name,12000);
                result.States.Add(restored);
                if(live.RestartPending||RemovalPending(d.Name)){result.Reboot=true;continue;}
                if(!restored.Ready||restored.DeviceNodes!=1||!live.RuntimeReady)
                    throw new IOException("总线设备尚未就绪。已保留原驱动，请稍后再检查。"+live.Error);
                log("ViGEmBus 总线设备已恢复，接口验证通过。");
                continue;
            }
            if(d.Name=="HidHide"){
                try{await RuntimePrerequisite.Ensure(root,log);}
                catch(Exception e){
                    result.Success=false;
                    result.Problems.Add(RuntimePrerequisite.Name+" 运行库未准备好，HidHide 尚未安装或修复。"+e.Message);
                    log(result.Problems[^1]);continue;
                }
            }
            using var desktopScope=DriverDesktopLinks.Capture(d.Name,log);
            string logRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CODMControllerProbe","maintenance","driver-logs");SafeFiles.NoLinks(logRoot);Directory.CreateDirectory(logRoot);
            string logfile=Path.Combine(logRoot,d.Name+"-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N")+".log");log("官方安装日志："+logfile);log("正在安装或修复 "+d.Name);
            int code;
            if(before.Products.Count>0)
                code=await RunInstall(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"msiexec.exe"),["/fa",before.Products[0],"/qn","/norestart","REBOOT=ReallySuppress","/L*v",logfile],log,d,before,result);
            else
                code=await RunInstall(vendor,["/exenoui","/qn","/norestart","REBOOT=ReallySuppress","/L*v",logfile],log,d,before,result);
            if(before.Products.Count>0&&code is 1612 or 1706 or 1605 or 1614){log(d.Name+" Windows Installer源文件/缓存异常，尝试已校验的完整官方安装包");code=await RunInstall(vendor,["/exenoui","/qn","/norestart","REBOOT=ReallySuppress","/L*v",logfile+"-bundle.log"],log,d,before,result);}
            bool pending=ExitPolicy.Reboot(code);
            result.Reboot|=pending;
            if(!ExitPolicy.Success(code)){result.Success=false;result.Problems.Add(d.Name+" 安装未完成（"+code+"）："+InstallerHint(code)+"；日志："+logfile);log(result.Problems[^1]);continue;}
            var (after,observed)=await WaitReady(d.Name,pending?0:8000);
            pending|=observed.RestartPending||RemovalPending(d.Name);
            result.Reboot|=pending;
            var receipt=Receipt(repairReceipt?.Root??root);
            if(receipt!=null&&Ownership.RecordNewProduct(receipt,before,after))
            {
                receipt.Save();
                log(d.Name+" 已记录本次全新安装的组件标识");
            }
            if(!pending&&Blocked(observed))throw new IOException("组件正被占用或没有访问权限，未移除原有驱动。"+observed.Error);
            if((!after.Ready||!observed.RuntimeReady)&&!pending&&before.Products.Count>0)
            {
                bool unchanged=before.Products.Count==1 && after.Products.Count==1 && after.InfPackages.Count<=1 &&
                    before.Products[0].Equals(after.Products[0],StringComparison.OrdinalIgnoreCase);
                if(!unchanged || receipt==null || !(explicitRepair || Ownership.OwnedProduct(receipt,after))
                    || WindowsIntegration.OtherInstallationExists(receipt))
                {
                    result.Success=false;result.States.Add(after);
                    result.Problems.Add(d.Name+" 已保留原有组件。请退出其他手柄工具，使用修复工具检查。如仍未就绪，请使用该组件的官方维护程序。");
                    log(result.Problems[^1]);continue;
                }
                // A repair may restore MSI registration without recreating a
                // missing root device. Reinstall only this official component.
                log(d.Name+" 常规修复后仍缺少可用系统设备，重新安装此组件");
                string product=after.Products.Single();
                int removed=await RunInstall(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"msiexec.exe"),["/x",product,"/qn","/norestart","REBOOT=ReallySuppress"],log,d,after,result,receipt);
                pending=ExitPolicy.Reboot(removed)||RemovalPending(d.Name);
                result.Reboot|=pending;
                if(!ExitPolicy.Success(removed)&&removed is not (1605 or 1614))
                    throw new IOException("重新安装前清理未完成（"+removed+"）"+InstallerHint(removed));
                var removedState=Inspect(d.Name);
                if(pending||NeedsRebootAfterRemoval(removedState,removedState.Service&&Loaded(d.Name))){
                    result.Reboot=true;result.States.Add(removedState);
                    throw new IOException("Windows 仍需释放旧驱动，重启后再次运行修复工具以补装组件。");
                }
                if(removedState.Products.Count!=0)throw new IOException("卸载后仍有组件登记，已停止重复安装。");
                VerifyVendor(vendor,d);
                int installed=await RunInstall(vendor,["/exenoui","/qn","/norestart","REBOOT=ReallySuppress","/L*v",logfile+"-reinstall.log"],log,d,removedState,result,receipt);
                pending=ExitPolicy.Reboot(installed);
                result.Reboot|=pending;
                if(!ExitPolicy.Success(installed))throw new IOException("重新安装未完成（"+installed+"）"+InstallerHint(installed));
                (after,observed)=await WaitReady(d.Name,pending?0:8000);
                pending|=observed.RestartPending||RemovalPending(d.Name);
                result.Reboot|=pending;
            }
            result.States.Add(after);log(d.Name+"："+after.Summary);
            if((!after.Ready||!observed.RuntimeReady)&&!pending){
                result.Success=false;result.Problems.Add(d.Name+" 未通过组件就绪检查："+after.Summary+" "+observed.Error);log(result.Problems[^1]);
            }
            }catch(Exception ex){result.Success=false;result.Problems.Add(d.Name+"："+ex.GetType().Name+"："+ex.Message);log(result.Problems[^1]);}
        }
        return result;
    }
    static string InstallerHint(int code)=>code switch{1618=>"Windows正在进行其他安装，请稍后重试",1612 or 1706=>"Windows Installer的安装源或缓存缺失",1603=>"官方安装器失败，需要查看详细日志中的Return value 3附近原因",1638=>"已存在另一版本的官方组件",_=>"官方安装器返回失败"};
    static async Task<int> RunInstall(string exe,IEnumerable<string> args,Action<string> log,
        Driver driver,DriverState initial,DriverOutcome result,InstallRecord? owner=null)
    {
        for(int attempt=0;;attempt++){
            int code=await WindowsIntegration.Run(exe,args,log);
            if(code!=1618||attempt>=2)return code;
            log("Windows其他安装占用，等待后自动重试（"+(attempt+1)+"/2）");
            await Task.Delay(5000);
            // A competing installer may have installed or replaced the driver
            // while MSI was busy. Never claim that package or erase it on retry.
            if(RemovalPending(driver.Name)||ReadRuntime(driver.Name).RestartPending){
                result.Reboot=true;
                throw new IOException("Windows 正在释放或替换组件。请重启后重试。");
            }
            var current=Inspect(driver.Name);
            if(current.HasResidue!=initial.HasResidue ||
               !current.Products.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(initial.Products) ||
               !current.InfPackages.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(initial.InfPackages) ||
               owner!=null&&WindowsIntegration.OtherInstallationExists(owner))
                throw new IOException("等待期间组件登记已变化，已停止自动重试。请重新检查。");
            if(Path.GetFileName(exe).Equals(driver.File,StringComparison.OrdinalIgnoreCase))VerifyVendor(exe,driver);
        }
    }
    static CODMControllerProbe.ComponentState ReadRuntime(string name)
    {
        var probe=CODMControllerProbe.ComponentProbe.Capture();
        return name=="HidHide"?probe.HidHide:probe.Vigem;
    }
    static bool Blocked(CODMControllerProbe.ComponentState state)=>
        state.Error.Contains("[Win32=5]")||state.Error.Contains("[Win32=32]");
    static async Task<(DriverState State,CODMControllerProbe.ComponentState Runtime)> WaitReady(string name,int timeout)
    {
        // Poll the runtime health check, not the full INF and MSI inventory.
        long deadline=Environment.TickCount64+timeout;
        var runtime=ReadRuntime(name);
        while(!runtime.RuntimeReady&&!runtime.RestartPending&&!Blocked(runtime)&&Environment.TickCount64<deadline){
            await Task.Delay(400);
            runtime=ReadRuntime(name);
        }
        return (Inspect(name),runtime);
    }
    static async Task RemoveRemainingNodes(string name,DriverOutcome result,Action<string> log)
    {
        foreach(var device in CODMControllerProbe.DriverDevices.Enumerate(name))
        {
            // Match again immediately before removal; never delete root nodes
            // based only on a display name or broad vendor substring.
            if(!CODMControllerProbe.DriverDevices.Enumerate(name).Any(d=>d.InstanceId.Equals(device.InstanceId,StringComparison.OrdinalIgnoreCase)))continue;
            log(name+" 清理残留系统设备："+device.InstanceId);
            int code=await WindowsIntegration.Run(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"pnputil.exe"),["/remove-device",device.InstanceId],log);
            result.Reboot|=ExitPolicy.Reboot(code);
            if(!ExitPolicy.Success(code))log(name+" 设备移除返回码 "+code+"，将按实际剩余状态复查");
        }
    }
    public static async Task<DriverOutcome> Remove(InstallRecord record,Action<string> log,bool sharedSettings,bool keepAll,bool resume)
    {
        var result=new DriverOutcome();
        bool cleanedMaintenance=false;
        foreach(var d in Packages.Reverse())
        {
            var state=Inspect(d.Name);
            if(!state.HasResidue){
                // The file or service may already be gone while a deferred
                // operation for it is still scheduled by Windows.
                if(record.PendingDriverRemovals.Contains(d.Name)&&RemovalPending(d.Name)){
                    result.Pending.Add(d.Name);result.Reboot=true;
                    log(d.Name+" 仍有待完成的系统清理操作，请重启后复查。");
                }else log(d.Name+" 未检测到残留");
                result.States.Add(state);continue;
            }
            WindowsIntegration.VerifyUninstallTarget(record);
            bool other=WindowsIntegration.OtherInstallationExists(record);
            // RunOnce is a verification pass. Never uninstall a package installed
            // in the meantime, even with the same product code.
            bool continuing=record.PendingDriverRemovals.Contains(d.Name);
            bool orphanRetry=continuing && IsOrphanCandidate(state) && state.DeviceNodes==0 &&
                !other && !keepAll && !sharedSettings;
            if(!(orphanRetry || (!resume && Ownership.MayRemove(record,state,record.RemoveDrivers,other,sharedSettings,keepAll))))
            {
                if(continuing && resume && state.Products.Count==0 && !other && !sharedSettings && !keepAll)
                {
                    result.Success=false;
                    result.Problems.Add(d.Name+" 重启后仍有未释放的组件。请退出其他手柄应用后重新运行卸载程序。");
                }
                else
                {
                    string reason=other?"另一版本仍在使用":sharedSettings?"检测到其他配置":keepAll?"按你的选择":resume?"未纳入本次重启复查":"原已存在或归属不明确";
                    result.Retained.Add(d.Name+" 已保留（"+reason+"）");log(result.Retained[^1]);
                }
                result.States.Add(state);continue;
            }
            if(!cleanedMaintenance)
            {
                if(!await OrphanFileCleanup.RemoveRegistered(log)){result.Success=false;result.Problems.Add("先前的临时维护安装项尚未清除");return result;}
                cleanedMaintenance=true;
            }
            var one=new DriverOutcome();
            try
            {
                if(!continuing)
                {
                    record.PendingDriverRemovals.Add(d.Name);
                    record.Save();
                }
                await RemoveOne(record,d,state,one,log,orphanRetry);
            }
            catch(Exception ex){one.Success=false;one.Problems.Add(d.Name+" 移除未完成："+ex.Message);}
            result.Success&=one.Success;
            result.Reboot|=one.Reboot;
            if(one.Reboot || !one.Success)result.Pending.Add(d.Name);
            else {record.PendingDriverRemovals.Remove(d.Name);record.Save();}
            result.States.AddRange(one.States);
            result.Problems.AddRange(one.Problems);
        }
        return result;
    }
    static async Task RemoveOne(InstallRecord record,Driver d,DriverState state,DriverOutcome result,Action<string> log,bool orphanRetry)
    {
        if(RemovalPending(d.Name)){result.Reboot=true;result.States.Add(state);log(d.Name+" 等待 Windows 完成已登记的移除操作");return;}
        if(state.DeviceNodes==0&&await CleanOrphan(state,result,log)) {
            var verified=Inspect(d.Name);result.States.Add(verified);log(d.Name+" 孤立组件复查："+verified.Summary);
            if(verified.HasResidue&&!result.Reboot){result.Success=false;result.Problems.Add(d.Name+" 孤立组件尚有残留");}return;
        }
        if(RemovalPending(d.Name)||NeedsRebootAfterRemoval(state,Loaded(d.Name)))
        {result.Reboot=true;result.States.Add(state);log(d.Name+" 官方登记与加载状态表明移除待重启；重启后仍须复查");return;}
        if(orphanRetry){result.Success=false;result.Problems.Add(d.Name+" 残留项归属无法核验，请使用官方维护程序。");return;}
        if(state.Products.Count==0&&(state.Service||state.Filter||state.SysFile))
        {
            // Repair registration through the official signed package; never manually delete a live filter/service/sys file.
            log(d.Name+" 官方卸载注册缺失，先通过官方包修复卸载入口");
            string vendor=SafeFiles.Child(record.Root,"components/"+d.File);VerifyVendor(vendor,d);
            using var desktopScope=DriverDesktopLinks.Capture(d.Name,log);
            int repair=await RunInstall(vendor,["/exenoui","/qn","/norestart","REBOOT=ReallySuppress"],log,d,state,result,record);
            result.Reboot|=ExitPolicy.Reboot(repair);state=Inspect(d.Name);
            if(!ExitPolicy.Success(repair)||state.Products.Count==0){result.Success=false;result.Problems.Add(d.Name+" 官方卸载入口修复未完成，已保留文件供重试");result.States.Add(state);return;}
            if(result.Reboot||RemovalPending(d.Name)){
                result.Reboot=true;result.Success=false;result.States.Add(state);
                result.Problems.Add(d.Name+" 卸载入口恢复仍需手动重启，请重启后再次运行卸载程序。");return;
            }
        }
        foreach(string product in state.Products)
        {
            WindowsIntegration.VerifyUninstallTarget(record);
            if(WindowsIntegration.OtherInstallationExists(record))throw new IOException("发现另一版本，未继续移除共享组件");
            var current=Inspect(d.Name);
            if(!current.Products.Contains(product,StringComparer.OrdinalIgnoreCase)||
                (!record.RemoveDrivers&&!Ownership.OwnedProduct(record,current)))throw new IOException("组件归属已改变，未继续移除");
            log("通过 Windows Installer 卸载 "+d.Name);
            int code=await RunInstall(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"msiexec.exe"),["/x",product,"/qn","/norestart","REBOOT=ReallySuppress"],log,d,current,result,record);
            result.Reboot|=ExitPolicy.Reboot(code);
            if(!ExitPolicy.Success(code)&&code is not (1605 or 1614)){result.Success=false;result.Problems.Add(d.Name+" 官方卸载失败（"+code+"）"+InstallerHint(code));break;}
            if(result.Reboot)break;
        }
        var after=Inspect(d.Name);
        if(!result.Success || (result.Reboot && after.HasResidue) || (after.HasResidue && RemovalPending(d.Name)))
        {
            result.Reboot|=RemovalPending(d.Name);
            result.States.Add(after);log(d.Name+" 官方卸载复查："+after.Summary);return;
        }
        if(after.InfPackages.Except(state.InfPackages,StringComparer.OrdinalIgnoreCase).Any())
            throw new IOException("出现未登记的新驱动包，已停止额外清理");
        if(after.Products.Count==0&&!after.Filter)
        {await RemoveRemainingNodes(d.Name,result,log);after=Inspect(d.Name);}
        if(!result.Reboot&&!after.Filter&&after.Products.Count==0)
        {
            foreach(string inf in after.InfPackages)
            {
                if(!Regex.IsMatch(inf,@"^oem[0-9]+\.inf$",RegexOptions.IgnoreCase))throw new IOException("驱动包名称校验失败");
                if(!state.InfPackages.Contains(inf,StringComparer.OrdinalIgnoreCase)||
                    WindowsIntegration.OtherInstallationExists(record))
                    throw new IOException("组件登记已变化，已停止额外清理。");
                log("清理精确识别的 "+d.Name+" 驱动包："+inf);
                int code=await WindowsIntegration.Run(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"pnputil.exe"),["/delete-driver",inf,"/uninstall"],log);
                result.Reboot|=ExitPolicy.Reboot(code);
                if(!ExitPolicy.Success(code)){result.Success=false;result.Problems.Add(d.Name+" 驱动包移除未完成（"+code+"）");break;}
                if(result.Reboot)break;
            }
        }
        after=Inspect(d.Name);log(d.Name+" 卸载复查："+after.Summary);
        if(result.Success&&!result.Reboot&&await CleanOrphan(after,result,log)){after=Inspect(d.Name);log(d.Name+" 最终复查："+after.Summary);}
        if(RemovalPending(d.Name)||NeedsRebootAfterRemoval(after,Loaded(d.Name))){result.Reboot=true;log(d.Name+" 仍由 Windows 加载或标记删除，须重启释放后复查");}
        if(after.SysFile&&PendingFileDeletion(d.Name)){result.Reboot=true;log(d.Name+" 驱动文件已由系统安排重启删除，尚未宣称清理完成");}
        result.States.Add(after);
        if(after.HasResidue&&!result.Reboot){result.Success=false;result.Problems.Add(d.Name+" 仍有残留，需要继续处理");}
    }
}
