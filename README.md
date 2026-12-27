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

- 自适应多段下载与断点续传，下载时约每 5 秒保存一次进度
- 任务栏显示总进度，任务详情可查看分块进度
- 自定义文件名和目录、重复任务提醒、按文件类型自动分类
- 任务优先级与拖拽排序、实时速度曲线、断网恢复后自动续传
- [Edge / Chrome 扩展](browser/README.md)，支持右键下载与按规则自动接管
- 全局速度限制、代理、自定义 User-Agent
- 完成通知，可聚合成一条汇总
- 深色 / 浅色 / 跟随系统，简体中文 / English
- 单实例运行，重复启动会唤醒已有窗口

## 自动化与下载规则

在设置中可开启剪贴板监听和智能限速。复制单个 HTTP(S) 链接后，窗口内会显示 15 秒下载提示，点击后打开新建窗口，可先确认目录。独占全屏游戏、演示模式或支持的会议软件处于前台时，智能限速将总速度限制在 512 KiB/s 以内。

分时限速可分别添加工作日、周末的多个时段。跨午夜的时段按开始日计算，同时生效的总限速取最低值。

拖拽下载规则可调整优先级。规则从上到下匹配精确域名、扩展名和大小（MiB）。探测后按首条匹配规则设置保存目录、限速和请求头预设。大小未知时跳过带大小条件的规则。规则目录优先，手填限速和已有请求头优先。仅手动使用的预设通过规则绑定域名时限默认端口的 HTTPS。

新建或编辑单个任务时，可在下载选项里每行填一个备用镜像地址。源失效或起步过慢时会尝试下一个地址，默认切换后从头下载。可在「高级选项」粘贴可信来源提供的分块清单。首行填分块大小（以 KiB 为单位的整数，256 至 32768），之后按文件顺序每行填一个分块的 SHA-256 十六进制值，尾块按实际长度计算。支持分段的镜像会复用通过校验的块，完成时再逐块验证。镜像不携带原站的自定义请求头。建议填写预期 SHA-256 核对文件。分段下载会根据实测速度合并相邻请求，接近结尾时缩小请求范围。

在设置的“自动化与下载规则”中可测试示例地址、文件名和大小，查看首个命中及冲突规则。下载遇到限流时会降低并发；提供可信分块清单后，支持 Range 的服务器可仅重传校验失败的块。

## 下载管理

- 在下载页的队列菜单导出或导入 `.kunai` 文件。可迁移公开直链、文件名、优先级、限速和预期 SHA-256。含查询参数、凭据或分块清单的任务会跳过。导入时选择新目录并重新下载。
- 在设置中查看最近七天的流量、累计接收字节和成功率。全部任务成功后可自动打开目录、睡眠、关机或退出 Kunai。
- 在“帮助”中手动检查 GitHub 更新，或开启启动时检查。

新建下载时可粘贴链接或导入 TXT 文件，每行一个。批量预览显示新增、重复及冲突数量，可统一设定目录、限速和启动时间。单链接预览会显示对应的规则序号、任务限速和保存目录，勾选「本次跳过下载规则」可使用自己的设置。单个链接可指定文件名，留空时采用服务器建议的文件名。可在设置中开启自动分类，也可以只为本次下载勾选。压缩包、程序、视频、音乐、图片和文档分别保存到所选目录下的子文件夹，其他类型保存在原目录。

单个链接可先预览文件名、大小和续传支持。展开下载选项可以设置单任务限速（KiB/s）、一次性开始和暂停时间，以及单个文件的预期 SHA-256。只有校验通过才会生成最终文件。计划按本地时间执行，需要保持 Kunai 运行，可最小化到托盘。退出期间错过的开始时间会在下次启动时处理，暂停时间也已过的任务不会启动。

右键已暂停的任务可修改名称、目录、请求头和下载选项。磁盘空间不足时，释放空间或更换保存目录后可手动继续。不支持续传的文件需要重新下载。服务器限流时会减少连接数，并根据 Retry-After 等待重试。

在设置中保存请求头预设后，可在新建下载时选用。填写网站地址后，协议、域名和端口均匹配的手动下载会自动套用预设。只填写域名时按 HTTPS 匹配。

展开「本次下载的请求头」，每行填写一个请求头，例如：

```http
Referer: https://example.com/
User-Agent: Kunai/1.0
X-Api-Key: example
```

本次输入对这批新任务中的每个链接生效。未指定的项沿用全局设置，同名项会覆盖全局值，写成 `Cookie:` 可停用全局 Cookie。请勿将私密请求头用于不信任的链接。跨源重定向不会转发这些请求头，更换为其他来源的链接后也会清除它们。分段和传输相关的请求头（如 `Range`）由 Kunai 管理。

右键任务可以设置优先级，拖到另一行的上方或下方可以调整顺序。跨组拖动会采用目标行的优先级。优先级决定有空位时先启动哪个任务，已经开始的下载会继续运行。下载页底部显示合计速度，右键打开「任务详情」可查看单个任务近 60 秒的速度曲线。

支持续传的下载遇到连接中断时会释放下载名额，网络恢复或等待时间到后自动重新排队。手动暂停可以停止自动重试。若临时链接过期，请右键已暂停或失败的任务，选择「更换下载链接」。只有新链接支持分段，且来源、路径、文件长度、强 ETag 和本地分块记录一致时，才会沿用已下载的分块。无法验证时可取消保留原任务，或确认从头下载。

可从设置的“自动化与下载规则”安装、测试、修复或卸载 BrowserBridge。详见[浏览器扩展安装指南](browser/README.md)。自动接管和 Cookie 传递默认关闭。需要登录的 HTTPS 直链可在扩展中按下载域名单独授权。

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
.\scripts\build-msix.ps1 -PackageType msixbundle
.\scripts\build-msix.ps1 -Configuration Release -PackageType msixupload
```

## 发布 GitHub Release

在 GitHub Actions 中选择 **Publish GitHub Release**，点击 **Run workflow**，选择要发布的分支。工作流读取 `Kunai.csproj` 的版本，用 `vX.X.X` 创建标签和同名 Release，并上传未签名的三架构 MSIXBundle、BrowserBridge ZIP 和扩展 ZIP。两个 ZIP 只需仓库中的公钥。

Changelog 列出上一版标签之后的提交。首次发布缺少历史标签时，工作流会从项目文件的版本变更记录确定起点。完成 Release 构建和 `./scripts/build-extension.ps1 -ZipOnly` 后，可运行 `./scripts/publish-release.ps1` 在本地预览。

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
