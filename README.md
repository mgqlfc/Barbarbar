<img src="docs/images/Barbarbar.png" alt="Barbarbar" align="right" width="92">

# Barbarbar

Universal Serial Bars

在 macOS 菜单栏和 Windows 任务栏看天气、切歌、跟着歌词唱。天气和音乐各占一枚小胶囊，想看逐时预报或控制播放时，点开就好。

项目原名 **LumiBar**。Mac 和 Windows 的新版都已更名为 **Barbarbar**。

## 下载安装包

| 系统 | 直接下载 | 预发布说明 |
| --- | --- | --- |
| Mac · macOS 26.0 及以上 · Apple 芯片和 Intel | **[下载 Mac 通用版 DMG（Universal）](https://github.com/mgqlfc/Barbarbar/releases/download/macos-v0.2.3-preview.275/Barbarbar-0.2.3-275-macOS-Universal.dmg)** | [0.2.3 · Build 275](https://github.com/mgqlfc/Barbarbar/releases/tag/macos-v0.2.3-preview.275) |
| Windows 11 · x64 | **[下载 Windows 版 EXE](https://github.com/mgqlfc/Barbarbar/releases/download/v0.8.27-preview.1/Barbarbar-0.8.27-Windows11-x64-Setup.exe)** | [0.8.27 · Preview 1](https://github.com/mgqlfc/Barbarbar/releases/tag/v0.8.27-preview.1) |

**Mac** 打开 DMG，将 Barbarbar 拖入「应用程序」。从 LumiBar 升级时请先退出旧版，将旧应用移出「应用程序」并保留备份。预发布版使用临时签名，未经 Apple 公证。[查看 Mac 安装与使用指南](MACOS_HANDOFF.md)

**Windows** 运行下载的 `.exe` 安装包。升级前请从系统托盘退出旧版，安装时保留原目录。此预发布版的安装包未签名。

也可以在 [所有发布版本](https://github.com/mgqlfc/Barbarbar/releases) 中找到对应平台，展开 **Assets**，选择 `.dmg` 或 `.exe`。`Source code` 是源码压缩包。

## 两个版本都能做什么

- **看天气。** 胶囊显示当前天气和温度。悬停看速览，点开查预报、空气质量和天气预警。可以收藏常看的城市，也能用当前位置查天气。
- **控制正在播放的音乐。** 查看封面和曲目信息，播放、暂停或切歌。播放器支持时，可以在详情里拖动进度。
- **跟着歌词一起唱。** Barbarbar 会从多个来源匹配歌词，有逐字时间轴就随唱词高亮，有译文就能一起显示。
- **整理自己的歌词库。** 在歌词管理里查看匹配结果、选用其他版本、编辑或导入歌词，并单独调整每首歌的同步时间。改好的歌词可以导出。
- **按习惯调整外观。** 独立控制天气和音乐胶囊是否显示，还可以调整字体、明暗主题和光效。

## 两个平台的特色

### Windows

天气和音乐胶囊排在任务栏上。完整的音乐胶囊可以直接显示两行歌词，点开还能看歌词详情和播放控件。天气详情里可以继续查看逐时趋势、生活指数和十日预报。

**Windows 0.8.27 · 预览版 1**　HDR 歌词可选高亮 1.6× 或低亮 1.3×，首次开启默认高亮。从收藏城市切回定位时，天气窗口保持原有高度。天气或歌词加载失败后，可以在原处重试。

### macOS

天气和音乐胶囊并排待在菜单栏。音乐胶囊悬停显示歌名、歌手和专辑，点封面打开三键播控。**歌词 Bar** 在屏幕顶部显示两行歌词，自动避开刘海。点左侧小箭头可展开查看更多歌词和播放进度。天气与歌词窗口采用 macOS 的液态玻璃风格。

**Mac 0.2.3 · 预览版 275**　歌词 Bar 可以分别设置浅色和深色下的收起与展开光效。想让小字清爽、展开时更有动感，可以把轻抬留给展开的歌词。浅色展开时，「水墨炫光」会随专辑换色，收起时「水晶焦散」与「釉面微光」更清晰。

歌词的逐字高亮和译文取决于这首歌能匹配到的数据。天气预警和临近降水详情随地点与数据源而异。

[反馈问题](https://github.com/mgqlfc/Barbarbar/issues) · [Mac 构建说明](https://github.com/mgqlfc/Barbarbar/blob/codex/macos-port/work/LumiBarMac/README.md#构建)

制作者 Ma Guanqun · Codex · Antigravity

## 独立声明

Barbarbar(Universal Serial Bars)是一款独立的天气与音乐桌面组件，与 USB Implementers Forum（USB-IF）无任何关联、授权或赞助关系。
