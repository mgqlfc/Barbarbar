import AppKit
import SwiftUI

@MainActor
func copyLibraryText(_ text: String) {
    let pasteboard = NSPasteboard.general
    pasteboard.clearContents()
    pasteboard.setString(text, forType: .string)
}

struct LibraryHoverStyle: ButtonStyle {
    let radius: CGFloat
    var enabled = true
    @ViewState private var hovered = false
    @Environment(\.isEnabled) private var canInteract

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .background(.primary.opacity(canInteract && enabled ? (configuration.isPressed ? 0.09 : hovered ? 0.045 : 0) : 0),
                        in: .rect(cornerRadius: radius))
            .opacity(canInteract ? 1 : 0.48)
            .onHover { hovered = $0 }
    }
}

struct LibraryFlatIcon: View {
    let symbol: String
    var selected = false

    var body: some View {
        Image(systemName: symbol).font(.system(size: 13, weight: .semibold))
            .foregroundStyle(selected ? Color.accentColor : .secondary)
            .frame(width: 26, height: 26)
            .background(Color.accentColor.opacity(selected ? 0.14 : 0), in: Capsule())
            .contentShape(Capsule())
    }
}

struct LibraryGlassMenuIcon: View {
    let symbol: String
    let size: CGFloat
    var selected = false

    var body: some View {
        Image(systemName: symbol)
            .font(.system(size: 13, weight: .semibold)).foregroundStyle(.primary)
            .frame(width: size, height: size).contentShape(Circle())
            .glassEffect(.regular.tint(selected ? Color.accentColor.opacity(0.44) : nil).interactive(), in: Circle())
    }
}

struct LibraryMenu<Content: View>: View {
    @ViewBuilder let content: Content

    var body: some View {
        VStack(spacing: 2) { content }
            .frame(minWidth: 150).fixedSize(horizontal: true, vertical: false).padding(6)
    }
}

struct LibraryMenuItem: View {
    let title: String
    let symbol: String?
    let destructive: Bool
    let selected: Bool
    let action: () -> Void
    @Environment(\.isEnabled) private var enabled

    init(_ title: String, symbol: String?, destructive: Bool = false, selected: Bool = false, action: @escaping () -> Void) {
        self.title = title
        self.symbol = symbol
        self.destructive = destructive
        self.selected = selected
        self.action = action
    }

    var body: some View {
        Button(action: action) {
            HStack(spacing: 7) {
                Group {
                    if let symbol { Image(systemName: symbol) }
                    else { Color.clear.frame(height: 1) }
                }.frame(width: 16).foregroundStyle(selected ? Color.accentColor : .primary).accessibilityHidden(true)
                Text(title).lineLimit(1)
                Spacer(minLength: 12)
            }
            .font(.subheadline).foregroundStyle(destructive ? .red : .primary)
            .opacity(enabled ? 1 : 0.44)
            .padding(.horizontal, 7).frame(height: 29).contentShape(RoundedRectangle(cornerRadius: 8))
            .glassEffect(selected ? .regular.tint(Color.accentColor.opacity(0.26)).interactive() : .identity,
                         in: RoundedRectangle(cornerRadius: 8))
        }
        .buttonStyle(LibrarySegmentStyle())
        .accessibilityLabel(title)
    }
}

struct LibraryGlassDialog<Content: View>: View {
    @Environment(\.colorScheme) private var scheme
    var onBackdropTap: (() -> Void)? = nil
    @ViewBuilder let content: Content

    var body: some View {
        ZStack {
            Color.black.opacity(scheme == .dark ? 0.16 : 0.10)
                .contentShape(Rectangle())
                .onTapGesture { onBackdropTap?() }
                .accessibilityHidden(true)
            content
                .glassEffect(.regular, in: .rect(cornerRadius: 24))
                .background {
                    Color.clear.contentShape(.rect(cornerRadius: 24)).onTapGesture {}
                        .accessibilityHidden(true)
                }
                .accessibilityElement(children: .contain)
                .accessibilityAddTraits(.isModal)
        }
    }
}

struct CandidatePreviewScrollBoundary: NSViewRepresentable {
    func makeNSView(context: Context) -> Attachment { Attachment() }

