import AppKit
import SwiftUI

enum LyricPreviewStyle: String, CaseIterable {
    case none = "无刘海"
    case notch = "普通刘海"
    case capsule = "胶囊刘海"
}

enum LyricEditingMode: String, CaseIterable {
    case day = "日间配置"
    case night = "夜间配置"

    var dark: Bool { self == .night }
    var scheme: ColorScheme { dark ? .dark : .light }
}

extension LyricScreenLayout {
    // The preview follows the same silhouette as the real screen by default.
    var previewStyle: LyricPreviewStyle {
        if notchless { return .none }
        return hasCapsule ? .capsule : .notch
    }

    init(preview style: LyricPreviewStyle, actual: Self?) {
        if let actual, actual.previewStyle == style {
            self = actual
            return
        }
        center = 0
        top = 0
        menuHeight = 24
        switch style {
        case .none: camera = .zero
        case .notch: camera = CGSize(width: 162, height: 32)
        case .capsule: camera = CGSize(width: 59, height: 40)
        }
    }
}

/// Both previews follow this window-local selection without changing display preferences.
@MainActor @Observable
final class LyricPreviewScreen {
    @ObservationIgnored private lazy var example = LyricExample()
    var actual = LyricScreenLayout.current
    private var selection: LyricPreviewStyle?
    // Until the user chooses a profile, follow the actual lyric window. An
    // explicit selection is local to Settings, including its floating preview.
    var editingMode: LyricEditingMode?
    var systemDark = NSApp?.effectiveAppearance.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua

    func mode(for options: NotchLyricsOptions) -> LyricEditingMode {
        if let editingMode { return editingMode }
        switch options.theme {
        case "Light": return .day
        case "Dark": return .night
        default: return systemDark ? .night : .day
        }
    }

    var style: LyricPreviewStyle {
        get { selection ?? actual?.previewStyle ?? .none }
        set { selection = newValue }
    }
    var placement: LyricScreenLayout { LyricScreenLayout(preview: style, actual: actual) }

    func previewMusic(for live: MusicModel) -> MusicModel {
        if live.track != nil, !live.ignoresCurrentWebPlayback, live.currentLyricKind != .playbackOnly {
            return live
        }
        return example.music
    }
}

/// Only Settings holds this model. A frozen phrase keeps typography comparisons stable.
@MainActor
private final class LyricExample {
    private let domain = "com.lumibar.macos.lyric-example." + UUID().uuidString
    let music: MusicModel

    init() {
        let sample = MusicModel(defaults: UserDefaults(suiteName: domain)!)
        music = sample
        // Set the existing preview sentinel before any settings can enable observation.
        sample.previewSpectrum = []
        let lines = [
            ("暮色沿着河岸", "Dusk settles by the river"),
            ("灯火落进水面", "Lights fall on the water"),
            ("小船摇着月亮", "A boat rocks the moon"),
            ("晚风穿过树梢", "Wind in the treetops"),
            ("你轻轻哼着歌", "You hum a little tune"),
            ("影子慢了半拍", "Shadows lag a beat"),
            ("一路走到天亮", "We walk until dawn")
        ]
        sample.lyrics = lines.enumerated().map { index, line in
            let start = Double(index) * 4
            let step = 4.0 / Double(line.0.count)
            let words = line.0.enumerated().map { part, character in
                Lyric.Word(time: start + Double(part) * step, duration: step, text: String(character))
            }
            return Lyric(time: start, text: line.0, translation: line.1, words: words)
        }
        sample.track = Track(player: Player(rawValue: "barbarbar.example", name: "Barbarbar"),
                             title: "晚风", artist: "Barbarbar", album: "", duration: Double(lines.count) * 4,
                             position: 14.2, playing: false, artworkURL: nil, pid: 0, observedAt: .now)
        sample.lyricsProvider = "示例歌词"
        sample.artwork = Bundle.main.url(forResource: "reference-cover", withExtension: "png", subdirectory: "Reference")
            .flatMap { NSImage(contentsOf: $0) }
    }

    deinit { UserDefaults.standard.removePersistentDomain(forName: domain) }
}

struct LyricPreviewCamera: View {
    let placement: LyricScreenLayout
    let compactWidth: CGFloat
    let expanded: Bool
    let music: MusicModel

