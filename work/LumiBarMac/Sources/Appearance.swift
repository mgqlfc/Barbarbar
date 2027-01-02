import SwiftUI

extension Color {
    static func rgb(_ value: UInt32, saturation: Double = 1) -> Color {
        let red = Double((value >> 16) & 255) / 255
        let green = Double((value >> 8) & 255) / 255
        let blue = Double(value & 255) / 255
        guard saturation != 1 else { return Color(red: red, green: green, blue: blue) }
        let gray = red * 0.2126 + green * 0.7152 + blue * 0.0722
        return Color(red: gray + (red - gray) * saturation,
                     green: gray + (green - gray) * saturation,
                     blue: gray + (blue - gray) * saturation)
    }
}

@MainActor
@Observable
final class AppearanceModel {
    private let defaults: UserDefaults
    var onThemeChange: (() -> Void)?
    var onEntryChange: (() -> Void)?
    var westernFont: String {
        didSet { defaults.set(westernFont, forKey: "appearance.westernFont"); onEntryChange?() }
    }
    var chineseFont: String {
        didSet { defaults.set(chineseFont, forKey: "appearance.chineseFont"); onEntryChange?() }
    }
    var lyricsSize: Double {
        didSet { defaults.set(lyricsSize, forKey: "appearance.lyricsSize") }
    }
    var theme: String {
        didSet {
            defaults.set(theme, forKey: "appearance.theme")
            onThemeChange?()
        }
    }
    var glassDensity: Double {
        didSet { defaults.set(glassDensity, forKey: "appearance.glassDensity") }
    }
    var animation: Bool {
        didSet { defaults.set(animation, forKey: "appearance.animation"); onEntryChange?() }
    }
    var windowAppearance: NSAppearance? {
        switch theme {
        case "Dark": NSAppearance(named: .darkAqua)
        case "Light": NSAppearance(named: .aqua)
        default: nil
        }
    }

    init(defaults: UserDefaults) {
        self.defaults = defaults
        westernFont = defaults.string(forKey: "appearance.westernFont") ?? ""
        chineseFont = defaults.string(forKey: "appearance.chineseFont") ?? ""
        let size = defaults.object(forKey: "appearance.lyricsSize") as? Double ?? 22
        lyricsSize = size.isFinite ? min(36, max(18, size)) : 22
        theme = defaults.string(forKey: "appearance.theme") ?? "System"
        let density = defaults.object(forKey: "appearance.glassDensity") as? Double ?? 0.50
        glassDensity = density.isFinite ? min(0.95, max(0.35, density)) : 0.50
        animation = defaults.object(forKey: "appearance.animation") as? Bool ?? true

    }

    func tint(_ scheme: ColorScheme) -> Color {
        let density = min(0.95, max(0.35, glassDensity))
        if scheme == .dark {
            return Color.rgb(0x141927).opacity(0.40 + (density - 0.35) * 0.62)
        }
        return Color.white.opacity(0.34 + (density - 0.35) * 0.37)
    }

    func styledText(_ value: String, size: CGFloat, weight: Font.Weight = .regular) -> Text {
        Text(styledTextContent(value, size: size, weight: weight))
    }

    func styledTextContent(_ value: String, size: CGFloat, weight: Font.Weight = .regular) -> AttributedString {
        let pieces = Self.scriptRuns(value)
        var content = AttributedString()
        for (part, chinese) in pieces {
            var run = AttributedString(part)
            if let family = fontFamily(forChinese: chinese) {
                run.font = .custom(family, size: size).weight(weight)
            } else {
                run.font = .system(size: size, weight: weight)
            }
            content += run
        }
        return content
    }

    func textWidth(_ value: String, size: CGFloat, weight: Font.Weight = .regular) -> CGFloat {
        let (systemWeight, familyWeight): (NSFont.Weight, Int) = switch weight {
        case .medium: (.medium, 6)
        case .semibold: (.semibold, 8)
        default: (.regular, 5)
        }
        let fallback = NSFont.systemFont(ofSize: size, weight: systemWeight)
        return Self.scriptRuns(value).reduce(0) { total, run in
            let font = fontFamily(forChinese: run.1).flatMap {
                NSFontManager.shared.font(withFamily: $0, traits: [], weight: familyWeight, size: size)
            } ?? fallback
            return total + (run.0 as NSString).size(withAttributes: [.font: font]).width
        }
    }

    func fontFamily(forChinese chinese: Bool) -> String? {
        if chinese { return chineseFont.isEmpty ? nil : chineseFont }
        return westernFont.isEmpty ? "Geist" : westernFont
    }

    nonisolated static func scriptRuns(_ value: String) -> [(String, Bool)] {
        var result: [(String, Bool)] = []
        for character in value {
            let han = character.unicodeScalars.contains { scalar in
                (0x2E80...0x9FFF).contains(scalar.value) || (0xF900...0xFAFF).contains(scalar.value)
                    || (0x20000...0x323AF).contains(scalar.value)
            }
            if let last = result.indices.last, result[last].1 == han {
                result[last].0.append(character)
            } else {
                result.append((String(character), han))
            }
        }
        return result
    }
}

private extension AlbumLighting.Surface {
    var label: String {
        switch self {
        case .capsule: "音乐胶囊"
        case .lyrics: "歌词"
        }
    }

    func anchor(_ key: String) -> String {
        self == .capsule ? "music." + key : "lyrics." + key
    }
}

struct SettingsView: View {
    private enum Page: CaseIterable {
        case general, weather, music, lyrics, about

        var title: String {
            switch self {
            case .general: "界面外观"
            case .weather: "天气Bar"
            case .music: "音乐Bar"
            case .lyrics: NotchLyricsOptions.displayName
            case .about: "关于"
            }
        }

        var searchAliases: String {
            switch self {
            case .weather: "天气与气象"
            case .music: "音乐与播放"
            case .lyrics: "歌词Bar Lumi 歌词 Lumi歌词 卡拉OKBar 卡拉OK 卡拉 OK K歌"
            case .general, .about: ""
            }
        }

        var symbol: String {
            switch self {
            case .general: "gearshape"
            case .weather: "cloud.sun"
            case .music: "music.note"
            case .lyrics: "captions.bubble"
            case .about: "info.circle"
            }
        }

        var shortcut: Character {
            switch self {
            case .general: "1"
            case .weather: "2"
            case .music: "3"
            case .lyrics: "4"
            case .about: "5"
            }
        }
    }

    private enum WeatherPage: String, CaseIterable {
        case capsule = "胶囊外观"
        case details = "详情与单位"
        case cities = "城市与定位"
        case data = "数据来源"
    }

    private enum MusicPage: String, CaseIterable {
        case capsule = "胶囊与频谱"
        case playback = "连接与校准"
        case sources = "歌词来源"
    }

    private enum LyricsPage: String, CaseIterable {
        case display = "显示与内容"
        case layout = "尺寸与排版"
        case style = "颜色与光效"
    }

    private enum Destination: Hashable {
        case general, weather(WeatherPage), music(MusicPage), lyrics(LyricsPage), about

        var page: Page {
            switch self {
            case .general: .general
            case .weather: .weather
            case .music: .music
            case .lyrics: .lyrics
            case .about: .about
            }
        }
    }

