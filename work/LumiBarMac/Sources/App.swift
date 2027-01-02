import AppKit
import CoreText
import OSLog
import ServiceManagement
import SwiftUI

// Command Line Tools ships the state wrapper without the SwiftUI macro plug-in.
typealias ViewState<Value> = SwiftUI.State<Value>

@MainActor
func lumiFont(_ size: CGFloat, weight: Font.Weight = .regular) -> Font {
    if NSFont(name: "Geist-Regular", size: size) != nil { return .custom("Geist", size: size).weight(weight) }
    return .system(size: size, weight: weight)
}

@main
enum LumiBarApp {
    @MainActor
    static func main() {
        if let geist = Bundle.main.url(forResource: "Geist-VariableFont_wght", withExtension: "ttf") {
            CTFontManagerRegisterFontsForURL(geist as CFURL, .process, nil)
        }
        let app = NSApplication.shared
        let delegate = LumiBarController()
        app.delegate = delegate
        app.setActivationPolicy(.accessory)
        app.run()
    }
}

private let menuBarWindowBehavior: NSWindow.CollectionBehavior = [
    .canJoinAllSpaces, .canJoinAllApplications, .fullScreenAuxiliary, .ignoresCycle
]

private final class SurfacePanel: NSPanel {
    private var transition = 0
    private var closing = false
    var isPresented: Bool { isVisible && !closing }
    var onCancel: (() -> Void)?
    override var canBecomeKey: Bool { true }

    init(menuBar: Bool = false) {
        super.init(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel],
                   backing: .buffered, defer: false)
        isOpaque = false
        backgroundColor = .clear
        hasShadow = false
        hidesOnDeactivate = false
        isMovable = false
        isFloatingPanel = true
        isReleasedWhenClosed = false
        level = .statusBar
        collectionBehavior = menuBar ? menuBarWindowBehavior : [.moveToActiveSpace, .fullScreenNone, .ignoresCycle]
        animationBehavior = .none
    }

    func prepareForPresentation() {
        guard closing else { return }
        transition += 1
        closing = false
        contentView = nil
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0
            animator().alphaValue = 1
        }
    }

    func present(_ frame: NSRect, key: Bool = false) {
        if self.frame != frame { setFrame(frame, display: true) }
        if key { makeKeyAndOrderFront(nil) }
        else if !isVisible { orderFrontRegardless() }
    }

    func dismiss(animated: Bool, duration: TimeInterval = 0.12) {
        guard isVisible else { return }
        if !animated {
            transition += 1
            finishDismissal()
            return
        }
        guard !closing else { return }
        transition += 1
        let generation = transition
        closing = true
        // Retain the live glass until WindowServer has finished compositing it.
        ignoresMouseEvents = true
        NSAnimationContext.runAnimationGroup { context in
            context.duration = duration
            context.timingFunction = CAMediaTimingFunction(name: .easeOut)
            animator().alphaValue = 0
        } completionHandler: { [weak self] in
            Task { @MainActor in
                guard let self, self.transition == generation else { return }
                self.finishDismissal()
            }
        }
    }

    private func finishDismissal() {
        orderOut(nil)
        prepareForPresentation()
        contentView = nil
        alphaValue = 1
    }

    override func cancelOperation(_ sender: Any?) {
        if let onCancel { onCancel() }
        else { orderOut(sender) }
    }
}

private final class MusicFlyoutHost: NSHostingView<MusicCapsuleFlyout> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

@MainActor
private final class FlyoutFrameAnimation: NSObject {
    private let panel: SurfacePanel
    private var link: CADisplayLink?
    private var step: ((CADisplayLink) -> Void)?

    init(panel: SurfacePanel) { self.panel = panel }

    func move(to target: NSRect, duration: TimeInterval, finalOpacity: CGFloat = 1, completion: @escaping () -> Void) {
        stop()
        guard let source = panel.contentView, panel.frame != target else {
            panel.present(target)
            panel.alphaValue = finalOpacity
            completion()
            return
        }
        let original = panel.frame
        let scale = panel.backingScaleFactor
        let originalOpacity = panel.alphaValue
        let start = CACurrentMediaTime()
        step = { [weak self] link in
            guard let self else { return }
            let elapsed = min(1, max(0, (link.targetTimestamp - start) / duration))
            if elapsed == 1 {
                self.panel.present(target)
                self.panel.alphaValue = finalOpacity
                self.stop()
                completion()
                return
            }
            let progress = elapsed * elapsed * (3 - 2 * elapsed)
            let fade = finalOpacity == 0 ? pow(progress, 4) : min(1, progress * 2.5)
            let opacity = originalOpacity + (finalOpacity - originalOpacity) * fade
            if self.panel.alphaValue != opacity { self.panel.alphaValue = opacity }
            func pixel(_ from: CGFloat, _ to: CGFloat) -> CGFloat {
                ((from + (to - from) * progress) * scale).rounded() / scale
            }
            let height = pixel(original.height, target.height)
            self.panel.present(NSRect(x: pixel(original.minX, target.minX), y: original.maxY - height,
                                      width: pixel(original.width, target.width), height: height))
        }
        let selector = #selector(advance(_:))
        let link = panel.screen?.displayLink(target: self, selector: selector) ?? source.displayLink(target: self, selector: selector)
        link.preferredFrameRateRange = CAFrameRateRange(minimum: 60, maximum: 120, preferred: 120)
        self.link = link
        link.add(to: .main, forMode: .common)
    }

    func stop() {
        link?.invalidate()
        link = nil
        step = nil
    }

    @objc private func advance(_ link: CADisplayLink) {
        guard self.link === link else { return }
        guard panel.isVisible else { stop(); return }
        step?(link)
    }
}

private final class ManagementWindow: NSWindow, NSWindowDelegate, SettingsSearchHost {
    var lyricEditing: LyricLibraryEditing?
    weak var settingsSearchField: NSSearchField?

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        lyricEditing?.windowShouldClose() ?? true
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        let modifiers = event.modifierFlags.intersection([.command, .control, .option, .shift])
        if modifiers == .command {
            switch event.charactersIgnoringModifiers?.lowercased() {
            case "w":
                performClose(nil)
                return true
            case "f":
                if let settingsSearchField, settingsSearchField.window === self {
                    settingsSearchField.selectText(nil)
                    return true
                }
                if attachedSheet == nil, lyricEditing?.focusLibrarySearch?() == true { return true }
            case "r":
                if attachedSheet == nil, lyricEditing?.refreshLibrary?() == true { return true }
            case "z":
                let field = firstResponder as? NSTextView
                if attachedSheet == nil, field?.hasMarkedText() != true, field?.undoManager?.canUndo != true,
                   let session = lyricEditing?.session, !session.isSaving, session.canUndo {
                    session.undo()
                    return true
                }
            default:
                break
            }
        }
        return super.performKeyEquivalent(with: event)
    }

    override func sendEvent(_ event: NSEvent) {
        // End only the settings field edit. The original mouse down still goes to
        // the target, including a search result, a slider or another text field.
        if (event.type == .leftMouseDown || event.type == .rightMouseDown || event.type == .otherMouseDown),
           let field = settingsSearchField, field.window === self,
           let editor = field.currentEditor(), firstResponder === editor,
           !field.bounds.contains(field.convert(event.locationInWindow, from: nil)) {
            makeFirstResponder(nil)
        }
        let modifiers = event.modifierFlags.intersection([.command, .control, .option, .shift])
        if event.type == .keyDown, modifiers.isEmpty, attachedSheet == nil,
           lyricEditing?.handleLibraryNavigationKey?(event.keyCode) == true { return }
        super.sendEvent(event)
    }
}

private enum MenuBarCapsule { case weather, music }
private enum MusicCapsuleAction: Equatable { case controls, playPause }
private typealias CapsuleHit = (capsule: MenuBarCapsule, frame: NSRect)

private final class CapsuleInputView: NSView {
    var capsuleAt: ((NSPoint) -> CapsuleHit?)?
    var highlightForPress: ((Int, NSPoint, CapsuleHit) -> NSRect?)?
    var onRelease: ((NSEvent, NSPoint, NSPoint, MenuBarCapsule) -> Void)?
    var onPointerMove: (() -> Void)?
    var idleWeatherGlow: NSImage? {
        didSet { if oldValue !== idleWeatherGlow { needsDisplay = true } }
    }
    var transitionImage: NSImage? {
        didSet { if oldValue !== transitionImage { needsDisplay = true } }
    }
    var transitionImageOrigin: NSPoint = .zero {
        didSet { if oldValue != transitionImageOrigin { needsDisplay = true } }
    }
    private var press: (button: Int, point: NSPoint, capsule: MenuBarCapsule)?
    private var pointerTrackingArea: NSTrackingArea?
    private var hoveredCover: NSRect?
    private lazy var coverHighlight: CAShapeLayer = {
        let highlight = CAShapeLayer()
        highlight.fillColor = NSColor.white.withAlphaComponent(0.18).cgColor
        highlight.strokeColor = NSColor.white.withAlphaComponent(0.72).cgColor
        highlight.lineWidth = 0.8
        highlight.opacity = 0
        wantsLayer = true
        layer?.insertSublayer(highlight, at: 0)
        return highlight
    }()
    private lazy var pressShade: CAShapeLayer = {
        let shade = CAShapeLayer()
        shade.fillColor = NSColor.black.cgColor
        shade.opacity = 0
        wantsLayer = true
        layer?.addSublayer(shade)
        return shade
    }()

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        if window != nil { _ = pressShade }
    }

    override func updateTrackingAreas() {
        if let pointerTrackingArea { removeTrackingArea(pointerTrackingArea) }
        let area = NSTrackingArea(rect: .zero, options: [.activeAlways, .inVisibleRect, .mouseEnteredAndExited, .mouseMoved],
                                  owner: self, userInfo: nil)
        addTrackingArea(area)
        pointerTrackingArea = area
        super.updateTrackingAreas()
    }

    override func mouseEntered(with event: NSEvent) { onPointerMove?() }
    override func mouseMoved(with event: NSEvent) { onPointerMove?() }
    override func mouseExited(with event: NSEvent) { onPointerMove?() }

    override func draw(_ dirtyRect: NSRect) {
        super.draw(dirtyRect)
        if let transitionImage {
            transitionImage.draw(in: NSRect(origin: transitionImageOrigin, size: transitionImage.size))
        } else if let glow = idleWeatherGlow {
            // Match the native composited image's one-pixel shift (see liteOverlayAnchor).
            let pixel = 1 / (window?.backingScaleFactor ?? 2)
            glow.draw(in: NSRect(x: bounds.maxX - glow.size.width + pixel, y: bounds.midY - glow.size.height / 2,
                                 width: glow.size.width, height: glow.size.height))
        }
    }

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func mouseDown(with event: NSEvent) { begin(event) }
    override func rightMouseDown(with event: NSEvent) { begin(event) }
    override func mouseDragged(with event: NSEvent) { drag(event) }
    override func rightMouseDragged(with event: NSEvent) { drag(event) }
    override func mouseUp(with event: NSEvent) { end(event) }
    override func rightMouseUp(with event: NSEvent) { end(event) }

    private func begin(_ event: NSEvent) {
        guard let window else { return }
        let point = window.convertPoint(toScreen: event.locationInWindow)
        guard let hit = capsuleAt?(point),
              let highlight = highlightForPress?(event.buttonNumber, point, hit) else { return }
        press = (event.buttonNumber, point, hit.capsule)
        shade(highlight)
    }

    private func drag(_ event: NSEvent) {
        guard let press, press.button == event.buttonNumber, let window else { return }
        let point = window.convertPoint(toScreen: event.locationInWindow)
        let highlight = capsuleAt?(point).flatMap { hit in
            hit.capsule == press.capsule ? highlightForPress?(press.button, point, hit) : nil
        }
        shade(highlight)
        onPointerMove?()
    }

    private func end(_ event: NSEvent) {
        guard let press, press.button == event.buttonNumber, let window else { return }
        self.press = nil
        shade(nil, fade: true)
        onRelease?(event, press.point, window.convertPoint(toScreen: event.locationInWindow), press.capsule)
    }

    func cancelPress() {
        guard press != nil else { return }
        press = nil
        shade(nil)
    }

    func setCoverHover(_ frame: NSRect?, animated: Bool) {
        guard hoveredCover != frame else { return }
        hoveredCover = frame
        let highlight = coverHighlight
        let from = highlight.presentation()?.opacity ?? highlight.opacity
        let target: Float = frame == nil ? 0 : 1
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        if let frame, let window {
            let local = convert(window.convertFromScreen(frame), from: nil).insetBy(dx: 0.6, dy: 0.6)
            highlight.path = CGPath(roundedRect: local, cornerWidth: 5, cornerHeight: 5, transform: nil)
        }
        highlight.removeAnimation(forKey: "coverHover")
        highlight.opacity = target
        CATransaction.commit()
        if animated, from != target {
            let fade = CABasicAnimation(keyPath: "opacity")
            fade.fromValue = from
            fade.toValue = target
            fade.duration = 0.14
            fade.timingFunction = CAMediaTimingFunction(name: .easeOut)
            highlight.add(fade, forKey: "coverHover")
        }
    }

    private func shade(_ capsule: NSRect?, fade: Bool = false) {
        let shade = pressShade
        let startOpacity = shade.opacity
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        shade.removeAnimation(forKey: "opacity")
        if let capsule, let window {
            let local = convert(window.convertFromScreen(capsule), from: nil)
            shade.path = local.width == local.height
                ? CGPath(ellipseIn: local, transform: nil)
                : MenuBarCapsuleShape.outline(height: local.height).path(in: local).cgPath
            shade.opacity = 0.18
        } else {
            shade.opacity = 0
        }
        CATransaction.commit()
        if fade, startOpacity > 0, !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
            let fadeOut = CABasicAnimation(keyPath: "opacity")
            fadeOut.fromValue = startOpacity
            fadeOut.toValue = 0
            fadeOut.duration = 0.16
            fadeOut.timingFunction = CAMediaTimingFunction(name: .easeOut)
            shade.add(fadeOut, forKey: "opacity")
        }
    }
}

