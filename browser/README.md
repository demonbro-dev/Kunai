# Kunai 浏览器扩展 · Edge / Chrome

此扩展需要本仓库中带浏览器支持的 Kunai。扩展和本机连接程序均为可选组件，安装 MSIX 不会自动安装它们。

## 安装

1. 安装新版 Kunai，然后从托盘菜单彻底退出。用普通用户身份在仓库根目录运行以下命令。

   ```powershell
   pwsh -NoProfile -File .\browser\install.ps1
   ```

2. 打开 `edge://extensions` 或 `chrome://extensions`，启用「开发人员模式」，点击「加载解压缩的扩展」，选择 [browser/extension](extension) 目录。保留该目录，更新后在扩展管理页面点击「重新加载」。
3. 右键单击公开的 HTTP(S) 文件直链，选择「使用 Kunai 下载」。如 Kunai 尚未启动，连接程序会尝试启动它。点击扩展图标可查看上次接管结果。

## 自动接管

默认仅响应右键操作。点击扩展图标，打开「自动接管下载」，可按最小大小、文件扩展名和域名筛选，然后点击「保存」。同时满足全部条件才会接管。建议先限定常用的公开下载站。

- 多项用逗号分隔。域名填写主机名，例如 `example.org` 包含子域名。遇到重定向时，原始和最终域名都要符合规则。扩展名支持 `zip, tar.gz`。列表留空表示不限。
- 最小大小设为 0 时，可包含大小未知的文件。1 MiB 等于 1,048,576 字节。
- 自动接管跳过无痕窗口、其他扩展发起的下载，以及浏览器未标记为安全的任务。仅在 Kunai 确认新任务入队后取消原下载。连接失败或 Kunai 拒绝任务时，浏览器继续下载。
- 入队确认不保证下载成功。需要登录、依赖 Cookie、一次性链接或 POST 表单的下载，请关闭自动接管后使用浏览器。接管后若下载失败，请在原网站重新发起下载。

## 本机通信与卸载

扩展只将下载地址（包括查询参数，不含片段）交给本机连接程序。浏览器 Cookie、登录凭据、网页内容和保存路径都不会传递。Kunai 使用自己的默认下载目录、分类、User-Agent 和代理设置。浏览器任务会跳过 Kunai 的自定义 Host、Referer、Cookie 和 Authorization，重新启动后仍然生效。

安装脚本使用系统自带的 .NET Framework 编译器，在 `%LOCALAPPDATA%\Kunai\BrowserBridge` 生成连接程序、主机清单和随机通道标识，并在当前用户的 Chrome 和 Edge `NativeMessagingHosts` 注册 `dev.skarledd.kunai`。扩展通过 Native Messaging 与连接程序通信，后者通过仅限当前用户的命名管道联系 Kunai。无需管理员权限或监听网络端口。

卸载时，在浏览器扩展管理页面移除 Kunai，退出 Kunai 后运行以下命令。

```powershell
pwsh -NoProfile -File .\browser\install.ps1 -Uninstall
```

## English

Install a Kunai build with browser support, exit it from the tray, then run the installation command above from the repository root as your regular user. In `edge://extensions` or `chrome://extensions`, enable developer mode and load the unpacked [extension](extension) directory. Keep that directory in place. Right-click a public HTTP(S) file link and choose **Download with Kunai**.

Automatic capture is off by default. Click the toolbar icon, enable capture, choose filters and save. All filters apply together. Use comma-separated extensions and domains. A domain includes its subdomains and must match both ends of a redirect. Empty lists match all. A minimum of 0 MiB includes downloads of unknown size.

Kunai receives the download URL, including its query. Browser cookies stay in the browser. Browser tasks ignore custom Host, Referer, Cookie and Authorization headers in Kunai. The browser cancels its copy only after Kunai accepts the task. A queued transfer can still fail. Disable capture for sign-in, POST and single-use links.

The installer registers a per-user native host for both browsers. To remove it, remove the extension from each browser, exit Kunai and run the uninstall command above.

## Tests

The Windows host test uses PowerShell 7 and builds in `artifacts/browser-test` without registering the host. Run both suites with Node.js 24.

```powershell
node --test browser/tests/extension.test.mjs browser/tests/host.test.mjs
```

The implementation uses the [Chrome downloads API](https://developer.chrome.com/docs/extensions/reference/api/downloads) and the native messaging interfaces for [Chrome](https://developer.chrome.com/docs/extensions/develop/concepts/native-messaging) and [Edge](https://learn.microsoft.com/en-us/microsoft-edge/extensions/developer-guide/native-messaging).
