<p align="center">
  <img src="Kunai/Assets/Square150x150Logo.scale-200.png" width="120" alt="Kunai">
</p>

<h1 align="center">Kunai</h1>

<p align="center">采用 Vibe Coding 方式开发，小巧的 Windows 下载管理器，基于 WinUI 3。</p>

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

---

- 多段并发下载与断点续传
- 全局速度限制、代理、自定义 User-Agent
- 完成通知，可聚合成一条汇总
- 深色 / 浅色 / 跟随系统，简体中文 / English
- 单实例运行，重复启动会唤醒已有窗口

## 系统要求

Windows 10 LTSC 2019（build 17763）或更高。

> 1809 的家庭版与专业版已于 2020 年停止服务，不在 .NET 10 的支持范围内。Windows 11 上可获得完整的 Mica 背景效果。

## 构建

```powershell
dotnet build Kunai\Kunai.csproj -p:Platform=x64
```

`Platform` 可为 `x86`、`x64` 或 `ARM64`。

## 安装

未签名的 MSIX 不能直接双击安装。仓库里的脚本会构建并注册本机架构的包：

```powershell
.\scripts\build-msix.ps1 -Deploy
```

其他产物形态：

```powershell
.\scripts\build-msix.ps1 -PackageType msixbundle                     # x86 + x64 + arm64
.\scripts\build-msix.ps1 -Configuration Release -PackageType msixupload
```

## 技术栈

WinUI 3 (Windows App SDK 2.7) / .NET 10 / MSIX / CommunityToolkit.Mvvm / WinUIEx

## 开发

代码约定、部署细节与已知陷阱见 [AGENTS.md](AGENTS.md)。

```powershell
dotnet build Kunai\Kunai.csproj -p:Platform=x64   # 编译
dotnet test Kunai.Tests\Kunai.Tests.csproj -p:Platform=x64   # 单元测试
```

## 隐私

应用不收集任何个人信息，也不会上传任何内容。详见 [PRIVACY.md](PRIVACY.md)。

如果你要反馈问题，设置页的「导出诊断日志」可以把日志和设置打包成 zip，由你决定是否分享。

## 许可

[MIT License](LICENSE)。第三方组件声明见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)。
