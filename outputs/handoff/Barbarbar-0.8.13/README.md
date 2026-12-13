# Barbarbar · Mac 同步包

2026-12-13 · W-20261213-07 · 对应 Windows 0.8.13.0。请先同步品牌和关于页。桌宠还在讨论，见文末。

## 已定稿

- 应用显示名 **Barbarbar**。只大写开头的 B。保留 LumiBar 作为设置搜索别名与升级兼容名。
- 介绍只写 **Universal Serial Bars**，不补充解释。继续沿用原有作者、版本展示与仓库链接。
- 应用、启动器和关于页用歪头金属 USB。需要小型品牌入口时用橙黄色简脸，保留两只方眼和短嘴。保持音乐与天气胶囊原来的内容和位置，别额外占一格菜单栏。
- 「关于」页最底部单列 **独立声明**，默认展示，随宽度换行，可选中复制。在设置搜索栏输入 USB-IF、授权或赞助可直达。正文如下。

> Barbarbar（Universal Serial Bars）是一款独立的天气与音乐桌面组件，与 USB Implementers Forum（USB-IF）无任何关联、授权或赞助关系。

## 直接可取的资源

| 文件 | 用途 |
| --- | --- |
| [App.icns](App.icns) | macOS 图标候选文件，10 个 PNG 条目，原生最高 512×512，含 Retina 条目。已核对容器、帧尺寸和内容，待 Mac 实机确认。 |
| [App.png](App.png) | 512×512 透明底，应用与关于页，和 Windows 正式版 PNG 一致。 |
| [Tray.png](Tray.png) | 512×512 透明底，适合小图标。彩色图像保留原色，不设成单色 template。 |
| [App.ico](App.ico) · [Tray.ico](Tray.ico) | Windows 正式版原始图标，各 17 档。 |
| [Sizes.png](Sizes.png) | 两种底色下的原生尺寸对照。每组上排是应用，下排是托盘。 |
| [About.png](About.png) | Windows 最小窗口实测。Mac 用原生排版，保留标题、正文和位置。 |
| [SHA256SUMS.txt](SHA256SUMS.txt) | 在本目录执行 `shasum -a 256 -c SHA256SUMS.txt` 校验。 |

![浅色与深色对照](Sizes.png)

## Mac 接入和核验

1. 公开分支的 `work/LumiBarMac/build.sh` 目前从 `Resources/LumiBar.icns` 复制图标。先在构建副本试用 App.icns，保留资源文件名，用 `iconutil -c iconset App.icns` 验证可读。Finder、Dock、关于页、菜单栏分别查清晰度和边缘。若系统二次套底造成白边，回到透明 PNG 检查。图标源只有 512 像素，无原生 1024 稿。
2. 统一窗口、设置、关于、退出项和对外展示名。保留现有 bundle ID、签名、钥匙串、偏好与缓存目录、IPC 和仓库路径。确认旧版原位升级沿用权限和个人设置。不要直接改 Windows、Mac 运行标识。
3. 检查浅色、深色、最窄宽度、来源与字体展开、搜索跳转。Windows 已跑后台 868 项、隔离设置两轮各 78 项。Mac 端安装与运行待验证，回填 W-20261213-07。

## 仅讨论

[Pet Bar 设计提案](Pet-Bar-proposal.md) 记录 Dodo 和 **Barbar-A** 的设想。Barbar-A 是角色名，Barbarbar 是应用名。暂未接入桌宠，角色动画素材另做，当前两个图标只作造型参考。
