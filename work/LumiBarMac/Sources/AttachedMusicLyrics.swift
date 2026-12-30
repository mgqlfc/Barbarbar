import AppKit
import CoreText
import SwiftUI

private extension LyricScreenLayout {
    var cameraCornerRadius: CGFloat {
        let frame = cameraDisplayFrame
        return hasCapsule ? frame.height / 2 : min(7, frame.width / 2, frame.height)
    }
}

/// The preview draws the silhouette itself. The live panel only draws its soft shadow.
struct LyricCameraSilhouette: View {
    let placement: LyricScreenLayout

    var body: some View {
        let frame = placement.cameraDisplayFrame
        if !placement.notchless {
            let radius = placement.cameraCornerRadius
            let top = placement.hasCapsule ? radius : 0
            UnevenRoundedRectangle(topLeadingRadius: top, bottomLeadingRadius: radius,
                                   bottomTrailingRadius: radius, topTrailingRadius: top, style: .circular)
                .fill(.black)
                .frame(width: frame.width, height: frame.height)
                .offset(x: frame.midX, y: frame.minY)
        }
    }
}

struct LyricCameraShadow: View {
    let placement: LyricScreenLayout
    @Environment(\.colorScheme) private var scheme

    // A fixed 2x texture keeps the same point distances on both display scales.
    // The camera frame, including its top inset, identifies the screen geometry.
    private static let scale: CGFloat = 2
    private static let reach: CGFloat = 54
    private static let textures = NSCache<NSValue, CGImage>()

    var body: some View {
        if !placement.notchless, let image = shadowTexture() {
            Image(decorative: image, scale: Self.scale)
                .fixedSize()
                .opacity(scheme == .dark ? 0.30 : 0.075)
                .offset(x: placement.cameraDisplayFrame.midX)
                .allowsHitTesting(false)
                .accessibilityHidden(true)
        }
    }

    private func shadowTexture() -> CGImage? {
        let frame = placement.cameraDisplayFrame
        let key = NSValue(rect: frame)
        if let cached = Self.textures.object(forKey: key) { return cached }

        let scale = Self.scale
        let width = Int(ceil(frame.width / 2 + Self.reach) * 2 * scale)
        let height = Int(ceil(frame.maxY + Self.reach) * scale)
        guard let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                      bytesPerRow: width * 4, space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let pixels = context.data?.bindMemory(to: UInt8.self, capacity: width * height * 4) else { return nil }
        pixels.initialize(repeating: 0, count: width * height * 4)

        // A capsule is a line segment plus a radius. A notch extends the same
        // construction up to the screen edge. Use one falloff for every normal.
        let radius = placement.cameraCornerRadius
        let halfSpan = frame.width / 2 - radius
        let lower = frame.maxY - radius
        let upper = placement.hasCapsule ? lower : 0
        for row in 0..<height {
            let y = (CGFloat(row) + 0.5) / scale
            let dy = max(0, upper - y, y - lower)
            for column in 0..<width {
                let x = (CGFloat(column) + 0.5 - CGFloat(width) / 2) / scale
                let dx = max(0, abs(x) - halfSpan)
                let distance = max(0, sqrt(dx * dx + dy * dy) - radius)
                let t = min(1, distance / Self.reach)
                // Fade to zero with zero slope, including the very last pixel.
                let alpha = (1 - t) * (1 - t) * (1 + t)
                pixels[(row * width + column) * 4 + 3] = UInt8((255 * alpha).rounded())
            }
        }
        guard let image = context.makeImage() else { return nil }
        Self.textures.setObject(image, forKey: key)
        return image
    }
}

struct AttachedLyricsBackdrop: View {
    let music: MusicModel
    let appearance: AppearanceModel
    let placement: LyricScreenLayout

    var body: some View {
        MusicView(model: music, appearance: appearance, surface: .attachedBackdrop, toggle: {})
            .overlay(alignment: .top) { LyricCameraShadow(placement: placement) }
    }
}

@MainActor @Observable
final class AttachedLyricsHeader {
    enum Item: Hashable {
        case trigger, options, offsetDown, offsetUp, player, source

        var offsetDelta: Double? {
            switch self {
            case .offsetDown: -0.2
            case .offsetUp: 0.2
            default: nil
            }
        }

        func offsetHint(at offset: Double) -> String? {
            guard let delta = offsetDelta else { return nil }
            return "时移\(delta < 0 ? "减" : "加") 0.2 秒（目前 \(AttachedLyricsHeader.offsetLabel(offset))）"
        }
    }

    private static let restingOpacity = 0.62
    private static let hoveredOpacity = 0.88
    private static let restingTint = labelTint(opacity: restingOpacity)
    private static let hoveredTint = labelTint(opacity: hoveredOpacity)

    var notchless = false
    var hovered: Item?
    var pressed: Item?
    @ObservationIgnored var sourceBounds: [Item: CGRect] = [:]

