using System.Security.Cryptography;
namespace Burrito.Installer;

// The x64 MSI's AddDeviceNode action only runs on fresh installation. Its
// normal maintenance action may leave a registered but unusable bus behind.
internal static class BusRecovery
{
    const string ProductCode="{966606F3-2745-49E9-BF15-5C3EAA4E9077}";
    const string Tool="0C5D8F50B2E83AF92E010238490EF3C9F030111809BAC4A629B0423D27BB57F5";
    const string Inf="4231781A6DB9CCF89987839A7B1EA5EED590B70190AD43CB1C7E03A1FB280BF8";
    const string Sys="B6D6FA5CA8334368FC366A3E78552EFB74EEF657061371B2DE407AA158B0A11C";
    static bool Eligible(DriverState s)=>s.Name=="ViGEmBus"&&s.Service&&s.Enabled&&s.SysFile&&
        !s.DeviceReady&&s.DeviceNodes<=1&&s.Products.Count==1&&s.Products[0].Equals(ProductCode,StringComparison.OrdinalIgnoreCase)&&s.InfPackages.Count==1;

    static bool Matches(string path,string hash)
    {
        if(!File.Exists(path))return false;
        SafeFiles.NoLinks(path);
        using var s=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s))==hash;
    }
    internal static async Task<bool> TryRestore(DriverState before,Action<string> log)
    {
        if(!Eligible(before))return false;
        var exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"Nefarius Software Solutions\ViGEm Bus Driver\nefconw.exe");
        if(!File.Exists(exe))return false;
        SafeFiles.NoLinks(exe);
        using var locked=File.OpenRead(exe);
        string folder=Path.GetDirectoryName(exe)!;
        string inf=Path.Combine(folder,"ViGEmBus.inf");
        if(Convert.ToHexString(SHA256.HashData(locked))!=Tool||
           !Matches(inf,Inf)||!Matches(Path.Combine(folder,"ViGEmBus.sys"),Sys)||
           !Matches(Path.Combine(folder,"vigembus.cat"),"44F7EACB1FC7F61276D508890D9115FCA12FE3424AFEF56D6F975849D7158FF6")||
           !Matches(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"INF",before.InfPackages[0]),Inf)||
           !Matches(Path.Combine(Environment.SystemDirectory,"drivers","ViGEmBus.sys"),Sys))return false;
        var current=Drivers.Inspect(before.Name);
        if(!Eligible(current)||!current.InfPackages.SequenceEqual(before.InfPackages)||Drivers.RemovalPending(before.Name)
           ||current.DeviceNodes!=before.DeviceNodes||CODMControllerProbe.DriverDevices.Enumerate(before.Name).Count!=current.DeviceNodes)
            throw new IOException("设备状态已改变，请重新检查。");
        if(current.DeviceNodes==0){
            log("ViGEmBus 驱动完整，使用原厂维护程序补回缺失的总线设备。");
            int code=await WindowsIntegration.Run(exe,["--create-device-node","--hardware-id",@"Nefarius\ViGEmBus\Gen1",
                "--class-name","System","--class-guid","4D36E97D-E325-11CE-BFC1-08002BE10318"],log);
            if(code!=0)log("设备维护程序返回 "+code+"，正在检查设备是否恢复。");
        }
        // An interrupted repair can leave one unbound node. Never create a
        // second one and do not enable a deliberately disabled device.
        var nodes=CODMControllerProbe.DriverDevices.Enumerate(before.Name);
        if(nodes.Count!=1||!nodes[0].Present||Drivers.RemovalPending(before.Name))
            throw new IOException("设备状态已改变，请稍后再次检查。");
        if(nodes[0].Started)return true;
        if(nodes[0].Problem is not (0 or 28))throw new IOException("设备未启动，已保留当前状态。设备代码 "+nodes[0].Problem);
        log("使用原厂程序为总线设备绑定已核验的驱动。");
        int bind=await WindowsIntegration.Run(exe,["--install-driver","--inf-path",inf],log);
        if(bind!=0)log("驱动绑定返回 "+bind+"，正在核实接口状态。");
        return true;
    }
}
