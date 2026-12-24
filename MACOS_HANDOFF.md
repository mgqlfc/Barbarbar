# Barbarbar(Universal Serial Bars) · Mac 安装指南

**[下载 Mac 安装包（DMG）](https://github.com/mgqlfc/Barbarbar/releases/download/macos-v0.2.2-preview.262/Barbarbar-0.2.2-262-macOS-arm64.dmg)** · [预发布说明](https://github.com/mgqlfc/Barbarbar/releases/tag/macos-v0.2.2-preview.262) · [SHA-256 校验文件](https://github.com/mgqlfc/Barbarbar/releases/download/macos-v0.2.2-preview.262/Barbarbar-0.2.2-262-macOS-arm64.dmg.sha256)

0.2.2 · Build 262 适用于搭载 Apple 芯片且运行 macOS 27 或更高版本的 Mac。

## 安装与升级

LumiBar 已更名为 **Barbarbar**。设置和歌词库仍使用原来的存储位置。

1. 右键点击旧版的天气或音乐胶囊，选择退出。首次安装可以跳过这一步。
2. 如果「应用程序」里还有 `LumiBar.app`，先把它移出并保留备份。两个版本的文件名不同，拖入新应用时系统不会自动替换旧名。无需删除设置或歌词库。
3. 打开下载的 `Barbarbar-0.2.2-262-macOS-arm64.dmg`，把 **Barbarbar** 拖到「应用程序」。升级 Barbarbar 时选择替换。推出磁盘映像，再从「应用程序」启动。
4. 升级后如果登录时启动了旧版，请在「系统设置 → 通用 → 登录项与扩展」检查是否还列着旧的 LumiBar，保留新版 Barbarbar。

此预发布版使用临时签名，未经 Apple 公证。首次启动可能受系统拦截，更新后也可能需要重新授权。遇到拦截请保留系统安全设置，并在 [Issues](https://github.com/mgqlfc/Barbarbar/issues) 附上系统版本与提示内容。

## 找到设置

Barbarbar 启动时默认不弹窗。右键点击菜单栏里的天气或音乐胶囊，选择橙黄色小脸旁的「Barbarbar 设置…」。如果已隐藏两个胶囊，运行中再次打开应用也能进入设置。

按 ⌘2、⌘3、⌘4 可分别打开「天气Bar」「音乐Bar」「歌词 Bar」。按 ⌘F 搜索「天气与气象」「音乐与播放」「Lumi 歌词」也能找到相关选项。

在设置中按 ⌘F 搜索「LumiBar」可找到关于页。搜索「USB-IF」「授权」或「赞助」可直接跳到独立声明，正文支持选中复制。

## 预览和调整歌词位置

打开「歌词 Bar → 尺寸与排版」，在右上角切换三种屏幕样式。点「预览展开」查看大窗，点「关闭预览」收回。切换样式只改变预览。

- 选「无刘海」可调「按钮与歌词区域的距离」，默认 12 pt，范围 0–22 pt。调到 0 pt 时两行歌词恢复原来的贴顶位置，长句可能与左上角的箭头重叠，箭头仍可点击。
- 选「普通刘海」或「胶囊刘海」可调「摄像头与歌词区域的距离」。这两种屏幕共用原来的数值，与无刘海的设置分开保存。

## 间奏倒计时

歌词 Bar 收起时，间奏中的三个点显示在下一句歌词前。开唱时三点淡出，歌词平滑回到正唱的位置。关闭动画或在 macOS 中启用「减少动态效果」时直接切换。

## 调整歌词高亮

在「歌词 Bar → 颜色与光效」打开「HDR 歌词高亮」，即可选择亮度。收起和展开共用同一个档位，默认中亮。关闭 HDR 后会保留上次选择。在支持 HDR 的屏幕上使用夜间模式即可看到效果。

| HDR 亮度 | 收起和展开的目标亮度 |
| --- | ---: |
| 高亮 | 1.60 |
| 中亮 | 1.40 |
| 低亮 | 1.20 |

收起时，已点亮的歌名、正唱歌词和间奏点共用亮度计算。无歌词时，跟随整曲播放进度点亮的歌名也适用。数值以普通白色为 1，实际效果受屏幕和系统当前可用的 HDR 范围限制。此选项不会调整系统屏幕亮度。

## 重新查找歌词

如果旧版把带片尾制作名单的歌词标为「录音或时间轴不匹配」，可在歌词管理中选中歌曲，打开「切换歌词」，点「联网搜索」查看新结果。搜索会保留当前歌词。要固定使用某个版本，点对应候选旁的「选用」。

## 开始使用

- 点天气胶囊查看详情。第一次使用，搜索常看的城市或选择「定位当前位置」。
- 点音乐胶囊的专辑封面打开播控。播放器支持时，可以暂停、恢复或切歌。
- 播放音乐时，歌词 Bar 贴顶显示，带刘海的屏幕自动避开摄像头。无刘海时默认宽 196 pt，两行歌词在 48 pt 基础高度上额外下移 12 pt。点击左侧箭头能展开歌词和播放进度。

[查看 Windows 与 Mac 的共同功能](README.md) · [从源码构建 Mac 版](https://github.com/mgqlfc/Barbarbar/blob/codex/macos-port/work/LumiBarMac/README.md#构建) · [Mac 更新记录](https://github.com/mgqlfc/Barbarbar/blob/codex/macos-port/work/LumiBarMac/CHANGELOG.md)