    nonisolated static func offsetLabel(_ offset: Double) -> String {
        offset.formatted(.number.precision(.fractionLength(0...1)).sign(strategy: .always(includingZero: false))) + " 秒"
    }

    static func coverColor(music: MusicModel, dark: Bool) -> NSColor? {
        guard music.lyricLighting.styled(dark: dark).tint, music.notchLyrics.styled(dark: dark).useCoverColors,
              music.artwork != nil, let cover = music.lyricPalette(dark: dark).colors.first else { return nil }
        return NSColor(cover).usingColorSpace(.sRGB)
    }

    func tint(for item: Item, cover: NSColor?) -> NSColor {
        let highlighted = hovered == item
        guard let cover else { return highlighted ? Self.hoveredTint : Self.restingTint }
        return Self.labelTint(opacity: highlighted ? Self.hoveredOpacity : Self.restingOpacity, cover: cover)
    }

    func backgroundOpacity(for item: Item) -> Double {
        guard hovered == item else { return 0 }
        return pressed == item ? 0.17 : 0.08
    }

    static func lyricSource(for music: MusicModel) -> String {
        guard !music.lyricsLoading, !music.lyrics.isEmpty,
              let provider = lyricProvider(for: music) else { return music.lyricsCaption }
        return provider
    }

    static func lyricSourceHint(for music: MusicModel) -> String {
        if music.lyricsLoading && music.activeLyricCandidateID == nil { return "歌词来源 · 查找歌词中" }
        guard !music.lyrics.isEmpty else { return "歌词来源 · \(music.lyricsCaption)" }

        let original = lyricProvider(for: music) ?? "未标明"
        let translation: String
        if let source = music.activeLyricTranslationSource {
            translation = "\(source.title)（补入）"
        } else if music.lyrics.contains(where: { $0.translation?.isEmpty == false }) {
            translation = original
        } else {
            translation = "暂无译文"
        }
        return "歌词来源 · \(original)\n译文来源 · \(translation)"
    }

    private static func lyricProvider(for music: MusicModel) -> String? {
        let provider = music.lyricsProvider?.trimmingCharacters(in: .whitespacesAndNewlines)
        return provider?.isEmpty == false ? provider : nil
    }

    private static func labelTint(opacity: Double, cover: NSColor? = nil) -> NSColor {
        NSColor(name: nil) { appearance in
            var color = NSColor.labelColor
            appearance.performAsCurrentDrawingAppearance {
                let ink = if let cover {
                    NSColor.labelColor.blended(withFraction: 0.36, of: cover) ?? .labelColor
                } else {
                    NSColor.labelColor
                }
                color = ink.withAlphaComponent(opacity)
            }
            return color
        }
    }
}

struct AttachedLyricsSources: View {
    private nonisolated static let sourceSpace = "lyrics-header-sources"

    let music: MusicModel
    let appearance: AppearanceModel
    let header: AttachedLyricsHeader
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private func ink(for item: AttachedLyricsHeader.Item) -> Color {
        let cover = AttachedLyricsHeader.coverColor(music: music, dark: scheme == .dark)
        return Color(nsColor: header.tint(for: item, cover: cover))
    }

    var body: some View {
        if let track = music.track {
            let layout = header.notchless ? AnyLayout(HStackLayout(spacing: 0))
                : AnyLayout(VStackLayout(alignment: .trailing, spacing: 0))
            layout {
                sourceLine(track.player.name, item: .player)
                if header.notchless { Text("·").font(.system(size: 10)).foregroundStyle(ink(for: .source)) }
                sourceLine(AttachedLyricsHeader.lyricSource(for: music), item: .source)
            }
            .lineLimit(1)
            .minimumScaleFactor(0.8)
            // Align the source labels' visible letterforms with the neighboring symbols.
            .padding(.top, header.notchless ? 0 : 1.5)
            .accessibilityElement(children: .combine)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .trailing)
            .coordinateSpace(name: Self.sourceSpace)
        }
    }

    private func sourceLine(_ title: String, item: AttachedLyricsHeader.Item) -> some View {
        appearance.styledText(title, size: 9.5)
            .foregroundStyle(ink(for: item))
            .padding(.horizontal, 4)
            .background { keyBackground(item, radius: 4) }
            .onGeometryChange(for: CGRect.self, of: { $0.frame(in: .named(Self.sourceSpace)) }) { bounds in
                header.sourceBounds[item] = bounds
            }
    }

    private func keyBackground(_ item: AttachedLyricsHeader.Item, radius: CGFloat) -> some View {
        RoundedRectangle(cornerRadius: radius).fill(.primary.opacity(header.backgroundOpacity(for: item)))
            .animation(appearance.animation && !reduceMotion ? .easeOut(duration: 0.13) : nil,
                       value: header.backgroundOpacity(for: item))
    }
}

