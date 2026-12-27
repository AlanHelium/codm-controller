# 构建普通版 v3.6.5

在 Windows x64 安装 .NET 10 SDK 和 PowerShell 7。首次还原依赖需连接 NuGet。请完整解压源码，在包含 build.ps1 的根目录运行以下命令。

```powershell
./build.ps1
```

输出位于 artifacts/release。构建过程不会安装驱动。安装时若系统缺少 VC++ x64 运行库，安装器会按需访问微软。分发要求见 LICENSE-NOTICE.md 和必看 README.TXT。
