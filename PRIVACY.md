# Kunai 隐私政策 / Privacy Policy

最后更新：2026-12-09

---

## 中文

Kunai 是一个本地运行的下载管理器。它不收集、不上传、不分享任何个人信息。

### 应用会保存什么

以下内容只保存在你这台设备的本地目录
`%LOCALAPPDATA%\Packages\Skarledd.Kunai_t05qxqj0r0xz2\LocalState` 中，不会离开设备：

| 文件 | 内容 |
|---|---|
| `settings.json` | 你的设置：线程数、速度限制、代理、界面语言、外观、下载路径等 |
| `missions-active.json` | 进行中、已暂停和排队中的下载任务记录 |
| `missions-completed.json` | 已完成任务的记录（文件名、大小、完成时间） |
| `Logs\*.log` | 运行日志，用于排查问题。按天滚动，只保留最近的记录 |

卸载应用会一并删除这些文件。

### 应用会访问网络吗

会，但只在你发起下载时，且只访问**你自己填写的 URL**。

- 下载请求会带上你在设置中配置的 User-Agent。
- 如果你启用了代理，请求会经过你指定的代理服务器。
- 应用不会连接任何统计、分析或广告服务。

### 通知

如果你开启了下载完成通知，应用会通过 Windows 通知系统提示你。通知内容只在本地生成。

### 日志

日志记录运行状态和错误，用于你自己排查问题，或在你主动发送时帮助定位问题。
应用**不会**自动发送日志。设置页提供"导出诊断日志"，由你手动导出并决定是否分享。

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
| `settings.json` | Your settings: threads, speed limit, proxy, UI language, theme, download path |
| `missions-active.json` | Records for in-flight, paused, and queued downloads |
| `missions-completed.json` | Records of finished downloads (file name, size, completion time) |
| `Logs\*.log` | Runtime logs for troubleshooting. Rolling daily, only recent entries kept |

Uninstalling the app removes these files.

### Network access

Yes, but only when you start a download, and only to the **URL you entered yourself**.

- Requests carry the User-Agent configured in settings.
- If you enable a proxy, requests go through the proxy server you specify.
- The app does not contact any analytics, telemetry, or advertising service.

### Notifications

If completion notifications are enabled, the app raises a Windows notification whose content is
generated locally.

### Logs

Logs record runtime state and errors so you can investigate problems yourself, or share them when
you choose to. The app **never** sends logs automatically. The settings page offers
"Export diagnostic logs", which you trigger manually.

### Third-party components

The open-source components used are listed in `THIRD-PARTY-NOTICES.txt`. None of them collect data.

### Children

The app is not directed at children and collects no age-related information.

### Changes

If this policy changes, the date above is updated and the new version ships with the app.

### Contact

Questions or concerns: https://github.com/demonbro-dev/Kunai/issues