extension LyricDaylight {
    @MainActor
    init?(music: MusicModel, dark: Bool, primary: Color? = nil, secondary: Color? = nil) {
        guard !dark else { return nil }
        guard music.artwork != nil else { self.init(); return }
        let palette = music.lyricPalette(dark: false)
        guard palette != .neutral else { self.init(); return }
        func pigment(_ color: Color?) -> CGColor? {
            color.flatMap { NSColor($0).usingColorSpace(.sRGB)?.cgColor }
        }
        self.init(cover: pigment(primary ?? palette.colors.first),
                  secondary: pigment(secondary ?? palette.colors.dropFirst().first))
    }
}

struct AttachedLyricsStyle {
    static let adjacentOpacity = 0.70

    let font: NSFont
    let chineseFont: NSFont
    let translationFont: NSFont
    let translationChineseFont: NSFont
    let original: NSColor
    let unsung: NSColor
    let sung: NSColor
    let translation: NSColor
    let shadow: Double
    let options: NotchLyricsOptions
    let hdr: Bool
    let daylight: LyricDaylight?

    @MainActor
    init(music: MusicModel, appearance: AppearanceModel, dark: Bool) {
        options = music.notchLyrics.styled(dark: dark)
        var light = LyricDaylight(music: music, dark: dark)
        if !dark, options.usesWordGlow, options.wordGlowStyle == .antigravity {
            let settings = music.lyricLighting.styled(dark: false)
            let moving = settings.tint && settings.animates && appearance.animation
                && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
            let rate = moving ? settings.speed / max(music.track?.playbackRate ?? 1, 0.1) : 0
            let phase = moving ? music.expandedLyricGlowTime(dark: false) : 0
            let position = music.track?.presentationPosition(at: .now) ?? 0
            light?.mist = LyricMist(phaseAtZero: phase - position * rate, rate: rate,
                                    saturation: settings.saturation)
        }
        daylight = light
        let neutral: CGFloat = dark ? 1 : 0.03
        hdr = dark && options.usesHDRLyricHighlights
        let ink = NSColor(srgbRed: neutral, green: neutral, blue: neutral, alpha: 1)
        original = ink.withAlphaComponent(0.72)
        unsung = original.withAlphaComponent(original.alphaComponent * Self.adjacentOpacity)
        sung = ink
        let accent = options.useCoverColors ? music.lyricPalette(dark: dark).translationAccent : nil
        let translated = accent.flatMap(CoverPalette.vividColor).map { CoverPalette.companionInk($0, dark: dark) } ?? ink
        translation = translated.withAlphaComponent(original.alphaComponent * options.translationOpacity)
        shadow = options.textShadow(dark: dark)
        let typography = LyricTypography(options: options, appearance: appearance)
        let size = appearance.lyricsSize
        (font, chineseFont) = typography.fonts(size: size)
        (translationFont, translationChineseFont) = typography.fonts(size: size * 0.61, weight: .medium)
    }

    func translationInk(sungFraction: Double) -> NSColor {
        translation.withAlphaComponent(translation.alphaComponent + 0.085 * sungFraction)
    }

}

struct LyricTypography: Equatable {
    private let westernFamily: String?
    private let chineseFamily: String?
    private let weight: NSFont.Weight

    @MainActor
    init(options: NotchLyricsOptions, appearance: AppearanceModel) {
        westernFamily = options.westernFontFamily.isEmpty ? appearance.fontFamily(forChinese: false) : options.westernFontFamily
        chineseFamily = options.chineseFontFamily.isEmpty ? appearance.fontFamily(forChinese: true) : options.chineseFontFamily
        weight = switch options.fontWeight {
        case ...400: .regular
        case ...500: .medium
        case ...600: .semibold
        case ...700: .bold
        default: .heavy
        }
    }

    @MainActor
    func fonts(size: CGFloat, weight override: NSFont.Weight? = nil) -> (western: NSFont, chinese: NSFont) {
        let weight = override ?? weight
        return (Self.font(size: size, weight: weight, family: westernFamily),
                Self.font(size: size, weight: weight, family: chineseFamily))
    }

    @MainActor
    private static func font(size: CGFloat, weight: NSFont.Weight, family: String?) -> NSFont {
        let system = NSFont.systemFont(ofSize: size, weight: weight)
        guard let family else { return system }
        let selected = NSFont(name: family, size: size)
        let requestedWeight = NSFontManager.shared.weight(of: system)
        return NSFontManager.shared.font(withFamily: selected?.familyName ?? family, traits: [],
                                         weight: requestedWeight, size: size) ?? selected ?? system
    }

    static func attributedText(_ text: String, westernFont: NSFont, chineseFont: NSFont?) -> NSAttributedString {
        let attributes: [NSAttributedString.Key: Any] = [
            .font: westernFont, NSAttributedString.Key(kCTForegroundColorFromContextAttributeName as String): true
        ]
        guard let chineseFont, chineseFont != westernFont else {
            return NSAttributedString(string: text, attributes: attributes)
        }
        let result = NSMutableAttributedString(string: text, attributes: attributes)
        var start = 0
        for (run, isChinese) in AppearanceModel.scriptRuns(text) {
            let count = run.utf16.count
            if isChinese { result.addAttribute(.font, value: chineseFont, range: NSRange(location: start, length: count)) }
            start += count
        }
        return result
    }
}