    func updateNSView(_ view: Attachment, context: Context) {}

    static func dismantleNSView(_ view: Attachment, coordinator: ()) {
        view.removeMonitor()
    }

    final class Attachment: NSView {
        private var monitor: Any?

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            removeMonitor()
            guard window != nil else { return }
            monitor = NSEvent.addLocalMonitorForEvents(matching: .scrollWheel) { [weak self] event in
                self?.reachesPreviewEdge(event) == true ? nil : event
            }
        }

        func removeMonitor() {
            guard let monitor else { return }
            NSEvent.removeMonitor(monitor)
            self.monitor = nil
        }

        private func reachesPreviewEdge(_ event: NSEvent) -> Bool {
            guard let scroll = enclosingScrollView, let document = scroll.documentView,
                  let window = scroll.window, event.window === window, event.scrollingDeltaY != 0 else { return false }
            let clip = scroll.contentView
            guard clip.bounds.contains(clip.convert(event.locationInWindow, from: nil)) else { return false }
            let visible = scroll.documentVisibleRect
            let atMinimum = visible.minY <= document.bounds.minY + 1
            let atMaximum = visible.maxY >= document.bounds.maxY - 1
            let towardsMinimum = document.isFlipped ? event.scrollingDeltaY > 0 : event.scrollingDeltaY < 0
            return towardsMinimum ? atMinimum : atMaximum
        }
    }
}

struct LibraryGlassSegments<Choice: Hashable>: View {
    @Binding var selection: Choice
    let choices: [Choice]
    var stretches = false
    var segmentHeight: CGFloat = 23
    var tooltip: ((Choice) -> String)? = nil
    var usesSystemHelp = true
    let title: (Choice) -> String
    @Namespace private var motion
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        HStack(spacing: 2) {
            ForEach(choices, id: \.self) { value in
                let selected = selection == value
                Button { selection = value } label: {
                    Text(title(value)).font(.caption.weight(selected ? .semibold : .medium))
                        .lineLimit(1).minimumScaleFactor(stretches ? 0.72 : 1).padding(.horizontal, stretches ? 3 : 9)
                        .frame(maxWidth: stretches ? .infinity : nil)
                        .frame(height: segmentHeight)
                        .background {
                            if selected {
                                Capsule().fill(.clear)
                                    .glassEffect(.regular.tint(Color.accentColor.opacity(0.44)), in: Capsule())
                                    .matchedGeometryEffect(id: "selection", in: motion)
                            }
                        }
                        .contentShape(Capsule())
                }
                .buttonStyle(LibrarySegmentStyle())
                .accessibilityAddTraits(selected ? .isSelected : [])
                .modifier(SegmentHelp(text: tooltip?(value), usesSystemHelp: usesSystemHelp))
            }
        }
        .padding(3)
        .glassEffect(.regular.interactive(), in: Capsule())
        .animation(reduceMotion ? nil : .smooth(duration: 0.2), value: selection)
    }
}

private struct SegmentHelp: ViewModifier {
    let text: String?
    let usesSystemHelp: Bool

    @ViewBuilder func body(content: Content) -> some View {
        if let text, usesSystemHelp {
            content.help(text).accessibilityHint(Text(text))
        } else if let text {
            content.accessibilityHint(Text(text))
        } else {
            content
        }
    }
}

private struct LibrarySegmentStyle: ButtonStyle {
    @ViewState private var hovered = false

    func makeBody(configuration: Configuration) -> some View {
        configuration.label.background(.primary.opacity(configuration.isPressed ? 0.12 : hovered ? 0.045 : 0), in: Capsule())
            .onHover { hovered = $0 }
    }
}

struct LibraryArtwork: View {
    let image: NSImage?
    let size: CGFloat

    var body: some View {
        ZStack {
            if let image {
                Image(nsImage: image).resizable().aspectRatio(contentMode: .fill)
            } else {
                let shape = RoundedRectangle(cornerRadius: size * 0.19)
                shape.fill(LinearGradient(colors: [.primary.opacity(0.055), .primary.opacity(0.105)],
                                          startPoint: .topLeading, endPoint: .bottomTrailing))
                    .overlay { shape.strokeBorder(.primary.opacity(0.095), lineWidth: 0.5) }
                Image(systemName: "music.note").font(.system(size: size * 0.33)).foregroundStyle(.secondary)
            }
        }.frame(width: size, height: size).clipShape(.rect(cornerRadius: size * 0.19)).accessibilityHidden(true)
    }
}

