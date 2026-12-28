import Foundation

struct NotchLyricsOptions: Codable, Equatable {
    enum HDRBrightness: String, CaseIterable {
        case high, medium, low

        var targetLuminance: CGFloat {
            switch self {
            case .high: 1.60
            case .medium: 1.40
            case .low: 1.20
            }
        }
    }

    enum CompactTranslationColor: String, Codable {
        case artist, original
    }

    static let displayName = "歌词 Bar"
    static let karaokeLabel = "逐字高亮"
    static let glowLabel = "\(displayName) 流光"

    static func expansionLabel(expanded: Bool) -> String {
        expanded ? "收起 \(displayName)" : "展开 \(displayName)"
    }

    static let hideWhenPausedLabel = "暂停播放时自动隐藏歌词"
    static let hideInFullScreenLabel = "全屏时自动隐藏歌词"
    static let webMusicOnlyLabel = "网页播放仅接收音乐站"
    static let translationOpacityRange = 0.72...0.96
    static let compactWidthRange = 192.0...420.0
    static let compactHeightRange = 64.0...144.0
    static let notchlessHeightRange = 48.0...108.0
    static let notchlessButtonOffsetRange = 0.0...22.0
    static let defaultNotchlessButtonOffset = 12.0
    static let compactCameraOffsetRange = -12.0...16.0
    static let expandedWidthRange = 360.0...640.0
    static let expandedHeightRange = 380.0...820.0
    static let firstLineExtraSizeRange = 0.0...4.0
    static let glowSpeedRange = 0.5...3.0
    private static let defaultTranslationOpacity = 0.86
    private static let defaultLineSpacing = 0.0

    var enabled = true
    var width = 196.0
    private var savedCompactHeight: Double?
    private var savedNotchlessHeight: Double?
    private var savedNotchlessButtonOffset: Double?
    private var savedCompactCameraOffset: Double?
    private var savedExpandedWidth: Double?
    private var savedExpandedHeight: Double?
    private var savedFirstLineExtraSize: Double?
    var fontSize = 11.5
    private var fontFamily = ""
    private var savedChineseFontFamily: String?
    private var savedWesternFontFamily: String?
    var fontWeight = 700
    var verticalPadding = 3.0
    var lineSpacing = Self.defaultLineSpacing
    var useCoverColors = true
    var lyricColor = "#D7EEE6"
    // Older releases require this key when they read the saved settings.
    private var translationColor = "#A6C4BA"
    private var contextualOpacity: Double?
    private var savedCompactTranslationColor: CompactTranslationColor?
    var shadow = 0.6
    var showIntroMetadata = true
    var showCountdown = true
    // Keep the saved key readable by older versions during rollback.
    private var countdownSeconds = 3.0
    var showTranslation = true
    var splitLongLines = true
    var karaoke = true
    var glow = true
    private var savedCompactGlowSpeed: Double?
    private var savedExpandedGlowSpeed: Double?
    var theme = "System"
    private var hoverFade: Bool?
    private var hideWhenPaused: Bool?
    private var hideInFullScreen: Bool?
    private var webMusicOnly: Bool?
    private var reducedLightTextShadow: Bool?
    private var roundedTopCorners: Bool?
    private var hdrLyricHighlights: Bool?
    // Same optional booleans as the original switches. A missing key uses the
    // new default, explicit true keeps Codex, and false disables the effect.
    enum InkStyle: String, CaseIterable { case codex = "Codex", antigravity = "Antigravity" }
    private var lyricDispersion: Bool?
    private var lyricWordGlow: Bool?
    private var lyricWordLift: Bool?

    enum BlurLevel: String, CaseIterable { case high = "高档", low = "低档" }
    // The optional switch also stores the level. Missing keeps build 268's curve.
    private var lyricDistanceBlur: Bool?
    private var savedHDRBrightness: String?
    private var systemGlassBorder: Bool?
    private var coverTintedBorder: Bool?
    private var savedBorderIntensity: Double?

    // Build 274 reads the expanded choices. Only store a compact override when
    // it differs. An empty object is meaningful: all three styles use defaults.
    private struct CompactEffects: Equatable, Codable {
        let lyricDispersion, lyricWordGlow, lyricWordLift: Bool?

        init(_ source: NotchLyricsOptions) {
            lyricDispersion = source.lyricDispersion
            lyricWordGlow = source.lyricWordGlow
            lyricWordLift = source.lyricWordLift
        }
    }
    private var compactEffects: CompactEffects?

