<p align="center">
  <img src="Kunai/Assets/Square150x150Logo.scale-200.png" width="120" alt="Kunai">
</p>

<h1 align="center">Kunai</h1>

<p align="center">基于 WinUI 3 的轻量级 Windows 下载管理器。</p>

<p align="center">
  <a href="https://apps.microsoft.com/detail/9P9MLT8MN0NK">
    <img src="https://get.microsoft.com/images/zh-cn%20dark.svg" width="170" alt="从 Microsoft Store 获取">
  </a>
</p>

<p align="center">
  <a href="https://github.com/demonbro-dev/Kunai/actions/workflows/build.yml">
    <img src="https://github.com/demonbro-dev/Kunai/actions/workflows/build.yml/badge.svg" alt="build">
  </a>
</p>

支持 Windows 10 LTSC 2019（内部版本 17763）及更高版本，提供简体中文和英文界面。

## 主要功能

- 自适应多段下载、断点续传、备用镜像、SHA-256 校验与损坏分块修复。
- 批量添加链接、拖放排序、定时下载、队列导入导出和流量统计。
- 按域名、文件类型和大小自动选择保存目录、限速和请求头预设。
- 支持代理、分时限速、完成通知及下载完成后自动退出、睡眠或关机。

## 浏览器扩展

在 Kunai 的「设置 → 自动化与下载规则」中安装 BrowserBridge，再按 [Edge / Chrome 安装指南](browser/README.md) 加载扩展，即可右键发送下载链接。自动接管和 Cookie 传递默认关闭，Cookie 需逐站授权。

## 技术栈

- **桌面应用** 使用 .NET 10、WinUI 3（Windows App SDK 2.7）、CommunityToolkit.Mvvm 和 WinUIEx，以 MSIX 打包。
- **浏览器集成** 使用 Windows 自带的 .NET Framework 4.0 系列编译器（`v4.0.30319\csc.exe`）构建本机连接程序和安装助手。

## 本地开发

在仓库根目录运行以下 PowerShell 命令。构建和测试以 x64 为例，也支持 x86 和 ARM64。

```powershell
dotnet build Kunai\Kunai.csproj -p:Platform=x64
dotnet test Kunai.Tests\Kunai.Tests.csproj -p:Platform=x64
.\scripts\build-msix.ps1 -Deploy
```

未签名的 MSIX 不能直接双击安装。`-Deploy` 会构建并注册本机架构的应用包。更多构建与部署说明见 [开发指南](AGENTS.md)。

[隐私说明](PRIVACY.md) | [MIT 许可证](LICENSE) | [第三方组件声明](THIRD-PARTY-NOTICES.txt)