    @Bindable var appearance: AppearanceModel
    @Bindable var weather: WeatherModel
    @Bindable var music: MusicModel
    var parentWindow: () -> NSWindow? = { nil }
    var openLyricLibrary: () -> Void = {}
    @ViewState private var expandedPreview = ExpandedLyricsPreview()
    @ViewState private var page: Page = .general
    @ViewState private var weatherSubpage: WeatherPage = .capsule
    @ViewState private var musicSubpage: MusicPage = .capsule
    @ViewState private var lyricsSubpage: LyricsPage = .display
    @ViewState private var editExpanded = false
    @ViewState private var addingFavoriteCity = false
    @ViewState private var proxyDraft = ""
    @ViewState private var proxyEnabledDraft = true
    @ViewState private var proxyDraftLoaded = false
    @ViewState private var previewMeter = MusicView.EntryMeter()
    @ViewState private var weatherPreviewMode: WeatherPreviewMode = .current
    @ViewState private var capsulePreviewScheme: ColorScheme?
    @ViewState private var settingsQuery = ""
    @ViewState private var selectedSearchResult = 0
    @ViewState private var searchBlurRequest = 0
    @ViewState private var scrollRequest: ScrollRequest?
    @ViewState private var highlightedSetting: String?
    @ViewState private var showsPermissions = false
    @ViewState private var webControlAccess = AppleMusicWebPlayback.canReadWebControls
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.appearsActive) private var appearsActive
    @Environment(\.displayScale) private var displayScale

    private enum WeatherPreviewMode: String, CaseIterable {
        case current = "当前"
        case standard = "标准"
        case lite = "Lite"
    }

    private struct ScrollRequest: Equatable {
        static let sectionAnchors: Set<String> = [
            "weather.units", "weather.cities", "weather.detail", "music.connection", "music.sources", "about.brand", "about.info", "about.links", "about.disclaimer"
        ]

        let setting: String
        let id = UUID()

        var target: String {
            switch setting {
            case "weather.temperature", "weather.windUnit": "weather.units"
            case "lyrics.compactProfile", "lyrics.expandedProfile": "lyrics.effectScope"
            default: setting
            }
        }
    }

    nonisolated static let windowSize = CGSize(width: 820, height: 650)
    private static let sidebarWidth: CGFloat = 196
    private static let sidebarTopInset: CGFloat = 10
    private static let searchFieldHeight: CGFloat = 27
    private static let lyricStageHeight: CGFloat = 90

    var body: some View {
        HStack(spacing: 0) {
            sidebar
            VStack(spacing: 0) {
                if page != .about {
                    previewStage
                    Divider().opacity(0.65)
                }
                if page == .lyrics || page == .weather || page == .music {
                    settingsTabs
                        .controlSize(.small)
                        .frame(maxWidth: 640, alignment: .leading)
                        .padding(.horizontal, 26).padding(.top, 10)
                        .frame(maxWidth: .infinity)
                }
                ScrollViewReader { reader in
                    ScrollView {
                        content
                            .frame(maxWidth: 640, alignment: .leading)
                            .padding(.horizontal, 26)
                            .padding(.top, page == .about ? 10 : 18)
                            .padding(.bottom, page == .about ? 10 : 21)
                            .frame(maxWidth: .infinity)
                            .nativeOverlayScrollIndicator()
                    }
                    .scrollBounceBehavior(.basedOnSize)
                    .modifier(SettingsFormTopFade())
                    .id(destination)
                    .task(id: scrollRequest) {
                        guard let request = scrollRequest else { return }
                        await Task.yield()
                        guard !Task.isCancelled, scrollRequest == request else { return }
                        withAnimation(reduceMotion ? nil : .easeOut(duration: 0.22)) {
                            reader.scrollTo(request.target, anchor: ScrollRequest.sectionAnchors.contains(request.target) ? .top : .center)
                        }
                        highlightedSetting = request.setting
                        do { try await Task.sleep(for: .seconds(1.5)) } catch { return }
                        withAnimation(reduceMotion ? nil : .easeOut(duration: 0.16)) { highlightedSetting = nil }
                    }
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didChangeScreenParametersNotification)) { _ in
            expandedPreview.display.actual = LyricScreenLayout.current
        }
        .onReceive(NSApp.publisher(for: \.effectiveAppearance, options: [.initial, .new])) {
            expandedPreview.display.systemDark = $0.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua
        }
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.willCloseNotification)) { note in
            guard let parent = parentWindow(), note.object as? NSWindow === parent else { return }
            expandedPreview.close()
            expandedPreview.display.editingMode = nil
            capsulePreviewScheme = nil
        }
        .onChange(of: colorScheme) { capsulePreviewScheme = nil }
        .onDisappear { expandedPreview.close() }
        .sheet(isPresented: $showsPermissions) {
            PermissionSettings(music: music)
        }
        .onChange(of: appearsActive, initial: true) { _, active in
            guard active else { return }
            let previouslyGranted = webControlAccess
            webControlAccess = AppleMusicWebPlayback.canReadWebControls
            if webControlAccess, !previouslyGranted { music.checkAppleMusicWebPlayback(force: true) }
        }
    }

    private func openWebControlAccess() {
        webControlAccess = AppleMusicWebPlayback.requestWebControlAccess()
        if webControlAccess {
            music.checkAppleMusicWebPlayback(force: true)
        } else if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
            NSWorkspace.shared.open(url)
        }
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 5) {
            settingsSearch
                .padding(.bottom, 6)
            ForEach(Page.allCases, id: \.self) { option in
                let selected = page == option
                Button { selectPage(option) } label: {
                    HStack(spacing: 10) {
                        Image(systemName: option.symbol)
                            .font(.system(size: 15, weight: .medium))
                            .foregroundStyle(selected ? (colorScheme == .dark ? Color.primary : .accentColor) : .secondary)
                            .frame(width: 19)
                            .accessibilityHidden(true)
                        Text(option.title)
                            .font(.system(size: 13, weight: selected ? .semibold : .medium))
                            .lineLimit(1)
                        Spacer(minLength: 4)
                        Text(verbatim: "⌘\(option.shortcut)")
                            .font(.system(size: 10).monospacedDigit())
                            .foregroundStyle(SettingsFormInk.note)
                            .accessibilityHidden(true)
                    }
                    .padding(.horizontal, 10)
                    .frame(maxWidth: .infinity, minHeight: 36, alignment: .leading)
                    .contentShape(RoundedRectangle(cornerRadius: 10))
                    .glassEffect(selected ? .regular.tint(Color.accentColor.opacity(0.34)).interactive() : .identity,
                                 in: RoundedRectangle(cornerRadius: 10))
                }
                .buttonStyle(SidebarItemButtonStyle(selected: selected))
                .keyboardShortcut(KeyEquivalent(option.shortcut), modifiers: .command)
                .accessibilityIdentifier("LumiBar.settings.page.\(option.shortcut)")
                .accessibilityAddTraits(selected ? .isSelected : [])
            }
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 13).padding(.top, Self.sidebarTopInset)
        .frame(width: Self.sidebarWidth)
        .background {
            (colorScheme == .light ? Color.rgb(0xECEEF4).opacity(0.55) : .black.opacity(0.13))
                .overlay(alignment: .trailing) {
                    Rectangle()
                        .fill(colorScheme == .dark ? .white.opacity(0.10) : .black.opacity(0.09))
                        .frame(width: 1 / max(1, displayScale))
                }
                .ignoresSafeArea(edges: .vertical)
        }
        .accessibilityElement(children: .contain).accessibilityLabel("设置分类")
    }

    private struct SearchResult: Identifiable {
        let id: String
        let title: String
        let aliases: String
        let destination: Destination
        var fallback: String? = nil
    }

    private var settingsSearch: some View {
        let results = settingsSearchResults
        return VStack(alignment: .leading, spacing: 5) {
            SettingsSearchField(query: $settingsQuery, blurRequest: searchBlurRequest, move: { direction in
                guard !results.isEmpty else { return false }
                selectedSearchResult = (selectedSearchResult + direction + results.count) % results.count
                return true
            }, submit: {
                guard results.indices.contains(selectedSearchResult) else { return false }
                reveal(results[selectedSearchResult])
                return true
            }, cancel: {
                guard !settingsQuery.isEmpty else { return false }
                settingsQuery = ""
                return true
            })
            .frame(height: Self.searchFieldHeight)
            .onChange(of: settingsQuery) { selectedSearchResult = 0 }

            if !settingsQuery.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                if results.isEmpty {
                    Text("找不到相关设置")
                        .font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
                        .padding(8).frame(maxWidth: .infinity, alignment: .leading)
                } else {
                    ScrollViewReader { reader in
                        ScrollView {
                            VStack(spacing: 2) {
                                ForEach(Array(results.enumerated()), id: \.element.id) { index, result in
                                    Button { reveal(result) } label: {
                                        VStack(alignment: .leading, spacing: 2) {
                                            Text(result.title).font(.system(size: 12, weight: .medium))
                                                .lineLimit(2)
                                            Text(result.destination.page.title).font(.system(size: 10))
                                                .foregroundStyle(SettingsFormInk.note)
                                        }
                                        .padding(.horizontal, 8).padding(.vertical, 5)
                                        .frame(maxWidth: .infinity, alignment: .leading)
                                        .background(Color.accentColor.opacity(index == selectedSearchResult ? 0.16 : 0),
                                                    in: .rect(cornerRadius: 7))
                                        .contentShape(Rectangle())
                                    }
                                    .buttonStyle(.plain)
                                    .id(index)
                                    .accessibilityIdentifier("LumiBar.settings.result." + result.id)
                                    .accessibilityAddTraits(index == selectedSearchResult ? .isSelected : [])
                                }
                            }
                            .padding(4)
                        }
                        .frame(maxHeight: 170)
                        .fixedSize(horizontal: false, vertical: results.count < 4)
                        .onChange(of: selectedSearchResult) { _, index in reader.scrollTo(index) }
                    }
                    .background(.primary.opacity(0.055), in: .rect(cornerRadius: 8))
                }
            }
        }
    }

    private var notchless: Bool { expandedPreview.display.actual?.notchless == true }
    private var previewIsNotchless: Bool { expandedPreview.display.style == .none }
    private var lyricDistanceTitle: String {
        previewIsNotchless ? "按钮与歌词区域的距离" : "摄像头与歌词区域的距离"
    }

    private var lyricVisibilityTitle: String {
        notchless ? "在屏幕顶部显示 \(NotchLyricsOptions.displayName)" : "在摄像头下显示 \(NotchLyricsOptions.displayName)"
    }

    private var settingsSearchResults: [SearchResult] {
        let words = settingsQuery.split(whereSeparator: \.isWhitespace).map(String.init)
        guard !words.isEmpty else { return [] }

        func entries(_ destination: Destination, _ options: [(String, String, String)]) -> [SearchResult] {
            options.map { SearchResult(id: $0.0, title: $0.1, aliases: $0.2, destination: destination) }
        }

        var index = entries(.general, [
            ("theme", "界面主题", "浅色模式 深色模式 跟随系统 外观 theme"),
            ("density", "玻璃密度", "透明度 磨砂 glass"),
            ("animation", "动态光效", "动画 流光 动态效果"),
            ("font.cn", "界面中文字体", "中文 苹方 font"),
            ("font.en", "界面西文字体", "西文 英文 Geist font")
        ])
        index += entries(.weather(.capsule), [
            ("weather.visible", "显示天气胶囊", "菜单栏 隐藏"),
            ("weather.lite", "始终使用 Lite 天气胶囊", "小胶囊 紧凑"),
            ("weather.glow", "天气胶囊流光", "动画 动态光效"),
            ("weather.tint", "天气着色", "配色 染色 颜色"),
            ("weather.strength", "天气着色强度", "染色 浓度"),
            ("weather.saturation", "天气着色饱和度", "染色 饱和度")
        ])
        index += entries(.weather(.cities), [
            ("weather.cities", "收藏城市", "管理收藏 添加城市 收藏"),
            ("weather.location", "定位当前区县", "定位 当前位置 GPS")
        ])
        index += entries(.weather(.details), [
            ("weather.temperature", "华氏温度", "单位 摄氏 华氏 °F °C"),
            ("weather.windUnit", "风速显示", "单位 风力 风级 蒲氏 蒲福 beaufort km/h m/s"),
            ("weather.detail", "天气详情显示", "开关 主天气详情")
        ])
        index += entries(.weather(.data), [
            ("weather.proxyEnabled", "优先使用 Barbarbar 天气代理", "接口 和风 备用天气源 数据来源 open-meteo"),
            ("weather.proxyAddress", "天气代理地址", "HTTPS URL 代理 proxy 恢复默认"),
            ("weather.applyProxy", "应用并刷新天气", "保存代理 更新天气")
        ])
        index += WeatherDetailItem.allCases.map {
            SearchResult(id: "weather.detail." + $0.rawValue, title: $0.title, aliases: "天气详情", destination: .weather(.details))
        }
        index += entries(.music(.capsule), [
            ("music.visible", "显示音乐胶囊", "菜单栏 隐藏"),
            ("music.spectrum", "实时频谱", "频谱 音频权限"),
            ("music.response", "胶囊频谱响应", "灵敏度 柱条 菜单栏"),
            ("music.expandedResponse", "展开频谱响应", "灵敏度 柱条 \(NotchLyricsOptions.displayName) Lumi 歌词 Lumi歌词")
        ])
        for surface in AlbumLighting.Surface.allCases {
            let target: Destination = surface == .capsule ? .music(.capsule) : .lyrics(.style)
            func setting(_ key: String, _ title: String, _ aliases: String) -> (String, String, String) {
                let legacy = surface == .lyrics ? " 收起" + title + " 展开" + title : ""
                return (surface.anchor(key), surface.label + title, aliases + legacy)
            }
            let aliases = surface == .lyrics ? " 歌词Bar流光 Lumi歌词流光 卡拉OKBar流光" : ""
            index += entries(target, [
                setting("palette", "封面取色", "拾光 原彩 和声 专辑 配色"),
                setting("tint", "封面着色", "背景 染色"),
                setting("strength", "着色强度", "封面着色强度 浓度"),
                setting("saturation", "着色饱和度", "封面着色饱和度"),
                setting("glow", "流光", "流光与着色 光晕 动画 动态光效" + aliases),
                setting("speed", "流光速度", "光效 快慢")
            ])
        }
        index += entries(.music(.playback), [
            ("music.connection", "播放器连接", "网易云 检查系统播放 自动化 权限"),
            ("music.calibration", "播放时间校准", "进度 延迟 音画同步 播放偏差")
        ])
        index += entries(.music(.sources), [
            ("music.sources", "歌词来源", "歌词源 排序 优先级 恢复默认顺序"),
            ("music.online", "在线查找同步歌词", "联网 搜词 自动查找")
        ])
        index += music.lyricSourceOrder.map {
            SearchResult(id: "music.source." + $0.rawValue, title: $0.title, aliases: "歌词来源", destination: .music(.sources))
        }
        index += entries(.lyrics(.display), [
            ("lyrics.theme", "桌面显示模式", "歌词主题 跟随系统 固定 始终日间 始终夜间 深色模式 浅色模式"),
            ("lyrics.library", "歌词管理", "歌词库 管理窗口"),
            ("lyrics.visible", lyricVisibilityTitle, "显示 隐藏 刘海"),
            ("lyrics.pause", NotchLyricsOptions.hideWhenPausedLabel, "暂停 播放停止 5秒"),
            ("lyrics.fullScreen", NotchLyricsOptions.hideInFullScreenLabel, "全屏"),
            ("lyrics.webMusic", NotchLyricsOptions.webMusicOnlyLabel, "浏览器 网页视频 网站 哔哩哔哩 B站 YouTube Apple Music 播放来源"),
            ("lyrics.hover", "鼠标指向时渐淡", "悬停 透明"),
            ("lyrics.translation", "显示译文", "翻译 双语"),
            ("lyrics.split", "长歌词自动分段", "分句 换行 断句"),
            ("lyrics.karaoke", NotchLyricsOptions.karaokeLabel, "卡拉OK 逐字 karaoke"),
            ("lyrics.intro", "收起时在前奏显示歌名和歌手", "开场 歌名 片头"),
            ("lyrics.countdown", "前奏与间奏倒计时", "三点 倒数")
        ])
        index += entries(.lyrics(.layout), [
            ("lyrics.compactWidth", "收起宽度", "紧凑 宽 尺寸"),
            ("lyrics.compactHeight", "收起基础高度", "紧凑 高 尺寸"),
            ("lyrics.expandedWidth", "展开宽度", "浮窗 宽 尺寸"),
            ("lyrics.expandedHeight", "展开高度", "浮窗 高 尺寸"),
            ("lyrics.rounds", "顶部圆角（收起与展开）", "边角 弧度"),
            ("lyrics.fontCN", "歌词中文字体", "中文 苹方 font"),
            ("lyrics.fontEN", "歌词西文字体", "西文 英文 Geist font"),
            ("lyrics.fontWeight", "歌词与译文字重", "粗细 粗体 半粗"),
            ("lyrics.fontSize", "收起字号", "字体大小 紧凑"),
            ("lyrics.expandedFontSize", "展开字号", "字体大小 浮窗"),
            ("lyrics.firstLine", "收起首行放大", "第一行 字号"),
            ("lyrics.camera", lyricDistanceTitle, previewIsNotchless ? "无刘海 开合按钮 下移 偏移 间距" : "刘海 偏移 间距"),
            ("lyrics.padding", "收起上下留白", "间距 内边距"),
            ("lyrics.lineSpacing", "收起行间距", "两行 间距")
        ])
        index += entries(.lyrics(.style), [
            ("lyrics.lightProfile", LyricEditingMode.day.rawValue, "日间配置"),
            ("lyrics.darkProfile", LyricEditingMode.night.rawValue, "夜间配置"),
            ("lyrics.compactProfile", "收起配置", "收起歌词 文字光效"),
            ("lyrics.expandedProfile", "展开配置", "展开歌词 文字光效"),
            ("lyrics.wordGlow", "光学炫光", "发光 高亮 " + LyricInkNames.glow.aliases),
            ("lyrics.dispersion", "边缘色散", "彩虹 逐字 逐行 " + LyricInkNames.dispersion.aliases),
            ("lyrics.focusPull", "待唱柔化", LyricInkNames.blurAliases(LyricInkNames.focusPull) + " 镜头拉焦 收起歌词 柔焦 磨砂显影 跟焦 景深 清晰度"),
            ("lyrics.distanceBlur", "行间虚化", LyricInkNames.blurAliases(LyricInkNames.distanceBlur) + " 歌词虚化 距离虚化 展开歌词 上下文 模糊"),
            ("lyrics.wordLift", "逐字轻抬", "逐字联动轻抬 相邻字衔接 上浮 放大 弹性 " + LyricInkNames.lift.aliases),
            ("lyrics.shadow", "文字柔影", "阴影"),
            ("lyrics.lightShadow", "浅色模式减弱文字阴影", "阴影 柔影"),
            ("lyrics.coverColor", "歌词颜色跟随封面", "封面 取色 染色"),
            ("lyrics.color", "歌词颜色", "自定义颜色 配色"),
            ("lyrics.translationColor", "收起译文颜色", "翻译 配色 歌手名"),
            ("lyrics.translationOpacity", "译文不透明度", "翻译 透明度"),
            ("lyrics.glass", "系统液态玻璃", "边框 Liquid Glass"),
            ("lyrics.borderTint", "面板描边跟随封面取色", "描边 边框"),
            ("lyrics.borderIntensity", "面板描边强度", "描边 边框 浓度"),
            ("lyrics.hdr", "HDR 歌词高亮", "深色模式 夜间模式 高动态范围 HDR 亮度 高亮 中亮 低亮")
        ])
        index += entries(.about, [
            ("about.brand", "Barbarbar", "LumiBar Universal Serial Bars"),
            ("about.permissions", "权限管理", "重新获取权限 授权 录屏 录音 系统音频 频谱权限 辅助功能 自动化 定位服务 隐私"),
            ("about.repository", "Barbarbar GitHub", "公开仓库 项目源码"),
            ("about.info", "应用信息", "版本 制作人 关于"),
            ("about.links", "特别鸣谢", "LyriMuse"),
            ("about.disclaimer", "独立声明", "USB-IF USB IF USB Implementers Forum 关联 授权 赞助")
        ])

        let query = words.joined(separator: " ")
        let ranked: [(SearchResult, Int)] = index.compactMap { entry in
            let page = entry.destination.page
            let text = "\(entry.title) \(entry.aliases) \(page.title) \(page.searchAliases)"
            guard words.allSatisfy({ text.localizedStandardContains($0) }) else { return nil }
            var result = entry
            switch entry.id {
            case "weather.proxyAddress" where !(proxyDraftLoaded ? proxyEnabledDraft : weather.proxyEnabled):
                result.fallback = "weather.proxyEnabled"
            case "lyrics.color" where editingOptions.wrappedValue.useCoverColors:
                result.fallback = "lyrics.coverColor"
            case "lyrics.borderTint", "lyrics.borderIntensity":
                if editingOptions.wrappedValue.usesSystemGlassBorder { result.fallback = "lyrics.glass" }
            default:
                break
            }
            let score = entry.title.localizedCaseInsensitiveCompare(query) == .orderedSame ? 2
                : entry.title.localizedStandardContains(query) ? 1 : 0
            return (result, score)
        }
        return ranked.sorted { $0.1 > $1.1 }.map(\.0)
    }

    private func selectPage(_ option: Page) {
        if option != .lyrics { expandedPreview.close() }
        page = option
        settingsQuery = ""
        scrollRequest = nil
        highlightedSetting = nil
    }

    private func reveal(_ result: SearchResult) {
        let query = settingsQuery
        selectPage(result.destination.page)
        switch result.id {
        case "lyrics.lightProfile", "lyrics.lightShadow": expandedPreview.display.editingMode = .day
        case "lyrics.darkProfile", "lyrics.hdr": expandedPreview.display.editingMode = .night
        case "lyrics.compactProfile", "lyrics.focusPull": editExpanded = false
        case "lyrics.expandedProfile", "lyrics.distanceBlur": editExpanded = true
        default: break
        }
        let ink: LyricInkNames? = switch result.id {
        case "lyrics.dispersion": .dispersion
        case "lyrics.wordGlow": .glow
        default: nil
        }
        if let mode = ink?.mode(matching: query) { expandedPreview.display.editingMode = mode }
        switch result.destination {
        case .weather(let tab): weatherSubpage = tab
        case .music(let tab): musicSubpage = tab
        case .lyrics(let tab): lyricsSubpage = tab
        case .general, .about: break
        }
        searchBlurRequest += 1
        // Both profile buttons live in the fixed tab bar outside the scroll view.
        if result.id == "lyrics.lightProfile" || result.id == "lyrics.darkProfile" { return }
        if result.id == "about.permissions" {
            showsPermissions = true
            return
        }
        scrollRequest = ScrollRequest(setting: result.fallback ?? result.id)
    }

    private func settingAnchor(_ id: String) -> SettingsAnchor {
        SettingsAnchor(id: id, highlighted: highlightedSetting == id, isSection: ScrollRequest.sectionAnchors.contains(id))
    }

    private var destination: Destination {
        switch page {
        case .general: .general
        case .weather: .weather(weatherSubpage)
        case .music: .music(musicSubpage)
        case .lyrics: .lyrics(lyricsSubpage)
        case .about: .about
        }
    }

    @ViewBuilder private var content: some View {
        switch destination {
        case .general: generalPage
        case .weather(.capsule): weatherCapsulePage
        case .weather(.details): weatherDetailsPage
        case .weather(.cities): favoriteCities
        case .weather(.data): weatherDataPage
        case .music(.capsule): musicCapsulePage
        case .music(.playback): playbackPage
        case .music(.sources): lyricSources
        case .lyrics: lyricsPage
        case .about: aboutPage
        }
    }

    private func themeSegments(_ title: String, selection: Binding<String>) -> some View {
        settingsSegments(title, selection: selection, choices: ["System", "Light", "Dark"]) {
            switch $0 {
            case "Light": "浅色"
            case "Dark": "深色"
            default: "跟随系统"
            }
        }
    }

    private var generalPage: some View {
        VStack(alignment: .leading, spacing: 20) {
            settingsSection("外观") {
                themeSegments("主题", selection: $appearance.theme)
                    .modifier(settingAnchor("theme"))
                percentControl("玻璃密度", value: $appearance.glassDensity, range: 0.35...0.95)
                    .modifier(settingAnchor("density"))
                toggleRow("动态光效", "让胶囊和面板的光效流动", binding: $appearance.animation)
                    .modifier(settingAnchor("animation"))
            }
            settingsSection("界面字体") {
                HStack(alignment: .top, spacing: 21) {
                    FontChoice(title: "中文字体", defaultName: "系统字体", family: $appearance.chineseFont)
                        .modifier(settingAnchor("font.cn"))
                        .frame(maxWidth: .infinity, alignment: .leading)
                    FontChoice(title: "西文字体", defaultName: "Geist", family: $appearance.westernFont)
                        .modifier(settingAnchor("font.en"))
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
            }
        }
    }

    private var previewStage: some View {
        // Keep the ordinary capsules level with Search, independent of the trailing controls.
        let height = page == .lyrics ? Self.lyricStageHeight
            : Self.searchFieldHeight + 2 * Self.sidebarTopInset
        // The title and traffic lights live over the sidebar. Reuse the empty strip on the right.
        let titleInset: CGFloat = if page == .lyrics, let window = parentWindow() {
            max(0, window.frame.height - window.contentLayoutRect.height)
        } else { 0 }
        return previewContent
            .frame(maxWidth: .infinity, alignment: page == .lyrics ? .center : .leading)
            .frame(maxWidth: 640)
            .frame(height: height + titleInset)
            .overlay(alignment: .trailing) {
                if page == .weather {
                    LibraryGlassSegments(selection: $weatherPreviewMode, choices: WeatherPreviewMode.allCases,
                                         segmentHeight: 20) { $0.rawValue }
                        .accessibilityElement(children: .contain).accessibilityLabel("天气胶囊预览模式")
                }
            }
            .controlSize(.small)
            .padding(.horizontal, 26)
            .padding(.top, -titleInset)
            .frame(maxWidth: .infinity)
    }

    private var profileSeparator: some View {
        Image(systemName: "chevron.right")
            .font(.system(size: 9, weight: .semibold))
            .foregroundStyle(.secondary)
            .accessibilityHidden(true)
    }

    @ViewBuilder private var settingsTabs: some View {
        switch page {
        case .weather: tabPicker("天气设置分类", $weatherSubpage)
        case .music: tabPicker("音乐设置分类", $musicSubpage)
        case .lyrics:
            HStack(spacing: 10) {
                tabPicker("歌词设置分类", $lyricsSubpage)
                if lyricsSubpage == .style {
                    profileSeparator
                    lyricProfilePicker
                }
            }
        case .general, .about: EmptyView()
        }
    }

    private func tabPicker<T: CaseIterable & Hashable & RawRepresentable>(_ label: String, _ tab: Binding<T>) -> some View
        where T.RawValue == String {
        LibraryGlassSegments(selection: Binding(get: { tab.wrappedValue }, set: { value in
            selectPage(page)
            tab.wrappedValue = value
        }), choices: Array(T.allCases), segmentHeight: 20) { $0.rawValue }
            .accessibilityElement(children: .contain).accessibilityLabel(label)
    }

    private var lyricSelectionColor: Color {
        colorScheme == .dark ? Color.rgb(0x90C5FF) : Color.rgb(0x145DBB)
    }

    private var editingMode: LyricEditingMode {
        expandedPreview.display.mode(for: music.notchLyrics)
    }

    private var editingOptions: Binding<NotchLyricsOptions> {
        lyricOptions(compact: false)
    }

    private func lyricOptions(compact: Bool) -> Binding<NotchLyricsOptions> {
        let dark = editingMode.dark
        return Binding(get: { music.notchLyrics.styled(dark: dark, compact: compact) },
                       set: { music.notchLyrics.setStyle($0, dark: dark, compact: compact) })
    }

    private var editingLighting: Binding<AlbumLighting> {
        let dark = editingMode.dark
        return Binding(get: { music.lyricLighting.styled(dark: dark) },
                       set: { music.lyricLighting.setStyle($0, dark: dark) })
    }

    private func lyricChoice(_ title: String, symbol: String, selected: Bool,
                             action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 4) {
                Image(systemName: symbol).font(.system(size: 11))
                Text(title).font(.system(size: 11, weight: selected ? .semibold : .medium))
            }
            .padding(.horizontal, 8).frame(height: 24)
            .foregroundStyle(selected ? lyricSelectionColor : Color.primary.opacity(0.72))
            .background(selected ? lyricSelectionColor.opacity(0.12) : Color.clear, in: Capsule())
            .contentShape(.capsule)
        }
        .buttonStyle(.plain)
        .accessibilityLabel(title)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }

    private var lyricEffectScope: some View {
        HStack(spacing: 3) {
            ForEach([false, true], id: \.self) { expanded in
                let title = expanded ? "展开配置" : "收起配置"
                let symbol = expanded ? "arrow.up.left.and.arrow.down.right" : "arrow.down.right.and.arrow.up.left"
                lyricChoice(title, symbol: symbol, selected: expanded == editExpanded) {
                    editExpanded = expanded
                }
                .help(expanded ? "编辑展开歌词的文字光效" : "编辑收起歌词的文字光效")
            }
        }
        .fixedSize()
        .accessibilityElement(children: .contain)
        .accessibilityLabel("编辑文字光效")
        .accessibilityIdentifier("Barbarbar.settings.lyricEffectScope")
        .id("lyrics.effectScope")
    }

    private var lyricProfilePicker: some View {
        HStack(spacing: 3) {
            ForEach(LyricEditingMode.allCases, id: \.self) { mode in
                lyricChoice(mode.rawValue, symbol: mode.dark ? "moon.fill" : "sun.max.fill", selected: mode == editingMode) {
                    expandedPreview.display.editingMode = mode
                }
                .help("预览并编辑" + mode.rawValue + "，保留桌面显示模式")
            }
        }
        .fixedSize()
        .accessibilityElement(children: .contain)
        .accessibilityLabel("预览并编辑歌词配置")
        .accessibilityIdentifier("Barbarbar.settings.lyricEditingMode")
    }

    private func screenGlyph(_ style: LyricPreviewStyle) -> some View {
        ZStack(alignment: .top) {
            RoundedRectangle(cornerRadius: 2.4, style: .continuous).strokeBorder(lineWidth: 1.25)
            switch style {
            case .none:
                EmptyView()
            case .notch:
                UnevenRoundedRectangle(bottomLeadingRadius: 1, bottomTrailingRadius: 1)
                    .frame(width: 8.5, height: 3.6)
            case .capsule:
                Capsule().frame(width: 7.5, height: 2.25).offset(y: 2.65)
            }
        }
        .frame(width: 18, height: 12.5)
    }

    private var lyricPreviewControls: some View {
        HStack(spacing: 0) {
            HStack(spacing: 0) {
                ForEach(LyricPreviewStyle.allCases, id: \.self) { style in
                    let selected = style == expandedPreview.display.style
                    Button { expandedPreview.display.style = style } label: {
                        screenGlyph(style)
                            .foregroundStyle(selected ? lyricSelectionColor : Color.primary.opacity(0.74))
                            .frame(width: 27, height: 24)
                            .background(selected ? lyricSelectionColor.opacity(0.19) : Color.clear, in: Capsule())
                            .contentShape(Rectangle())
                    }
                    .accessibilityLabel(style.rawValue)
                    .accessibilityAddTraits(selected ? .isSelected : [])
                    .help(style.rawValue)
                }
            }
            .accessibilityElement(children: .contain)
            .accessibilityLabel("歌词预览屏幕样式")
            .accessibilityIdentifier("Barbarbar.settings.lyricPreviewStyle")
            Rectangle().fill(.primary.opacity(0.16))
                .frame(width: 0.5, height: 14).padding(.horizontal, 3)
                .accessibilityHidden(true)
            expandedPreviewButton
        }
        .buttonStyle(.plain)
        .padding(3)
        .glassEffect(.regular.interactive(), in: Capsule())
        .fixedSize()
    }

    private var expandedPreviewButton: some View {
        let size = ExpandedLyricsPreview.previewSize(options: music.notchLyrics, placement: expandedPreview.display.placement)
        let title = expandedPreview.isOpen ? "关闭预览" : "预览展开"
        return Button {
            expandedPreview.toggle(beside: parentWindow(), music: music, appearance: appearance)
        } label: {
            Image(systemName: expandedPreview.isOpen
                  ? "arrow.down.right.and.arrow.up.left" : "arrow.up.left.and.arrow.down.right")
                .font(.system(size: 11, weight: .semibold))
                .frame(width: 27, height: 24).contentShape(Rectangle())
        }
        .accessibilityLabel(title)
        .help(title)
        .accessibilityIdentifier("Barbarbar.settings.expandedPreview")
        .onChange(of: size) { expandedPreview.position(beside: parentWindow(), options: music.notchLyrics) }
        .onChange(of: editingMode) { expandedPreview.position(beside: parentWindow(), options: music.notchLyrics) }
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.didEndLiveResizeNotification)) { note in
            if let parent = parentWindow(), note.object as? NSWindow === parent {
                expandedPreview.position(beside: parent, options: music.notchLyrics)
            }
        }
    }

    @ViewBuilder private var previewContent: some View {
        switch page {
        case .general, .music, .weather:
            HStack(spacing: 10) {
                capsuleSamples.environment(\.colorScheme, capsulePreviewScheme ?? colorScheme)
                capsuleAppearanceButton
            }
        case .lyrics:
            HStack(spacing: 0) {
                lyricPreview.padding(.horizontal, 13.5)
                lyricPreviewControls
            }
        case .about:
            EmptyView()
        }
    }

    private var capsuleAppearanceButton: some View {
        let dark = (capsulePreviewScheme ?? colorScheme) == .dark
        let label = dark ? "切换到浅色预览" : "切换到深色预览"
        return Button {
            capsulePreviewScheme = dark ? .light : .dark
        } label: {
            Image(systemName: dark ? "moon.fill" : "sun.max.fill")
                .font(.system(size: 12, weight: .medium))
                .foregroundStyle(dark ? Color.indigo : Color.orange)
                .frame(width: 25, height: 25).contentShape(Circle())
        }
        .buttonStyle(.plain)
        .glassEffect(.regular.interactive(), in: Circle())
        .help(label + "，仅影响胶囊预览")
        .accessibilityLabel(label)
        .accessibilityValue(dark ? "深色" : "浅色")
        .accessibilityIdentifier("Barbarbar.settings.capsuleAppearance")
    }

    @ViewBuilder private var capsuleSamples: some View {
        switch page {
        case .general:
            HStack(spacing: MenuBarCapsuleShape.entryGap) {
                Button { selectPage(.music) } label: { musicCapsuleSample }
                    .buttonStyle(.plain).accessibilityLabel("打开\(Page.music.title)设置")
                Button { selectPage(.weather) } label: {
                    weatherCapsuleSample(lite: weather.liteCapsule || music.showMusic)
                }
                .buttonStyle(.plain).accessibilityLabel("打开\(Page.weather.title)设置")
            }
        case .music:
            musicCapsuleSample
        case .weather:
            weatherCapsuleSample(lite: weatherPreviewMode == .current
                ? weather.liteCapsule || (music.showMusic && music.track != nil)
                : weatherPreviewMode == .lite)
        case .lyrics, .about:
            EmptyView()
        }
    }

    private var lyricPreview: some View {
        let rendering = expandedPreview.display.previewMusic(for: music)
        return GeometryReader { available in
            let size = CGSize(width: available.size.width, height: available.size.height - 20)
            CompactLyricSettingsPreview(music: rendering, appearance: appearance, maxSize: size,
                                        placement: expandedPreview.display.placement, previewDark: editingMode.dark)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .onChange(of: music.notchLyrics, initial: true) { _, options in
                    if rendering !== music { rendering.notchLyrics = options }
                }
                .onChange(of: music.lyricLighting, initial: true) { _, lighting in
                    if rendering !== music { rendering.lyricLighting = lighting }
                }
                // Only the drawing surface changes identity when playback starts.
                .id(ObjectIdentifier(rendering))
        }
    }

    private func weatherCapsuleSample(lite: Bool) -> some View {
        let moving = weather.capsuleGlow && weather.tintScale > 0 && appearance.animation && appearsActive && !reduceMotion
        return TimelineView(.animation(minimumInterval: 1 / 18, paused: !moving)) { tick in
            WeatherCapsule(model: weather, appearance: appearance, height: MenuBarCapsuleShape.entryHeight,
                           minimumWidth: lite ? MusicView.entryWidth : 2 * MusicView.entryWidth + MenuBarCapsuleShape.entryGap,
                           showsPrecipitation: !lite, lightTime: moving ? tick.date.timeIntervalSinceReferenceDate : nil,
                           showsSample: true)
        }
        .opacity(weather.showWeather ? 1 : 0.45)
        .accessibilityLabel("天气胶囊预览")
    }

    private var musicCapsuleSample: some View {
        let playing = music.track?.playing == true && !reduceMotion
        let spectrum = playing && (music.spectrumEnabled || music.previewSpectrum != nil)
        let glow = playing && music.capsuleLighting.animates && appearance.animation
        let refresh = appearsActive && (spectrum || glow)
        let interval = spectrum ? (appearance.animation ? 1.0 / 30 : 0.09) : 1.0 / 18
        return TimelineView(.animation(minimumInterval: interval, paused: !refresh)) { _ in
            let bands = previewMeter.bands(music: music, trackKey: music.track?.key, visible: spectrum,
                                           animated: refresh && appearance.animation)
            let time = glow && refresh ? music.capsuleGlowTime() : nil
            MusicView(model: music, appearance: appearance,
                      surface: .entry(height: MenuBarCapsuleShape.entryHeight, bands: bands,
                                      playback: nil, lightTime: time), toggle: {})
        }
        .opacity(music.showMusic ? 1 : 0.45)
        .accessibilityLabel("音乐胶囊预览")
    }

    private func settingsSection<Content: View>(_ title: String, @ViewBuilder content: () -> Content) -> some View {
        SettingsSectionCard(title: title, trailing: EmptyView(), content: content)
    }

    private func settingsSegments<Value: Hashable>(_ label: String, selection: Binding<Value>, choices: [Value],
                                                    tooltip: ((Value) -> String)? = nil,
                                                    title: @escaping (Value) -> String) -> some View {
        HStack(spacing: 10) {
            Text(label).font(.system(size: 13)).accessibilityHidden(true)
            Spacer(minLength: 4)
            LibraryGlassSegments(selection: selection, choices: choices, tooltip: tooltip, title: title)
                .accessibilityElement(children: .contain).accessibilityLabel(label)
        }
    }

    private func percentControl(_ label: String, value: Binding<Double>, range: ClosedRange<Double>) -> some View {
        VStack(alignment: .leading, spacing: 9) {
            Text(label).font(.system(size: 13))
            HStack(spacing: 12) {
                SettingsSlider(label: label, value: value, range: range, step: 0.01)
                Text(value.wrappedValue.formatted(.percent.precision(.fractionLength(0))))
                    .font(.subheadline.monospacedDigit()).frame(width: 42, alignment: .trailing)
            }
        }
    }

    private func toggleRow(_ title: String, _ subtitle: String, binding: Binding<Bool>) -> some View {
        HStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 6) {
                Text(title).font(.system(size: 13))
                Text(subtitle).font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
            }
            Spacer(minLength: 0)
            SettingsSwitch(title, isOn: binding, showsLabel: false)
        }.padding(.horizontal, 1).padding(.vertical, 3)
    }

    private var weatherCapsulePage: some View {
        VStack(alignment: .leading, spacing: 20) {
            settingsSection("胶囊显示") {
                SettingsSwitch("显示天气胶囊", isOn: $weather.showWeather)
                    .modifier(settingAnchor("weather.visible"))
                SettingsSwitch("始终使用 Lite 天气胶囊", isOn: $weather.liteCapsule)
                    .modifier(settingAnchor("weather.lite"))
            }
            settingsSection("流光与着色") {
                SettingsSwitch("天气胶囊流光", isOn: $weather.capsuleGlow)
                    .modifier(settingAnchor("weather.glow"))
                SettingsSwitch("天气着色", isOn: $weather.capsuleTint)
                    .modifier(settingAnchor("weather.tint"))
                HStack(alignment: .top, spacing: 21) {
                    percentControl("着色强度", value: $weather.capsuleTintStrength, range: 0...1)
                        .modifier(settingAnchor("weather.strength"))
                    percentControl("着色饱和度", value: $weather.capsuleTintSaturation, range: 0...1)
                        .modifier(settingAnchor("weather.saturation"))
                }.disabled(!weather.capsuleTint)
            }
        }
    }

    private var weatherDetailsPage: some View {
        VStack(alignment: .leading, spacing: 20) {
            settingsSection("显示单位") {
                SettingsSwitch("华氏温度", isOn: $weather.fahrenheit)
                    .modifier(settingAnchor("weather.temperature"))
                settingsSegments("风速显示", selection: $weather.windUnit, choices: WeatherWindUnit.allCases) { $0.title }
                    .modifier(settingAnchor("weather.windUnit"))
            }
            .modifier(settingAnchor("weather.units"))
            settingsSection("天气详情显示") {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 160), spacing: 16, alignment: .leading)], spacing: 10) {
                    ForEach(WeatherDetailItem.allCases, id: \.self) { item in
                        SettingsSwitch(item.title, isOn: Binding(get: { weather.showsDetail(item) },
                                                         set: { weather.setDetail(item, visible: $0) }))
                            .modifier(settingAnchor("weather.detail." + item.rawValue))
                    }
                }
                Text("以上开关仅控制主天气详情页显示；气象数据中心保留完整指标。")
                    .font(.caption)
                    .foregroundStyle(SettingsFormInk.note)
            }
            .modifier(settingAnchor("weather.detail"))
        }
    }

    private var weatherDataPage: some View {
        VStack(alignment: .leading, spacing: 20) {
            settingsSection("数据来源") {
                let trimmedDraft = proxyDraft.trimmingCharacters(in: .whitespacesAndNewlines)
                let draftValid = !proxyEnabledDraft || WeatherAPI.proxyURL(trimmedDraft) != nil
                let hasPendingProxyChanges = proxyDraftLoaded &&
                    (proxyEnabledDraft != weather.proxyEnabled || trimmedDraft != weather.proxy)
                SettingsSwitch("优先使用 Barbarbar 天气代理", isOn: $proxyEnabledDraft)
                    .modifier(settingAnchor("weather.proxyEnabled"))
                if proxyEnabledDraft {
                    VStack(alignment: .leading, spacing: 5) {
                        HStack(spacing: 8) {
                            TextField("HTTPS 服务地址", text: $proxyDraft)
                                .modifier(settingAnchor("weather.proxyAddress")).textFieldStyle(.roundedBorder)
                            if trimmedDraft != WeatherAPI.defaultProxy {
                                Button("恢复默认") { proxyDraft = WeatherAPI.defaultProxy }
                                    .buttonStyle(.glass).controlSize(.small)
                                    .help("恢复 Barbarbar 的默认天气代理地址")
                            }
                        }
                        if !draftValid {
                            Text("请输入有效的 HTTPS 地址。").font(.system(size: 11)).foregroundStyle(.red)
                        } else if hasPendingProxyChanges {
                            Text("点击「应用并刷新天气」后生效，编辑期间不会发送请求。")
                                .font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
                        }
                    }
                } else if hasPendingProxyChanges {
                    Text("点击「应用并刷新天气」后切换至公开备用天气源。")
                        .font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
                }
                Button("应用并刷新天气") {
                    weather.applyProxySettings(enabled: proxyEnabledDraft, proxy: trimmedDraft)
                }
                    .modifier(settingAnchor("weather.applyProxy"))
                .buttonStyle(.glass)
                .disabled((weather.city == nil && !hasPendingProxyChanges) || !draftValid)
            }
            .onAppear {
                if !proxyDraftLoaded {
                    proxyEnabledDraft = weather.proxyEnabled
                    proxyDraft = weather.proxy
                    proxyDraftLoaded = true
                }
            }
            .onChange(of: weather.proxy) { _, newValue in proxyDraft = newValue }
            .onChange(of: weather.proxyEnabled) { _, newValue in proxyEnabledDraft = newValue }
        }
    }

    private var favoriteCities: some View {
        SettingsSectionCard(title: "收藏城市", trailing: favoriteCityAddButton) {
            if weather.favorites.isEmpty {
                Text("还没有收藏城市。").font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
            }
            ForEach(Array(weather.favorites.enumerated()), id: \.element.id) { index, city in
                favoriteCityRow(city, index: index)
            }
            HStack(spacing: 10) {
                Button { weather.locate() } label: {
                    HStack(spacing: 5) {
                        if weather.locating { ProgressView().controlSize(.mini) }
                        Text(weather.locating ? "正在定位…" : "定位当前区县")
                    }
                }
                .disabled(weather.locating)
                .modifier(settingAnchor("weather.location"))
                if let city = weather.city, !weather.isFavorite(city) {
                    Button("收藏当前城市") { weather.addFavorite(city) }
                        .disabled(weather.favorites.count >= WeatherModel.favoriteLimit)
                }
            }
            if weather.favorites.count >= WeatherModel.favoriteLimit {
                Text("最多收藏 \(WeatherModel.favoriteLimit) 个城市。").font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
            }
            if let error = weather.locationError { InlineNoticeBanner(kind: .warning, message: error) }
        }
        .modifier(settingAnchor("weather.cities"))
    }

    private var favoriteCityAddButton: some View {
        Button("添加城市…") { addingFavoriteCity = true }
            .buttonStyle(.glass).controlSize(.small)
            .disabled(weather.favorites.count >= WeatherModel.favoriteLimit)
            .popover(isPresented: $addingFavoriteCity) {
                ScrollView {
                    WeatherCitySearch(model: weather, canSelect: { !weather.isFavorite($0) }) { city in
                        weather.addFavorite(city)
                        addingFavoriteCity = false
                    }.padding(14)
                }.frame(width: 360).frame(maxHeight: 320)
            }
    }

    private func favoriteCityRow(_ city: City, index: Int) -> some View {
        let selected = !weather.usingLocation && weather.city?.id == city.id
        return HStack(spacing: 4) {
            Button { weather.select(city) } label: {
                HStack(spacing: 7) {
                    Text(city.name).fontWeight(selected ? .semibold : .regular).lineLimit(1)
                    if let region = city.displayRegion {
                        Text(region).font(.system(size: 11)).foregroundStyle(SettingsFormInk.note).lineLimit(1)
                    }
                    if selected { Image(systemName: "checkmark").font(.caption).foregroundStyle(Color.accentColor) }
                }.frame(maxWidth: .infinity, alignment: .leading).contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityAddTraits(selected ? .isSelected : [])
            .help("查看\(city.name)的天气")
            favoriteCityButton("chevron.up", label: "上移\(city.name)") { weather.moveFavorite(city, by: -1) }
                .disabled(index == 0)
            favoriteCityButton("chevron.down", label: "下移\(city.name)") { weather.moveFavorite(city, by: 1) }
                .disabled(index == weather.favorites.count - 1)
            favoriteCityButton("trash", label: "移除\(city.name)收藏") { weather.removeFavorite(city) }
        }
    }

    private func favoriteCityButton(_ symbol: String, label: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol).font(.system(size: 11, weight: .medium)).frame(width: 16, height: 15)
                .contentShape(Rectangle())
        }.buttonStyle(.glass).controlSize(.small).accessibilityLabel(label).help(label)
    }

    private func lightingSection(_ surface: AlbumLighting.Surface, _ lighting: Binding<AlbumLighting>) -> some View {
        settingsSection("流光与着色") {
            settingsSegments("封面取色", selection: lighting.mode, choices: CoverColorMode.allCases,
                             tooltip: { $0.help }, title: { $0.title })
                .modifier(settingAnchor(surface.anchor("palette")))
            SettingsSwitch("封面着色", isOn: lighting.tint)
                .modifier(settingAnchor(surface.anchor("tint")))
            HStack(alignment: .top, spacing: 21) {
                percentControl("着色强度", value: lighting.strength, range: 0.08...0.55)
                    .modifier(settingAnchor(surface.anchor("strength")))
                percentControl("着色饱和度", value: lighting.saturation, range: 0...1)
                    .modifier(settingAnchor(surface.anchor("saturation")))
            }.disabled(!lighting.wrappedValue.tint)
            HStack(spacing: 21) {
                SettingsSwitch(surface.label + "流光", isOn: lighting.glow)
                    .frame(maxWidth: .infinity)
                    .modifier(settingAnchor(surface.anchor("glow")))
                    .help("关闭后保留静态着色。")
                lyricSettingSlider("流光速度", value: lighting.speed,
                                   range: NotchLyricsOptions.glowSpeedRange, step: 0.1, unit: "×")
                    .disabled(!lighting.wrappedValue.glow)
                    .modifier(settingAnchor(surface.anchor("speed")))
            }.disabled(!lighting.wrappedValue.tint)
        }
    }

    private var musicCapsulePage: some View {
        VStack(alignment: .leading, spacing: 20) {
            settingsSection("胶囊显示") {
                SettingsSwitch("显示音乐胶囊", isOn: $music.showMusic)
                    .modifier(settingAnchor("music.visible"))
            }
            lightingSection(.capsule, $music.capsuleLighting)
            settingsSection("音乐频谱") {
                SettingsSwitch("实时频谱（系统音频权限）", isOn: $music.spectrumEnabled)
                    .modifier(settingAnchor("music.spectrum"))
                HStack(alignment: .top, spacing: 21) {
                    lyricSettingSlider("胶囊频谱响应", value: $music.capsuleSpectrumResponse,
                                       range: MusicModel.spectrumResponseRange, step: 0.1, unit: "×")
                        .modifier(settingAnchor("music.response"))
                    lyricSettingSlider("展开频谱响应", value: $music.expandedSpectrumResponse,
                                       range: MusicModel.spectrumResponseRange, step: 0.1, unit: "×")
                        .modifier(settingAnchor("music.expandedResponse"))
                }
                Text("两个滑块分别调整菜单栏音乐胶囊和展开歌词的频谱灵敏度。")
                    .font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
                if let error = music.audioError {
                    InlineNoticeBanner(kind: .error, message: error,
                                       actionTitle: music.spectrumEnabled && music.track?.playing == true ? "重试" : nil,
                                       action: music.restartSpectrum)
                }
            }
        }
    }

    private var playbackPage: some View {
        VStack(alignment: .leading, spacing: 20) {
            settingsSection("播放器连接") {
                VStack(alignment: .leading, spacing: 6) {
                    Button {
                        music.connectNetease()
                    } label: {
                        Text(SystemMedia.executable == nil ? "连接网易云音乐…" : "检查系统播放连接")
                    }.buttonStyle(.glassProminent)
                    if let status = music.neteaseStatus { Text(status).font(.system(size: 11)).foregroundStyle(SettingsFormInk.note) }
                    Text(SystemMedia.executable == nil ? "Apple Music 和 Spotify 使用 macOS 自动化权限。"
                         : "支持通过 macOS 正在播放识别和控制播放器。")
                        .font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
                }
                if let error = music.automationError {
                    InlineNoticeBanner(kind: .warning, message: error, actionTitle: "重新检查自动化权限",
                                       action: music.retryAutomation)
                }
            }
            .modifier(settingAnchor("music.connection"))
            settingsSection("播放时间") {
                VStack(alignment: .leading, spacing: 6) {
                    lyricSettingSlider("播放时间校准", value: $music.playbackCalibration,
                                       range: MusicModel.playbackCalibrationRange, step: 0.1, unit: "秒", signed: true)
                        .modifier(settingAnchor("music.calibration"))
                    Text("正值让进度和歌词提前显示。每首歌的歌词时移仍可单独设置。")
                        .font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
                }
                Button("重置播放时间校准") { music.playbackCalibration = 0 }
                    .buttonStyle(.glass)
                    .disabled(music.playbackCalibration == 0)
            }
        }
    }

    private var lyricSources: some View {
        settingsSection("歌词来源") {
            VStack(alignment: .leading, spacing: 6) {
                SettingsSwitch("在线查找同步歌词", isOn: $music.onlineLyrics)
                    .modifier(settingAnchor("music.online"))
                Text("自动选择会比较各来源的匹配度与时间轴。分数相同时，排在上方的来源优先。")
                    .font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
            }
            ForEach(Array(music.lyricSourceOrder.enumerated()), id: \.element) { index, source in
                HStack(spacing: 6) {
                    if source == .appleMusic {
                        AppleMusicSourceSettings(music: music)
                    } else {
                        LyricSourceLabel(source: source)
                        Spacer()
                    }
                    sourceOrderButton(source, up: true, enabled: index > 0)
                    sourceOrderButton(source, up: false, enabled: index < music.lyricSourceOrder.count - 1)
                }
                .modifier(settingAnchor("music.source." + source.rawValue))
            }
            Button("恢复默认顺序") { music.resetLyricSourceOrder() }
                .buttonStyle(.glass)
                .disabled(music.lyricSourceOrder == MusicModel.LyricSource.defaultOrder)
        }
        .modifier(settingAnchor("music.sources"))
    }

    private func sourceOrderButton(_ source: MusicModel.LyricSource, up: Bool, enabled: Bool) -> some View {
        Button {
            music.moveLyricSource(source, by: up ? -1 : 1)
        } label: {
            Image(systemName: up ? "chevron.up" : "chevron.down")
                .font(.system(size: 10, weight: .semibold))
                .frame(width: 16, height: 15).contentShape(Rectangle())
        }
        .buttonStyle(.glass).controlSize(.small)
        .accessibilityLabel(source.title + (up ? "上移" : "下移"))
        .disabled(!enabled)
    }

    private var lyricsPage: some View {
        let cameraOffsetRange = music.minimumCompactCameraOffset...NotchLyricsOptions.compactCameraOffsetRange.upperBound
        let cameraOffset = Binding {
            max(cameraOffsetRange.lowerBound, music.notchLyrics.compactCameraOffset)
        } set: { offset in
            music.notchLyrics.compactCameraOffset = offset
        }
        return VStack(alignment: .leading, spacing: 20) {
            switch lyricsSubpage {
            case .display:
                settingsSection("桌面歌词") {
                    SettingsSwitch(lyricVisibilityTitle, isOn: $music.notchLyrics.enabled)
                        .modifier(settingAnchor("lyrics.visible"))
                    themeSegments("显示模式", selection: $music.notchLyrics.theme)
                        .modifier(settingAnchor("lyrics.theme"))
                    SettingsSwitch(NotchLyricsOptions.hideWhenPausedLabel, isOn: $music.notchLyrics.hidesWhenPaused)
                        .modifier(settingAnchor("lyrics.pause"))
                    SettingsSwitch(NotchLyricsOptions.hideInFullScreenLabel, isOn: $music.notchLyrics.hidesInFullScreen)
                        .modifier(settingAnchor("lyrics.fullScreen"))
                    SettingsSwitch("鼠标指向时渐淡", isOn: $music.notchLyrics.fadesOnHover)
                        .modifier(settingAnchor("lyrics.hover"))
                }
                settingsSection("歌词内容与片头") {
                    HStack(spacing: 10) {
                        Button("歌词管理", systemImage: "music.note.list", action: openLyricLibrary)
                            .accessibilityLabel("打开歌词管理…")
                            .modifier(settingAnchor("lyrics.library"))
                        Button("歌词来源", systemImage: "arrow.forward") {
                            reveal(SearchResult(id: "music.sources", title: "歌词来源", aliases: "", destination: .music(.sources)))
                        }
                        .modifier(settingAnchor("lyrics.sourcesLink"))
                    }
                    .buttonStyle(.glass).controlSize(.small)
                    SettingsSwitch(NotchLyricsOptions.webMusicOnlyLabel, isOn: $music.notchLyrics.onlyAcceptsVerifiedWebMusic)
                        .modifier(settingAnchor("lyrics.webMusic"))
                        .help("开启后，只在已识别的网页音乐站显示音乐胶囊、播控和歌词。")
                    if music.notchLyrics.onlyAcceptsVerifiedWebMusic, !webControlAccess {
                        InlineNoticeBanner(kind: .info, message: "Apple Music 网页缺少站点信息时，需要辅助功能核对播放页面。",
                                           actionTitle: "打开辅助功能…", action: openWebControlAccess)
                    }
                    SettingsSwitch("显示译文", isOn: $music.notchLyrics.showTranslation)
                        .modifier(settingAnchor("lyrics.translation"))
                    SettingsSwitch("长歌词自动分段", isOn: $music.notchLyrics.splitLongLines)
                        .modifier(settingAnchor("lyrics.split"))
                    SettingsSwitch(NotchLyricsOptions.karaokeLabel, isOn: $music.notchLyrics.karaoke)
                        .modifier(settingAnchor("lyrics.karaoke"))
                    SettingsSwitch("收起时在前奏显示歌名和歌手", isOn: $music.notchLyrics.showIntroMetadata)
                        .modifier(settingAnchor("lyrics.intro"))
                    SettingsSwitch("前奏与间奏倒计时", isOn: $music.notchLyrics.showCountdown)
                        .modifier(settingAnchor("lyrics.countdown"))
                        .help("收起时以歌名点亮显示开唱进度，无歌词时显示整曲进度。间奏使用三点。")
                }
            case .layout:
                settingsSection("面板尺寸") {
                    HStack(spacing: 20) {
                        lyricSettingSlider("收起宽度", value: $music.notchLyrics.width,
                                           range: NotchLyricsOptions.compactWidthRange, step: 1)
                            .modifier(settingAnchor("lyrics.compactWidth"))
                        lyricSettingSlider("收起基础高度",
                                           value: previewIsNotchless ? $music.notchLyrics.notchlessHeight : $music.notchLyrics.compactHeight,
                                           range: previewIsNotchless ? NotchLyricsOptions.notchlessHeightRange : NotchLyricsOptions.compactHeightRange,
                                           step: 1)
                            .modifier(settingAnchor("lyrics.compactHeight"))
                            .help(previewIsNotchless ? "双行歌词区域的最小高度，不含额外下移的距离。" : "摄像头与歌词区域的距离保持默认时，面板的最小高度。")
                    }
                    HStack(spacing: 20) {
                        lyricSettingSlider("展开宽度", value: $music.notchLyrics.expandedWidth,
                                           range: NotchLyricsOptions.expandedWidthRange, step: 1)
                            .modifier(settingAnchor("lyrics.expandedWidth"))
                        lyricSettingSlider("展开高度", value: $music.notchLyrics.expandedHeight,
                                           range: NotchLyricsOptions.expandedHeightRange, step: 1)
                            .modifier(settingAnchor("lyrics.expandedHeight"))
                    }
                    Text(previewIsNotchless
                         ? "展开宽度至少与收起相同，分段会随实际宽度重算。"
                         : "面板会为摄像头和两行歌词留足空间。展开宽度至少与收起相同，分段会随实际宽度重算。")
                        .font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
                    SettingsSwitch("顶部圆角（收起与展开）", isOn: $music.notchLyrics.roundsTopCorners)
                        .modifier(settingAnchor("lyrics.rounds"))
                }
                settingsSection("字体与间距") {
                    HStack(alignment: .top, spacing: 20) {
                        FontChoice(title: "歌词中文字体", defaultName: "跟随界面外观", family: $music.notchLyrics.chineseFontFamily)
                            .modifier(settingAnchor("lyrics.fontCN"))
                            .frame(maxWidth: .infinity, alignment: .leading)
                        FontChoice(title: "歌词西文字体", defaultName: "跟随界面外观", family: $music.notchLyrics.westernFontFamily)
                            .modifier(settingAnchor("lyrics.fontEN"))
                            .frame(maxWidth: .infinity, alignment: .leading)
                    }
                    HStack(spacing: 12) {
                        Text("歌词与译文字重").accessibilityHidden(true)
                        Spacer(minLength: 0)
                        Picker("歌词与译文字重", selection: $music.notchLyrics.fontWeight) {
                            Text("常规").tag(400)
                            Text("中等").tag(500)
                            Text("半粗").tag(600)
                            Text("粗体").tag(700)
                            Text("特粗").tag(800)
                        }
                        .labelsHidden()
                    }
                    .modifier(settingAnchor("lyrics.fontWeight"))
                    HStack(spacing: 20) {
                        lyricSettingSlider("收起字号", value: $music.notchLyrics.fontSize, range: 10...20, step: 0.5)
                            .modifier(settingAnchor("lyrics.fontSize"))
                        lyricSettingSlider("展开字号", value: $appearance.lyricsSize, range: 18...36, step: 1)
                            .modifier(settingAnchor("lyrics.expandedFontSize"))
                    }
                    lyricSettingSlider("收起首行放大", value: $music.notchLyrics.firstLineExtraSize,
                                       range: NotchLyricsOptions.firstLineExtraSizeRange, step: 0.5)
                        .modifier(settingAnchor("lyrics.firstLine"))
                    if previewIsNotchless {
                        lyricSettingSlider(lyricDistanceTitle, value: $music.notchLyrics.notchlessButtonOffset,
                                           range: NotchLyricsOptions.notchlessButtonOffsetRange, step: 1)
                            .modifier(settingAnchor("lyrics.camera"))
                            .help("默认 \(Int(NotchLyricsOptions.defaultNotchlessButtonOffset)) pt。设为 0 pt 时，歌词不额外下移，长句可能与按钮重叠。")
                    } else {
                        VStack(alignment: .leading, spacing: 5) {
                            lyricSettingSlider(lyricDistanceTitle, value: cameraOffset,
                                               range: cameraOffsetRange, step: 1, signed: true)
                                .modifier(settingAnchor("lyrics.camera"))
                            Text("以默认距离为 0 pt。调小距离时，收起面板的底部也会随之上移。")
                                .font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
                        }
                    }
                    HStack(spacing: 20) {
                        lyricSettingSlider("收起上下留白", value: $music.notchLyrics.verticalPadding, range: 1...12, step: 1)
                            .modifier(settingAnchor("lyrics.padding"))
                        lyricSettingSlider("收起行间距", value: $music.notchLyrics.lineSpacing, range: 0...10, step: 1)
                            .modifier(settingAnchor("lyrics.lineSpacing"))
                    }
                }
            case .style:
                lyricStyleSections
            }
        }
    }

    @ViewBuilder private var lyricStyleSections: some View {
        let profile = editingOptions
        let effects = lyricOptions(compact: !editExpanded)
        let scopePicker = HStack(spacing: 10) {
            profileSeparator
            lyricEffectScope
        }
        lightingSection(.lyrics, editingLighting)
        SettingsSectionCard(title: "文字光效", trailing: scopePicker, followsTitle: true) {
            LyricEffectSetting(title: "光学炫光", enabled: effects.usesWordGlow,
                               style: effects.wordGlowStyle, caption: LyricInkNames.glow.label(in: editingMode),
                               tooltip: { [day = !editingMode.dark] style in
                                   if day {
                                       if style == .codex { return "水面光纹沿已唱笔画流动" }
                                       return "专辑主色随歌词晕开，融入背景流光"
                                   }
                                   return style == .codex ? "辉光平缓地从一个字移向下一个字" : "柔白辉光带一线横向微光"
                               })
                .modifier(settingAnchor("lyrics.wordGlow"))
            LyricEffectSetting(title: "边缘色散", enabled: effects.usesLyricDispersion,
                               style: effects.dispersionStyle, caption: LyricInkNames.dispersion.label(in: editingMode),
                               tooltip: { [day = !editingMode.dark] style in
                                   if day {
                                       return style == .codex ? "字脚落下凉影，笔画上沿透出暖光" : "两束晶莹的彩光从已唱笔画背后透出"
                                   }
                                   return style == .codex ? "细彩边跟着点亮的笔画向前移动" : "细微的彩光留在笔画内"
                               })
                .modifier(settingAnchor("lyrics.dispersion"))
            if editExpanded {
                LyricEffectSetting(title: "行间虚化", enabled: profile.usesDistanceBlur,
                                   style: profile.distanceBlurLevel, selectionLabel: "强度",
                                   caption: { LyricInkNames.distanceBlur + $0.rawValue },
                                   tooltip: { level in
                                       level == .high ? "正唱句上下渐虚，翻看时聚焦中间"
                                           : "上下虚化更轻，翻看时聚焦中间"
                                   })
                    .modifier(settingAnchor("lyrics.distanceBlur"))
            } else {
                LyricEffectSetting(title: "待唱柔化", enabled: effects.usesFocusPull,
                                   style: effects.focusPullLevel, selectionLabel: "强度",
                                   caption: { LyricInkNames.focusPull + $0.rawValue },
                                   tooltip: { level in
                                       level == .high ? "待唱字柔化，唱到时变清晰"
                                           : "待唱字略微柔化，唱到时变清晰"
                                   })
                    .modifier(settingAnchor("lyrics.focusPull"))
            }
            LyricEffectSetting(title: "逐字轻抬", enabled: effects.usesWordLift,
                               style: effects.wordLiftStyle, caption: LyricInkNames.lift.label(in: editingMode),
                               tooltip: { $0 == .codex ? "前字缓落，后字提前抬起，自然衔接" : "左右相邻的字跟着轻抬，略微倾斜" })
                .modifier(settingAnchor("lyrics.wordLift"))
        }
        .id("ink-\(editingMode.rawValue)-\(editExpanded)")
        settingsSection("文字明暗") {
            percentControl("文字柔影", value: profile.shadow, range: 0...1)
                .modifier(settingAnchor("lyrics.shadow"))
            if editingMode.dark {
                SettingsSwitch("HDR 歌词高亮", isOn: $music.notchLyrics.usesHDRLyricHighlights)
                    .modifier(settingAnchor("lyrics.hdr"))
                    .help("深色模式下，支持 HDR 的屏幕可提亮当前歌词、歌名进度和间奏点。")
                if music.notchLyrics.usesHDRLyricHighlights {
                    settingsSegments("HDR 亮度", selection: $music.notchLyrics.hdrBrightness,
                                     choices: NotchLyricsOptions.HDRBrightness.allCases) {
                        switch $0 {
                        case .high: "高亮"
                        case .medium: "中亮"
                        case .low: "低亮"
                        }
                    }
                }
            } else {
                SettingsSwitch("浅色模式减弱文字阴影", isOn: $music.notchLyrics.reducesLightTextShadow)
                    .modifier(settingAnchor("lyrics.lightShadow"))
            }
        }
        .id(editingMode)
        settingsSection("歌词与译文") {
            SettingsSwitch("歌词颜色跟随封面", isOn: profile.useCoverColors)
                .modifier(settingAnchor("lyrics.coverColor"))
            if !profile.wrappedValue.useCoverColors {
                ColorPicker("歌词颜色", selection: hexColor(profile.lyricColor, fallback: 0xD7EEE6), supportsOpacity: false)
                    .modifier(settingAnchor("lyrics.color"))
            }
            settingsSegments("收起译文颜色", selection: profile.compactTranslationColor,
                             choices: [.artist, .original]) {
                $0 == .artist ? "跟随歌手名" : "跟随原文"
            }
            .modifier(settingAnchor("lyrics.translationColor"))
            percentControl(profile.wrappedValue.compactTranslationColor == .artist ? "展开译文不透明度" : "译文不透明度",
                           value: profile.translationOpacity,
                           range: NotchLyricsOptions.translationOpacityRange)
                .modifier(settingAnchor("lyrics.translationOpacity"))
        }
        settingsSection("面板外观") {
            SettingsSwitch("系统液态玻璃", isOn: profile.usesSystemGlassBorder)
                .modifier(settingAnchor("lyrics.glass"))
            if !profile.wrappedValue.usesSystemGlassBorder {
                SettingsSwitch("面板描边跟随封面取色", isOn: profile.tintsBorderFromCover)
                    .modifier(settingAnchor("lyrics.borderTint"))
                percentControl("面板描边强度", value: profile.borderIntensity, range: 0...1)
                    .modifier(settingAnchor("lyrics.borderIntensity"))
            }
        }
    }

    private var aboutPage: some View {
        VStack(alignment: .leading, spacing: 12) {
            aboutHeader
                .modifier(settingAnchor("about.brand"))
            settingsSection("应用信息") {
                aboutItem("制作人", "Ma Guanqun · Codex · Antigravity")
                aboutItem("前端技术", "SwiftUI · AppKit · Liquid Glass")
                aboutItem("后端架构", "Swift · 系统媒体事件 · 本地偏好设置")
                aboutItem("天气与空气", "和风天气代理 · Open-Meteo · MET Norway\n空气质量按数据源标注 · macOS 定位服务")
                aboutItem("音乐与歌词", "macOS 正在播放 · 系统音频频谱\n在线逐字与同步歌词 · 本地 LRC 和 TTML")
                aboutItem("默认字体", "中文为 macOS 系统字体，西文为内置 Geist。")
            }
            .modifier(settingAnchor("about.info"))
            settingsSection("特别鸣谢") {
                HStack(spacing: 14) {
                    VStack(alignment: .leading, spacing: 3) {
                        Text("LyriMuse").font(.system(size: 13, weight: .medium))
                        Text("歌词匹配、歌词源与管理流程参考")
                            .font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
                    }
                    Spacer(minLength: 0)
                    Link(destination: URL(string: "https://github.com/Yudaotor/lyrimuse")!) {
                        aboutExternalLinkLabel("查看项目")
                    }
                    .buttonStyle(.glass).controlSize(.small)
                    .fixedSize()
                    .accessibilityLabel("在 GitHub 上查看 LyriMuse")
                    .accessibilityIdentifier("LumiBar.settings.about.lyrimuse")
                }
            }
            .modifier(settingAnchor("about.links"))
            settingsSection("独立声明") {
                Text("Barbarbar（Universal Serial Bars）是一款独立的天气与音乐桌面组件，与 USB Implementers Forum（USB-IF）无任何关联、授权或赞助关系。")
                    .font(.system(size: 13))
                    .lineSpacing(3)
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .textSelection(.enabled)
            }
            .modifier(settingAnchor("about.disclaimer"))
        }
    }

    private var aboutHeader: some View {
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? ""
        let build = Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? ""
        let shape = RoundedRectangle(cornerRadius: 12)
        return HStack(spacing: 8) {
            Image(nsImage: NSApplication.shared.applicationIconImage)
                .resizable().scaledToFit().frame(width: 56, height: 56)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 8) {
                    Text("Barbarbar").font(lumiFont(23, weight: .semibold))
                        .lineLimit(1).minimumScaleFactor(0.9)
                    Text("v\(version) (\(build))")
                        .font(.system(size: 11, design: .monospaced))
                        .fixedSize()
                        .foregroundStyle(SettingsFormInk.label)
                        .padding(.horizontal, 8).padding(.vertical, 4)
                        .background(.primary.opacity(0.06), in: Capsule())
                }
                Text("Universal Serial Bars")
                    .font(.system(size: 12)).foregroundStyle(SettingsFormInk.note)
            }
            Spacer(minLength: 0)
            Button("权限管理…") { showsPermissions = true }
                .buttonStyle(.glass).controlSize(.small)
                .fixedSize()
                .accessibilityIdentifier("LumiBar.settings.about.permissions")
            Link(destination: URL(string: "https://github.com/mgqlfc/Barbarbar")!) {
                aboutExternalLinkLabel("GitHub")
            }
            .buttonStyle(.glassProminent).controlSize(.small)
            .fixedSize()
            .accessibilityLabel("在 GitHub 上查看 Barbarbar")
            .accessibilityIdentifier("LumiBar.settings.about.repository")
            .modifier(settingAnchor("about.repository"))
        }
        .padding(.horizontal, 16).padding(.vertical, 11)
        .background(colorScheme == .light ? .white.opacity(0.62) : .white.opacity(0.055), in: shape)
        .overlay { shape.strokeBorder(.primary.opacity(0.09), lineWidth: 0.5).allowsHitTesting(false) }
    }

    private func aboutExternalLinkLabel(_ title: String) -> some View {
        HStack(spacing: 5) {
            Text(title)
            Image(systemName: "arrow.up.right").imageScale(.small)
        }
    }

    private func aboutItem(_ title: String, _ detail: String) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 14) {
            Text(title).font(.system(size: 12)).foregroundStyle(SettingsFormInk.label)
                .frame(width: 84, alignment: .leading)
            Text(detail).font(.system(size: 13))
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private func lyricSettingSlider(_ label: String, value: Binding<Double>, range: ClosedRange<Double>,
                                    step: Double, unit: String = "pt", signed: Bool = false) -> some View {
        VStack(alignment: .leading, spacing: 5) {
            HStack {
                Text(label).font(.system(size: 13))
                Spacer(minLength: 8)
                Text(value.wrappedValue.formatted(.number.precision(.fractionLength(0...1))
                    .sign(strategy: signed ? .always(includingZero: false) : .automatic)) + " " + unit)
                    .font(.system(size: 11).monospacedDigit())
            }
            SettingsSlider(label: label, value: value, range: range, step: step)
        }.frame(maxWidth: .infinity, alignment: .leading)
    }

    private func hexColor(_ value: Binding<String>, fallback: UInt32) -> Binding<Color> {
        Binding {
            let digits = value.wrappedValue.trimmingCharacters(in: CharacterSet(charactersIn: "#"))
            return Color.rgb(UInt32(digits, radix: 16) ?? fallback)
        } set: { color in
            guard let rgb = NSColor(color).usingColorSpace(.sRGB) else { return }
            let channels = [rgb.redComponent, rgb.greenComponent, rgb.blueComponent]
                .map { Int((min(1, max(0, $0)) * 255).rounded()) }
            value.wrappedValue = String(format: "#%02X%02X%02X", channels[0], channels[1], channels[2])
        }
    }
}