struct ExpandedLyricFocus: Sendable {
    static let contentSpace = "lyrics-content"
    static let viewportSpace = "lyrics-viewport"
    static let rowsSpace = "lyrics-rows"
    let centerY: CGFloat?
    let animated: Bool
    var browsing = false
    var gap: CGFloat = 0

    // Medium at 26 pt. These samples are 76 points apart in the reference
    // layout. Keep that distance fixed when translations or wrapping change.
    private static let samples: [CGFloat] = [0, 0.68, 1.50, 2.26, 3, 3.56, 4.08, 4.60]

    func radius(at y: CGFloat?, fontSize: CGFloat) -> CGFloat {
        guard let centerY, let y, centerY.isFinite, y.isFinite else { return 0 }
        return Self.radius(distance: abs(y - centerY), fontSize: fontSize)
    }

    // During manual browsing the viewport moves over a stationary stack.
    // Keep the complete original + translation clear while it straddles the
    // middle. The adjacent row is already back on the usual blur curve.
    static func readingRadius(center: CGFloat, height: CGFloat, gap: CGFloat, fontSize: CGFloat) -> CGFloat {
        let half = max(1, (height + gap) / 2)
        let distance = abs(center - height / 2)
        let gain = lyricSmoothStep((distance - half) / half)
        return gain * radius(distance: distance, fontSize: fontSize)
    }

    private static func radius(distance: CGFloat, fontSize: CGFloat) -> CGFloat {
        let position = min(distance / 76, CGFloat(Self.samples.count - 1))
        let lower = min(Int(position), Self.samples.count - 2)
        let base = Self.samples[lower]
        let radius = base + (Self.samples[lower + 1] - base) * (position - CGFloat(lower))
        return radius * min(1, fontSize / 26)
    }
}

struct AttachedLyricRow: View {
    static let releaseDuration = 0.36

    let line: Lyric
    let track: Track
    let offset: Double
    let calibration: Double
    let width: CGFloat
    let style: AttachedLyricsStyle
    let lyricFocus: ExpandedLyricFocus
    let active: Bool
    let releaseStart: Double?
    let frozen: Bool
    let lightStart: Double
    let lightRelease: Double?
    @ViewState private var originalLayout = AttachedLyricLayoutCache()
    @ViewState private var translationLayout = AttachedLyricLayoutCache()
    @ViewState private var centerY: CGFloat?

