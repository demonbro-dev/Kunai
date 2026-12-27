# Kunai 浏览器扩展（Edge / Chrome）

此扩展需要本仓库中带浏览器支持的 Kunai。扩展和本机连接程序均为可选组件，安装 MSIX 不会自动安装它们。

## 使用发布包

1. 在 Kunai 打开「设置 → 自动化与下载规则」，找到 BrowserBridge，点击「安装」。如果已安装，直接进入下一步。
2. 从 [GitHub Releases](https://github.com/demonbro-dev/Kunai/releases) 的 **Assets** 下载与 Kunai 版本一致的 `Kunai-Extension-*.zip`，解压到固定目录。通过 Kunai 安装连接程序后，无需再下载 BrowserBridge 压缩包。
3. 打开 `edge://extensions` 或 `chrome://extensions`，启用「开发人员模式」，点击「加载解压缩的扩展」，选择包含 `manifest.json` 的目录。两个浏览器都要使用时，分别加载一次。
4. 点击浏览器工具栏中的 Kunai 图标，选择「测试连接」。看到「已连接到 Kunai」后，右键点击 HTTP(S) 文件直链，选择「使用 Kunai 下载」。

更新时，将新版扩展解压到原目录，在扩展管理页点击「重新加载」。如果扩展 ID 已更换，请移除旧扩展，再加载新版并重新确认网站授权。CRX3 适用于允许安装该签名包的环境。

### 更新与卸载

启动 Kunai 时会检查已安装的 BrowserBridge，并用随应用提供的新版更新。旧版连接程序会迁移到 Kunai 的应用数据目录。未安装时不会自动安装。可在设置中查看当前版本和更新状态。

卸载 Kunai 时，Windows 会删除应用数据中的连接程序。当前用户的计划任务会在收到卸载事件后清除 Chrome 和 Edge 的注册项，然后自行注销。如果系统策略阻止注册任务，或不希望依赖计划任务，请先在设置中卸载 BrowserBridge。浏览器扩展仍需单独移除。

### 连接失败时

- 在 Kunai 的 BrowserBridge 设置中点击「测试连接」。如果失败，点击「修复」，再回到扩展面板测试。
- 如果 Kunai 内测试成功、扩展仍连不上，请确认加载的是同一版本的扩展，并在浏览器中重新加载。扩展面板的测试会经过浏览器和本机连接程序，Kunai 内的测试只检查本机通信通道。

### 手动安装连接程序

如果设置中没有安装按钮，或修复失败，可从同一版本的 **Assets** 下载 `Kunai-BrowserBridge-*.zip`。从托盘退出 Kunai，解压后在该目录用普通用户身份运行以下命令，再启动 Kunai。

```powershell
pwsh -NoProfile -File .\install.ps1
```

## 从源码安装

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
- 入队确认不保证下载成功。对不支持的登录方式、一次性链接或 POST 表单下载，请关闭自动接管后使用浏览器。接管后若下载失败，请在原网站重新发起下载。

## 按网站传递 Cookie

默认关闭。更新后在浏览器扩展管理页重新加载 Kunai。打开扩展面板，开启「自动传递 Cookie」，输入下载服务器的完整域名（如 `files.example.org`），点击「授权」并确认浏览器提示。此设置立即生效，适用于右键发送和自动接管。可在域名旁点击「撤销」。关闭开关保留授权列表，关闭或撤销只影响新任务。

- 仅适用于 HTTPS 默认端口。子域名需要分别授权，自动接管的域名筛选不会授予 Cookie 权限。跨源跳转后的下载不附带 Cookie。
- Cookie 可能包含登录信息。仅授权可信网站。扩展按下载 URL 查询浏览器中的非分区 Cookie，Kunai 只在本次任务请求该地址时使用，重定向、镜像和换源不携带。重启后需从浏览器重新发起需要登录的下载。
- 不支持的 Cookie 格式、超长消息或权限失效会使交接失败，自动接管时浏览器保留原下载。浏览器登录状态不保证适用于所有网站。

## 本机通信与卸载

扩展将下载地址（包括查询参数，不含片段）和可选的已授权 Cookie 交给本机连接程序。不会传递网页内容和保存路径。Kunai 使用自己的默认下载目录、分类、User-Agent 和代理设置。浏览器任务会跳过 Kunai 的自定义 Host、Referer、Cookie 和 Authorization，重新启动后仍然生效。

安装脚本使用系统自带的 .NET Framework 编译器，在 `%LOCALAPPDATA%\Kunai\BrowserBridge` 生成连接程序、主机清单和随机通道标识，并在当前用户的 Chrome 和 Edge `NativeMessagingHosts` 注册 `dev.skarledd.kunai`。扩展通过 Native Messaging 与连接程序通信，后者通过仅限当前用户的命名管道联系 Kunai。无需管理员权限或监听网络端口。

在 Kunai 的「设置 → 自动化与下载规则」中，点击 BrowserBridge 旁的「卸载」。如需手动卸载，先从托盘退出 Kunai，再在连接程序 ZIP 的解压目录或源码的 `browser` 目录运行以下命令。请将两个脚本放在同一目录。浏览器扩展可在扩展管理页单独移除。

```powershell
pwsh -NoProfile -File .\uninstall.ps1
```

## English

1. In Kunai, open **Settings → Automation and download rules** and select **Install** next to BrowserBridge. Skip this step if already installed.
2. Download `Kunai-Extension-*.zip` for your version from [GitHub Releases](https://github.com/demonbro-dev/Kunai/releases) and extract it to a permanent folder.
3. Open `edge://extensions` or `chrome://extensions`, enable developer mode, select **Load unpacked** and choose the folder containing `manifest.json`.
4. Open the extension popup and select **Test connection** to check the entire connection from the browser to Kunai.

On startup, Kunai updates an existing BrowserBridge from the bundled copy and migrates older installations to its app data folder. Windows removes those files on uninstall. A per-user scheduled task removes the browser registrations after the uninstall event and then deletes itself. If task registration is blocked, uninstall BrowserBridge from Settings first.

If the test fails, use **Test connection** in Kunai to check the local channel. Select **Repair** if needed, then reload the matching extension and test again from the browser.

For manual installation, download and extract the matching `Kunai-BrowserBridge-*.zip`, exit Kunai from the tray, run `pwsh -NoProfile -File .\install.ps1` in the extracted folder and restart Kunai.

**From source** — Exit Kunai and run `pwsh -NoProfile -File .\browser\install.ps1` from the repository root as your regular user. In `edge://extensions` or `chrome://extensions`, enable developer mode and load the unpacked [extension](extension) directory. Keep that directory in place. Right-click a public HTTP(S) file link and choose **Download with Kunai**.

Automatic capture is off by default. Click the toolbar icon, enable capture, choose filters and save. All filters apply together. Use comma-separated extensions and domains. A domain includes its subdomains and must match both ends of a redirect. Empty lists match all. A minimum of 0 MiB includes downloads of unknown size.

Kunai receives the download URL, including its query. Cookie sharing is off by default. Enable it in the popup, enter an exact download host such as `files.example.org` and approve the browser prompt. Each HTTPS host requires separate permission. Only matching unpartitioned cookies are shared for that task in memory, never for redirects, mirrors or replacement links. Revoking a host or disabling sharing affects future tasks. Browser tasks ignore custom Host, Referer, Cookie and Authorization headers in Kunai. The browser cancels its copy only after Kunai accepts the task. A queued transfer can still fail. Use the browser for unsupported sign-in flows, POST and single-use links.

The installer registers a per-user native host for both browsers. To remove the host, select **Uninstall** next to BrowserBridge in Kunai. Alternatively, exit Kunai and run `pwsh -NoProfile -File .\uninstall.ps1` from the folder containing both scripts. Remove the extension separately in each browser.

## Packaging

Run `pwsh -NoProfile -File scripts/build-extension.ps1` from the repository root with Edge and the matching private key available. The script reads the key from `%LOCALAPPDATA%\Kunai\Signing\extension.pem` or `-KeyPath` and writes the three packages under `artifacts/browser/<version>`. Keep an offline backup of the key outside the repository.

## Tests

The Windows host test uses PowerShell 7 and builds in `artifacts/browser-test` without registering the host. Run both suites with Node.js 24.

```powershell
node --test browser/tests/extension.test.mjs browser/tests/host.test.mjs
```

The implementation uses the [Chrome downloads API](https://developer.chrome.com/docs/extensions/reference/api/downloads) and the native messaging interfaces for [Chrome](https://developer.chrome.com/docs/extensions/develop/concepts/native-messaging) and [Edge](https://learn.microsoft.com/en-us/microsoft-edge/extensions/developer-guide/native-messaging).
