# Barbarbar for Mac

**[下载 Barbarbar 296 预发布版 Universal DMG](https://github.com/mgqlfc/Barbarbar/releases/download/macos-v0.2.4-preview.296/Barbarbar-0.2.4-296-macOS-Universal.dmg)** · [安装与使用指南](../../MACOS_HANDOFF.md) · [预发布说明](https://github.com/mgqlfc/Barbarbar/releases/tag/macos-v0.2.4-preview.296)

0.2.4 · Build 296 的通用安装包面向 macOS 26.0 及以上系统，包含 Apple 芯片（arm64）和 Intel（x86_64）版本。安装包使用临时签名，未经 Apple 公证。

Barbarbar 的 macOS 客户端。音乐和天气在系统菜单栏用一组相邻的紧凑圆角胶囊。音乐显示小封面，右侧在播放时显示频谱，暂停时显示播放键。悬停时，胶囊下方的小卡显示曲目信息。天气显示彩色天气图标和温度。天气详情沿用原版彩色天气图标、局部柔光、逐时温度曲线和逐日温差条。天气与歌词浮窗采用 SwiftUI 的 Liquid Glass。原版图集和 Geist 从仓库内复用，中文默认跟随 macOS 系统字体。天气保留三列速览和完整预报，歌词页保留上下渐隐、封面柔光、底部频谱和播放进度。

设置侧栏的三个功能页分别为天气Bar、音乐Bar、歌词 Bar。逐字歌词匹配时会忽略明确的片尾制作署名与录音编码。网易云逐字时间轴不可用时，会尝试同一曲目的逐行歌词。

[查看 macOS 更新记录](CHANGELOG.md) · [Mac ↔ Windows / Antigravity 对接表](../../CROSS_PLATFORM_HANDOFF.md)

## 构建

使用带 macOS 27 SDK 的 Xcode 或 Command Line Tools。从仓库根目录运行：

```sh
bash work/LumiBarMac/build.sh
open work/LumiBarMac/build/Barbarbar.app
bash work/LumiBarMac/package.sh
```

检测到完整 Xcode 时用 Icon Composer 分层资源编译应用图标，金属插头与橙色底座使用透明 SVG，背景和外轮廓由系统生成。仅有 Command Line Tools 时使用同版浅色静态 ICNS。

默认按当前 Mac 的架构生成最低系统为 macOS 27.0 的应用，并沿用仓库中的应用图标和天气图集。也可以给构建、打包脚本传入输出目录，以便保留正在使用的版本。有本机签名配置时，构建复用登录钥匙串中的 LumiBar 专用证书。证书指纹保存在 `~/Library/Application Support/LumiBar/Signing/identity`，私钥由本机钥匙串管理。没有配置时，默认使用临时签名。可通过 `LUMIBAR_SIGN_IDENTITY` 明确指定签名身份。DMG 保存于 `work/LumiBarMac/build`，公开分发前需要 Developer ID 签名及 Apple 公证。

当前版本使用 `Barbarbar.app`。从 LumiBar 升级时退出旧版，保留可回退备份，避免在应用程序目录同时安装两个同标识的副本。部署请保留 `com.lumibar.macos` 和同一个签名证书。已有证书签名的安装版升级前，用 `codesign -d -r- <应用路径>` 对比候选包与安装版的指定要求。首次从临时签名迁移后，macOS 可能要求确认一次定位或钥匙串访问。隔离预览可用 `LUMIBAR_SIGN_IDENTITY=-` 构建，再为预览副本设置单独的应用标识。

系统播控使用 BSD-3-Clause 的 [media-control](https://github.com/ungive/media-control)。构建会把可用的媒体桥接一同打包。可以从 Homebrew 安装 `media-control`，或用 `LUMIBAR_MEDIA_CONTROL_ROOT` 指向含有 `bin`、`lib` 和 `Frameworks` 的安装目录。

### Universal 安装包

296 的[公开源码](https://github.com/mgqlfc/Barbarbar/commit/b6984f94a01867f7dcc467602fe2e0b9da230b41)和[预发布工作流](https://github.com/mgqlfc/Barbarbar/blob/bf9ebef9752baed9a0aad1085afb4a67f90b41d2/.github/workflows/macos-preview-296.yml)均已固定。[GitHub Actions](https://github.com/mgqlfc/Barbarbar/actions/runs/52755518086) 长时间排队后已取消。本次通用包由本机使用相同的公开源码构建，已从公开下载地址回下载并校验 SHA-256。主程序和媒体组件最低支持 macOS 26.0。构建通用版时先编译 media-control v0.7.6 的 arm64 和 x86_64 版本，再将安装目录设为 `LUMIBAR_MEDIA_CONTROL_ROOT`。仅含一种架构的媒体组件会被拒绝。请使用独立的输出目录。

```sh
LUMIBAR_UNIVERSAL=1 LUMIBAR_SIGN_IDENTITY=- bash work/LumiBarMac/build.sh "$PWD/build-universal"
LUMIBAR_UNIVERSAL=1 bash work/LumiBarMac/package.sh "$PWD/build-universal"
```

## 使用

- 「歌词 Bar → 颜色与光效」按浅色和深色分别保存。在「文字光效」旁选「收起配置 / 展开配置」分别调整炫光、色散和逐字轻抬。收起时用「显影」控制待唱字的清晰度，展开时用「朦胧」调整上下行的虚化，两者均可选高档、低档或关闭。可在设置里按 ⌘F 搜索旧名。桌面歌词显示模式在「显示与内容」中设置，尺寸和排版共用。
- 在「关于 → 权限管理」查看定位、系统音频、辅助功能和自动化。按 ⌘F 搜索「权限管理」也可以打开弹窗。播放时，系统音频区分等待音频、未检测到声音和已接收音频。
- 歌词 Bar 的收起和展开预览在空闲时显示同一段双语示例，开始播放后跟随真实曲目。展开歌词的频谱在暂停时自然回落到完全隐藏，继续播放后随音频升起。
- 音乐播放时，悬停后点击胶囊右侧的按钮可暂停。暂停后可直接点击同一位置恢复播放。移出音乐或天气胶囊会立即关闭各自的悬停小卡。音乐胶囊隐藏时，天气胶囊铺满并在右侧显示降水概率。点击天气胶囊打开详情，再点击收起。首次使用时搜索城市或点击定位图标。
- 天气优先使用原版的和风天气代理，失败时依次使用 Open-Meteo 和 MET Norway。定位按区县解析名称并继续用原坐标查询实况。预警取决于代理数据。
- 在带刘海的屏幕上，歌词 Bar 显示在摄像头下方。无刘海时，两行歌词贴顶居中，默认宽 196 pt、基础高度 48 pt。点击左上角的小箭头展开。点击壁纸显示桌面或点击浮窗之外时，详情收回为紧凑歌词。展开后可查看歌词与播放进度，播放器支持跳转时可直接拖动进度。任一胶囊的右键菜单可立即隐藏或显示歌词。在「歌词 Bar → 显示与内容 → 桌面歌词」或右键菜单中可选择在暂停或全屏时自动隐藏歌词。暂停隐藏在 5 秒后生效。
- 在「歌词 Bar → 尺寸与排版」选「无刘海」可调整两行歌词的下移距离。默认 12 pt，范围 0–22 pt。调到 0 pt 允许歌词与按钮重叠。普通刘海与胶囊刘海沿用独立保存的摄像头间距。
- 歌词 Bar 收起时，间奏倒计时的三点会在开唱时淡出，歌词随之平滑放大或移回中央。逐字高亮跟随播放进度。
- 在「歌词 Bar → 颜色与光效」的深色配置中，进入「文字明暗」开启「HDR 歌词高亮」后，收起和展开共用高亮 1.60、中亮 1.40、低亮 1.20 三档。默认中亮，关闭再开启会保留选择。深色模式下，收起时已点亮的歌名、正唱原词与间奏点共用亮度计算。实际效果受屏幕和系统可用的 HDR 范围限制。
- 歌词预览右侧的三个图标从左到右依次为无刘海、普通刘海和胶囊刘海。点最右侧箭头可开合展开预览。切换屏型或编辑配置时，桌面显示模式保持原样。天气和音乐胶囊旁的明暗按钮仅供预览。
- 在「天气Bar → 城市与定位」添加、排序和移除收藏城市。在「详情与单位」分别开关天气详情的实况、预警、预报及底部指标。风速可用 km/h、m/s 或按风速换算的蒲氏风级显示。
- 在「天气Bar → 胶囊外观」和「音乐Bar → 胶囊与频谱」分别控制两个胶囊的显示、流光和着色。天气页还可选择 Lite 模式，音乐页可设置实时频谱和频谱响应。两个胶囊都隐藏时，从「应用程序」再次打开 Barbarbar 可回到设置。
- 展开歌词后，悬停左上角的加减按钮可查看本曲时移。连续点按时，标签会随时移量一起更新。
- 自带媒体桥接的构建优先订阅 macOS 正在播放会话，按系统时间戳和播放速率更新歌词。网易云和向系统报告播放状态的其他播放器可直接连接。跳转取决于播放器对系统命令的支持。缺少桥接时可继续使用原有播放器接入方式。
- 同步歌词同时查询网易云、AMLL、酷狗、QQ 音乐、汽水音乐、Deezer、咪咕、LRCLIB、酷我和 Megalobiz。AMLL 可直接查询官方 TTML 词库，同时保留网易云 ID 索引作为补充。通过录音版本校验的候选按元数据、实际逐字时间轴和译文评分。可在「播放与歌词来源」查看本曲匹配并锁定候选，亦支持 UTF-8 LRC 导入和逐曲偏移。
- 需要频谱时，在设置启用「实时频谱」，并授权系统音频录制。频谱只分析选中播放器的音频，不保留录音。

## 界面改动记录

以下是 Mac 版在实机反馈后调整的细节，可供 Windows 同步界面时参考。

- **歌词详情与曲目信息**。歌词 Bar 高亮当前歌词，下一句淡化，换行时平滑移位。菜单栏的曲目信息卡内只显示封面、歌名、歌手和专辑。
- **歌词滚动条**。歌词区始终隐藏右侧滚动条，保留鼠标滚轮、触控板滚动和随播放进度同步滚动。连接鼠标、手动滚动和歌曲切换时都应保持右侧干净。
- **天气胶囊染色**。天气色铺满标准和 Lite 胶囊，叠加沿着胶囊缓慢流动的亮部。深色模式保留饱和度，浅色模式使用较柔和的染色。关闭动态光效或启用减弱动态效果时保留静态底色。
- **天气流光**。每团光晕绘制到完整的渐隐半径。晴夜和白天的流光在整个动画周期里都应平滑，经过绘制边界时不能出现直线色差。
- **天气浮窗外缘**。保留圆角玻璃和面板内的染色，移除天气详情和速览的额外外投影。用明暗分界明显的背景检查圆角外及窗口四边，确认桌面背景没有出现矩形半透明边。

## 视觉对照

预览使用 [Windows 还原包](../../outputs/Mac前端还原包/README.md) 的同一份样例与封面。每个窗口以逻辑尺寸绘制，浅色底板为 `#F3F5FA`，深色底板为 `#171922`。预览使用隔离的设置和样例播放数据。

打开菜单栏的交互样例：

```sh
open -n work/LumiBarMac/build/Barbarbar.app --args --preview --weather --lyrics
open -n work/LumiBarMac/build/Barbarbar.app --args --preview --weather-hover
```

逐窗对照时可指定 `weather`、`weather-hover`、`weather-capsule`、`weather-lite`、`weather-wide`、`weather-alerts`、`music` 或 `settings`。默认浅色，带 `--dark` 时显示深色。

```sh
open -n work/LumiBarMac/build/Barbarbar.app --args --reference-case music --dark
```