// Retain the system ink hue over tinted glass in both appearances.
enum SettingsFormInk {
    static let label = Color.primary.opacity(0.86)
    static let note = Color.primary.opacity(0.76)
}

struct SettingsSectionCard<Trailing: View, Content: View>: View {
    let title: String
    let trailing: Trailing
    var followsTitle = false
    @ViewBuilder let content: Content
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 12)
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: followsTitle ? 10 : 8) {
                Text(title)
                    .font(.system(size: 13, weight: .semibold))
                    .foregroundStyle(SettingsFormInk.label)
                    .accessibilityAddTraits(.isHeader)
                if !followsTitle { Spacer(minLength: 0) }
                trailing
                if followsTitle { Spacer(minLength: 0) }
            }
            .padding(.horizontal, 3)
            Group(subviews: content) { rows in
                VStack(alignment: .leading, spacing: 0) {
                    ForEach(rows) { row in
                        if row.id != rows.first?.id {
                            Rectangle().fill(.primary.opacity(0.09)).frame(height: 0.5)
                                .padding(.horizontal, 13).accessibilityHidden(true)
                        }
                        row
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .padding(.horizontal, 13).padding(.vertical, 8)
                    }
                }
                .font(.system(size: 13))
                .background(colorScheme == .light ? .white.opacity(0.62) : .white.opacity(0.055), in: shape)
                .overlay {
                    shape.strokeBorder(.primary.opacity(0.09), lineWidth: 0.5)
                        .allowsHitTesting(false).accessibilityHidden(true)
                }
            }
        }
    }
}