struct LibraryAlbumLight: View {
    let artwork: NSImage?
    let archived: Data?
    let sidebarWidth: CGFloat
    let mode: CoverColorMode
    @ViewState private var palette: [Color] = []
    @Environment(\.colorScheme) private var scheme

    private struct ImageKey: Hashable {
        let live: ObjectIdentifier?
        let archived: Data?
        let mode: CoverColorMode
    }

    var body: some View {
        GeometryReader { proxy in
            if let first = palette.first {
                let leading = min(proxy.size.width, max(0, sidebarWidth - 28))
                let width = max(0, proxy.size.width - leading)
                if width > 0 {
                    let second = palette.last ?? first
                    ZStack {
                        RadialGradient(colors: [first.opacity(scheme == .dark ? 0.38 : 0.25), .clear],
                                       center: UnitPoint(x: 0.18, y: 0.02), startRadius: 12, endRadius: width * 0.89)
                        RadialGradient(colors: [second.opacity(scheme == .dark ? 0.32 : 0.21), .clear],
                                       center: UnitPoint(x: 0.84, y: 0.13), startRadius: 0, endRadius: width * 0.73)
                    }
                    .mask {
                        LinearGradient(stops: [.init(color: .clear, location: 0),
                                               .init(color: .white, location: 0.14), .init(color: .white, location: 1)],
                                       startPoint: .leading, endPoint: .trailing)
                            .mask {
                                LinearGradient(stops: [.init(color: .white, location: 0),
                                                       .init(color: .white, location: 0.24),
                                                       .init(color: .clear, location: 1)],
                                               startPoint: .top, endPoint: .bottom)
                            }
                    }
                    .frame(width: width, height: min(340, proxy.size.height))
                    .offset(x: leading)
                }
            }
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
        .task(id: ImageKey(live: artwork.map(ObjectIdentifier.init), archived: archived, mode: mode)) {
            palette = (artwork ?? archived.flatMap(NSImage.init(data:))).map {
                extractCoverPalette($0, mode: mode).colors
            } ?? []
        }
    }
}

struct LibraryBadge: View {
    enum Kind {
        case source(MusicModel.LyricSource)
        case wordTiming
        case translation(MusicModel.LyricSource?)
        case locked
        case edited
        case instrumental
        case unassigned(hasLyrics: Bool)

        var title: String {
            switch self {
            case .source(let source): source.title
            case .wordTiming: "逐字"
            case .translation(let source): source.map { "译文 · \($0.title)" } ?? "译文"
            case .locked: "已锁定"
            case .edited: "手动编辑"
            case .instrumental: "纯音乐"
            case .unassigned(let hasLyrics): hasLyrics ? "本地时间轴" : "暂无歌词"
            }
        }

        var appearance: (symbol: String, day: UInt32, night: UInt32) {
            switch self {
            case .wordTiming: ("text.word.spacing", 0x145493, 0x8BC8FF)
            case .translation: ("translate", 0x126653, 0x82DEC8)
            case .locked: ("lock", 0x6A4A18, 0xEDC48A)
            case .edited: ("pencil", 0x6A4A18, 0xEDC48A)
            case .instrumental: ("music.note", 0x654887, 0xC9B4EB)
            case .unassigned: ("text.alignleft", 0x575960, 0xC6C9D4)
            case .source(let source):
                switch source {
                case .automatic: ("wand.and.stars", 0x575960, 0xC6C9D4)
                case .netease: ("music.note", 0x9E2C43, 0xFF9AAC)
                case .amll: ("text.bubble", 0x654390, 0xCFB7FF)
                case .qqMusic: ("music.note.list", 0x21653F, 0x8EDDAB)
                case .kugou: ("headphones", 0x035E7D, 0x8CD9EE)
                case .kuwo: ("speaker.wave.2", 0x79541D, 0xDEC68C)
                case .lrclib: ("books.vertical", 0x474DA0, 0xABB5FF)
                case .megalobiz: ("doc.text", 0x6D4D44, 0xE5B5A7)
                case .migu: ("radio", 0x86580B, 0xE8BB72)
                case .soda: ("bolt", 0x772D82, 0xE7A7ED)
                case .deezer: ("heart", 0x673EA9, 0xCBB3FA)
                case .appleMusic: ("music.note", 0xA22843, 0xFF9BB7)
                case .local: ("internaldrive", 0x495F73, 0xB2CDD9)
                }
            }
        }
    }

