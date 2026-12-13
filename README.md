# Barbarbar(Universal Serial Bars)

Barbarbar 把天气、音乐控制和同步歌词放在 Windows 任务栏和 macOS 菜单栏。看一眼气温，随手换首歌，点开胶囊就能查预报、看歌词。

项目原名 **LumiBar**。下方两个预发布版发布于更名前，安装包和应用仍显示 LumiBar。

## 下载安装包

| 系统 | 直接下载 | 预发布说明 |
| --- | --- | --- |
| Mac · Apple 芯片 · macOS 27 或更高版本 | **[下载 Mac 版 DMG](https://github.com/mgqlfc/LumiBar-public/releases/download/macos-v0.2.1-preview.241/LumiBar-0.2.1-241-macOS-arm64.dmg)** | [0.2.1 · Build 241](https://github.com/mgqlfc/LumiBar-public/releases/tag/macos-v0.2.1-preview.241) |
| Windows 11 · x64 | **[下载 Windows 版 EXE](https://github.com/mgqlfc/LumiBar-public/releases/download/v0.8.10-preview.1/LumiBar-0.8.10-Windows11-x64-Setup.exe)** | [0.8.10 · Preview 1](https://github.com/mgqlfc/LumiBar-public/releases/tag/v0.8.10-preview.1) |

**Mac** 打开 DMG，将 LumiBar 拖到「应用程序」。此预发布版使用临时签名，未经 Apple 公证，首次打开时可能被系统拦截。[查看 Mac 安装与使用指南](MACOS_HANDOFF.md)

**Windows** 运行下载的 `.exe` 安装包。更新时沿用原安装位置即可。

也可以在 [所有发布版本](https://github.com/mgqlfc/LumiBar-public/releases) 中找到对应平台，展开 **Assets**，选择 `.dmg` 或 `.exe`。`Source code` 是源码压缩包。

## 两个版本都能做什么

- **看天气。** 胶囊显示当前天气和温度。悬停看速览，点开查预报、空气质量和天气预警。可以收藏常看的城市，也能用当前位置查天气。
- **控制正在播放的音乐。** 查看封面和曲目信息，播放、暂停或切歌。播放器支持时，可以在详情里拖动进度。
- **跟着歌词一起唱。** Barbarbar 会从多个来源匹配歌词，有逐字时间轴就随唱词高亮，有译文就能一起显示。
- **整理自己的歌词库。** 在歌词管理里查看匹配结果、选用其他版本、编辑或导入歌词，并单独调整每首歌的同步时间。改好的歌词可以导出。
- **按习惯调整外观。** 独立控制天气和音乐胶囊是否显示，还可以调整字体、明暗主题和光效。

## 两个平台的特色

### Windows

天气和音乐胶囊排在任务栏上。完整的音乐胶囊可以直接显示两行歌词，点开还能看歌词详情和播放控件。天气详情里可以继续查看逐时趋势、生活指数和十日预报。

### macOS

天气和音乐胶囊并排待在菜单栏。音乐胶囊悬停显示歌名、歌手和专辑，点封面打开三键播控。**Lumi 歌词**在屏幕顶部显示两行歌词，自动避开刘海。点左侧小箭头可展开查看更多歌词和播放进度。天气与歌词窗口采用 macOS 的液态玻璃风格。

**Mac 版 241 更新**　天气和音乐设置改为标签页，搜索后可直达选项。逐时气温集中在曲线上方，五日预报行距更宽。生活指数按日期展示，点开即可查看建议。

歌词的逐字高亮和译文取决于这首歌能匹配到的数据。天气预警和临近降水详情随地点与数据源而异。

[反馈问题](https://github.com/mgqlfc/LumiBar-public/issues) · [Mac 构建说明](https://github.com/mgqlfc/LumiBar-public/blob/codex/macos-port/work/LumiBarMac/README.md#构建)

制作者 Ma Guanqun · Codex · Antigravity

## 独立声明

Barbarbar（Universal Serial Bars）是一款独立的天气与音乐桌面组件，与 USB Implementers Forum（USB-IF）无任何关联、授权或赞助关系。