// Style identities are shared with the renderer and old preferences. Only the
// displayed names depend on the effect and the profile currently being edited.
private struct LyricInkNames {
    typealias Pair = (codex: String, antigravity: String)
    let day: Pair
    let night: Pair
    var dayAlias = ""
    var nightAlias = ""

    static let focusPull = "显影"
    static let distanceBlur = "朦胧"
    static func blurAliases(_ name: String) -> String {
        NotchLyricsOptions.BlurLevel.allCases.map { name + $0.rawValue }.joined(separator: " ")
    }

    static let lift = Self(day: ("潮汐", "失重"), night: ("潮汐", "失重"),
                           dayAlias: "水波轻漾 紧致柔连", nightAlias: "水波轻漾 紧致柔连")
    static let dispersion = Self(day: ("夏至正午", "镭射CD"), night: ("星彩", "流萤"),
                                 dayAlias: "夏日柔影 背光棱镜 错位字影 夏日正午 天顶短影 日光微透 水晶焦散 宝石棱镜",
                                 nightAlias: "棱镜色散 流萤色散 笔画内色散")
    static let glow = Self(day: ("无人泳池", "波子汽水"), night: ("热夜梦", "末班车"),
                           dayAlias: "粼粼水光 颜料入水 落光柔影 波光粼粼 孔雀墨光 釉面微光 水墨炫光 焦散光带",
                           nightAlias: "月晕柔光 夜航白光 逐字辉光")

