using CODMControllerProbe;

namespace Burrito.Installer;

public sealed class UninstallRunner(Action<Update> progress)
{
    public async Task<Outcome> Run(string recordPath,bool removeDrivers,bool deleteData,bool keepAllDrivers=false,bool resume=false)
    {
        var result=new Outcome();
        InstallRecord? recovery=null;
        IDisposable? maintenance=null;
        void Log(string text){result.Details.Add(text);progress(new(1,text));}
        try
        {
            maintenance=WindowsIntegration.AcquireMaintenance();
            var record=InstallRecord.Load(recordPath);
            WindowsIntegration.VerifyUninstallTarget(record);
            if(resume)
            {
                if(!Ownership.CanResume(record,ExitPolicy.Boot))throw new IOException("上次清理已取消或尚未重启，未执行自动清理。");
                removeDrivers=record.RemoveDrivers;deleteData=record.DeleteData;
            }
            WindowsIntegration.EnsureIdle();
            progress(new(0,"恢复实体输入并核对安装位置"));
            bool other=WindowsIntegration.OtherInstallationExists(record);
            if(other)Log("检测到另一版本，将保留共用组件和用户设置。");
            record.UninstallPending=true;
            record.PendingBoot=0;
            record.RemoveDrivers=removeDrivers&&!other&&!keepAllDrivers;
            record.DeleteData=deleteData&&!other;
            record.PendingReasons.Clear();
            record.Save();recovery=record;
            bool sharedSettings=RestoreInput(record,other,Log);

            progress(new(1,"核对组件来源并清理本次安装的文件"));
            var drivers=await Drivers.Remove(record,Log,sharedSettings,keepAllDrivers,resume);
            result.RestartRequired=drivers.Reboot;
            result.Retained.AddRange(drivers.Retained);
            result.Details.AddRange(drivers.Problems);
            record.PendingDriverRemovals=drivers.Pending;
            record.Save();
            if(!drivers.Success)
                throw new IOException(drivers.Problems.FirstOrDefault()??"组件清理未完成，请退出其他手柄软件后重试。");

            progress(new(2,"检查文件和卸载入口"));
            WindowsIntegration.VerifyUninstallTarget(record);
            // User data was already processed before RunOnce was registered.
            // Re-checking after a reboot must never erase newly created settings.
            if(resume&&record.DeleteData)Log("重启后仅复查组件，保留此后新增的设置。");
            else if(record.DeleteData&&!WindowsIntegration.OtherInstallationExists(record))
            {
                SafeFiles.RemoveUserData(result.Retained);
                Log("已按清单移除当前用户的设置和诊断记录。");
            }
            else result.Retained.Add(other?"另一版本仍在使用用户设置。":"手感、键位和用户设置已保留。");

            if(result.RestartRequired)
            {
                if(resume)throw new IOException("Windows 仍在占用组件。已停止自动续办，请关闭其他手柄工具后重新打开卸载程序。");
                var blocked=SafeFiles.RemoveInstalledFiles(record.Root,true);
                if(blocked.Count>0)throw new IOException("请关闭正在使用这些文件的程序后重试。"+string.Join("，",blocked));
                record.PendingBoot=ExitPolicy.Boot;
                record.PendingReasons=result.Details.ToList();
                record.Save();
                var shortcutWarning=WindowsIntegration.ResumeAfterReboot(record);
                if(shortcutWarning!=null)Log(shortcutWarning);
                result.Success=true;
                result.Summary="Windows 需要重启才能释放组件。下次登录后将继续检查。";
                return result;
            }

            var errors=SafeFiles.RemoveInstalledFiles(record.Root,false,result.Retained,()=>WindowsIntegration.Unregister(record));
            if(errors.Count!=0)throw new IOException("请关闭占用文件的程序后重试。"+string.Join("，",errors));
            recovery=null;
            result.Success=true;
            result.CompleteCleanup=!resume&&record.DeleteData&&result.Retained.Count==0;
            result.Summary=result.CompleteCleanup?"程序、配置与组件已移除。":result.Retained.Count==0?"卸载完成。":"卸载完成，保留项目见详细记录。";
            Log(result.Summary);
        }
        catch(Exception ex)
        {
            if(recovery!=null && File.Exists(Path.Combine(recovery.Root,Product.RecordName)))
            {
                try
                {
                    WindowsIntegration.VerifyUninstallTarget(recovery);
                    string helper=SafeFiles.Child(recovery.Root,Product.UninstallName);
                    if(!File.Exists(helper))File.Copy(Environment.ProcessPath!,helper);
                    var warning=WindowsIntegration.RecoveryRegistration(recovery);
                    if(warning!=null)result.Details.Add(warning);
                    result.Details.Add("已保留卸载入口，请排除问题后重新打开。");
                }
                catch(Exception repair){result.Details.Add("无法恢复卸载入口："+repair.Message);}
            }
            result.Summary="卸载未完成。"+ex.Message;
            result.Details.Add(ex.Message);
            progress(new(2,result.Summary));
        }
        finally{maintenance?.Dispose();}
        return result;
    }

    private static bool RestoreInput(InstallRecord record,bool other,Action<string> log)
    {
        var hide=Drivers.Inspect("HidHide");
        if(!hide.Service||Drivers.RemovalPending("HidHide")||!Drivers.Loaded("HidHide"))return false;
        string own=HidHideManager.ToDriverImagePath(SafeFiles.Child(record.Root,Product.MainName));
        if(string.IsNullOrWhiteSpace(own))throw new IOException("无法核对应用路径，未更改共享输入设置。");
        string session=SafeFiles.Child(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CODMControllerProbe/hidhide-session.json");
        if(File.Exists(session))
        {
            if(new FileInfo(session).Length>4*1024*1024)throw new IOException("输入恢复记录异常，请先运行修复工具。");
            bool belongs=Ownership.SessionBelongsHere(File.ReadAllText(session),own);
            if(!belongs)
            {
                if(!other)throw new IOException("无法确认输入恢复记录归属，请先运行修复工具。");
                log("已保留另一版本的输入恢复记录。");
                return true;
            }
            if(!HidHideManager.Restore())throw new IOException("请先运行修复工具恢复实体输入。"+HidHideManager.LastError);
        }
        var snapshot=HidHideManager.TakeSnapshot();
        if(!snapshot.Success)
        {
            log("无法读取共享输入配置，保留相关组件。请关闭其他手柄工具后运行修复工具。");
            if(record.RemoveDrivers)throw new IOException("请关闭其他手柄工具，使用修复工具检查输入设置后再卸载共享组件。");
            return true;
        }
        if(snapshot.Whitelist.Contains(own,StringComparer.OrdinalIgnoreCase))
        {
            var expected=snapshot.Whitelist.Where(p=>!string.Equals(p,own,StringComparison.OrdinalIgnoreCase)).ToList();
            if(!HidHideManager.SetWhitelist(expected))throw new IOException("无法移除本程序的输入授权，请退出其他手柄工具后重试。");
            snapshot=HidHideManager.TakeSnapshot();
            if(!snapshot.Success||!expected.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(snapshot.Whitelist))
                throw new IOException("输入授权刚刚发生变化，请退出其他手柄工具后重试。");
        }
        return snapshot.Whitelist.Count>0 || snapshot.Blacklist.Count>0 || snapshot.Inverse;
    }
}