    // Keep the original flat keys for day and for older builds. Only style fields
    // can be overridden at night. Layout, content and the desktop theme stay shared.
    // HDR is night-only and reduced light shadows are day-only, so each keeps its key.
    private struct NightStyle: Equatable, Codable {
        let useCoverColors: Bool
        let lyricColor: String
        let contextualOpacity: Double?
        let savedCompactTranslationColor: CompactTranslationColor?
        let shadow: Double
        let lyricDispersion, lyricWordGlow, lyricWordLift, lyricDistanceBlur: Bool?
        let compactEffects: CompactEffects?
        let systemGlassBorder, coverTintedBorder: Bool?
        let savedBorderIntensity: Double?

        init(_ source: NotchLyricsOptions) {
            useCoverColors = source.useCoverColors
            lyricColor = source.lyricColor
            contextualOpacity = source.contextualOpacity
            savedCompactTranslationColor = source.savedCompactTranslationColor
            shadow = source.shadow
            lyricDispersion = source.lyricDispersion
            lyricWordGlow = source.lyricWordGlow
            lyricWordLift = source.lyricWordLift
            lyricDistanceBlur = source.lyricDistanceBlur
            compactEffects = source.compactEffects
            systemGlassBorder = source.systemGlassBorder
            coverTintedBorder = source.coverTintedBorder
            savedBorderIntensity = source.savedBorderIntensity
        }
    }

    private var nightStyle: NightStyle?

    func styled(dark: Bool, compact: Bool = false) -> Self {
        var result = self
        result.nightStyle = nil
        if dark, let nightStyle { result.apply(nightStyle) }
        if compact, let effects = result.compactEffects {
            result.lyricDispersion = effects.lyricDispersion
            result.lyricWordGlow = effects.lyricWordGlow
            result.lyricWordLift = effects.lyricWordLift
        }
        result.compactEffects = nil
        return result
    }

    mutating func setStyle(_ value: Self, dark: Bool, compact: Bool = false) {
        // Snapshot the other surface before the first edit, including its nils.
        // Compact edits can only change the three ink effects, never blur or color.
        var expanded = compact ? styled(dark: dark) : value
        let effects = CompactEffects(compact ? value : styled(dark: dark, compact: true))
        expanded.compactEffects = effects == CompactEffects(expanded) ? nil : effects
        let updated = NightStyle(expanded)
        let current = dark ? (nightStyle ?? NightStyle(self)) : NightStyle(self)
        guard updated != current else { return }
        // Snapshot before the first day edit so it cannot change the night default.
        if dark {
            nightStyle = updated
        } else {
            if nightStyle == nil { nightStyle = NightStyle(self) }
            apply(updated)
        }
    }

    private mutating func apply(_ style: NightStyle) {
        useCoverColors = style.useCoverColors
        lyricColor = style.lyricColor
        contextualOpacity = style.contextualOpacity
        savedCompactTranslationColor = style.savedCompactTranslationColor
        shadow = Self.bounded(style.shadow, in: 0...1, fallback: 0.6)
        lyricDispersion = style.lyricDispersion
        lyricWordGlow = style.lyricWordGlow
        lyricWordLift = style.lyricWordLift
        lyricDistanceBlur = style.lyricDistanceBlur
        compactEffects = style.compactEffects
        systemGlassBorder = style.systemGlassBorder
        coverTintedBorder = style.coverTintedBorder
        savedBorderIntensity = style.savedBorderIntensity
    }

    var chineseFontFamily: String {
        get { savedChineseFontFamily ?? fontFamily }
        set { savedChineseFontFamily = newValue }
    }

    var westernFontFamily: String {
        get { savedWesternFontFamily ?? fontFamily }
        set { savedWesternFontFamily = newValue }
    }

    var fadesOnHover: Bool {
        get { hoverFade ?? true }
        set { hoverFade = newValue }
    }

    var hidesWhenPaused: Bool {
        get { hideWhenPaused ?? false }
        set { hideWhenPaused = newValue }
    }

    var hidesInFullScreen: Bool {
        get { hideInFullScreen ?? false }
        set { hideInFullScreen = newValue }
    }

    var onlyAcceptsVerifiedWebMusic: Bool {
        get { webMusicOnly ?? false }
        set { webMusicOnly = newValue }
    }

    var reducesLightTextShadow: Bool {
        get { reducedLightTextShadow ?? true }
        set { reducedLightTextShadow = newValue }
    }

    var roundsTopCorners: Bool {
        get { roundedTopCorners ?? false }
        set { roundedTopCorners = newValue }
    }

    var hdrBrightness: HDRBrightness {
        get { savedHDRBrightness.flatMap(HDRBrightness.init(rawValue:)) ?? .medium }
        set { savedHDRBrightness = newValue.rawValue }
    }

    var usesHDRLyricHighlights: Bool {
        get { hdrLyricHighlights ?? false }
        set { hdrLyricHighlights = newValue }
    }

    var usesWordLift: Bool {
        get { lyricWordLift ?? true }
        set { if newValue != usesWordLift { lyricWordLift = newValue ? nil : false } }
    }