    var aliases: String {
        [day.codex, day.antigravity, dayAlias, night.codex, night.antigravity, nightAlias, "Codex Antigravity"].joined(separator: " ")
    }

    func label(in mode: LyricEditingMode) -> (NotchLyricsOptions.InkStyle) -> String {
        let names = mode.dark ? night : day
        return { $0 == .codex ? names.codex : names.antigravity }
    }

    func mode(matching query: String) -> LyricEditingMode? {
        // Generic searches such as 逐字 should not switch the active profile.
        let words = query.split(whereSeparator: \.isWhitespace).map(String.init).filter { $0.count > 1 && $0 != "逐字" }
        // Use the same matching as the search index, including "镭射cd" and "CD".
        func matches(_ pair: Pair, _ aliases: String) -> Bool {
            let names = [pair.codex, pair.antigravity, aliases]
            return words.contains { word in names.contains { $0.localizedStandardContains(word) } }
        }
        let days = matches(day, dayAlias)
        let nights = matches(night, nightAlias)
        guard days != nights else { return nil }
        return days ? .day : .night
    }
}

private struct LyricEffectSetting<Choice: CaseIterable & Sendable & Hashable>: View {
    let title: String
    @Binding var enabled: Bool
    @Binding var style: Choice
    var selectionLabel = "风格"
    let caption: (Choice) -> String
    let tooltip: (Choice) -> String
    @Namespace private var rowSpace
    @Environment(\.layoutDirection) private var direction
    @Environment(\.appearsActive) private var active
    @ViewState private var choicesFrame = CGRect.zero
    @ViewState private var hovered: Choice?
    @ViewState private var showingTip = false

