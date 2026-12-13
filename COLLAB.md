# LumiBar Mac 与 Windows / Antigravity 接力

2026-12-05 · Windows 0.8 复测（对照 Mac 0.2.1 build 202）

后续跨端更新在 [Mac ↔ Windows / Antigravity 对接表](CROSS_PLATFORM_HANDOFF.md)登记和回填。

- **下一棒** · `W-20261205-13` Firefox 受控网页滑块接管通过。网易云与 Apple Music 实测页面仍待兼容复验；T-37 双屏不同缩放和系统高对比度留专项。L05、U04 暂缓，L07 当前硬件不适用。
- **Windows 当前构建** · 本机正式版 0.8.4.0，默认中文 OPPO Sans 4.0，包含降水摘要、刻度对齐及歌词管理搜索，见 `W-20261206-05`。公开下载为 [0.8.4 Windows 11 x64 预发布](https://github.com/mgqlfc/Barbarbar/releases/tag/v0.8.4-preview.1)。
- **双端对齐** · Windows 栏 58/65 完成、7 部分，加权 94%。Mac 当前公开 build 202，见 `M-20261205-05`。
- **专项实机** · Antigravity H11 的 SDK 联调见 `W-20261130-04`。多人共用同机验收时，外置任务栏接管、混合 DPI 多屏、真播放器切换和明确确认后写音量单独跑，当前内置使用环境保留。
- **Mac 源码** · 当前公开分支为 build 180。本机用于构建的质检提交为 `50f2c96`，验收记录为 `94dd64d`。[构建与逐提交索引](work/LumiBarMac/docs/Mac更新逐提交索引.md)包括 0.1.54 之后的本地历史细节。
- **外观核对** · [视觉参考](work/LumiBarMac/docs/visual/README.md)区分原生截图、样本和较早预览，现行细节见[行为基准](MACOS_BEHAVIOR.md)。
- **Antigravity 协作** · 气象数据中心采用 Antigravity 的正式布局，设置与歌词管理依其提案进行了原生预览复核。网页媒体识别的辅助功能权限、网页时钟和多窗口回归也经过接力。Windows 侧按自己的任务栏、系统媒体和前端协议复用这些行为。[气象模块 QA](outputs/qa/weather-observation-qa-2026-11-26.md) · [协作细节](work/LumiBarMac/docs/Windows同步说明.md#七antigravity-怎么接)
