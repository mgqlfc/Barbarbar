# Barbarbar(Universal Serial Bars) · Mac 安装指南

**[下载 Mac 安装包（DMG）](https://github.com/mgqlfc/LumiBar-public/releases/download/macos-v0.2.1-preview.241/LumiBar-0.2.1-241-macOS-arm64.dmg)** · [预发布说明](https://github.com/mgqlfc/LumiBar-public/releases/tag/macos-v0.2.1-preview.241) · [SHA-256 校验文件](https://github.com/mgqlfc/LumiBar-public/releases/download/macos-v0.2.1-preview.241/LumiBar-0.2.1-241-macOS-arm64.dmg.sha256)

本指南适用于搭载 Apple 芯片、运行 macOS 27 或更高版本的 Mac。0.2.1 · Build 241 发布于更名前，下载和安装时看到的应用名称仍是 **LumiBar**。

## 从 238 更新到 241

- 在「天气与气象」里切换胶囊外观、详情与单位、城市与定位、数据来源。在「音乐与播放」里切换胶囊与频谱、连接与校准、歌词来源。按 ⌘F 可以搜索设置并直接跳到相应标签。
- 逐时温度只在曲线上方显示，五日预报留出更多行距。气象趋势和日期选择器会突出当前选项，指针移上去时显示淡底。
- 生活指数直接列出当天可用的建议。穿衣和运动置顶，点击下方任一项即可查看说明，再次点击收起。空调提示缩短为四个字。

## 下载与安装

1. 点击上方下载链接，或在[预发布页](https://github.com/mgqlfc/LumiBar-public/releases/tag/macos-v0.2.1-preview.241)展开 **Assets**，选择 `LumiBar-0.2.1-241-macOS-arm64.dmg`。
2. 更新前请先退出旧版。打开 DMG，将 **LumiBar** 拖到 **应用程序**，然后推出磁盘映像。
3. 从「应用程序」打开 LumiBar。启动后看屏幕顶部的菜单栏，右键点击天气或音乐胶囊即可打开设置。

此预发布版使用临时签名，未经 Apple 公证。macOS 可能阻止首次打开。若遇到拦截，请保留系统安全设置，并在[反馈页面](https://github.com/mgqlfc/LumiBar-public/issues)附上系统版本和提示内容。

## 开始使用

首次从「应用程序」启动时，LumiBar 会注册为登录项。登录后自动启动，默认不弹出设置窗口。

- 点天气胶囊查看详情。第一次使用，搜索常看的城市或选择「定位当前位置」。
- 点音乐胶囊的专辑封面打开播控。播放器支持时，可以暂停、恢复或切歌。
- 播放音乐时，Lumi 歌词贴顶显示，带刘海的屏幕自动避开摄像头。无刘海屏幕默认显示 196 × 48 pt 的两行歌词。点击左侧箭头能展开歌词和播放进度。

[查看 Windows 与 Mac 的共同功能](README.md) · [从源码构建 Mac 版](https://github.com/mgqlfc/LumiBar-public/blob/codex/macos-port/work/LumiBarMac/README.md#构建) · [Mac 更新记录](https://github.com/mgqlfc/LumiBar-public/blob/codex/macos-port/work/LumiBarMac/CHANGELOG.md)