    var wordLiftStyle: InkStyle {
        get { lyricWordLift == true ? .codex : .antigravity }
        set { lyricWordLift = newValue == .codex ? true : nil }
    }

    var usesLyricDispersion: Bool {
        get { lyricDispersion ?? true }
        set { if newValue != usesLyricDispersion { lyricDispersion = newValue ? nil : false } }
    }

    var dispersionStyle: InkStyle {
        get { lyricDispersion == true ? .codex : .antigravity }
        set { lyricDispersion = newValue == .codex ? true : nil }
    }

    var usesWordGlow: Bool {
        get { lyricWordGlow ?? true }
        set { if newValue != usesWordGlow { lyricWordGlow = newValue ? nil : false } }
    }

    var wordGlowStyle: InkStyle {
        get { lyricWordGlow == true ? .codex : .antigravity }
        set { lyricWordGlow = newValue == .codex ? true : nil }
    }

    var usesDistanceBlur: Bool {
        get { lyricDistanceBlur ?? true }
        set { if newValue != usesDistanceBlur { lyricDistanceBlur = newValue ? nil : false } }
    }

    var distanceBlurLevel: BlurLevel {
        get { lyricDistanceBlur == true ? .low : .high }
        set { lyricDistanceBlur = newValue == .low ? true : nil }
    }

    var distanceBlurScale: CGFloat {
        guard usesDistanceBlur else { return 0 }
        return distanceBlurLevel == .low ? 0.5 : 1
    }

    var usesSystemGlassBorder: Bool {
        get { systemGlassBorder ?? false }
        set { systemGlassBorder = newValue }
    }

    var tintsBorderFromCover: Bool {
        get { coverTintedBorder ?? false }
        set { coverTintedBorder = newValue }
    }

    var borderIntensity: Double {
        get { Self.bounded(savedBorderIntensity ?? 0.12, in: 0...1, fallback: 0.12) }
        set { savedBorderIntensity = Self.bounded(newValue, in: 0...1, fallback: 0.12) }
    }

    var compactGlowSpeed: Double {
        get { Self.bounded(savedCompactGlowSpeed ?? 1, in: Self.glowSpeedRange, fallback: 1) }
        set { savedCompactGlowSpeed = Self.bounded(newValue, in: Self.glowSpeedRange, fallback: 1) }
    }

    var expandedGlowSpeed: Double {
        get { Self.bounded(savedExpandedGlowSpeed ?? 1, in: Self.glowSpeedRange, fallback: 1) }
        set { savedExpandedGlowSpeed = Self.bounded(newValue, in: Self.glowSpeedRange, fallback: 1) }
    }

    func textShadow(dark: Bool) -> Double {
        shadow * (dark || !reducesLightTextShadow ? 1 : 0.45)
    }

    var compactHeight: Double {
        get { Self.bounded(savedCompactHeight ?? 84, in: Self.compactHeightRange, fallback: 84) }
        set { savedCompactHeight = Self.bounded(newValue, in: Self.compactHeightRange, fallback: 84) }
    }

    var notchlessHeight: Double {
        get { Self.bounded(savedNotchlessHeight ?? 48, in: Self.notchlessHeightRange, fallback: 48) }
        set { savedNotchlessHeight = Self.bounded(newValue, in: Self.notchlessHeightRange, fallback: 48) }
    }

    var notchlessButtonOffset: Double {
        get { Self.bounded(savedNotchlessButtonOffset ?? Self.defaultNotchlessButtonOffset,
                           in: Self.notchlessButtonOffsetRange, fallback: Self.defaultNotchlessButtonOffset) }
        set { savedNotchlessButtonOffset = Self.bounded(newValue, in: Self.notchlessButtonOffsetRange,
                                                      fallback: Self.defaultNotchlessButtonOffset) }
    }

    var compactCameraOffset: Double {
        get { Self.bounded(savedCompactCameraOffset ?? 0, in: Self.compactCameraOffsetRange, fallback: 0) }
        set { savedCompactCameraOffset = Self.bounded(newValue, in: Self.compactCameraOffsetRange, fallback: 0) }
    }