    var body: some View {
        let original = originalLayout.drawing(text: line.text, words: line.words, font: style.font, width: width,
                                              balances: style.options.splitLongLines, chineseFont: style.chineseFont)
        let translated = (style.options.showTranslation ? line.translation : nil).flatMap { text in
            text.isEmpty ? nil : translationLayout.drawing(text: text, words: [], font: style.translationFont,
                                                            width: width, balances: style.options.splitLongLines,
                                                            chineseFont: style.translationChineseFont)
        }
        let showsHighlight = active || releaseStart != nil
        let tracksWords = showsHighlight && style.options.karaoke && original.hasWordTiming
        let leaving = !active && releaseStart != nil
        let lighting = LyricInkOptions(style.options, motion: lyricFocus.animated, playing: track.playing && !frozen,
                                       daylight: style.daylight)
        let timed = style.options.karaoke && original.hasWordTiming
        let trails = lighting.hasTrailingLight
        let lightClock = lighting.needsLineClock && (active || (trails && lightRelease != nil)
            || (leaving && (lighting.glow == .codex || lighting.summerShadow)))
            && (!timed || trails)
        let samplesPosition = tracksWords || leaving || lightClock
        let moving: Bool = {
            guard samplesPosition && track.playing && !frozen else { return false }
            if leaving || !active { return true }
            let now = track.lyricPosition(offset: calibration + offset)
            return timed ? now < original.effectEnd : lighting.animatesLine(at: now - lightStart)
        }()

        let browsingScale = lyricFocus.browsing ? style.options.distanceBlurScale : 0
        let typeSize = style.font.pointSize, gap = lyricFocus.gap
        // Keep the Canvas and its layout alive when the singing row changes.
        return TimelineView(.animation(paused: !moving)) { tick in
            let playhead = samplesPosition ? track.lyricPosition(at: moving ? tick.date : .now,
                                                               offset: calibration + offset, frozen: frozen) : nil
            // Hold the sung edge at the handoff while its light fades. The
            // slower scroll clock must never rewind the spring or relight it.
            let position = tracksWords ? playhead.map { min($0, releaseStart ?? $0) } : nil
            let highlight = if let releaseStart, let playhead {
                Self.releasedHighlight(elapsed: playhead - releaseStart)
            } else {
                active ? 1.0 : 0
            }
            let cue = lightClock ? playhead.map { LyricLightCue(time: $0, start: lightStart, release: lightRelease, timed: timed) } : nil
            let sungInk = tracksWords ? releasing(style.sung, fraction: highlight) : style.original
            let remainingInk = tracksWords ? releasing(style.unsung, fraction: highlight) : nil
            let translationProgress = (position.map { original.sungFraction(at: $0) } ?? 1) * highlight
            VStack(alignment: .leading, spacing: 4) {
                row(original, color: sungInk, unsung: remainingInk, focus: position,
                    fullLineHighlight: showsHighlight && !tracksWords, highlightOpacity: highlight, cue: cue)
                if let translated {
                    row(translated, color: style.translationInk(sungFraction: translationProgress))
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        // Reading follows the clip directly, without relaying every wheel
        // delta through the playback timeline or animating an old radius.
        .visualEffect { display, proxy in
            let center = browsingScale > 0 ? proxy.bounds(of: .named(ExpandedLyricFocus.viewportSpace))?.midY : nil
            let rows = center == nil ? nil : proxy.bounds(of: .named(ExpandedLyricFocus.rowsSpace))
            let radius = center.map { y in
                let focus = min(rows?.maxY ?? y, max(rows?.minY ?? y, y))
                return ExpandedLyricFocus.readingRadius(center: focus, height: proxy.size.height,
                                                        gap: gap, fontSize: typeSize)
            } ?? 0
            return display.blur(radius: radius * browsingScale)
        }
        // Automatic follow uses a stable position in content coordinates.
        .onGeometryChange(for: CGFloat.self) { proxy in
            proxy.frame(in: .named(ExpandedLyricFocus.contentSpace)).midY
        } action: { centerY = $0 }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel([line.text, style.options.showTranslation ? line.translation : nil].compactMap { $0 }.joined(separator: "\n"))
    }

    static func releasedHighlight(elapsed: Double) -> Double {
        let progress = min(1, max(0, elapsed / releaseDuration))
        return 1 - progress * progress * (3 - 2 * progress)
    }

    private func releasing(_ ink: NSColor, fraction: Double) -> NSColor {
        guard fraction < 1, releaseStart != nil else { return ink }
        return style.original.blended(withFraction: fraction, of: ink) ?? style.original
    }

    private func row(_ drawing: AttachedLyricDrawing, color: NSColor, unsung: NSColor? = nil,
                     focus: Double? = nil, fullLineHighlight: Bool = false,
                     highlightOpacity: Double = 1, cue: LyricLightCue? = nil) -> some View {
        let radius = active || lyricFocus.browsing ? 0
            : lyricFocus.radius(at: centerY, fontSize: style.font.pointSize) * style.options.distanceBlurScale
        var effects = (fullLineHighlight || focus != nil || cue != nil)
            ? LyricInkOptions(style.options, motion: lyricFocus.animated, playing: track.playing && !frozen,
                              daylight: style.daylight) : nil
        effects?.cue = cue
        let transition = Animation.timingCurve(1.0 / 3, 0, 2.0 / 3, 1, duration: active ? 0.15 : 0.68)
        return LyricInkCanvas(drawing: drawing, color: color, unsung: unsung, position: focus,
                              shadow: style.shadow, highlightOpacity: highlightOpacity, effects: effects)
        .animation(lyricFocus.animated && !lyricFocus.browsing ? transition : nil) { canvas in
            canvas.blur(radius: radius)
        }
        .overlay {
            if style.hdr, highlightOpacity > 0, fullLineHighlight || focus.map({ drawing.sungFraction(at: $0) > 0 }) == true {
                let inset = drawing.inkInset(effects)
                let size = CGSize(width: width + inset * 2, height: drawing.height + inset * 2)
                ExpandedHDRLyricInk(drawing: drawing, size: size, color: style.sung, position: focus,
                                    brightness: style.options.hdrBrightness, effects: effects, strength: highlightOpacity)
                    .frame(width: size.width, height: size.height)
                    .padding(-inset)
                    .opacity(highlightOpacity)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
            }
        }
        .accessibilityHidden(true)
    }
}

@MainActor
private final class AttachedLyricLayoutCache {
    private struct Shaping: Equatable {
        let text: String
        let words: [Lyric.Word]
        let font: NSFont
        let width: CGFloat
        let balances: Bool
        let chineseFont: NSFont?
    }

    // Only the latest layout for this row is retained. Changing the playhead or ink does not reshape the text.
    private var latest: (shaping: Shaping, drawing: AttachedLyricDrawing)?

    func drawing(text: String, words: [Lyric.Word], font: NSFont, width: CGFloat,
                 balances: Bool, chineseFont: NSFont?) -> AttachedLyricDrawing {
        let shaping = Shaping(text: text, words: words, font: font, width: width,
                              balances: balances, chineseFont: chineseFont)
        if let latest, latest.shaping == shaping { return latest.drawing }
        let drawing = AttachedLyricDrawing(text: text, words: words, font: font, width: width,
                                           balances: balances, chineseFont: chineseFont)
        latest = (shaping, drawing)
        return drawing
    }
}

/// Keep the full light field inside the backing surface. Negative padding gives
/// the parent exactly the original line box, including when a lyric wraps.
struct LyricInkCanvas: View {
    let drawing: AttachedLyricDrawing
    let color: NSColor
    let unsung: NSColor?
    let position: Double?
    let shadow: Double
    let highlightOpacity: Double
    let effects: LyricInkOptions?

    var body: some View {
        let space = LyricInkTexture.lightOutset(size: drawing.pointSize, style: effects?.glow,
                                               ink: drawing.inkInset(effects) > 0, daylight: effects?.daylight != nil)
        Canvas { context, _ in
            context.withCGContext { cg in
                cg.translateBy(x: space.width, y: space.height)
                drawing.draw(in: cg, height: drawing.height, color: color, unsung: unsung, position: position,
                             shadow: shadow, highlightOpacity: highlightOpacity, effects: effects)
            }
        }
        .frame(height: drawing.height + 2 * space.height)
        .padding(.vertical, -space.height)
        .padding(.horizontal, -space.width)
        .allowsHitTesting(false)
    }
}

struct AttachedLyricDrawing {
    private struct Fragment {
        let line: CTLine
        let ascent: CGFloat
        let height: CGFloat
        let slices: [LyricWordSlice]
        let effects: LyricInkLine
    }

    private let fragments: [Fragment]
    let height: CGFloat
    let pointSize: CGFloat
    var firstBaseline: CGFloat { fragments.first?.ascent ?? 0 }
    let effectEnd: Double
    var hasWordTiming: Bool { fragments.contains { !$0.slices.isEmpty } }

    // Accents can cross the typographic ascender as a glyph rises. Give
    // the sung mask and both brightness passes the same extra drawing room.
    func inkInset(_ effects: LyricInkOptions?) -> CGFloat {
        guard let effects, effects.lift != nil || effects.dispersion != nil else { return 0 }
        return LyricInkTexture.inkOutset(size: pointSize)
    }

    func sungFraction(at position: Double) -> Double {
        var sung = 0.0
        var total = 0.0
        for fragment in fragments {
            for slice in fragment.slices {
                total += slice.width
                sung += slice.width * slice.fraction(at: position)
            }
        }
        return total > 0 ? sung / total : 0
    }

    init(text: String, words: [Lyric.Word], font: NSFont, width: CGFloat, balances: Bool,
         chineseFont: NSFont? = nil) {
        pointSize = font.pointSize
        let source = words.isEmpty ? text : words.map(\.text).joined()
        // Flatten line breaks without changing their UTF-16 length before remapping the word ranges.
        let prepared = LyricDisplayText(source.components(separatedBy: .newlines).joined(separator: " "))
        let display = prepared.string
        let marked = LyricTypography.attributedText(display, westernFont: font, chineseFont: chineseFont)
        let typesetter = CTTypesetterCreateWithAttributedString(marked)
        let whole = CTLineCreateWithAttributedString(marked)
        let fullWidth = CTLineGetTypographicBounds(whole, nil, nil, nil)
        let ranges: [NSRange]
        if fullWidth <= width {
            ranges = [.init(location: 0, length: marked.length)]
        } else if balances, let balanced = NotchLyricBreaks.ranges(for: display, using: typesetter, width: width, fullWidth: fullWidth) {
            ranges = balanced
        } else {
            var wrapped: [NSRange] = []
            var start = 0
            while start < marked.length {
                let length = max(1, CTTypesetterSuggestLineBreak(typesetter, start, width))
                let end = min(marked.length, start + length)
                wrapped.append(.init(location: start, length: end - start))
                start = end
            }
            ranges = wrapped
        }

        let timedWords = prepared.timedWords(words)
        fragments = ranges.map { range in
            let line = CTTypesetterCreateLine(typesetter, CFRange(location: range.location, length: range.length))
            var ascent: CGFloat = 0
            var descent: CGFloat = 0
            let lineWidth = CTLineGetTypographicBounds(line, &ascent, &descent, nil)
            let baseline = max(font.ascender, ascent)
            let lineHeight = ceil(baseline + max(-font.descender, descent)) + 2
            let slices = LyricWordSlice.make(timedWords, line: line, range: range, width: lineWidth)
            return Fragment(line: line, ascent: baseline, height: lineHeight, slices: slices,
                            effects: LyricInkLine(line, text: display, size: font.pointSize))
        }
        effectEnd = fragments.lazy.flatMap(\.slices).map { $0.time + $0.duration }.max().map { $0 + 1 } ?? 0
        height = max(1, fragments.reduce(0) { $0 + $1.height })
    }

    func draw(in context: CGContext, height: CGFloat, color: NSColor, unsung: NSColor?, position: Double?,
              shadow: Double, highlightOpacity: Double = 1, effects: LyricInkOptions? = nil) {
        context.saveGState()
        context.translateBy(x: 0, y: height)
        context.scaleBy(x: 1, y: -1)
        let highlight = color.withAlphaComponent(color.alphaComponent * highlightOpacity)
        paint(in: context, base: color.cgColor, unsung: unsung?.cgColor, ink: highlight.cgColor,
              position: position, shadow: shadow, effects: effects, strength: highlightOpacity)
        context.restoreGState()
    }

    func drawSung(in context: CGContext, ink: CGColor, at position: Double?,
                  effects: LyricInkOptions? = nil, strength: Double = 1) {
        paint(in: context, base: nil, unsung: nil, ink: ink, position: position, shadow: 0,
              effects: effects, strength: strength)
    }

    private func paint(in context: CGContext, base: CGColor?, unsung: CGColor?, ink: CGColor,
                       position: Double?, shadow: Double, effects: LyricInkOptions?, strength: Double) {
        var y = height
        let inset = inkInset(effects)
        for fragment in fragments {
            let baseline = y - fragment.ascent
            y -= fragment.height
            let clips = position.map { time in
                fragment.slices.compactMap { $0.clip(at: time, y: y - baseline - inset, height: fragment.height + 2 * inset) }
            }
            let frame = effects.flatMap {
                // The tail can contain light only. Never bring back
                // the sung foreground or a new whole-line effect on a timed cue.
                let tailTime = strength == 0 && $0.cue?.timed == true ? $0.cue?.release : nil
                return fragment.effects.frame(slices: fragment.slices, position: position ?? tailTime, options: $0,
                                       compact: false, opacity: strength)
            }
            context.saveGState()
            context.translateBy(x: 0, y: baseline)
            let paper = position != nil && !fragment.slices.isEmpty ? unsung ?? base : base
            // Fragments draw in reading order, then the translation draws
            // in front. A projection never claims space in the layout.
            LyricInkFrame.paint(in: context, line: fragment.line, frame: frame, base: paper,
                                ink: ink, clips: clips, shadow: shadow)
            context.restoreGState()
        }
    }
}

struct ExpandedCountdownDots: View {
    let start: Double
    let duration: Double
    let caption: String
    let track: Track
    let offset: Double
    let frozen: Bool
    let style: AttachedLyricsStyle?
    let scale: CGFloat
    let motion: Bool

    private var playing: Bool { track.playing && !frozen }
    @ViewState private var layout = LyricInkLine(compactDots: false)

    private var size: CGSize {
        CGSize(width: LyricCountdownDots.size.width * scale, height: LyricCountdownDots.size.height * scale)
    }

    var body: some View {
        // Keep the cue start stable across the scroll view's slower updates.
        // Replacing a relative progress sample there would add off-beat paints.
        TimelineView(.animation(paused: !playing)) { tick in
            let position = track.lyricPosition(at: tick.date, offset: offset, frozen: frozen)
            dots(progress: min(1, max(0, (position - start) / duration)))
        }
    }

    private func dots(progress: Double) -> some View {
        let color = style?.sung ?? .labelColor
        let effects = style.map { LyricInkOptions($0.options, motion: motion, playing: playing, daylight: $0.daylight) }
        // Give the lifted dots and their soft light room without changing the scroll anchor.
        let space = LyricInkTexture.lightOutset(size: layout.pointSize, style: effects?.glow,
                                               daylight: effects?.daylight != nil)
        let origin = CGPoint(x: ceil(max(5, space.width) * scale), y: ceil(max(5, space.height) * scale))
        let surface = CGSize(width: size.width + 2 * origin.x, height: size.height + 2 * origin.y)
        return Canvas { context, _ in
            context.withCGContext { cg in
                cg.translateBy(x: 0, y: surface.height)
                cg.scaleBy(x: 1, y: -1)
                LyricCountdownDots.draw(in: cg, origin: origin, scale: scale, progress: progress,
                                        ink: color.cgColor, duration: duration, layout: layout, options: effects)
            }
        }
        .frame(width: surface.width, height: surface.height)
        .overlay {
            if let style, style.hdr, progress > 0 {
                HDRCountdownInk(progress: progress, duration: duration, color: color, size: surface, scale: scale, origin: origin,
                                layout: layout, effects: effects, brightness: style.options.hdrBrightness)
            }
        }
        .frame(width: size.width, height: size.height)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(caption)
        .allowsHitTesting(false)
    }
}

private struct HDRCountdownInk: NSViewRepresentable {
    let progress: Double
    let duration: Double
    let color: NSColor
    let size: CGSize
    let scale: CGFloat
    let origin: CGPoint
    let layout: LyricInkLine
    let effects: LyricInkOptions?
    let brightness: NotchLyricsOptions.HDRBrightness

    func makeNSView(context: Context) -> HDRLyricView { HDRLyricView(frame: .zero) }

    func updateNSView(_ view: HDRLyricView, context: Context) {
        view.render(size: size, color: color, brightness: brightness) { context, ink in
            LyricCountdownDots.draw(in: context, origin: origin, scale: scale, progress: progress,
                                    ink: ink, highlightOnly: true, duration: duration, layout: layout, options: effects)
        }
    }
}

private struct ExpandedHDRLyricInk: NSViewRepresentable {
    let drawing: AttachedLyricDrawing
    let size: CGSize
    let color: NSColor
    let position: Double?
    let brightness: NotchLyricsOptions.HDRBrightness
    let effects: LyricInkOptions?
    let strength: Double

    func makeNSView(context: Context) -> HDRLyricView { HDRLyricView(frame: .zero) }

    func updateNSView(_ view: HDRLyricView, context: Context) {
        view.render(size: size, color: color, brightness: brightness) { context, ink in
            let inset = drawing.inkInset(effects)
            context.translateBy(x: inset, y: inset)
            drawing.drawSung(in: context, ink: ink, at: position, effects: effects, strength: strength)
        }
    }
}

struct AttachedPlaybackProgress: View {
    @Environment(\.colorScheme) private var scheme
    private struct SeekRequest {
        let id = UUID()
        let position: Double
        let delay: Duration
    }

    let track: Track
    let music: MusicModel
    let appearance: AppearanceModel
    @ViewState private var seekRequest: SeekRequest?
    @ViewState private var rejected = false
    @ViewState private var thumbHoverX: CGFloat?
    @GestureState private var dragPosition: Double?

    private var draft: Double? { dragPosition ?? seekRequest?.position }

    var body: some View {
        let duration = track.duration.isFinite ? max(0, track.duration) : 0
        let canSeek = duration > 0 && track.systemSession && !track.estimatedPosition && SystemMedia.executable != nil
        return TimelineView(.animation(minimumInterval: 0.06, paused: !track.playing)) { _ in
            let now = Date.now
            let position = track.displayPosition(at: now, calibration: music.playbackCalibration)
            let rail = MusicProgressRail(position: draft ?? position, duration: duration, estimated: track.estimatedPosition,
                                         appearance: appearance, colors: music.lyricPalette(dark: scheme == .dark).colors,
                                         showsThumb: canSeek,
                                         thumbHoverX: thumbHoverX, thumbPressed: dragPosition != nil) {
                if canSeek {
                    dragArea(position: track.presentationPosition(at: now), duration: duration)
                }
            }
            Group {
                if canSeek {
                    rail
                } else {
                    rail.accessibilityElement(children: .ignore)
                        .accessibilityLabel("播放进度")
                        .accessibilityValue(rail.timeLabel)
                }
            }
            .overlay(alignment: .topLeading) {
                if rejected && dragPosition == nil {
                    Text("播放器未确认跳转").font(.caption2).foregroundStyle(.secondary)
                        .accessibilityAddTraits(.updatesFrequently)
                        .offset(y: -12)
                        .allowsHitTesting(false)
                }
            }
        }
        .task(id: seekRequest?.id) {
            guard let request = seekRequest else { return }
            await performSeek(request)
        }
    }

    private func dragArea(position: Double, duration: Double) -> some View {
        GeometryReader { geometry in
            let width = geometry.size.width
            Color.clear
                .contentShape(Rectangle())
                .onContinuousHover { phase in
                    switch phase {
                    case .active(let location): thumbHoverX = location.x
                    case .ended: thumbHoverX = nil
                    }
                }
                .gesture(DragGesture(minimumDistance: 0)
                    .updating($dragPosition) { value, position, _ in
                        position = seekPosition(at: value.location.x, width: width, duration: duration)
                    }
                    .onEnded { value in
                        requestSeek(to: seekPosition(at: value.location.x, width: width, duration: duration), after: .zero)
                    })
                .focusable()
                .focusEffectDisabled()
                .onKeyPress(.leftArrow) {
                    requestSeek(to: max(0, (draft ?? position) - 5))
                    return .handled
                }
                .onKeyPress(.rightArrow) {
                    requestSeek(to: min(duration, (draft ?? position) + 5))
                    return .handled
                }
                .accessibilityRepresentation {
                    Slider(value: Binding(get: { draft ?? position }, set: { requestSeek(to: $0) }), in: 0...duration)
                        .accessibilityLabel("播放进度")
                        .accessibilityIdentifier("LumiBar.attached.progress")
                }
                .help(draft == nil ? "拖动调整播放进度" : "")
        }
    }

    private func seekPosition(at x: CGFloat, width: CGFloat, duration: Double) -> Double {
        let fraction = width > 0 ? min(1, max(0, x / width)) : 0
        return duration * fraction
    }

    private func requestSeek(to position: Double, after delay: Duration = .milliseconds(135)) {
        rejected = false
        seekRequest = SeekRequest(position: position, delay: delay)
    }

    private func performSeek(_ request: SeekRequest) async {
        if request.delay > .zero {
            do { try await Task.sleep(for: request.delay) } catch { return }
        }
        guard !Task.isCancelled, seekRequest?.id == request.id else { return }
        let confirmed = await music.control(.seek(request.position), trackKey: track.key, expectedPID: track.pid)
        guard !Task.isCancelled, seekRequest?.id == request.id else { return }
        seekRequest = nil
        rejected = !confirmed && music.track?.key == track.key && music.track?.pid == track.pid
    }

}