    var body: some View {
        GeometryReader { area in
            let trigger = placement.triggerFrame(compactWidth: compactWidth)
            LyricCameraSilhouette(placement: placement)
                .frame(width: area.size.width, alignment: .top)
            if placement.hasCapsule, music.track != nil {
                let frame = placement.cameraDisplayFrame
                PreviewPlaybackCapsule(music: music)
                    .frame(width: frame.width, height: frame.height)
                    .position(x: area.size.width / 2 + frame.midX, y: frame.midY)
            }
            Image(systemName: expanded ? "chevron.up" : "chevron.down")
                .font(.system(size: 9, weight: .semibold))
                .foregroundStyle(.secondary)
                .position(x: area.size.width / 2 + trigger.midX - placement.center, y: placement.top - trigger.midY)
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}

private struct PreviewPlaybackCapsule: View {
    let music: MusicModel
    @ViewState private var meter = MusicView.EntryMeter()
    @Environment(\.appearsActive) private var active
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let sampling = music.track?.playing == true && (music.spectrumEnabled || music.previewSpectrum != nil)
        let moving = sampling && active && !reduceMotion
        HStack(spacing: 0) {
            if let cover = music.artwork {
                Image(nsImage: cover).resizable().scaledToFill()
                    .frame(width: 20, height: 20)
                    .clipShape(RoundedRectangle(cornerRadius: 4, style: .continuous))
            }
            Spacer(minLength: 0)
            TimelineView(.animation(minimumInterval: 1.0 / 30, paused: !moving)) { _ in
                let bands = meter.bands(music: music, trackKey: music.track?.key, visible: sampling, animated: moving)
                MusicView.entrySpectrum(bands, ink: .white)
            }
        }
        .padding(.horizontal, 12)
    }
}

/// Lives with Settings. This never opens or toggles the real notch window.
@MainActor @Observable
final class ExpandedLyricsPreview: NSObject, NSWindowDelegate {
    let display = LyricPreviewScreen()
    private(set) var isOpen = false
    @ObservationIgnored private var panel: NSPanel?

    func toggle(beside owner: NSWindow?, music: MusicModel, appearance: AppearanceModel) {
        if isOpen { close(); return }
        guard let owner, owner.isVisible else { return }
        let size = Self.previewSize(options: music.notchLyrics, placement: display.placement)
        let window = NSPanel(contentRect: CGRect(origin: .zero, size: size),
                             styleMask: [.borderless, .nonactivatingPanel],
                             backing: .buffered, defer: false)
        window.identifier = NSUserInterfaceItemIdentifier("Barbarbar.expandedPreview")
        window.isReleasedWhenClosed = false
        window.isRestorable = false
        window.hidesOnDeactivate = true
        window.becomesKeyOnlyIfNeeded = true
        window.isMovableByWindowBackground = true
        window.backgroundColor = .clear
        window.isOpaque = false
        window.hasShadow = true
        window.delegate = self
        panel = window
        position(beside: owner, options: music.notchLyrics)
        let host = PreviewHost(rootView: ExpandedPreviewContent(live: music, appearance: appearance, display: display))
        host.sizingOptions = []
        host.frame = window.contentLayoutRect
        window.contentView = host
        owner.addChildWindow(window, ordered: .above)
        window.orderFront(nil)
        isOpen = true
    }

    func position(beside owner: NSWindow?, options: NotchLyricsOptions) {
        guard let owner, let panel, let screen = owner.screen ?? NSScreen.main else { return }
        let safe = screen.visibleFrame.insetBy(dx: 8, dy: 8)
        let size = Self.previewSize(options: options, placement: display.placement)
        panel.appearance = NSAppearance(named: display.mode(for: options).dark ? .darkAqua : .aqua)
        let space = Self.frame(requested: size, alongside: owner.frame, visible: safe)
        guard space.height > 0, space.width > 0 else { return }
        let scale = min(1, space.width / size.width, space.height / size.height)
        let fitted = CGSize(width: ceil(size.width * scale), height: ceil(size.height * scale))
        let target = Self.frame(requested: fitted, alongside: owner.frame, visible: safe)
        if target != panel.frame { panel.setFrame(target, display: true) }
    }

    static func previewSize(options: NotchLyricsOptions, placement: LyricScreenLayout) -> CGSize {
        let width = placement.compactWidth(options.width)
        let trigger = placement.triggerFrame(compactWidth: width)
        let leftEnd = placement.toolbarBounds(trigger: trigger).leftEnd
        let minWidth = 2 * (placement.center - leftEnd + 8 - AttachedLyricsTools.sideInset + AttachedLyricsTools.width)
        return CGSize(width: max(CGFloat(options.expandedWidth), width, minWidth), height: options.expandedHeight)
    }

    static func frame(requested: CGSize, alongside owner: CGRect, visible safe: CGRect) -> CGRect {
        let gap: CGFloat = 12
        let left = owner.minX - safe.minX - gap
        let right = safe.maxX - owner.maxX - gap
        let useRight = right >= requested.width || right >= left
        let room = max(left, right)
        let width = min(requested.width, max(320, room), safe.width)
        let height = min(requested.height, safe.height)
        let x = useRight ? owner.maxX + gap : owner.minX - gap - width
        let y = owner.midY - height / 2
        return CGRect(x: min(max(x, safe.minX), safe.maxX - width),
                      y: min(max(y, safe.minY), safe.maxY - height), width: width, height: height)
    }

