# Kunai 隐私政策 / Privacy Policy

最后更新：2026-12-21

---

## 中文

Kunai 是一个本地运行的下载管理器。它不收集、不上传、不分享任何个人信息。

### 应用会保存什么

以下内容只保存在你这台设备的本地目录
`%LOCALAPPDATA%\Packages\Skarledd.Kunai_t05qxqj0r0xz2\LocalState` 中，不会离开设备：

| 文件 | 内容 |
|---|---|
| `statistics.json` | 累计接收字节、成功与失败次数和近 30 天的每日流量 |
| `settings.json` | 你的设置：线程数、速度限制、代理、界面语言、外观、下载路径等 |
| `missions-active.json` | 未完成任务的记录，包括下载链接、文件路径和进度 |
| `missions-completed.json` | 已完成任务的记录，包括下载链接、文件路径、大小和完成时间 |
| `Logs\*.log` | 运行日志，用于排查问题。按天滚动，只保留最近的记录 |

卸载应用会一并删除这些文件。

全局 Cookie、Authorization、代理密码和请求头预设的内容由 Windows 当前用户账户加密保存。

### 应用会访问网络吗

Kunai 会为你添加或通过浏览器规则接管的任务请求下载地址，并可能跟随服务器的重定向。

- 下载请求默认使用设置中配置的 User-Agent。
- 新建下载时填写的请求头会发送给本批各个新链接的来源，不会随跨源跳转转发。未完成任务的这部分请求头使用 Windows 当前用户账户加密保存，完成后清除，导出诊断包时会排除该字段。
- 如果你启用了代理，请求会经过你指定的代理服务器。
- 手动检查更新或开启启动时检查后，应用向 GitHub 查询最新正式版本。GitHub 会收到你的 IP 地址和 Kunai 版本号。
- 应用不会连接任何统计、分析或广告服务。

### 可选自动化

剪贴板监听默认关闭。开启后，Kunai 在本地读取变更后的文本并提示下载单个链接，点击提示后打开新建窗口，预填的剪贴板链接需手动预览或开始下载。新建窗口中主动填写或导入的单个链接可能触发自动预览请求，以读取文件信息。智能限速在下载期间检查 Windows 通知状态和前台进程名称。备用镜像链接保存在未完成的任务中，切换时会向备用地址发送请求。规则保存在设置中。

### 可选浏览器扩展

扩展在浏览器本地检查下载地址、文件名、大小和状态，自动接管默认关闭。右键发送链接或匹配接管规则时，扩展通过本机连接程序将完整下载地址（包括查询参数）发送给 Kunai。自动传递 Cookie 默认关闭。开启并逐站授权后，扩展可读取匹配下载地址的 Cookie（可能包含登录信息），通过本机连接程序交给 Kunai。仅限已授权的 HTTPS 域名和原始任务地址，重定向和镜像不会收到这些 Cookie。Cookie 只在任务内存中使用，不写入任务记录或日志，退出后不保留。撤销授权或关闭功能仅影响新任务。含临时签名的链接可能具有访问权限，请谨慎分享任务记录。

接管规则保存在浏览器中，本机连接程序及其通信标识保存在 `%LOCALAPPDATA%\Kunai\BrowserBridge`。卸载 Kunai 不会移除这两个可选组件。可按照[浏览器扩展说明](browser/README.md)分别卸载。

### 通知

如果你开启了下载完成通知，应用会通过 Windows 通知系统提示你。通知内容只在本地生成。

### 日志

日志记录运行状态和错误，用于你自己排查问题，或在你主动发送时帮助定位问题。
应用**不会**自动发送日志。设置页提供"导出诊断日志"，由你手动导出并决定是否分享。导出内容会遮盖下载链接、凭据和用户目录。

### 第三方组件

应用使用的开源组件列在仓库的 `THIRD-PARTY-NOTICES.txt` 中，它们不会收集数据。

### 儿童

应用不面向儿童，也不收集任何年龄相关信息。

### 变更

如果本政策发生变化，会更新本文件的日期，并随应用版本一起发布。

### 联系

问题或疑问请提交到 https://github.com/demonbro-dev/Kunai/issues

---

## English

Kunai is a locally running download manager. It does not collect, upload, or share any personal
information.

### What the app stores

The following stays on your device, in
`%LOCALAPPDATA%\Packages\Skarledd.Kunai_t05qxqj0r0xz2\LocalState`, and never leaves it:

| File | Contents |
|---|---|
| `statistics.json` | Total received bytes, success and failure counts, and daily traffic for up to 30 days |
| `settings.json` | Your settings: threads, speed limit, proxy, UI language, theme, download path |
| `missions-active.json` | Unfinished downloads, including URLs, file paths and progress |
| `missions-completed.json` | Finished downloads, including URLs, file paths, sizes and completion times |
| `Logs\*.log` | Runtime logs for troubleshooting. Rolling daily, only recent entries kept |

Uninstalling the app removes these files.

Global Cookie and Authorization headers, the proxy password, and saved preset header values are encrypted for the current Windows user.

### Network access

Kunai requests the URLs you add or capture through browser rules and may follow server redirects.

- Requests use the User-Agent configured in settings by default.
- Headers entered in the new download dialog apply to the original origin of each new link in that batch. They are not forwarded on cross-origin redirects. Kunai protects these headers for the current Windows user while a task is unfinished, clears them on completion, and omits this field from diagnostic exports.
- If you enable a proxy, requests go through the proxy server you specify.
- Manual or opt-in startup update checks send your IP address and Kunai version to GitHub to look up the latest stable release.
- The app does not contact any analytics, telemetry, or advertising service.

### Optional automation

Clipboard monitoring is off by default. When enabled, Kunai reads changed text locally and offers to download a single link. A clipboard suggestion opens a form for manual preview or download. Entering or importing a single URL in that form may trigger an automatic request for file information. Smart limiting checks Windows notification state and the foreground process name during transfers. Pending tasks store backup URLs and may request them when switching sources. Download rules are stored in settings.

### Optional browser extension

The extension checks download URLs, file names, sizes and status locally. Automatic capture is off by default. When you send a link or a download matches your rules, the extension passes the full download URL, including query parameters, to Kunai through a local host. Cookie sharing is off by default. When enabled with explicit site permission, the extension can read cookies matching the HTTPS download URL, including sign-in data, and send them through the local host. Kunai uses them in memory only for that task and URL, never for redirects or mirrors. They are excluded from task records and logs and do not survive exit. Revoking or disabling sharing affects future tasks. Signed URLs may grant access to a resource, so use care when sharing task records.

Rules stay in the browser. The native host and its channel identifier live in `%LOCALAPPDATA%\Kunai\BrowserBridge`. Removing Kunai leaves these two optional components installed. See the [extension guide](browser/README.md) for removal instructions.

### Notifications

If completion notifications are enabled, the app raises a Windows notification whose content is
generated locally.

### Logs

Logs record runtime state and errors so you can investigate problems yourself, or share them when
you choose to. The app **never** sends logs automatically. The settings page offers
"Export diagnostic logs", which you trigger manually. The export masks download URLs, credentials, and the Windows user directory.

### Third-party components

The open-source components used are listed in `THIRD-PARTY-NOTICES.txt`. None of them collect data.

### Children

The app is not directed at children and collects no age-related information.

### Changes

If this policy changes, the date above is updated and the new version ships with the app.

### Contact

Questions or concerns: https://github.com/demonbro-dev/Kunai/issues