@MainActor
final class LumiBarController: NSObject, NSApplicationDelegate {
    private static let isLyricLibraryPreview = Bundle.main.bundleIdentifier == "com.lumibar.macos.library-preview"
    private let preview = LumiBarController.isLyricLibraryPreview || ProcessInfo.processInfo.arguments.contains("--preview")
    private let checkMenuBar = ProcessInfo.processInfo.arguments.contains("--check-menu-bar")
    private let reference = ReferenceRequest.current
    private let logger = Logger(subsystem: "com.lumibar.macos", category: "lifecycle")
    private var previewDomain: String?
    private lazy var defaults: UserDefaults = {
        // The preview never reads or writes the user's preferences.
        if preview || reference != nil {
            let name = "com.lumibar.macos.preview.\(UUID())"
            if let isolated = UserDefaults(suiteName: name) {
                previewDomain = name
                return isolated
            }
        }
        return .standard
    }()
    private lazy var appearance = AppearanceModel(defaults: defaults)
    private lazy var weather = WeatherModel(defaults: defaults)
    private lazy var music = MusicModel(defaults: defaults)
    private lazy var status = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
    private let weatherPanel = SurfacePanel(menuBar: true)
    private var weatherFlyoutHasContent: Bool { weatherPanel.contentView is NSHostingView<WeatherView> }
    private var weatherFlyoutIsPresented: Bool { weatherPanel.isPresented && weatherFlyoutHasContent }
    private let weatherFlyoutLayout = WeatherFlyoutLayout()
    private lazy var weatherGlassMotion = FlyoutFrameAnimation(panel: weatherPanel)
    private let capsuleGap = MenuBarCapsuleShape.entryGap
    private var capsuleInputFrame: NSRect?
    private lazy var capsuleInputView: CapsuleInputView = {
        let view = CapsuleInputView()
        view.capsuleAt = { [weak self] point in self?.capsule(at: point) }
        view.highlightForPress = { [weak self] button, point, hit in
            guard let self else { return nil }
            guard button == 0, hit.capsule == .music else { return hit.frame }
            switch musicCapsuleAction(at: point, in: hit.frame) {
            case .controls: return MusicView.entryCoverFrame(in: hit.frame)
            case .playPause: return MusicView.entryControlFrame(in: hit.frame)
            case nil: return nil
            }
        }
        view.onRelease = { [weak self] event, start, end, capsule in
            self?.statusPointerReleased(event, at: end, startedAt: start, pressed: capsule)
        }
        view.onPointerMove = { [weak self] in
            self?.resumePointerTracking()
            self?.updateCapsuleHover()
        }
        return view
    }()
    // The native item supplies layout and keyboard access. The panel handles input and keeps the Lite transition anchored.
    private lazy var capsuleInputPanel: NSPanel = {
        let panel = NSPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel],
                            backing: .buffered, defer: false)
        panel.isOpaque = false
        panel.backgroundColor = NSColor.black.withAlphaComponent(0.01)
        panel.hasShadow = false
        panel.isMovable = false
        panel.hidesOnDeactivate = false
        panel.acceptsMouseMovedEvents = true
        panel.level = NSWindow.Level(rawValue: NSWindow.Level.statusBar.rawValue + 1)
        panel.collectionBehavior = menuBarWindowBehavior
        panel.contentView = capsuleInputView
        return panel
    }()
    private var minimumMenuBarWidth: CGFloat { MusicView.entryWidth * 2 + capsuleGap }
    private var showsMusicCapsule: Bool { music.showMusic && menuBarMusicTrack != nil && !backgrounded }
    private var menuBarMusicTrack: Track? {
        if music.ignoresCurrentWebPlayback { return nil }
        return music.track ?? ((music.awaitingTrackNavigation || menuBarCommandTask != nil) ? musicTransportTrack : nil)
    }
    private var usesLiteWeatherCapsule: Bool { weather.liteCapsule || showsMusicCapsule }
    private var wideWeatherImage: MenuBarCapsuleImage?
    private var narrowWeatherImage: MenuBarCapsuleImage?
    private var weatherStatusImage: MenuBarCapsuleImage? {
        guard weather.showWeather else { return nil }
        return usesLiteWeatherCapsule ? narrowWeatherImage : wideWeatherImage
    }
    private var musicStatusImage: MenuBarCapsuleImage?
    private var splitProgress: CGFloat = 0
    private var splitTarget: CGFloat?
    private var splitUsesLite = false
    private var splitHasWeather = true
    private var liteSplitAnchor: NSPoint?
    private var splitTask: Task<Void, Never>?
    private var renderedSplit: MenuBarCapsuleTransition?
    private var systemAppearanceObservation: NSKeyValueObservation?
    private var lastWeatherImageAt: TimeInterval = -.infinity
    private var weatherCapsuleRasterizer: WeatherCapsuleLightRasterizer?
    private var weatherLightTime: TimeInterval?
    private var lastMusicImageAt = Date.distantPast
    private var lastMusicBars: [Int] = []
    private let musicCapsuleSpectrum = MusicView.EntryMeter()
    private var lastMusicArt: NSImage?
    private var lastMusicScheme: ColorScheme?
    private var lastMusicPlayback: MusicView.EntryPlayback?
    private var menuBarCommandTask: Task<Void, Never>?
    private var menuBarCommandSession: Track?
    private var menuBarCommands: [SystemMedia.Command] = []
    private let musicFlyoutPanel = SurfacePanel(menuBar: true)
    private var musicGlassFrame: NSRect { MusicFlyoutGeometry.glassFrame(in: musicFlyoutPanel.frame) }
    private var musicFlyoutHasContent: Bool { musicFlyoutPanel.contentView is MusicFlyoutHost }
    private var musicFlyoutIsPresented: Bool { musicFlyoutPanel.isPresented && musicFlyoutHasContent }
    private let musicFlyoutLayout = MusicCapsuleFlyoutLayout()
    private lazy var musicGlassMotion = FlyoutFrameAnimation(panel: musicFlyoutPanel)
    private var musicFlyoutTransition = 0
    private var musicTransportTrack: Track?
    private var musicTransportOpenedAt: TimeInterval = 0
    private lazy var notchLyricsPanel = NotchLyricsPanel(music: music, appearance: appearance,
                                                       openLyricLibraryForTrack: { [weak self] track in
        self?.showLyricLibrary(selecting: track)
    }) { [weak self] in
        self?.showLyricLibraryFromMenu()
    }
    private var settings: NSWindow?
    private var referenceWindow: SurfacePanel?
    private var lyricLibraryWindow: NSWindow?
    private var timer: Timer?
    private var trackPointerUntil: CFTimeInterval = 0
    private static let activeTick: TimeInterval = 0.04
    private static let weatherTick: TimeInterval = 0.12
    private var weatherTimer: Timer?
    private var displaysSleeping = false
    private var terminationPending = false
    private var globalClicks: Any?
    private var localClicks: Any?
    private var menuTrackingDepth = 0
    private var nativeCapsulePress: (point: NSPoint, capsule: MenuBarCapsule)?
    private var weatherLayoutGeneration = 0
    private var weatherFlyoutTransition = 0
    private var weatherHeightLimit: CGFloat = 0
    private var weatherNaturalHeight: CGFloat?
    private weak var weatherAlertWindow: NSWindow?
    private var measuredWeatherHiddenItems: Set<WeatherDetailItem> = []
    private var weatherHoverAnchor: NSRect?
    private var previewTime: Date?
    private var weatherOpenedAt: TimeInterval = 0
    private var weatherDetailOpen = false
    private var weatherPreviewPinned = false
    private var weatherDismissedUntilExit = false
    private var musicDismissedUntilExit = false
    private var hoveredCapsule: MenuBarCapsule?
    private var backgrounded = false
    private var musicScreen: NSScreen? { NSScreen.screens.first }
    private var motion: Bool { appearance.animation && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion }
    private var animatesFlyoutDismissal: Bool { motion && !backgrounded && !displaysSleeping }
    private let capsuleHeight = MenuBarCapsuleShape.entryHeight

    func applicationDidFinishLaunching(_ notification: Notification) {
        if let reference {
            showReference(reference)
            return
        }
        let arguments = ProcessInfo.processInfo.arguments
        if preview, Self.isLyricLibraryPreview || arguments.contains("--lyric-library") {
            previewTime = try? PreviewData.install(weather: weather, music: music, appearance: appearance, scene: .music,
                                                  expandedLibrary: true)
            appearance.theme = arguments.contains("--dark") ? "Dark" : "Light"
            showLyricLibrary()
            return
        }
        DisplaySpaces.refresh()
        status.button?.target = self
        status.button?.action = #selector(statusClicked)
        status.button?.sendAction(on: [.leftMouseUp, .rightMouseUp])
        status.button?.isBordered = false
        status.button?.imageScaling = .scaleNone
        (status.button?.cell as? NSButtonCell)?.highlightsBy = []
        status.button?.setAccessibilityLabel("Barbarbar 天气")
        weatherPanel.onCancel = { [weak self] in
            guard let self else { return }
            if self.weatherFlyoutLayout.showingDataCenter {
                withAnimation(self.motion ? .easeOut(duration: 0.2) : nil) {
                    self.weatherFlyoutLayout.dataCenterAnchor = nil
                }
            } else {
                self.dismissWeather()
            }
        }
        musicFlyoutPanel.onCancel = { [weak self] in self?.dismissMusic() }
        weather.onChange = { [weak self] in self?.updateStatus() }
        if !preview { retireLumiBarLiveActivities() }
        appearance.onEntryChange = { [weak self] in self?.updateStatus() }
        appearance.onThemeChange = { [weak self] in
            guard let self else { return }
            weatherPanel.appearance = appearance.windowAppearance
            musicFlyoutPanel.appearance = appearance.windowAppearance
            settings?.appearance = appearance.windowAppearance
            lyricLibraryWindow?.appearance = appearance.windowAppearance
            updateStatus()
        }
        systemAppearanceObservation = NSApp.observe(\.effectiveAppearance, options: [.new]) { [weak self] _, _ in
            Task { @MainActor in
                guard let self, self.appearance.windowAppearance == nil else { return }
                self.updateStatus()
            }
        }
        music.onTrackChange = { [weak self] in
            guard let self else { return }
            if music.ignoresCurrentWebPlayback { menuBarCommandTask?.cancel() }
            updateStatus()
            refreshNotchLyrics()
        }
        music.onDisplayChange = { [weak self] in
            guard let self else { return }
            updateStatus()
            refreshNotchLyrics()
        }
        let center = NotificationCenter.default
        center.addObserver(self, selector: #selector(screensChanged), name: NSApplication.didChangeScreenParametersNotification, object: nil)
        center.addObserver(self, selector: #selector(menuBeganTracking), name: NSMenu.didBeginTrackingNotification, object: nil)
        center.addObserver(self, selector: #selector(menuEndedTracking), name: NSMenu.didEndTrackingNotification, object: nil)
        let workspace = NSWorkspace.shared.notificationCenter
        workspace.addObserver(self, selector: #selector(spaceChanged), name: NSWorkspace.activeSpaceDidChangeNotification, object: nil)
        workspace.addObserver(self, selector: #selector(browserActivated), name: NSWorkspace.didActivateApplicationNotification, object: nil)
        workspace.addObserver(self, selector: #selector(sleeping), name: NSWorkspace.willSleepNotification, object: nil)
        workspace.addObserver(self, selector: #selector(woke), name: NSWorkspace.didWakeNotification, object: nil)
        workspace.addObserver(self, selector: #selector(screensSleeping), name: NSWorkspace.screensDidSleepNotification, object: nil)
        workspace.addObserver(self, selector: #selector(screensWoke), name: NSWorkspace.screensDidWakeNotification, object: nil)
        let clickEvents: NSEvent.EventTypeMask = [.leftMouseDown, .rightMouseDown, .leftMouseUp]
        globalClicks = NSEvent.addGlobalMonitorForEvents(matching: clickEvents) { [weak self] event in
            let type = event.type
            let point = event.locationInWindow
            let timestamp = event.timestamp
            Task { @MainActor in self?.handleMouse(type, at: point, timestamp: timestamp) }
        }
        localClicks = NSEvent.addLocalMonitorForEvents(matching: clickEvents) { [weak self] event in
            let point = event.window?.convertPoint(toScreen: event.locationInWindow) ?? event.locationInWindow
            if event.type == .leftMouseDown { self?.rememberNativeCapsulePress(event, point: point) }
            self?.handleMouse(event.type, at: point, timestamp: event.timestamp, window: event.window)
            return event
        }
        startPointerTimer()
        weatherTimer = Timer.scheduledTimer(timeInterval: 20 * 60, target: self,
                                            selector: #selector(refreshWeather), userInfo: nil, repeats: true)

        if preview {
            let showsAlerts = arguments.contains("--weather-alerts")
            previewTime = try? PreviewData.install(weather: weather, music: music, appearance: appearance,
                                                  scene: showsAlerts ? .alerts : .weather)
            if showsAlerts || arguments.contains("--weather") || arguments.contains("--weather-hover") {
                Task { @MainActor [weak self] in
                    try? await Task.sleep(for: .milliseconds(350))
                    self?.openPreviewWeather(compact: arguments.contains("--weather-hover"))
                }
            }
        } else {
            weather.refresh()
            music.start()
            Task { await music.refreshAppleMusicLyricConnection(reload: true) }
        }
        updateStatus()
        refreshNotchLyrics()
        if preview, arguments.contains("--lyrics") { notchLyricsPanel.toggle() }
        if !preview && !checkMenuBar { registerLoginItemIfNeeded() }
        if arguments.contains("--settings") { showSettings() }
        if checkMenuBar {
            Task { @MainActor [weak self] in
                try? await Task.sleep(for: .milliseconds(750))
                self?.reportStatusItems()
            }
        }
        logger.notice("LumiBar started")
    }

    private func registerLoginItemIfNeeded() {
        // A build or test copy must never become the user's login item.
        let app = Bundle.main
        let directories = FileManager.default.urls(for: .applicationDirectory, in: [.localDomainMask, .userDomainMask])
        guard app.bundleIdentifier == "com.lumibar.macos",
              directories.contains(where: { app.bundleURL.path.hasPrefix($0.path + "/") }) else { return }

        let service = SMAppService.mainApp
        do {
            if service.status == .notRegistered { try service.register() }
            switch service.status {
            case .enabled: logger.notice("Login item enabled")
            case .requiresApproval: logger.notice("Login item requires approval in System Settings")
            default: logger.error("Login item unavailable")
            }
        } catch {
            logger.error("Could not register login item: \(error.localizedDescription)")
        }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        guard !preview, reference == nil else { return false }
        showSettings()
        return false
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        if terminationPending { return .terminateLater }
        guard !preview, reference == nil, music.lyricLibrary.hasPendingWrites else { return .terminateNow }
        terminationPending = true
        music.stop()
        music.lyricLibrary.finishPendingWrites(for: sender)
        return .terminateLater
    }

    func applicationWillTerminate(_ notification: Notification) {
        notchLyricsPanel.hide()
        menuBarCommandTask?.cancel()
        splitTask?.cancel()
        systemAppearanceObservation?.invalidate()
        timer?.invalidate()
        weatherTimer?.invalidate()
        if let globalClicks { NSEvent.removeMonitor(globalClicks) }
        if let localClicks { NSEvent.removeMonitor(localClicks) }
        music.stop()
        MediaSubprocess.terminateAll()
        music.spectrum.stop()
        if let previewDomain { defaults.removePersistentDomain(forName: previewDomain) }
    }

    @objc private func refreshWeather() {
        if !preview { weather.refresh() }
    }

    private var statusFrame: NSRect? {
        guard weather.showWeather else { return nil }
        guard let group = statusImageFrame, let image = weatherStatusImage else { return entryFrame(status) }
        if let renderedSplit {
            let frame = showsWideWeatherDuringSplit(renderedSplit) ? renderedSplit.frame : renderedSplit.weatherFrame
            return frame.offsetBy(dx: group.minX, dy: group.minY)
        }
        return NSRect(x: group.maxX - image.size.width, y: group.minY,
                      width: image.size.width, height: group.height)
    }

    private var musicFrame: NSRect? {
        guard splitTask == nil, showsMusicCapsule, let group = statusImageFrame else { return nil }
        guard let image = musicStatusImage else { return weather.showWeather ? nil : group }
        return NSRect(x: group.minX, y: group.minY, width: image.size.width, height: group.height)
    }

    private func showsWideWeatherDuringSplit(_ transition: MenuBarCapsuleTransition) -> Bool {
        !splitUsesLite && transition.progress <= 0.45
    }

    private var canControlMusic: Bool {
        showsMusicCapsule && menuBarMusicTrack?.systemSession == true && SystemMedia.executable != nil
    }

    private func musicControlContains(_ point: NSPoint, in frame: NSRect) -> Bool {
        let control = MusicView.entryControlFrame(in: frame)
        return Circle().path(in: control).contains(point)
    }

    private func musicCapsuleAction(at point: NSPoint, in frame: NSRect) -> MusicCapsuleAction? {
        guard musicStatusImage != nil, canControlMusic else { return nil }
        if musicControlContains(point, in: frame) { return .playPause }
        return MusicView.entryCoverFrame(in: frame).contains(point) ? .controls : nil
    }

    private var statusImageFrame: NSRect? {
        if capsuleInputView.transitionImage != nil { return capsuleInputFrame }
        return nativeStatusImageFrame
    }

    private var nativeStatusImageFrame: NSRect? {
        guard let frame = entryFrame(status), let image = status.button?.image else { return nil }
        let size = image.size
        return NSRect(x: frame.midX - size.width / 2, y: frame.midY - size.height / 2,
                      width: size.width, height: size.height)
    }

    private func capsuleContains(_ pointer: NSPoint, in frame: NSRect?) -> Bool {
        guard let frame, frame.contains(pointer) else { return false }
        return MenuBarCapsuleShape.outline(height: frame.height).path(in: frame).contains(pointer)
    }

    private func capsule(at pointer: NSPoint) -> CapsuleHit? {
        if let musicFrame, capsuleContains(pointer, in: musicFrame) { return (.music, musicFrame) }
        guard let statusFrame else { return nil }
        if let renderedSplit, showsWideWeatherDuringSplit(renderedSplit) {
            let local = NSPoint(x: pointer.x - statusFrame.minX, y: pointer.y - statusFrame.minY)
            let outline = MenuBarCapsuleShape.movingOutline(leading: renderedSplit.musicFrame,
                trailing: renderedSplit.weatherFrame, progress: renderedSplit.progress)
            return outline.contains(local) ? (.weather, statusFrame) : nil
        }
        if capsuleContains(pointer, in: statusFrame) { return (.weather, statusFrame) }
        return nil
    }

    private func syncCapsuleInputPanel() {
        guard !displaysSleeping, let native = nativeStatusImageFrame, let window = status.button?.window,
              window.isVisible, !backgrounded, menuBarVisible(on: native, window: window) else {
            if liteSplitAnchor != nil {
                liteSplitAnchor = nil
                displayStatusImages()
            }
            capsuleInputView.cancelPress()
            capsuleInputView.setCoverHover(nil, animated: false)
            capsuleInputFrame = nil
            if capsuleInputPanel.isVisible { capsuleInputPanel.orderOut(nil) }
            return
        }
        placeCapsuleInputPanel(at: statusImageFrame ?? native)
    }

    private func menuBarVisible(on frame: NSRect, window: NSWindow) -> Bool {
        let center = NSPoint(x: frame.midX, y: frame.midY)
        guard let screen = NSScreen.screens.first(where: { $0.frame.contains(center) }),
              DisplaySpaces.isFullScreen(on: screen) else { return true }
        return window.occlusionState.contains(.visible)
    }

    private func placeCapsuleInputPanel(at frame: NSRect) {
        // Keep fractional image coordinates inside the panel: WindowServer rounds the panel itself.
        let panelFrame = capsuleInputView.transitionImage == nil ? frame : frame.integral
        let imageOrigin = NSPoint(x: frame.minX - panelFrame.minX, y: frame.minY - panelFrame.minY)
        if capsuleInputFrame != frame || capsuleInputView.transitionImageOrigin != imageOrigin {
            capsuleInputFrame = frame
            capsuleInputView.transitionImageOrigin = imageOrigin
            if capsuleInputPanel.frame != panelFrame { capsuleInputPanel.setFrame(panelFrame, display: true) }
        }
        let passesClicks = NSEvent.modifierFlags.contains(.command)
        if capsuleInputPanel.ignoresMouseEvents != passesClicks {
            if passesClicks { capsuleInputView.cancelPress() }
            capsuleInputPanel.ignoresMouseEvents = passesClicks
        }
        if !capsuleInputPanel.isVisible { capsuleInputPanel.orderFrontRegardless() }
    }

    private func entryFrame(_ item: NSStatusItem) -> NSRect? {
        guard item.isVisible, let button = item.button, let window = button.window else { return nil }
        let anchor = window.convertToScreen(button.convert(button.bounds, to: nil))
        let center = NSPoint(x: anchor.midX, y: anchor.midY)
        guard anchor.width > 0, NSScreen.screens.contains(where: { screen in
            screen.frame.contains(center) && screen.frame.maxY - center.y < max(48, screen.safeAreaInsets.top + 12)
        }) else { return nil }
        return anchor
    }

    private var interfaceAppearance: NSAppearance { appearance.windowAppearance ?? NSApp.effectiveAppearance }

    private var statusScheme: ColorScheme {
        interfaceAppearance.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua ? .dark : .light
    }

    private func statusImage<V: View>(_ view: V, button: NSStatusBarButton,
                                      reusingContent: NSImage? = nil) -> MenuBarCapsuleImage? {
        let scheme = statusScheme
        let scale = button.window?.backingScaleFactor ?? NSScreen.main?.backingScaleFactor ?? 2
        func render(_ layer: MenuBarCapsuleLayer) -> NSImage? {
            let renderer = ImageRenderer(content: view
                .environment(\.colorScheme, scheme)
                .environment(\.menuBarCapsuleLayer, layer))
            renderer.scale = scale
            let image = renderer.nsImage
            image?.isTemplate = false
            return image
        }
        guard let surface = render(.surface),
              let content = (reusingContent?.size == surface.size ? reusingContent : nil) ?? render(.content) else { return nil }
        return MenuBarCapsuleImage(surface: surface, content: content)
    }

    private func reportStatusItems() {
        let mode = statusScheme == .light ? "light" : "dark"
        logger.notice("Menu bar appearance: \(mode, privacy: .public)")
        if statusFrame == nil {
            let frame = status.button?.window?.frame.debugDescription ?? "none"
            logger.notice("Menu bar item visible=\(self.status.isVisible), window=\(frame, privacy: .public)")
        }
        let top = NSScreen.screens.first?.frame.maxY ?? 0
        for (name, frame, image) in [("weather", statusFrame, weatherStatusImage), ("music", musicFrame, musicStatusImage)] {
            guard let frame, let image else {
                logger.notice("Menu bar \(name, privacy: .public): no active item")
                continue
            }
            logger.notice("Menu bar \(name, privacy: .public): rect \(Int(frame.minX)),\(Int(top - frame.maxY)),\(Int(frame.width)),\(Int(frame.height)) image \(Int(image.size.width))×\(Int(image.size.height))")
        }
    }

    private func openPreviewWeather(compact: Bool) {
        guard let screen = musicScreen else { return }
        let menuHeight = max(24, screen.safeAreaInsets.top)
        let fallback = NSRect(x: screen.frame.maxX - 168, y: screen.frame.maxY - menuHeight,
                              width: 56, height: menuHeight)
        let anchor = statusFrame ?? fallback
        if compact {
            weatherPreviewPinned = true
            showWeatherHover(anchor: anchor)
        } else {
            showWeatherDetail(anchor: anchor)
        }
    }

    private func updateStatus() {
        guard !displaysSleeping else { return }
        resumePointerTracking()
        let visible = weather.showWeather || showsMusicCapsule
        if status.isVisible != visible { status.isVisible = visible }
        if !weather.showWeather, weatherPanel.isPresented { dismissWeather() }
        guard let button = status.button else { return }
        updateSplitTarget()
        button.appearance = appearance.windowAppearance
        button.imagePosition = .imageOnly
        button.title = ""
        _ = updateWeatherStatusImages(force: true)
        _ = updateMusicStatusImage(force: true)
        displayStatusImages()
        updateStatusAccessibility()
        syncCapsuleInputPanel()
        syncMusicTransport()
        updateCapsuleHover(reposition: true)
    }

    private func updateWeatherStatusImages(force: Bool = false) -> Bool {
        guard weather.showWeather, let button = status.button else { return false }
        let moving = weather.capsuleGlow && weather.tintScale > 0 && motion && !backgrounded
            && !displaysSleeping && weather.weather != nil
        let now = CACurrentMediaTime()
        let interval = weatherPanel.isPresented && !weatherDetailOpen ? 1.0 / 18.0 : Self.weatherTick
        // At rest the timer itself paces the glow. Allow minor scheduling jitter.
        let slack = timer?.timeInterval == Self.weatherTick ? 0.004 : 0.0
        guard force || (moving && button.window?.isVisible == true && now - lastWeatherImageAt >= interval - slack)
        else { return false }
        let time = moving ? now : nil
        func renderCapsule(minimumWidth: CGFloat, showsPrecipitation: Bool) -> MenuBarCapsuleImage? {
            let capsule = WeatherCapsule(model: weather, appearance: appearance, height: capsuleHeight,
                                         minimumWidth: minimumWidth, showsPrecipitation: showsPrecipitation, lightTime: time)
            return statusImage(capsule, button: button)
        }

        if force {
            weatherLightTime = nil
            weatherCapsuleRasterizer = weather.weather.flatMap { forecast in
                WeatherCapsuleLightRasterizer(code: forecast.code, day: forecast.isDay, tint: weather.tintScale,
                                              saturation: weather.capsuleTintSaturation, scheme: statusScheme)
            }
            narrowWeatherImage = renderCapsule(minimumWidth: MusicView.entryWidth, showsPrecipitation: false)
            if weather.liteCapsule {
                wideWeatherImage = nil
            } else {
                // Keep the group the same width before and after the capsules split.
                let musicAndGap = MusicView.entryWidth + capsuleGap
                let narrowWidth = narrowWeatherImage?.size.width ?? MusicView.entryWidth
                let pairedWidth = musicAndGap + narrowWidth
                wideWeatherImage = renderCapsule(minimumWidth: pairedWidth, showsPrecipitation: true)
                if let wideWidth = wideWeatherImage?.size.width, wideWidth > pairedWidth {
                    narrowWeatherImage = renderCapsule(minimumWidth: wideWidth - musicAndGap, showsPrecipitation: false)
                }
            }
        } else {
            // The foreground and measured bounds only change on a model or display update.
            guard weatherStatusImage != nil, weatherCapsuleRasterizer != nil else { return false }
            weatherLightTime = time
        }
        lastWeatherImageAt = now
        return true
    }

    private func updateSplitTarget() {
        let target: CGFloat = weather.showWeather && showsMusicCapsule ? 1 : 0
        let modeChanged = splitHasWeather != weather.showWeather || splitUsesLite != weather.liteCapsule
        splitUsesLite = weather.liteCapsule
        splitHasWeather = weather.showWeather
        let canAnimate = weather.showWeather && motion && !backgrounded && !displaysSleeping && !modeChanged
        guard splitTarget != target || (splitTask != nil && !canAnimate) else { return }
        let needsAnimation = splitTarget != nil && canAnimate && abs(splitProgress - target) > 0.001
        splitTarget = target
        splitTask?.cancel()
        guard needsAnimation else {
            splitTask = nil
            splitProgress = target
            liteSplitAnchor = nil
            return
        }
        if splitUsesLite, liteSplitAnchor == nil, let frame = nativeStatusImageFrame,
           let window = status.button?.window, window.isVisible, menuBarVisible(on: frame, window: window) {
            liteSplitAnchor = liteOverlayAnchor(for: frame)
        }
        let from = splitProgress
        let duration = max(0.16, 0.46 * abs(target - from))
        let start = CACurrentMediaTime()
        splitTask = Task { @MainActor [weak self] in
            while !Task.isCancelled {
                guard let self else { return }
                let elapsed = min(1, (CACurrentMediaTime() - start) / duration)
                let eased = elapsed * elapsed * (3 - 2 * elapsed)
                splitProgress = from + (target - from) * eased
                if elapsed >= 1 {
                    if liteSplitAnchor != nil {
                        displayStatusImages()
                        await settleLiteSplitAnchor()
                        guard !Task.isCancelled else { return }
                    }
                    splitTask = nil
                    liteSplitAnchor = nil
                    if !showsMusicCapsule { musicStatusImage = nil }
                    displayStatusImages()
                    syncCapsuleInputPanel()
                    return
                }
                displayStatusImages()
                try? await Task.sleep(for: .milliseconds(16))
            }
        }
    }

    private var liteTransitionMatchesNativeFrame: Bool {
        guard let frame = capsuleInputFrame, let native = nativeStatusImageFrame else { return false }
        let anchor = liteOverlayAnchor(for: native)
        return abs(frame.maxX - anchor.x) <= 0.5 && abs(frame.midY - anchor.y) <= 0.5
            && abs(frame.width - native.width) <= 0.5
    }

    private func liteOverlayAnchor(for native: NSRect) -> NSPoint {
        // The compositor shifts the image one backing pixel right of the button frame.
        let pixel = 1 / statusBackingScale
        return NSPoint(x: native.maxX + pixel, y: native.midY)
    }

    private func settleLiteSplitAnchor() async {
        let start = CACurrentMediaTime()
        // AppKit can report the final frame before the composited menu bar finishes reflowing.
        let earliestHandoff = start + (splitProgress == 0 ? 0.54 : 0)
        let deadline = max(start + 0.58, earliestHandoff + 0.14)
        var matchingSince: TimeInterval?
        while !Task.isCancelled, liteSplitAnchor != nil, CACurrentMediaTime() < deadline {
            if liteTransitionMatchesNativeFrame {
                let now = CACurrentMediaTime()
                if now >= earliestHandoff, let matchingSince, now - matchingSince >= 0.06 { return }
                matchingSince = matchingSince ?? now
            } else {
                matchingSince = nil
            }
            do { try await Task.sleep(for: .milliseconds(16)) } catch { return }
        }
        // A layout change from another menu-bar item can legitimately move our slot.
        // Slide the overlay to the new position before handing it back.
        guard let anchor = liteSplitAnchor, let native = nativeStatusImageFrame else { return }
        let destination = liteOverlayAnchor(for: native)
        for step in 1...7 {
            do { try await Task.sleep(for: .milliseconds(16)) } catch { return }
            guard liteSplitAnchor != nil else { return }
            let progress = CGFloat(step) / 7
            let eased = progress * progress * (3 - 2 * progress)
            liteSplitAnchor = NSPoint(x: anchor.x + (destination.x - anchor.x) * eased,
                                      y: anchor.y + (destination.y - anchor.y) * eased)
            displayStatusImages()
        }
    }

    private func presentStatusImage(_ image: NSImage, reservingWidth: CGFloat? = nil) {
        guard let button = status.button else { return }
        if let anchor = liteSplitAnchor, let reservingWidth {
            // Keep the visual position while macOS moves the native slot to accommodate the new width.
            let size = image.size
            let placeholderSize = NSSize(width: reservingWidth, height: size.height)
            if status.length != reservingWidth { status.length = reservingWidth }
            if capsuleInputView.transitionImage == nil || button.image?.size != placeholderSize {
                button.image = NSImage(size: placeholderSize, flipped: false) { _ in true }
            }
            capsuleInputView.transitionImage = image
            placeCapsuleInputPanel(at: NSRect(x: anchor.x - size.width, y: anchor.y - size.height / 2,
                                              width: size.width, height: size.height))
        } else {
            if status.length != image.size.width { status.length = image.size.width }
            button.image = image
            capsuleInputView.transitionImage = nil
        }
    }

    private func displayStatusImages(onlyWeatherMoved: Bool = false) {
        guard let button = status.button else { return }
        // On one visible desktop, animate just the two light spots in our existing panel.
        // The native item always retains both capsules, their borders, text and controls.
        let hadGlow = capsuleInputView.idleWeatherGlow != nil
        if onlyWeatherMoved, timer?.timeInterval == Self.weatherTick, splitTask == nil,
           liteSplitAnchor == nil, capsuleInputPanel.isVisible, capsuleInputFrame != nil,
           capsuleInputPanel.occlusionState.contains(.visible), NSScreen.screens.count == 1,
           let screen = button.window?.screen, !DisplaySpaces.isFullScreen(on: screen),
           let weatherStatusImage, let weatherLightTime, let weatherCapsuleRasterizer {
            let size = weatherStatusImage.size
            capsuleInputView.idleWeatherGlow = statusBitmap(size: size) { context in
                let frame = CGRect(origin: .zero, size: size)
                let shape = MenuBarCapsuleShape.outline(height: size.height)
                context.addPath(shape.inset(by: 0.5).path(in: frame).cgPath)
                context.clip()
                weatherCapsuleRasterizer.drawGlow(in: frame, time: weatherLightTime, context: context)
                weatherStatusImage.content.draw(in: frame, from: .zero, operation: .destinationOut, fraction: 1)
            }
            if hadGlow { return }
        } else {
            capsuleInputView.idleWeatherGlow = nil
        }
        let separateGlow = capsuleInputView.idleWeatherGlow != nil
        let scheme = statusScheme
        if weather.showWeather, splitTask != nil, !(splitUsesLite && splitProgress == 0),
           let narrowWeatherImage, let musicStatusImage,
           splitUsesLite || wideWeatherImage != nil {
            let wideImage = wideWeatherImage
            let progress = splitProgress
            let opening = max(0, (progress - 0.76) / 0.24)
            let gap = capsuleGap * opening * opening * (3 - 2 * opening)
            let growth = min(1, progress / 0.76)
            let originalMusicWidth = musicStatusImage.size.width
            let musicWidth = splitUsesLite
                ? (originalMusicWidth * growth * (2 - growth)).rounded()
                : originalMusicWidth + (capsuleGap - gap) / 2
            let musicHeight = min(capsuleHeight, musicWidth)
            let musicFrame = NSRect(x: 0, y: (capsuleHeight - musicHeight) / 2, width: musicWidth, height: musicHeight)
            let weatherX = musicFrame.maxX + gap
            let size = wideImage?.size ?? CGSize(width: weatherX + narrowWeatherImage.size.width, height: capsuleHeight)
            let frame = NSRect(origin: .zero, size: size)
            let weatherFrame = NSRect(x: weatherX, y: 0, width: size.width - weatherX, height: size.height)
            let transition = MenuBarCapsuleTransition(frame: frame, musicFrame: musicFrame, weatherFrame: weatherFrame,
                                                      progress: progress)
            renderedSplit = transition
            let image = statusBitmap(size: size) { context in
                transition.draw(wide: wideImage, music: musicStatusImage, weather: narrowWeatherImage,
                                scheme: scheme, in: context)
            }
            let reservedWidth = musicWidth > 0 || splitTarget == 1
                ? narrowWeatherImage.size.width + originalMusicWidth + capsuleGap
                : size.width
            presentStatusImage(image, reservingWidth: splitUsesLite ? reservedWidth : nil)
            return
        }
        renderedSplit = nil
        let musicImage = showsMusicCapsule ? musicStatusImage : nil
        let weatherImage = weatherStatusImage
        let gap = musicImage != nil && weatherImage != nil ? capsuleGap : 0
        let weatherX = (musicImage?.size.width ?? 0) + gap
        let size = CGSize(width: weatherX + (weatherImage?.size.width ?? 0), height: capsuleHeight)
        if size.width > 0 {
            let image = statusBitmap(size: size) { [weatherLightTime, weatherCapsuleRasterizer] context in
                let capsule = MenuBarCapsuleShape.outline(height: size.height)
                func draw(_ image: MenuBarCapsuleImage, x: CGFloat, lightsWeather: Bool = false) {
                    let frame = NSRect(origin: NSPoint(x: x, y: 0), size: image.size)
                    MenuBarCapsuleChrome.draw(outline: capsule.path(in: frame), scheme: scheme, in: context) {
                        if lightsWeather, let weatherLightTime, let weatherCapsuleRasterizer {
                            weatherCapsuleRasterizer.drawBase(in: frame, context: context)
                            if !separateGlow {
                                weatherCapsuleRasterizer.drawGlow(in: frame, time: weatherLightTime, context: context)
                            }
                        } else {
                            image.surface.draw(in: frame)
                        }
                        image.content.draw(in: frame)
                    }
                }
                if let musicImage { draw(musicImage, x: 0) }
                if let weatherImage { draw(weatherImage, x: weatherX, lightsWeather: true) }
            }
            presentStatusImage(image, reservingWidth: liteSplitAnchor == nil ? nil : size.width)
        } else {
            capsuleInputView.transitionImage = nil
            if status.isVisible {
                status.length = NSStatusItem.squareLength
                let symbol = weather.showWeather ? "cloud.sun" : "music.note"
                let image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)
                image?.isTemplate = true
                button.image = image
            } else {
                button.image = nil
            }
        }
    }

    private var statusBackingScale: CGFloat {
        status.button?.window?.backingScaleFactor ?? NSScreen.main?.backingScaleFactor ?? 2
    }

    private func statusBitmap(size: CGSize, draw: @escaping (CGContext) -> Void) -> NSImage {
        let width = Int(ceil(size.width * statusBackingScale))
        let height = Int(ceil(size.height * statusBackingScale))
        if let space = CGColorSpace(name: CGColorSpace.sRGB),
           let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                   bytesPerRow: 0, space: space, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) {
            context.scaleBy(x: CGFloat(width) / size.width, y: CGFloat(height) / size.height)
            NSGraphicsContext.saveGraphicsState()
            NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: false)
            draw(context)
            NSGraphicsContext.restoreGraphicsState()
            if let bitmap = context.makeImage() { return NSImage(cgImage: bitmap, size: size) }
        }
        return NSImage(size: size, flipped: false) { _ in
            guard let context = NSGraphicsContext.current?.cgContext else { return false }
            draw(context)
            return true
        }
    }

    private func updateStatusAccessibility() {
        guard let button = status.button else { return }
        var label = "Barbarbar"
        if weather.showWeather {
            label += " 天气"
            if let forecast = weather.weather {
                let condition = forecast.conditionText ?? Weather.appearance(forecast.code, day: forecast.isDay).name
                label += "，\(condition)，\(weather.temperature(forecast.temperature))"
                if !usesLiteWeatherCapsule, let rain = forecast.rain {
                    label += "，降水概率 " + rain.formatted(.number.precision(.fractionLength(0))) + "%"
                }
            }
        }
        if showsMusicCapsule, let track = menuBarMusicTrack {
            label += weather.showWeather ? "，音乐，" : " 音乐，"
            label += "\(track.title)，\(track.artist)"
            if !track.playing { label += "，已暂停" }
            let actionName = track.playing ? "暂停音乐" : "播放音乐"
            let transportAction = musicTransportTrack == nil || musicFlyoutLayout.returnStage != nil ? "打开音乐播控" : "关闭音乐播控"
            button.setAccessibilityCustomActions(track.systemSession && SystemMedia.executable != nil ? [
                NSAccessibilityCustomAction(name: transportAction, target: self, selector: #selector(toggleMusicTransport)),
                NSAccessibilityCustomAction(name: actionName, target: self, selector: #selector(toggleMusicPlayback))
            ] : [])
        } else {
            button.setAccessibilityCustomActions([])
        }
        button.setAccessibilityLabel(label)
    }

    @objc private func toggleMusicPlayback() -> Bool {
        enqueueMenuBarCommand(.playPause)
    }

    @discardableResult
    private func enqueueMenuBarCommand(_ command: SystemMedia.Command) -> Bool {
        guard canControlMusic, let track = menuBarMusicTrack, menuBarCommands.count < 16 else { return false }
        if let session = menuBarCommandSession, session.player != track.player || session.pid != track.pid { return false }
        menuBarCommands.append(command)
        guard menuBarCommandTask == nil else { return true }
        menuBarCommandSession = track
        menuBarCommandTask = Task { @MainActor [weak self] in
            guard let self else { return }
            defer {
                menuBarCommands.removeAll(keepingCapacity: true)
                menuBarCommandSession = nil
                menuBarCommandTask = nil
            }
            while !Task.isCancelled, !menuBarCommands.isEmpty {
                let next = menuBarCommands.removeFirst()
                guard await music.controlFromCapsule(next, session: track) else {
                    logger.notice("Menu bar playback command was not accepted")
                    break
                }
            }
        }
        return true
    }

    private static let settingsMenuIcon: NSImage? = {
        guard let url = Bundle.main.url(forResource: "BarbarbarTray", withExtension: "png"),
              let image = NSImage(contentsOf: url) else { return nil }
        image.size = NSSize(width: 16, height: 16)
        image.isTemplate = false
        return image
    }()

    private func showStatusMenu(_ sender: NSStatusBarButton) {
        dismissWeather()
        dismissMusic()
        let menu = NSMenu()
        menu.appearance = interfaceAppearance
        let settings = menu.addItem(withTitle: "Barbarbar 设置…", action: #selector(showSettings), keyEquivalent: ",")
        settings.target = self
        settings.image = Self.settingsMenuIcon
        menu.addItem(withTitle: "打开歌词管理…", action: #selector(showLyricLibraryFromMenu), keyEquivalent: "").target = self
        let lyricsVisibility = music.notchLyrics.enabled ? "隐藏 \(NotchLyricsOptions.displayName)" : "显示 \(NotchLyricsOptions.displayName)"
        menu.addItem(withTitle: lyricsVisibility, action: #selector(toggleLyricsVisibility), keyEquivalent: "").target = self
        if notchLyricsPanel.canExpand {
            let label = NotchLyricsOptions.expansionLabel(expanded: notchLyricsPanel.expanded)
            menu.addItem(withTitle: label, action: #selector(toggleNotchLyrics), keyEquivalent: "").target = self
        }
        menu.addItem(.separator())
        let hidePaused = menu.addItem(withTitle: NotchLyricsOptions.hideWhenPausedLabel,
                                      action: #selector(togglePausedLyricsVisibility), keyEquivalent: "")
        hidePaused.target = self
        hidePaused.state = music.notchLyrics.hidesWhenPaused ? .on : .off
        let hideInFullScreen = menu.addItem(withTitle: NotchLyricsOptions.hideInFullScreenLabel,
                                            action: #selector(toggleFullScreenLyricsVisibility), keyEquivalent: "")
        hideInFullScreen.target = self
        hideInFullScreen.state = music.notchLyrics.hidesInFullScreen ? .on : .off
        menu.addItem(.separator())
        menu.addItem(withTitle: "退出 Barbarbar", action: #selector(quit), keyEquivalent: "q").target = self
        menu.popUp(positioning: nil, at: NSPoint(x: 0, y: sender.bounds.height), in: sender)
    }

    @objc private func toggleLyricsVisibility() {
        music.notchLyrics.enabled.toggle()
    }

    @objc private func togglePausedLyricsVisibility() {
        music.notchLyrics.hidesWhenPaused.toggle()
        refreshNotchLyrics()
    }

    @objc private func toggleFullScreenLyricsVisibility() {
        music.notchLyrics.hidesInFullScreen.toggle()
        refreshNotchLyrics()
    }

    private func refreshNotchLyrics() {
        guard !displaysSleeping, !backgrounded else { return }
        notchLyricsPanel.refresh(active: true)
    }

    @objc private func toggleNotchLyrics() {
        guard !displaysSleeping, !backgrounded else { return }
        notchLyricsPanel.toggle()
    }

    private func rememberNativeCapsulePress(_ event: NSEvent, point: NSPoint) {
        nativeCapsulePress = nil
        // AppKit can deliver the press through a replica of the menu bar item.
        // Only statusClicked consumes this sample, and it still checks both hit targets.
        guard event.window !== capsuleInputPanel, !event.modifierFlags.contains(.command),
              let hit = capsule(at: point) else { return }
        if hit.capsule == .music, musicCapsuleAction(at: point, in: hit.frame) == nil {
            return
        }
        nativeCapsulePress = (point, hit.capsule)
    }

    @objc private func statusClicked(_ sender: NSStatusBarButton) {
        if let event = NSApp.currentEvent, event.type == .leftMouseUp || event.type == .rightMouseUp {
            let point = event.window?.convertPoint(toScreen: event.locationInWindow) ?? event.locationInWindow
            let press = nativeCapsulePress
            nativeCapsulePress = nil
            if event.type == .leftMouseUp {
                guard let press else { return }
                statusPointerReleased(event, at: point, startedAt: press.point, pressed: press.capsule)
            } else {
                statusPointerReleased(event, at: point)
            }
        } else if weather.showWeather {
            toggleWeather(at: NSEvent.mouseLocation, timestamp: ProcessInfo.processInfo.systemUptime)
        } else {
            _ = toggleMusicPlayback()
        }
    }

    private func statusPointerReleased(_ event: NSEvent, at pointer: NSPoint, startedAt start: NSPoint? = nil,
                                       pressed: MenuBarCapsule? = nil) {
        guard let hit = capsule(at: pointer), pressed == nil || pressed == hit.capsule else { return }
        if event.type == .rightMouseUp, let button = status.button {
            showStatusMenu(button)
        } else if hit.capsule == .music {
            guard let start, !event.modifierFlags.contains(.command),
                  let action = musicCapsuleAction(at: start, in: hit.frame),
                  action == musicCapsuleAction(at: pointer, in: hit.frame) else { return }
            switch action {
            case .controls: _ = toggleMusicTransport()
            case .playPause: _ = toggleMusicPlayback()
            }
        } else {
            toggleWeather(at: pointer, timestamp: event.timestamp)
        }
    }

    private func toggleWeather(at cursor: NSPoint, timestamp: TimeInterval) {
        guard weather.showWeather else { return }
        if weatherDetailOpen {
            if weatherFlyoutIsPresented, weatherFlyoutLayout.returnStage == nil {
                returnWeatherToHover()
                return
            }
            dismissWeather()
        }
        dismissMusic()
        let anchor = statusFrame ?? NSRect(x: cursor.x - 10, y: cursor.y - capsuleHeight / 2, width: 20, height: capsuleHeight)
        weatherOpenedAt = timestamp
        showWeatherDetail(anchor: anchor)
        if checkMenuBar { logger.notice("Menu bar weather detail opened") }
    }

    private func dismissWeather() {
        if checkMenuBar && weatherDetailOpen { logger.notice("Menu bar weather detail closed") }
        let wasDetail = weatherDetailOpen
        weatherDismissedUntilExit = true
        weatherDetailOpen = false
        weatherPreviewPinned = false
        weatherGlassMotion.stop()
        weatherFlyoutLayout.isDismissing = true
        weatherLayoutGeneration += 1
        weatherFlyoutTransition += 1
        weatherPanel.dismiss(animated: animatesFlyoutDismissal, duration: wasDetail ? 0.16 : 0.12)
        weatherAlertWindow = nil
    }

    private func hideWeatherHover() {
        if !weatherDetailOpen && !weatherPreviewPinned { hideHover(weatherPanel) }
    }

    private func showWeatherHover(anchor: NSRect) {
        guard let screen = weatherScreen(anchor: anchor) else { return }
        let size = CGSize(width: min(WeatherView.hoverSize.width, screen.visibleFrame.width),
                          height: WeatherView.hoverSize.height)
        weatherPanel.prepareForPresentation()
        weatherFlyoutLayout.isDismissing = false
        weatherFlyoutLayout.phase = .quick
        weatherFlyoutLayout.returnStage = nil
        weatherPanel.title = "Barbarbar 天气速览"
        weatherPanel.ignoresMouseEvents = true
        installWeatherFlyoutIfNeeded()
        weatherPanel.present(weatherFrame(anchor: anchor, size: size, screen: screen))
    }

    private func showWeatherDetail(anchor: NSRect) {
        guard let screen = weatherScreen(anchor: anchor) else { return }
        let morphs = motion && weatherFlyoutIsPresented && weatherFlyoutLayout.phase == .quick
        weatherPanel.prepareForPresentation()
        weatherFlyoutLayout.isDismissing = false
        weatherFlyoutLayout.returnStage = nil
        weatherFlyoutLayout.dataCenterAnchor = nil
        weatherDetailOpen = true
        weatherPreviewPinned = false
        weatherHeightLimit = max(180, menuBarFlyoutTop(on: screen) - screen.visibleFrame.minY)
        let width = min(512, screen.visibleFrame.width)
        let initialHeight = (weather.weather == nil ? 275.0 : 742.0) - FlyoutChrome.inset
        let height = min(weatherHeightLimit, weatherNaturalHeight ?? initialHeight)
        let size = CGSize(width: width, height: height)
        weatherFlyoutLayout.detailSize = size
        weatherPanel.title = "Barbarbar 天气详情"
        weatherPanel.ignoresMouseEvents = false
        weatherPanel.acceptsMouseMovedEvents = true
        let target = weatherFrame(anchor: anchor, size: size, screen: screen)
        if motion {
            if !morphs {
                weatherFlyoutLayout.phase = .fadingQuick
                installWeatherFlyoutIfNeeded()
                weatherPanel.alphaValue = 0
                let seed = flyoutSeed(at: target, sideInset: FlyoutChrome.inset, bottomInset: FlyoutChrome.inset)
                weatherPanel.present(seed, key: true)
                let generation = weatherFlyoutTransition
                Task { @MainActor [weak self] in
                    try? await Task.sleep(for: .milliseconds(35))
                    guard let self, self.weatherFlyoutTransition == generation else { return }
                    self.expandWeatherGlass(anchor: anchor, screen: screen, original: seed, generation: generation)
                }
            } else {
                animateWeatherDetail(anchor: anchor, screen: screen)
            }
        } else {
            weatherFlyoutLayout.phase = .details
            installWeatherFlyoutIfNeeded()
            weatherPanel.present(target, key: true)
        }
    }

    private func animateWeatherDetail(anchor: NSRect, screen: NSScreen) {
        let generation = weatherFlyoutTransition
        let original = weatherPanel.frame
        weatherPanel.makeKeyAndOrderFront(nil)
        withAnimation(.easeOut(duration: 0.065), completionCriteria: .removed) {
            weatherFlyoutLayout.phase = .fadingQuick
        } completion: { [weak self] in
            guard let self, self.weatherFlyoutTransition == generation else { return }
            self.expandWeatherGlass(anchor: anchor, screen: screen, original: original, generation: generation)
        }
    }

    private func expandWeatherGlass(anchor: NSRect, screen: NSScreen, original: NSRect, generation: Int) {
        let size = weatherFlyoutLayout.detailSize
        var target = weatherFrame(anchor: anchor, size: size, screen: screen)
        target.origin.y = original.maxY - size.height
        weatherFlyoutLayout.phase = .expanding
        weatherGlassMotion.move(to: target, duration: 0.165) { [weak self] in
            guard let self, self.weatherFlyoutTransition == generation else { return }
            self.revealWeatherDetail(generation: generation)
        }
    }

    private func returnWeatherToHover() {
        let hit = capsule(at: NSEvent.mouseLocation)
        guard motion, weatherPanel.isVisible else {
            dismissWeather()
            if let hit, hit.capsule == .weather { weatherDismissedUntilExit = false; showWeatherHover(anchor: hit.frame) }
            return
        }
        weatherGlassMotion.stop()
        weatherFlyoutTransition += 1
        let generation = weatherFlyoutTransition
        weatherAlertWindow = nil
        weatherPanel.ignoresMouseEvents = true
        let original = weatherPanel.frame
        let hoverFrame = hit.flatMap { hit -> NSRect? in
            guard hit.capsule == .weather, let screen = weatherScreen(anchor: hit.frame) else { return nil }
            let size = CGSize(width: min(WeatherView.hoverSize.width, screen.visibleFrame.width), height: WeatherView.hoverSize.height)
            var frame = weatherFrame(anchor: hit.frame, size: size, screen: screen)
            frame.origin.y = original.maxY - frame.height
            return frame
        }
        withAnimation(.easeOut(duration: 0.065), completionCriteria: .removed) {
            weatherFlyoutLayout.returnStage = .fadingContent
        } completion: { [weak self] in
            guard let self, self.weatherFlyoutTransition == generation else { return }
            self.weatherFlyoutLayout.returnStage = .movingGlass
            self.weatherGlassMotion.move(to: hoverFrame ?? self.flyoutSeed(at: original, sideInset: FlyoutChrome.inset,
                                                                          bottomInset: FlyoutChrome.inset),
                duration: 0.145, finalOpacity: hoverFrame == nil ? 0 : 1) { [weak self] in
                guard let self, self.weatherFlyoutTransition == generation else { return }
                self.revealWeatherHover(generation: generation)
            }
        }
    }

    private func revealWeatherHover(generation: Int) {
        guard let hit = capsule(at: NSEvent.mouseLocation), hit.capsule == .weather else { dismissWeather(); return }
        weatherPanel.title = "Barbarbar 天气速览"
        withAnimation(.easeIn(duration: 0.065), completionCriteria: .removed) {
            weatherFlyoutLayout.returnStage = .revealingHover
        } completion: { [weak self] in
            guard let self, self.weatherFlyoutTransition == generation else { return }
            self.weatherFlyoutLayout.phase = .quick
            self.weatherFlyoutLayout.returnStage = nil
            self.weatherDetailOpen = false
            self.weatherDismissedUntilExit = false
            self.weatherHoverAnchor = hit.frame
        }
    }

    private func revealWeatherDetail(generation: Int) {
        withAnimation(.easeIn(duration: 0.075), completionCriteria: .removed) {
            weatherFlyoutLayout.phase = .revealingDetails
        } completion: { [weak self] in
            guard let self, self.weatherFlyoutTransition == generation else { return }
            self.weatherFlyoutLayout.phase = .details
            self.repositionOpenWeatherDetail()
            if let height = self.weatherNaturalHeight { self.resizeWeather(to: height, generation: self.weatherLayoutGeneration) }
        }
    }

    private func weatherScreen(anchor: NSRect) -> NSScreen? {
        NSScreen.screens.first { $0.frame.contains(NSPoint(x: anchor.midX, y: anchor.midY)) } ?? musicScreen
    }

    private func weatherFrame(anchor: NSRect, size: CGSize, screen: NSScreen) -> NSRect {
        let x = max(screen.visibleFrame.minX, min(anchor.midX - size.width / 2, screen.visibleFrame.maxX - size.width))
        return NSRect(x: x, y: menuBarFlyoutTop(on: screen) - size.height, width: size.width, height: size.height)
    }

    private func menuBarFlyoutTop(on screen: NSScreen) -> CGFloat {
        menuBarBottom(on: screen) - 1
    }

    private func menuBarBottom(on screen: NSScreen) -> CGFloat {
        let screenTop = screen.frame.maxY
        let visibleTop = screen.visibleFrame.maxY
        if visibleTop < screenTop { return visibleTop }

        // An auto-hidden menu bar can appear over the visible desktop area.
        let barHeight = max(screen.safeAreaInsets.top, NSStatusBar.system.thickness)
        return screenTop - barHeight
    }

    private func restoreWeatherAfterDisplayChange() {
        guard weatherDetailOpen, !displaysSleeping, !backgrounded else { return }
        if weatherFlyoutLayout.returnStage != nil {
            dismissWeather()
            return
        }
        if weatherFlyoutLayout.phase != .details {
            weatherFlyoutTransition += 1
            weatherGlassMotion.stop()
            weatherPanel.alphaValue = 1
            weatherFlyoutLayout.phase = .details
        }
        installWeatherFlyoutIfNeeded()
        repositionOpenWeatherDetail()
    }

    private func repositionOpenWeatherDetail() {
        guard weatherDetailOpen, weatherFlyoutLayout.phase == .details, weatherFlyoutLayout.returnStage == nil else { return }
        let old = weatherPanel.frame
        let anchor = statusFrame
        let anchorScreen = anchor.flatMap { anchor in
            NSScreen.screens.first { $0.frame.contains(NSPoint(x: anchor.midX, y: anchor.midY)) }
        }
        guard let screen = anchorScreen ?? weatherPanel.screen ?? musicScreen else { return }
        let available = screen.visibleFrame
        let preferredHeight = weatherNaturalHeight ?? weatherFlyoutLayout.detailSize.height
        let placement = (anchorScreen == nil ? nil : anchor) ??
            NSRect(x: old.midX, y: menuBarBottom(on: screen), width: 0, height: 0)
        weatherHeightLimit = max(180, menuBarFlyoutTop(on: screen) - available.minY)
        let size = CGSize(width: min(512, available.width), height: min(weatherHeightLimit, preferredHeight))
        let frame = weatherFrame(anchor: placement, size: size, screen: screen)
        if weatherFlyoutLayout.detailSize != size { weatherFlyoutLayout.detailSize = size }
        weatherPanel.present(frame)
    }

    private func installWeatherFlyoutIfNeeded() {
        // A new NSPanel contains an empty NSView before the SwiftUI host is installed.
        guard !weatherFlyoutHasContent else { return }
        weatherLayoutGeneration += 1
        let generation = weatherLayoutGeneration
        let view = NSHostingView(rootView: WeatherView(model: weather, appearance: appearance, compact: false,
            width: nil, height: nil, flyout: weatherFlyoutLayout, referenceDate: previewTime, measured: { [weak self] value in
                Task { @MainActor in self?.resizeWeather(to: value, generation: generation) }
            }, alertWindowChanged: { [weak self] window in
                guard let self, self.weatherLayoutGeneration == generation else { return }
                self.weatherAlertWindow = window
            },
            showSettings: { [weak self] in self?.showSettings() }, quit: { [weak self] in self?.quit() }))
        view.sizingOptions = []
        weatherPanel.appearance = appearance.windowAppearance
        weatherPanel.contentView = view
    }

    private func resizeWeather(to desired: CGFloat, generation: Int) {
        guard generation == weatherLayoutGeneration, weatherDetailOpen, weatherFlyoutLayout.returnStage == nil,
              desired.isFinite, weatherPanel.isVisible else { return }
        weatherNaturalHeight = max(96, ceil(desired))
        if weatherFlyoutLayout.phase == .fadingQuick {
            weatherFlyoutLayout.detailSize.height = min(weatherHeightLimit, weatherNaturalHeight ?? desired)
        }
        guard weatherFlyoutLayout.phase == .details else { return }
        let animate = motion && measuredWeatherHiddenItems == weather.hiddenDetailItems
        measuredWeatherHiddenItems = weather.hiddenDetailItems
        let old = weatherPanel.frame
        let height = min(weatherHeightLimit, weatherNaturalHeight ?? old.height)
        if weatherFlyoutLayout.detailSize.height != height { weatherFlyoutLayout.detailSize.height = height }
        guard abs(old.height - height) > 1 else { return }
        let frame = NSRect(x: old.minX, y: old.maxY - height, width: old.width, height: height)
        NSAnimationContext.runAnimationGroup { context in
            context.duration = animate ? (height > old.height ? 0.28 : 0.22) : 0
            context.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut)
            weatherPanel.animator().setFrame(frame, display: true)
        }
    }

    private func flyoutSeed(at frame: NSRect, sideInset: CGFloat = 0, bottomInset: CGFloat = 0) -> NSRect {
        let width = 22 + 2 * sideInset
        let height = 6 + bottomInset
        return NSRect(x: frame.midX - width / 2, y: frame.maxY - height, width: width, height: height)
    }

    private func handleMouse(_ type: NSEvent.EventType, at pointer: NSPoint, timestamp: TimeInterval, window: NSWindow? = nil) {
        if type != .rightMouseDown {
            notchLyricsPanel.headerMouseChanged(isDown: type == .leftMouseDown, at: pointer)
        }
        guard type != .leftMouseUp else { return }
        if musicFlyoutPanel.isPresented, !capsuleContains(pointer, in: musicFrame) {
            if musicTransportTrack != nil {
                let controls = musicFrame.flatMap { musicFlyoutFrame(anchor: $0, size: MusicTransportStrip.size) }
                if timestamp >= musicTransportOpenedAt, !(controls ?? musicGlassFrame).contains(pointer) {
                    dismissMusicTransport()
                }
            } else if !musicGlassFrame.contains(pointer) {
                dismissMusic()
            }
        }
        if menuTrackingDepth == 0 { notchLyricsPanel.dismissIfOutside(pointer) }
        if weatherDetailOpen, timestamp > weatherOpenedAt, capsule(at: pointer) == nil,
           !weatherGlassContains(pointer), window == nil || window !== weatherAlertWindow {
            dismissWeather()
        }
    }

    private func weatherGlassContains(_ point: NSPoint) -> Bool {
        let frame = weatherPanel.frame
        let inset = FlyoutChrome.inset
        // Weather glass reaches the top of its panel. Only the sides and foot have clear padding.
        let glass = frame.insetBy(dx: inset, dy: 0)
            .divided(atDistance: inset, from: .minYEdge).remainder
        let radius = weatherFlyoutLayout.cornerRadius(for: frame.size)
        return RoundedRectangle(cornerRadius: radius, style: .continuous).path(in: glass).contains(point)
    }

    @objc private func menuBeganTracking() {
        menuTrackingDepth += 1
        notchLyricsPanel.isTrackingMenu = true
        updateCapsuleHover()
    }

    @objc private func menuEndedTracking() {
        menuTrackingDepth = max(0, menuTrackingDepth - 1)
        notchLyricsPanel.isTrackingMenu = menuTrackingDepth > 0
        if menuTrackingDepth == 0 { updateCapsuleHover() }
    }

    @objc private func pointerTick() {
        guard !displaysSleeping, !backgrounded else { return }
        defer { adjustPointerTimer() }
        if lyricLibraryWindow?.isKeyWindow == true { music.spectrum.refreshInputAvailability() }
        syncCapsuleInputPanel()
        syncMusicTransport()
        refreshNotchLyrics()
        updateCapsuleHover()
        if weatherDetailOpen, weatherFlyoutLayout.phase == .details { weatherFlyoutLayout.sampleRainPointer() }
        guard splitTask == nil, menuTrackingDepth == 0 else { return }
        let weatherImageChanged = updateWeatherStatusImages()
        let musicImageChanged = updateMusicStatusImage()
        if weatherImageChanged || musicImageChanged {
            displayStatusImages(onlyWeatherMoved: weatherImageChanged && !musicImageChanged)
        }
    }

    private func resumePointerTracking() {
        trackPointerUntil = CACurrentMediaTime() + 0.8
        if timer != nil { startPointerTimer() }
    }

    private func adjustPointerTimer() {
        // Keep the native hit-test fallback alive even if a tracking event is missed.
        // Never slow playback, the pause fade, open panels or capsule transitions.
        let active = CACurrentMediaTime() < trackPointerUntil || music.track?.playing == true
            || music.awaitingTrackNavigation || notchLyricsPanel.needsFrequentRefresh
            || hoveredCapsule != nil || splitTask != nil || menuTrackingDepth != 0
            || weatherPanel.isVisible || musicFlyoutPanel.isVisible || menuBarCommandTask != nil
        if active { startPointerTimer(); return }
        let glow = weather.showWeather && weather.capsuleGlow && weather.tintScale > 0 && motion && weather.weather != nil
        startPointerTimer(interval: glow ? Self.weatherTick : 0.24)
    }

    private func startPointerTimer(interval: TimeInterval = LumiBarController.activeTick) {
        guard !displaysSleeping, !backgrounded, timer?.timeInterval != interval else { return }
        timer?.invalidate()
        let timer = Timer(timeInterval: interval, target: self, selector: #selector(pointerTick), userInfo: nil, repeats: true)
        self.timer = timer
        RunLoop.main.add(timer, forMode: .common)
    }

    @objc private func screensSleeping() {
        displaysSleeping = true
        splitTask?.cancel()
        splitTask = nil
        splitTarget = nil
        liteSplitAnchor = nil
        if weatherDetailOpen && weatherFlyoutLayout.returnStage == nil {
            // Retain the open detail state, but detach the live content until the display is available.
            weatherGlassMotion.stop()
            weatherFlyoutTransition += 1
            weatherLayoutGeneration += 1
            weatherPanel.dismiss(animated: false)
            weatherAlertWindow = nil
        } else {
            dismissWeather()
        }
        dismissMusic()
        notchLyricsPanel.hide()
        nativeCapsulePress = nil
        capsuleInputView.cancelPress()
        capsuleInputFrame = nil
        capsuleInputPanel.orderOut(nil)
        hoveredCapsule = nil
        weatherDismissedUntilExit = false
        musicDismissedUntilExit = false
        timer?.invalidate()
        timer = nil
    }

    @objc private func screensWoke() {
        displaysSleeping = false
        guard !backgrounded else { return }
        updateStatus()
        restoreWeatherAfterDisplayChange()
        startPointerTimer()
        music.checkAppleMusicWebPlayback(force: true)
        refreshNotchLyrics()
    }

    private func updateCapsuleHover(reposition: Bool = false) {
        let pointer = NSEvent.mouseLocation
        let hit = capsule(at: pointer)
        if hit?.capsule != .music { musicDismissedUntilExit = false }
        if hit?.capsule != .weather { weatherDismissedUntilExit = false }
        let nativeCapsuleVisible = capsuleInputFrame == nil && hit != nil && isNativeCapsuleVisible()
        guard (capsuleInputFrame != nil || nativeCapsuleVisible), !backgrounded, !displaysSleeping, menuTrackingDepth == 0,
              !NSEvent.modifierFlags.contains(.command) else {
            hoveredCapsule = nil
            capsuleInputView.setCoverHover(nil, animated: motion)
            hideWeatherHover()
            if musicTransportTrack == nil { hideHover(musicFlyoutPanel) }
            return
        }
        if let hit, hit.capsule != hoveredCapsule, capsuleInputFrame != nil,
           !capsuleInputPanel.occlusionState.contains(.visible) {
            // isVisible can stay true when WindowServer has covered the input panel.
            // Reorder only on arrival so a covered menu bar is never raised every tick.
            capsuleInputPanel.orderFrontRegardless()
        }
        hoveredCapsule = hit?.capsule
        if weatherDetailOpen, weatherFlyoutLayout.returnStage == .revealingHover, hit?.capsule != .weather { dismissWeather() }
        if musicTransportTrack != nil, musicFlyoutLayout.returnStage == .revealingHover, hit?.capsule != .music { dismissMusicTransport() }
        let cover = hit.flatMap { target in
            target.capsule == .music && musicCapsuleAction(at: pointer, in: target.frame) == .controls
                ? MusicView.entryCoverFrame(in: target.frame) : nil
        }
        capsuleInputView.setCoverHover(cover, animated: motion)
        if musicTransportTrack != nil {
            hideWeatherHover()
            return
        }

        if let hit, hit.capsule == .weather, !weatherDetailOpen, !weatherDismissedUntilExit, !weatherPreviewPinned {
            if reposition || hit.frame != weatherHoverAnchor || !weatherFlyoutIsPresented {
                showWeatherHover(anchor: hit.frame)
                weatherHoverAnchor = hit.frame
            }
        } else {
            hideWeatherHover()
        }
        if let hit, hit.capsule == .music, !musicDismissedUntilExit {
            if reposition || !musicFlyoutIsPresented { layoutMusic(anchor: hit.frame) }
        } else {
            hideHover(musicFlyoutPanel)
        }
    }

    private func isNativeCapsuleVisible() -> Bool {
        guard let frame = nativeStatusImageFrame, let window = status.button?.window, window.isVisible else { return false }
        return menuBarVisible(on: frame, window: window)
    }

    private func hideHover(_ panel: SurfacePanel) {
        panel.dismiss(animated: animatesFlyoutDismissal)
    }

    private func dismissMusic() {
        musicDismissedUntilExit = true
        if musicTransportTrack != nil { dismissMusicTransport() }
        else { hideHover(musicFlyoutPanel) }
    }

    @objc private func toggleMusicTransport() -> Bool {
        if musicTransportTrack != nil {
            if musicFlyoutIsPresented, musicFlyoutLayout.returnStage == nil {
                returnMusicToHover()
                return true
            }
            dismissMusicTransport()
        }
        guard canControlMusic, let track = menuBarMusicTrack, let anchor = musicFrame,
              let frame = musicFlyoutFrame(anchor: anchor, size: MusicTransportStrip.size) else { return false }
        let morphs = motion && musicFlyoutIsPresented
        musicFlyoutPanel.prepareForPresentation()
        dismissWeather()
        musicFlyoutLayout.returnStage = nil
        musicFlyoutLayout.transportPlaying = track.playing
        musicTransportTrack = track
        musicTransportOpenedAt = ProcessInfo.processInfo.systemUptime
        updateStatusAccessibility()
        musicFlyoutPanel.title = "Barbarbar 音乐播控"
        musicFlyoutPanel.ignoresMouseEvents = false
        if morphs {
            animateMusicTransport()
        } else if motion {
            musicFlyoutLayout.phase = .growingControls
            musicFlyoutPanel.alphaValue = 0
            presentMusicFlyout(anchor: anchor, frame: flyoutSeed(at: frame), key: true)
            musicFlyoutTransition += 1
            let transition = musicFlyoutTransition
            musicGlassMotion.move(to: MusicFlyoutGeometry.windowFrame(around: frame), duration: 0.17) { [weak self] in
                self?.revealMusicTransport(transition: transition)
            }
        } else {
            musicFlyoutLayout.phase = .controls
            presentMusicFlyout(anchor: anchor, frame: frame, key: true)
        }
        return true
    }

    private func animateMusicTransport() {
        // Keep the original pixel-aligned frame through the opaque glass portion of the transition.
        musicFlyoutPanel.makeKeyAndOrderFront(nil)
        musicFlyoutTransition += 1
        let transition = musicFlyoutTransition
        withAnimation(.easeOut(duration: 0.085), completionCriteria: .removed) {
            musicFlyoutLayout.phase = .fadingInformation
        } completion: { [weak self] in
            self?.shrinkMusicFlyout(transition: transition)
        }
    }

    private func shrinkMusicFlyout(transition: Int) {
        guard musicFlyoutTransition == transition else { return }
        withAnimation(.timingCurve(0.35, 0, 0.22, 1, duration: 0.17), completionCriteria: .removed) {
            musicFlyoutLayout.phase = .shrinkingGlass
        } completion: { [weak self] in
            self?.revealMusicTransport(transition: transition)
        }
    }

    private func revealMusicTransport(transition: Int) {
        guard musicFlyoutTransition == transition else { return }
        withAnimation(.easeIn(duration: 0.10), completionCriteria: .removed) {
            musicFlyoutLayout.phase = .revealingControls
        } completion: { [weak self] in
            guard let self, self.musicFlyoutTransition == transition else { return }
            self.musicFlyoutLayout.phase = .controls
        }
        syncMusicTransport()
    }

    private func returnMusicToHover() {
        let hit = capsule(at: NSEvent.mouseLocation)
        let phase = musicFlyoutLayout.phase
        guard motion else {
            dismissMusicTransport()
            if let hit, hit.capsule == .music { musicDismissedUntilExit = false; layoutMusic(anchor: hit.frame) }
            return
        }
        let hasHoverBacking = phase == .shrinkingGlass || phase == .fadingInformation
        musicGlassMotion.stop()
        musicFlyoutTransition += 1
        let transition = musicFlyoutTransition
        musicFlyoutPanel.ignoresMouseEvents = true
        let original = musicGlassFrame
        let hoverFrame = hit.flatMap { hit -> NSRect? in
            guard hit.capsule == .music, let track = menuBarMusicTrack,
                  var frame = musicInformationFrame(for: track, anchor: hit.frame) else { return nil }
            frame.origin.y = original.maxY - frame.height
            musicFlyoutLayout.infoWidth = frame.width
            return frame
        }
        withAnimation(.easeOut(duration: 0.075), completionCriteria: .removed) {
            musicFlyoutLayout.returnStage = .fadingContent
        } completion: { [weak self] in
            guard let self, self.musicFlyoutTransition == transition else { return }
            if hasHoverBacking, let hoverFrame, hoverFrame == original {
                withAnimation(.easeInOut(duration: 0.14), completionCriteria: .removed) {
                    self.musicFlyoutLayout.phase = .information
                    self.musicFlyoutLayout.returnStage = .movingGlass
                } completion: { [weak self] in
                    guard let self, self.musicFlyoutTransition == transition else { return }
                    self.revealMusicHover(transition: transition)
                }
                return
            }
            self.musicFlyoutLayout.returnStage = .movingGlass
            let target = hoverFrame ?? self.flyoutSeed(at: original)
            self.musicGlassMotion.move(to: MusicFlyoutGeometry.windowFrame(around: target), duration: 0.17,
                finalOpacity: hoverFrame == nil ? 0 : 1) { [weak self] in
                guard let self, self.musicFlyoutTransition == transition else { return }
                self.revealMusicHover(transition: transition)
            }
        }
        updateStatusAccessibility()
    }

    private func revealMusicHover(transition: Int) {
        guard let hit = capsule(at: NSEvent.mouseLocation), hit.capsule == .music,
              let track = menuBarMusicTrack, let frame = musicInformationFrame(for: track, anchor: hit.frame) else {
            dismissMusicTransport()
            return
        }
        musicFlyoutLayout.infoWidth = frame.width
        presentMusicFlyout(anchor: hit.frame, frame: frame)
        musicFlyoutPanel.title = "Barbarbar 曲目信息"
        withAnimation(.easeIn(duration: 0.08), completionCriteria: .removed) {
            musicFlyoutLayout.returnStage = .revealingHover
        } completion: { [weak self] in
            guard let self, self.musicFlyoutTransition == transition else { return }
            self.musicFlyoutLayout.phase = .information
            self.musicFlyoutLayout.returnStage = nil
            self.musicTransportTrack = nil
            self.musicDismissedUntilExit = false
            self.musicFlyoutLayout.anchorX = hit.frame.midX - self.musicGlassFrame.minX
            self.updateStatusAccessibility()
            self.updateCapsuleHover(reposition: true)
        }
    }

    private func syncMusicTransport() {
        guard musicTransportTrack != nil else { return }
        guard showsMusicCapsule, let track = menuBarMusicTrack, track.systemSession else {
            dismissMusicTransport()
            return
        }
        musicTransportTrack = track
        if musicFlyoutLayout.transportPlaying != track.playing { musicFlyoutLayout.transportPlaying = track.playing }
        guard let anchor = musicFrame else { return }
        if musicFlyoutLayout.returnStage == .revealingHover, let frame = musicInformationFrame(for: track, anchor: anchor) {
            if musicFlyoutLayout.infoWidth != frame.width { musicFlyoutLayout.infoWidth = frame.width }
            presentMusicFlyout(anchor: anchor, frame: frame)
        } else if musicFlyoutLayout.returnStage == nil, !musicFlyoutLayout.phase.keepsOriginalWindow,
                  let frame = musicFlyoutFrame(anchor: anchor, size: MusicTransportStrip.size) {
            presentMusicFlyout(anchor: anchor, frame: frame)
        }
    }

    private func musicFlyoutFrame(anchor: NSRect, size: CGSize) -> NSRect? {
        guard let screen = NSScreen.screens.first(where: { $0.frame.contains(NSPoint(x: anchor.midX, y: anchor.midY)) }) else { return nil }
        let visible = MusicFlyoutGeometry.glassFrame(in: screen.visibleFrame)
        let x = max(visible.minX, min(anchor.midX - size.width / 2, visible.maxX - size.width))
        return NSRect(x: x, y: menuBarFlyoutTop(on: screen) - size.height, width: size.width, height: size.height)
    }

    private func dismissMusicTransport() {
        guard musicTransportTrack != nil else { return }
        musicGlassMotion.stop()
        musicFlyoutTransition += 1
        musicTransportTrack = nil
        musicDismissedUntilExit = true
        musicFlyoutPanel.dismiss(animated: animatesFlyoutDismissal, duration: 0.16)
        if music.track == nil { updateStatus() }
        else { updateStatusAccessibility() }
    }

    private func updateMusicStatusImage(force: Bool = false) -> Bool {
        if music.track == nil, showsMusicCapsule, musicStatusImage != nil { return false }
        guard showsMusicCapsule, let button = status.button, let track = menuBarMusicTrack else {
            guard force || musicStatusImage != nil else { return false }
            if splitTask == nil { musicStatusImage = nil }
            return true
        }
        let now = Date.now
        let movingTint = music.capsuleLighting.animates && track.playing && motion && music.artwork != nil
        let pointer = NSEvent.mouseLocation
        let hovered = menuTrackingDepth == 0 && !NSEvent.modifierFlags.contains(.command)
            && capsuleContains(pointer, in: musicFrame)
        let playback: MusicView.EntryPlayback?
        if !track.playing || hovered {
            let highlighted = hovered && musicFrame.map { musicControlContains(pointer, in: $0) } == true
            playback = .init(playing: track.playing, highlighted: highlighted,
                             enabled: canControlMusic)
        } else {
            playback = nil
        }
        let spectrumVisible = track.playing && playback == nil &&
            (music.previewSpectrum != nil || music.spectrumEnabled) && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        let movesSpectrum = spectrumVisible && motion
        let refreshInterval = movingTint || movesSpectrum ? 1.0 / 30.0 : 0.09
        guard force || playback != lastMusicPlayback || now.timeIntervalSince(lastMusicImageAt) > refreshInterval else { return false }
        lastMusicImageAt = now
        let bands = musicCapsuleSpectrum.bands(music: music, trackKey: track.key, visible: spectrumVisible,
                                                animated: movesSpectrum)
        let scheme = statusScheme
        let contentChanged = force || bands != lastMusicBars || music.artwork !== lastMusicArt || scheme != lastMusicScheme
            || playback != lastMusicPlayback
        guard contentChanged || movingTint || musicStatusImage == nil else { return false }
        lastMusicBars = bands
        lastMusicArt = music.artwork
        lastMusicScheme = scheme
        lastMusicPlayback = playback
        let entry = MusicView(model: music, appearance: appearance,
                              surface: .entry(height: capsuleHeight, bands: bands, playback: playback,
                                              lightTime: movingTint ? music.capsuleGlowTime() : nil)) { }
        musicStatusImage = statusImage(entry, button: button, reusingContent: contentChanged ? nil : musicStatusImage?.content)
        return true
    }

    private func layoutMusic(anchor: NSRect) {
        guard let track = menuBarMusicTrack, let frame = musicInformationFrame(for: track, anchor: anchor) else { return }
        musicFlyoutPanel.prepareForPresentation()
        musicFlyoutLayout.phase = .information
        musicFlyoutLayout.returnStage = nil
        musicFlyoutLayout.infoWidth = frame.width
        musicFlyoutPanel.title = "Barbarbar 曲目信息"
        musicFlyoutPanel.ignoresMouseEvents = true
        presentMusicFlyout(anchor: anchor, frame: frame)
    }

    private func musicInformationFrame(for track: Track, anchor: NSRect) -> NSRect? {
        guard let screen = NSScreen.screens.first(where: { $0.frame.contains(NSPoint(x: anchor.midX, y: anchor.midY)) })
        else { return nil }
        let width = min(MusicView.hoverWidth(for: track, appearance: appearance),
                        MusicFlyoutGeometry.glassFrame(in: screen.visibleFrame).width)
        return musicFlyoutFrame(anchor: anchor, size: CGSize(width: width, height: MusicView.hoverHeight))
    }

    private func presentMusicFlyout(anchor: NSRect, frame: NSRect, key: Bool = false) {
        let anchorX = anchor.midX - frame.minX
        if musicFlyoutLayout.anchorX != anchorX { musicFlyoutLayout.anchorX = anchorX }
        // A newly created NSPanel already has an empty AppKit content view.
        if !musicFlyoutHasContent {
            let view = MusicFlyoutHost(rootView: MusicCapsuleFlyout(layout: musicFlyoutLayout, model: music,
                appearance: appearance, send: { [weak self] command in self?.enqueueMenuBarCommand(command) }))
            view.sizingOptions = []
            musicFlyoutPanel.contentView = view
        }
        if musicFlyoutPanel.appearance != appearance.windowAppearance {
            musicFlyoutPanel.appearance = appearance.windowAppearance
        }
        musicFlyoutPanel.present(MusicFlyoutGeometry.windowFrame(around: frame), key: key)
    }

    @objc private func screensChanged() {
        DisplaySpaces.refresh()
        liteSplitAnchor = nil
        refreshNotchLyrics()
        updateStatus()
        restoreWeatherAfterDisplayChange()
    }

    @objc private func browserActivated(_ notification: Notification) {
        guard let app = notification.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication,
              AppleMusicWebPlayback.supportsBrowser(app.bundleIdentifier) else { return }
        music.checkAppleMusicWebPlayback(force: true)
    }

    @objc private func spaceChanged() {
        DisplaySpaces.refresh()
        notchLyricsPanel.hide()
        nativeCapsulePress = nil
        capsuleInputView.cancelPress()
        capsuleInputFrame = nil
        hoveredCapsule = nil
        if capsuleInputPanel.isVisible { capsuleInputPanel.orderOut(nil) }
        if liteSplitAnchor != nil {
            liteSplitAnchor = nil
            displayStatusImages()
        }
        hideWeatherHover()
        dismissMusic()
        weatherDismissedUntilExit = false
        musicDismissedUntilExit = false
        restoreWeatherAfterDisplayChange()
    }

    @objc private func sleeping() {
        backgrounded = true
        timer?.invalidate()
        timer = nil
        notchLyricsPanel.hide()
        syncCapsuleInputPanel()
        music.spectrum.stop()
        updateStatus()
    }

    @objc private func woke() {
        DisplaySpaces.refresh()
        backgrounded = false
        if music.spectrumEnabled { music.restartSpectrum() }
        updateStatus()
        restoreWeatherAfterDisplayChange()
        startPointerTimer()
        refreshNotchLyrics()
        refreshWeather()
    }

    @objc private func showSettings() {
        dismissWeather()
        dismissMusic()
        if settings == nil {
            let window = ManagementWindow(contentRect: NSRect(origin: .zero, size: SettingsView.windowSize),
                                        styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
                                        backing: .buffered, defer: false)
            window.isRestorable = false
            window.title = ReferenceRequest.isSettingsPreview ? "Barbarbar 设置预览" : "Barbarbar 设置"
            window.contentMinSize = NSSize(width: 730, height: 530)
            window.collectionBehavior = [.moveToActiveSpace]
            let content = SettingsView(appearance: appearance, weather: weather, music: music,
                                       parentWindow: { [weak window] in window },
                                       openLyricLibrary: { [weak self] in self?.showLyricLibrary() })
            installGlassContent(content, in: window)
            NotificationCenter.default.addObserver(self, selector: #selector(settingsWillClose(_:)),
                                                   name: NSWindow.willCloseNotification, object: window)
            window.center()
            settings = window
        }
        guard let settings else { return }
        let opening = !settings.isVisible && !settings.isMiniaturized
        if !preview, reference == nil, !checkMenuBar, NSApp.activationPolicy() != .regular {
            NSApp.setActivationPolicy(.regular)
        }
        NSApp.activate()
        if settings.isMiniaturized { settings.deminiaturize(nil) }
        settings.makeKeyAndOrderFront(nil)
        if opening { settings.makeFirstResponder(nil) }
    }

    @objc private func settingsWillClose(_ notification: Notification) {
        if NSApp.activationPolicy() == .regular { NSApp.setActivationPolicy(.accessory) }
    }

    @objc private func showLyricLibraryFromMenu() {
        let switching = NSApp.activationPolicy() == .regular && NSApp.isActive
        if let settings, settings.isVisible || settings.isMiniaturized { settings.close() }
        showLyricLibrary()
        // Only an explicit menu handoff can lose its activation to the pending
        // policy change. Never refocus after a normal close or subsequent input.
        guard switching, let editor = lyricLibraryWindow else { return }
        let start = ProcessInfo.processInfo.systemUptime
        Task { @MainActor [weak editor] in
            try? await Task.sleep(for: .milliseconds(80))
            let elapsed = ProcessInfo.processInfo.systemUptime - start
            guard let editor, editor.isVisible, !editor.isMiniaturized,
                  !NSApp.isActive, !NSApp.isHidden, NSApp.activationPolicy() == .accessory,
                  [CGEventType.leftMouseDown, .rightMouseDown, .keyDown].allSatisfy({
                      CGEventSource.secondsSinceLastEventType(.combinedSessionState, eventType: $0) > elapsed
                  }) else { return }
            NSApp.activate()
            editor.makeKeyAndOrderFront(nil)
        }
    }

    private func showLyricLibrary(selecting track: Track? = nil) {
        if lyricLibraryWindow == nil {
            let window = ManagementWindow(contentRect: NSRect(x: 0, y: 0, width: 960, height: 702),
                                  styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
                                  backing: .buffered, defer: false)
            window.title = "Barbarbar 歌词管理"
            window.identifier = LyricLibraryView.windowIdentifier
            window.contentMinSize = NSSize(width: 770, height: 522)
            window.collectionBehavior = [.moveToActiveSpace]
            let editing = LyricLibraryEditing()
            editing.window = window
            window.lyricEditing = editing
            window.delegate = window
            installGlassContent(LyricLibraryView(music: music, editing: editing), in: window)
            if preview || !window.setFrameUsingName("LumiBar Lyric Library") { window.center() }
            if !preview { window.setFrameAutosaveName("LumiBar Lyric Library") }
            lyricLibraryWindow = window
        }
        NSApp.activate()
        let opening = lyricLibraryWindow?.isVisible == false && lyricLibraryWindow?.isMiniaturized == false
        if lyricLibraryWindow?.isMiniaturized == true { lyricLibraryWindow?.deminiaturize(nil) }
        lyricLibraryWindow?.makeKeyAndOrderFront(nil)
        if opening { lyricLibraryWindow?.makeFirstResponder(nil) }
        if let track {
            let id = music.lyricLibrary.id(for: track)
            (lyricLibraryWindow as? ManagementWindow)?.lyricEditing?.locateSong(id)
        }
    }

    private func installGlassContent<Content: View>(_ content: Content, in window: NSWindow) {
        window.titlebarAppearsTransparent = true
        window.titlebarSeparatorStyle = .none
        window.isOpaque = false
        window.backgroundColor = .clear
        window.isReleasedWhenClosed = false
        window.appearance = appearance.windowAppearance

        let backdrop = NSVisualEffectView()
        backdrop.material = .sidebar
        backdrop.blendingMode = .behindWindow
        backdrop.state = .active
        let hosting = NSHostingView(rootView: content.defaultAppStorage(defaults))
        hosting.translatesAutoresizingMaskIntoConstraints = false
        backdrop.addSubview(hosting)
        window.contentView = backdrop
        NSLayoutConstraint.activate([
            hosting.leadingAnchor.constraint(equalTo: backdrop.leadingAnchor),
            hosting.trailingAnchor.constraint(equalTo: backdrop.trailingAnchor),
            hosting.topAnchor.constraint(equalTo: backdrop.topAnchor),
            hosting.bottomAnchor.constraint(equalTo: backdrop.bottomAnchor),
        ])
    }

    private func showReference(_ request: ReferenceRequest) {
        do {
            previewTime = try PreviewData.install(weather: weather, music: music, appearance: appearance, scene: request.scene)
        } catch {
            logger.error("Could not open visual fixture: \(error.localizedDescription)")
            NSApp.terminate(nil)
            return
        }
        appearance.theme = request.dark ? "Dark" : "Light"
        let size = request.scene.size
        let backdrop = Color.rgb(request.dark ? 0x171922 : 0xF3F5FA)
        let content: AnyView
        switch request.scene {
        case .music:
            content = AnyView(MusicView(model: music, appearance: appearance, surface: .referenceLyrics) { NSApp.terminate(nil) })
        case .settings:
            appearance.onThemeChange = { [weak self] in
                guard let self else { return }
                settings?.appearance = appearance.windowAppearance
                lyricLibraryWindow?.appearance = appearance.windowAppearance
            }
            showSettings()
            return
        case .capsule, .lite, .wide:
            let narrow = request.scene == .lite
            content = AnyView(WeatherCapsule(model: weather, appearance: appearance, height: 34,
                minimumWidth: narrow ? MusicView.entryWidth : minimumMenuBarWidth, showsPrecipitation: !narrow))
        case .weather, .hover, .alerts:
            content = AnyView(WeatherView(model: weather, appearance: appearance, compact: request.scene == .hover,
                width: size.width, height: size.height, referenceDate: previewTime, showSettings: {}, quit: {}))
        }
        let panel = SurfacePanel()
        panel.title = "Barbarbar Reference \(request.scene.rawValue)"
        panel.level = .floating
        panel.appearance = appearance.windowAppearance
        panel.contentView = NSHostingView(rootView: content.frame(width: size.width, height: size.height).background(backdrop)
            .environment(\.colorScheme, request.dark ? .dark : .light))
        panel.setContentSize(size)
        panel.center()
        referenceWindow = panel
        NSApp.activate()
        panel.present(panel.frame, key: true)
    }

    @objc private func quit() { NSApp.terminate(nil) }
}