    func compactLayout(for screen: LyricScreenLayout, rowHeight: CGFloat, textRowHeight: CGFloat, fontPointSize: CGFloat)
        -> (height: CGFloat, bottomPadding: CGFloat, minimumOffset: Double, textCeiling: CGFloat?) {
        let cameraHeight = screen.camera.height
        let naturalHeight = cameraHeight + verticalPadding * 2 + rowHeight * 2 + lineSpacing
        let extraFirstRow = max(0, firstLineExtraSize - 1) * rowHeight / fontPointSize
        if screen.notchless {
            // The separate button window can overlap these noninteractive rows.
            // Keep the full line width and bottom inset even at zero offset.
            let rows = max(naturalHeight + extraFirstRow, notchlessHeight, screen.menuHeight + 24)
            let bottomPadding = (rows - 2 * rowHeight - lineSpacing) / 2
            return (rows + notchlessButtonOffset, bottomPadding, 0, nil)
        }
        let baseHeight = max(naturalHeight + extraFirstRow, compactHeight)
        let firstLineScale = 1 + firstLineExtraSize / fontPointSize
        let textHeight = max(rowHeight - 5, textRowHeight) + textRowHeight * firstLineScale + lineSpacing
        let roomAboveText = (baseHeight - cameraHeight - textHeight) / 2
        let minimumOffset = max(Self.compactCameraOffsetRange.lowerBound, ceil(-max(0, roomAboveText - 1)))
        let offset = max(compactCameraOffset, minimumOffset)
        let height = CGFloat(baseHeight + offset)
        // An unchanged bottom inset moves the lyrics and the bottom edge by the same distance.
        let bottomPadding = CGFloat(verticalPadding + (baseHeight - naturalHeight) / 2)
        let textCeiling = offset < 0 ? height - cameraHeight - 1 : nil
        return (height, bottomPadding, minimumOffset, textCeiling)
    }

    var expandedWidth: Double {
        get { Self.bounded(savedExpandedWidth ?? 420, in: Self.expandedWidthRange, fallback: 420) }
        set { savedExpandedWidth = Self.bounded(newValue, in: Self.expandedWidthRange, fallback: 420) }
    }

    var expandedHeight: Double {
        get { Self.bounded(savedExpandedHeight ?? 682, in: Self.expandedHeightRange, fallback: 682) }
        set { savedExpandedHeight = Self.bounded(newValue, in: Self.expandedHeightRange, fallback: 682) }
    }

    var firstLineExtraSize: Double {
        get { Self.bounded(savedFirstLineExtraSize ?? 1, in: Self.firstLineExtraSizeRange, fallback: 1) }
        set { savedFirstLineExtraSize = Self.bounded(newValue, in: Self.firstLineExtraSizeRange, fallback: 1) }
    }

    var translationOpacity: Double {
        get {
            Self.bounded(contextualOpacity ?? Self.defaultTranslationOpacity,
                         in: Self.translationOpacityRange, fallback: Self.defaultTranslationOpacity)
        }
        set {
            contextualOpacity = Self.bounded(newValue, in: Self.translationOpacityRange,
                                              fallback: Self.defaultTranslationOpacity)
        }
    }

    var compactTranslationColor: CompactTranslationColor {
        get { savedCompactTranslationColor ?? .artist }
        set { savedCompactTranslationColor = newValue }
    }

    static func load(from defaults: UserDefaults) -> Self {
        var options = defaults.data(forKey: "music.notchLyrics.options").flatMap {
            try? JSONDecoder().decode(Self.self, from: $0)
        } ?? Self()
        options.width = bounded(options.width, in: compactWidthRange, fallback: 196)
        options.fontSize = bounded(options.fontSize, in: 10...20, fallback: 11.5)
        options.verticalPadding = bounded(options.verticalPadding, in: 1...12, fallback: 3)
        options.lineSpacing = bounded(options.lineSpacing, in: 0...10, fallback: defaultLineSpacing)
        options.shadow = bounded(options.shadow, in: 0...1, fallback: 0.6)
        if ![400, 500, 600, 700, 800].contains(options.fontWeight) { options.fontWeight = 700 }
        if !["System", "Light", "Dark"].contains(options.theme) { options.theme = "System" }
        let migrationKey = "music.notchLyrics.migratedToLocalPanel"
        if !defaults.bool(forKey: migrationKey) {
            if defaults.object(forKey: "music.notchLyrics") as? Bool == false, options.enabled {
                options.enabled = false
                options.save(to: defaults)
            }
            defaults.set(true, forKey: migrationKey)
        }
        let lineSpacingMigrationKey = "music.notchLyrics.adjustedCompactLineSpacing"
        if !defaults.bool(forKey: lineSpacingMigrationKey) {
            if options.lineSpacing == 2 {
                options.lineSpacing = defaultLineSpacing
                options.save(to: defaults)
            }
            defaults.set(true, forKey: lineSpacingMigrationKey)
        }
        return options
    }

    func save(to defaults: UserDefaults) {
        if let data = try? JSONEncoder().encode(self) {
            defaults.set(data, forKey: "music.notchLyrics.options")
        }
    }

    private static func bounded(_ value: Double, in range: ClosedRange<Double>, fallback: Double) -> Double {
        value.isFinite ? min(range.upperBound, max(range.lowerBound, value)) : fallback
    }
}
