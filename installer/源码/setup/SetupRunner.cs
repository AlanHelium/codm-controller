using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Burrito.Installer;

public sealed record Payload(string Name,string Resource,string Hash,long Bytes);
public sealed class SetupRunner(Action<Update> progress)
{
    public async Task<Outcome> Run(string input)
    {
        var outcome=new Outcome();string root="";string? shortcutWarning=null;
        void Log(string text){outcome.Details.Add(text);progress(new(1,text));if(outcome.FilesInstalled&&Directory.Exists(root))try{File.AppendAllText(Path.Combine(root,"install.log"),text+Environment.NewLine);}catch{}}
        try
        {
            progress(new(0,"检查安装位置、运行中的程序和包内文件"));
            if(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture!=System.Runtime.InteropServices.Architecture.X64)throw new IOException("此安装包仅支持 Windows x64");
            if(!RuntimePrerequisite.ClientOS())throw new IOException("ViGEmBus 不支持 Windows Server，请使用 Windows 10 或 11 x64 桌面系统。");
            WindowsIntegration.EnsureIdle();using var maintenance=WindowsIntegration.AcquireMaintenance();root=SafeFiles.ValidateRoot(input);
            var prior=WindowsIntegration.InspectTarget(root,Log);
            if(prior?.Portable==true)throw new IOException("这是免安装目录，请在安装选项中选择独立安装目录。");
            if(prior!=null&&Version.TryParse(prior.Version,out var previous)&&Product.CompareVersion(previous)>0)
                throw new IOException("已安装的版本更高。请下载对应版本或新版安装包，已保留现有安装。");
            if(prior?.UninstallPending==true)
            {
                outcome.RestartRequired=Drivers.Packages.Any(d=>Drivers.RemovalPending(d.Name)||Drivers.NeedsRebootAfterRemoval(Drivers.Inspect(d.Name),Drivers.Loaded(d.Name)));
                if(outcome.RestartRequired){outcome.Summary="Windows 仍在释放上次移除的组件，请保存工作后重启再安装";progress(new(2,outcome.Summary));return outcome;}
                Log("上次卸载记录已核对，无待释放组件，继续本次安装并修复需要的项目");
            }
            var assembly=typeof(SetupRunner).Assembly;
            using var manifest=assembly.GetManifestResourceStream("payload.manifest")??throw new IOException("缺少安装清单");
            var payloads=JsonSerializer.Deserialize<List<Payload>>(manifest)??throw new IOException("安装清单无效");
            if(payloads.Count!=Product.PayloadNames.Length||payloads.Any(p=>p.Bytes<=0||string.IsNullOrWhiteSpace(p.Resource))||
               payloads.Select(p=>p.Resource).Distinct().Count()!=payloads.Count||!payloads.Select(p=>p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(Product.PayloadNames))throw new IOException("安装文件清单不匹配");
            foreach(var driver in Drivers.Packages)
                if(!payloads.Any(p=>p.Name=="components/"+driver.File&&p.Hash==driver.Hash))
                    throw new IOException("安装包内组件校验失败，请重新下载完整安装包。");
            var required=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
            void Need(string path,long bytes){var drive=Path.GetPathRoot(path)!;required[drive]=required.GetValueOrDefault(drive)+bytes;}
            var copies=payloads.Concat(payloads.Where(p=>!p.Name.StartsWith("components/")).Select(p=>p with{Name="recovery/"+p.Name})).ToList();
            var helper=payloads.Single(p=>p.Name==Product.UninstallName);
            copies.Add(helper with{Name=LocalRecovery.RepairExe});copies.Add(helper with{Name=LocalRecovery.UninstallExe});
            Need(root,copies.Sum(p=>p.Bytes));
            Need(Path.GetTempPath(),payloads.Sum(p=>p.Bytes));
            foreach(var (drive,bytes) in required){
                long needed=bytes+64L*1024*1024;
                if(new DriveInfo(drive).AvailableFreeSpace<needed)throw new IOException($"磁盘 {drive} 空间不足，需要约 {Math.Ceiling(needed/1048576d)} MB 可用空间，尚未改动安装。");
            }
            // Stage and verify every embedded file before touching the user's target directory.
            string staging=Path.Combine(Path.GetTempPath(),"CODM-Setup-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(staging);
            try
            {
                foreach(var payload in payloads)
                {
                    string file=SafeFiles.Child(staging,payload.Name);Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    using(var from=assembly.GetManifestResourceStream(payload.Resource)??throw new IOException("内嵌文件缺失："+payload.Name))using(var to=File.Create(file))from.CopyTo(to);
                    using var read=File.OpenRead(file);if(read.Length!=payload.Bytes||Convert.ToHexString(SHA256.HashData(read))!=payload.Hash)throw new IOException("文件校验失败："+payload.Name);
                }
                var record=new InstallRecord{
                    Root=root,Channel=Product.Edition,
                    OwnershipRecorded=prior?.OwnershipRecorded??true,
                    OwnedDriverProducts=prior?.OwnedDriverProducts??new(),
                    DriversPreviouslyPresent=prior?.DriversPreviouslyPresent??Drivers.Packages.ToDictionary(d=>d.Name,d=>Drivers.Inspect(d.Name).HasResidue),
                    ComponentRestartRequired=prior?.ComponentRestartRequired==true&&CODMControllerProbe.ComponentProbe.SameBoot(prior.ComponentPreparedBoot,CODMControllerProbe.ComponentProbe.BootStamp),
                    ComponentPreparedBoot=prior?.ComponentPreparedBoot??0
                };
                Directory.CreateDirectory(root);
                using var transaction=new UpgradeTransaction(root,Log);
                transaction.WriteText(Product.RecordName,JsonSerializer.Serialize(record,Product.Json));
                foreach(var payload in payloads){
                    transaction.Replace(SafeFiles.Child(staging,payload.Name),payload.Name,payload.Hash);
                    Log("已校验并写入："+payload.Name);
                }
                transaction.WriteText(RepairFiles.Manifest,JsonSerializer.Serialize(payloads.Select(p=>new PortableFile(p.Name,p.Hash)),Product.Json));
                LocalRecovery.Install(staging,root,payloads.Select(p=>new PortableFile(p.Name,p.Hash)),transaction);Log("已准备修复工具.exe、卸载程序.exe及本地恢复文件");
                WindowsIntegration.Register(record);
                transaction.Commit();
                outcome.FilesInstalled=true;
                Log("已注册系统卸载入口");
                shortcutWarning=WindowsIntegration.RegisterShortcut(root,Product.MainName);
                if(shortcutWarning==null)Log("已准备开始菜单快捷方式");
                else{outcome.HasWarnings=true;Log(shortcutWarning+" 软件文件与驱动安装将继续。");}
                if(prior!=null)try{WindowsIntegration.CancelCleanup(prior);}catch(Exception ex){outcome.HasWarnings=true;Log("无法取消旧清理任务，已更新安装记录："+ex.Message);}
            }
            finally{try{SafeFiles.DeleteOwnedTree(staging,staging);}catch(Exception ex){outcome.HasWarnings=true;Log("临时文件被占用，已保留："+ex.Message);}}
            progress(new(1,"准备官方手柄驱动"));var drivers=await Drivers.Install(root,Log);outcome.RestartRequired=drivers.Reboot;outcome.Details.AddRange(drivers.States.Select(s=>s.Name+"："+s.Summary));
            outcome.Success=drivers.Success;outcome.Details.AddRange(drivers.Problems);
            var installed=InstallRecord.Load(Path.Combine(root,Product.RecordName));
            installed.ComponentRestartRequired=drivers.Reboot||(installed.ComponentRestartRequired&&CODMControllerProbe.ComponentProbe.SameBoot(installed.ComponentPreparedBoot,CODMControllerProbe.ComponentProbe.BootStamp));installed.ComponentPreparedBoot=CODMControllerProbe.ComponentProbe.BootStamp;installed.Save();
            progress(new(1,"检查驱动接口，等待 Windows 完成初始化"));
            var readiness=await CODMControllerProbe.ComponentProbe.WaitAsync(root);outcome.RestartRequired=readiness.NeedsRestart||(drivers.Reboot&&!readiness.Ready);outcome.ReadyToLaunch=drivers.Success&&readiness.Ready;
            outcome.Success=drivers.Success&&(outcome.ReadyToLaunch||outcome.RestartRequired);
            outcome.Details.Add(readiness.Message);
            outcome.Details.AddRange(readiness.Details);
            string action=prior==null?"安装完成":Product.CompareVersion(Version.Parse(prior.Version))==0?"重新安装完成":"更新完成";
            outcome.Summary=!drivers.Success?(outcome.RestartRequired?"安装尚未完成，请手动重启后运行安装目录中的“修复工具.exe”":"驱动未准备好，请运行安装目录中的“修复工具.exe”"):outcome.RestartRequired?"请保存工作，稍后手动重启电脑完成安装":outcome.ReadyToLaunch?action+"，可以开始使用":"组件暂时无法调用，请运行安装目录中的“修复工具.exe”";
            if(outcome.ReadyToLaunch){
                var isolation=await IsolationRepair.Run(root,Log,verifyHardware:false);
                outcome.HasWarnings|=isolation.Pending;
                outcome.ReadyToLaunch=outcome.Success=isolation.Success;
                outcome.Details.Add(isolation.Message);
                if(!isolation.Success)outcome.Summary=isolation.Message;
            }
            if(shortcutWarning!=null)outcome.Summary+="；开始菜单快捷方式未创建，请从安装目录打开软件";
            progress(new(2,outcome.Summary));
        }
        catch(Exception ex){outcome.Success=false;outcome.ReadyToLaunch=false;outcome.Summary=outcome.FilesInstalled?"文件已安装，请运行安装目录中的“修复工具.exe”":"安装未完成："+ex.Message;outcome.Details.Add(ex.Message);progress(new(2,outcome.Summary));}
        return outcome;
    }
}