    private var tipText: String? {
        guard active, showingTip, let hovered else { return nil }
        return caption(hovered) + " · " + tooltip(hovered)
    }

    var body: some View {
        let choices = Array(Choice.allCases)
        let space = rowSpace
        HStack(spacing: 12) {
            Text(title).font(.system(size: 13)).accessibilityHidden(true)
                .onTapGesture { enabled.toggle() }
            // Use just the existing gap. The hint never moves a switch, covers
            // the following row or becomes a new target under the pointer.
            Spacer(minLength: 4)
                .overlay(alignment: .trailing) {
                    if let tipText {
                        Text(tipText)
                            .font(.system(size: 11.5))
                            .foregroundStyle(.primary)
                            .fixedSize(horizontal: false, vertical: true)
                            .padding(.horizontal, 8).padding(.vertical, 4)
                            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 7))
                            .shadow(color: .black.opacity(0.11), radius: 4, y: 1)
                            .allowsHitTesting(false).accessibilityHidden(true)
                    }
                }
            if enabled {
                LibraryGlassSegments(selection: $style, choices: choices, stretches: true,
                                     tooltip: tooltip, usesSystemHelp: false, title: caption)
                    .frame(width: 136)
                    .onGeometryChange(for: CGRect.self) { $0.frame(in: .named(space)) } action: { choicesFrame = $0 }
                    .accessibilityElement(children: .contain).accessibilityLabel(title + selectionLabel)
            }
            SettingsSwitch(title, isOn: $enabled, showsLabel: false)
                .accessibilityHint(Text(tooltip(style)))
        }
        .frame(minHeight: 29)
        .contentShape(Rectangle())
        .coordinateSpace(name: space)
        .onContinuousHover { phase in
            guard case .active(let point) = phase else { hovered = nil; return }
            // The complete halves of the selector own their tips, including
            // their clear padding and the seam. The rest explains the selection.
            let inside = enabled && choicesFrame.minX <= point.x && point.x < choicesFrame.maxX
            let first = (point.x < choicesFrame.midX) == (direction == .leftToRight)
            let target = inside ? (first ? choices.first : choices.last) : style
            if hovered != target { hovered = target }
        }
        .task(id: active && hovered != nil) {
            guard active, hovered != nil else { showingTip = false; return }
            do { try await Task.sleep(for: .milliseconds(380)) } catch { return }
            showingTip = true
        }
    }
}