    func close() {
        guard let panel else { return }
        panel.delegate = nil
        panel.parent?.removeChildWindow(panel)
        panel.close()
        self.panel = nil
        isOpen = false
    }

    func windowWillClose(_ notification: Notification) {
        guard let panel, notification.object as? NSWindow === panel else { return }
        panel.parent?.removeChildWindow(panel)
        self.panel = nil
        isOpen = false
    }
}

// The Settings button owns the preview. Embedded controls cannot send playback actions.
private final class PreviewHost: NSHostingView<ExpandedPreviewContent> {
    override func hitTest(_ point: NSPoint) -> NSView? { nil }
}

private struct ExpandedPreviewContent: View {
    let live: MusicModel
    private var music: MusicModel { display.previewMusic(for: live) }
    let appearance: AppearanceModel
    let display: LyricPreviewScreen
    @ViewState private var header = AttachedLyricsHeader()
    var body: some View {
        let mode = display.mode(for: live.notchLyrics)
        let options = music.notchLyrics.styled(dark: mode.dark)
        let placement = display.placement
        let size = ExpandedLyricsPreview.previewSize(options: options, placement: placement)
        let outline = AttachedNotchOutline(openness: 1, collapsedWidth: options.width, collapsedHeight: options.compactHeight,
                                          squareTop: true, roundsTop: options.roundsTopCorners)
        let border = NotchLyricsBorder(music: music, dark: mode.dark)
        GeometryReader { area in
            // AppKit scroll views need an invertible transform even during a zero-size layout pass.
            let scale = min(1, area.size.width / size.width, area.size.height / size.height)
            ZStack {
                AttachedLyricsBackdrop(music: music, appearance: appearance, placement: placement)
                if let track = music.track {
                    VStack(spacing: 0) {
                        previewHeader(placement).id(ObjectIdentifier(music))
                        MusicView(model: music, appearance: appearance, surface: .attachedLyrics(header), toggle: {})
                            .id(track.key)
                    }
                }
            }
            .frame(width: size.width, height: size.height)
            .clipShape(outline)
            .glassEffect(.regular, in: outline)
            .overlay {
                if border.opacity > 0 { outline.stroke(border.color.opacity(border.opacity), lineWidth: 2).clipShape(outline) }
            }
            .scaleEffect(scale > 0 ? scale : 1)
            .frame(width: area.size.width, height: area.size.height)
            .allowsHitTesting(false)
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(music.track.map { "展开预览，\($0.title)，\($0.artist)" } ?? "展开歌词预览")
            .onChange(of: placement.notchless, initial: true) { _, value in header.notchless = value }
        }
        .environment(\.colorScheme, mode.scheme)
    }

    private func previewHeader(_ placement: LyricScreenLayout) -> some View {
        let compactWidth = placement.compactWidth(music.notchLyrics.width)
        return GeometryReader { area in
            let frame = CGRect(x: placement.center - area.size.width / 2, y: placement.top - area.size.height,
                               width: area.size.width, height: area.size.height)
            let row = placement.headerFrames(in: frame, compactWidth: compactWidth,
                                             toolsWidth: AttachedLyricsTools.width, sideInset: AttachedLyricsTools.sideInset)
            PreviewTools(music: music, header: header)
                .frame(width: row.tools.width, height: row.tools.height)
                .position(x: row.tools.midX - frame.minX, y: placement.top - row.tools.midY)
            AttachedLyricsSources(music: music, appearance: appearance, header: header)
                .frame(width: row.sources.width, height: row.sources.height)
                .position(x: row.sources.midX - frame.minX, y: placement.top - row.sources.midY)
        }
        .frame(height: placement.expandedHeaderHeight)
        .overlay {
            LyricPreviewCamera(placement: placement, compactWidth: compactWidth, expanded: true, music: music)
        }
    }
}

private struct PreviewTools: NSViewRepresentable {
    let music: MusicModel
    let header: AttachedLyricsHeader

    func makeNSView(context: Context) -> AttachedLyricsTools {
        AttachedLyricsTools(music: music, prepareMenu: {}, openLyricLibrary: {}, openLyricImport: {})
    }

    func updateNSView(_ view: AttachedLyricsTools, context: Context) {
        let cover = AttachedLyricsHeader.coverColor(music: music, dark: context.environment.colorScheme == .dark)
        view.update(header: header, cover: cover, animated: false)
    }
}