    let kind: Kind
    var compact = false
    var iconOnly = false
    var quiet = false
    var selected = false
    var width: CGFloat?
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let style = kind.appearance
        let ink = quiet ? Color.secondary : Color.rgb(scheme == .dark ? style.night : style.day)
        let highlighted = selected && scheme == .dark
        HStack(spacing: 3) {
            Image(systemName: style.symbol).accessibilityHidden(true)
            if !iconOnly { Text(kind.title).lineLimit(1) }
        }
        .font(.system(size: compact ? 10 : 11, weight: .medium))
        .foregroundStyle(ink)
        .padding(.horizontal, compact ? 4 : 6)
        .frame(width: width, height: compact ? 15 : 20)
        .background(ink.opacity(highlighted ? 0.11 : 0.045), in: Capsule())
        .overlay(Capsule().strokeBorder(ink.opacity(highlighted ? 0.55 : quiet ? 0.21 : 0.36), lineWidth: 0.6))
        .help(kind.title)
        .accessibilityLabel(kind.title)
    }
}

struct LibraryKaraokeLine: View {
    let lyric: Lyric
    let active: Bool
    let position: Double?
    let showTranslation: Bool
    let width: CGFloat
    let scale: CGFloat
    let options: NotchLyricsOptions
    let playing: Bool
    let daylight: LyricDaylight?
    @ViewState private var drawing: AttachedLyricDrawing?
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private struct Shaping: Equatable {
        let text: String
        let words: [Lyric.Word]
        let width: CGFloat
    }

    var body: some View {
        let key = Shaping(text: lyric.text, words: lyric.words, width: width.rounded(.down))
        let ink = scheme == .dark ? NSColor.white : NSColor.black
        let dormantInk = ink.withAlphaComponent(scheme == .dark ? 0.65 : 0.57)
        let sungInk = Self.accent(for: scheme)
        let fraction = position.map { drawing?.sungFraction(at: $0) ?? 1 } ?? 0
        VStack(alignment: .leading, spacing: 5 * scale) {
            if let drawing {
                let baseline = drawing.firstBaseline
                let effects = active && position != nil
                    ? LyricInkOptions(options, motion: !reduceMotion, playing: playing, daylight: daylight) : nil
                LyricInkCanvas(drawing: drawing, color: active ? sungInk : dormantInk, unsung: dormantInk,
                               position: position, shadow: 0, highlightOpacity: 1, effects: effects)
                .alignmentGuide(.firstTextBaseline) { _ in baseline }
                .accessibilityLabel(lyric.text)
            } else {
                Text(LyricDisplayText(lyric.text).string).font(.system(size: 13 * scale))
                    .foregroundStyle(Color(nsColor: active ? sungInk : dormantInk))
                    .animation(reduceMotion ? nil : .easeInOut(duration: 0.16), value: active)
            }
            if showTranslation, let translation = lyric.translation {
                let color = ink.blended(withFraction: 0.68 * fraction, of: sungInk) ?? ink
                Text(LyricDisplayText(translation).string).font(.system(size: 12 * scale))
                    .foregroundStyle(Color(nsColor: color.withAlphaComponent(0.48 + 0.39 * fraction)))
            }
        }
        .onChange(of: key, initial: true) { _, key in
            drawing = key.words.isEmpty ? nil : AttachedLyricDrawing(
                text: key.text, words: key.words, font: .systemFont(ofSize: 13 * scale),
                width: key.width, balances: false)
        }
    }

    static func accent(for scheme: ColorScheme) -> NSColor {
        let accent = NSColor.controlAccentColor
        let base: NSColor = scheme == .dark ? .white : .black
        return accent.blended(withFraction: scheme == .dark ? 0.56 : 0.21, of: base) ?? accent
    }
}