private struct SettingsSwitch: View {
    let title: String
    @Binding var isOn: Bool
    @Environment(\.isEnabled) private var enabled
    let showsLabel: Bool

    init(_ title: String, isOn: Binding<Bool>, showsLabel: Bool = true) {
        self.title = title
        _isOn = isOn
        self.showsLabel = showsLabel
    }

    var body: some View {
        HStack(spacing: 6) {
            if showsLabel {
                Text(title)
                    .contentShape(Rectangle())
                    .onTapGesture { if enabled { isOn.toggle() } }
                    .accessibilityHidden(true)
                Spacer(minLength: 1)
            }
            Toggle(title, isOn: $isOn)
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.small)
                .accessibilityLabel(title)
        }
        .font(.system(size: 13))
    }
}

struct LyricSourceLabel: View {
    let source: MusicModel.LyricSource

    var body: some View {
        HStack(spacing: 6) {
            Text(source.title)
            if source.supportsWordTiming {
                Text("支持逐字").font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
            }
        }
    }
}

private struct FontChoice: View {
    let title: String
    let defaultName: String
    @Binding var family: String
    @ViewState private var searching = false
    @ViewState private var query = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title).font(.system(size: 13))
            Button { searching.toggle() } label: {
                Text(family.isEmpty ? "默认：\(defaultName)" : family).lineLimit(1)
            }
                .buttonStyle(.glass)
                .accessibilityIdentifier("LumiBar.font." + title)
                .popover(isPresented: $searching) {
                    let names = NSFontManager.shared.availableFontFamilies
                    let results = query.isEmpty ? names : names.filter { $0.localizedCaseInsensitiveContains(query) }
                    VStack(alignment: .leading, spacing: 10) {
                        TextField("搜索已安装字体", text: $query).textFieldStyle(.roundedBorder)
                        List(results, id: \.self) { name in
                            Button(name) { family = name; searching = false }.buttonStyle(.plain)
                        }
                    }.padding(13).frame(width: 290, height: 290)
                }
            if !family.isEmpty {
                Button("恢复默认") { family = "" }
                    .buttonStyle(.glass).controlSize(.small)
                    .help("恢复默认：\(defaultName)")
                    .accessibilityIdentifier("LumiBar.font.reset." + title)
            }
        }
    }
}
