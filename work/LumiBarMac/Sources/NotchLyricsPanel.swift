import AppKit
import CoreText
import QuartzCore
import SwiftUI

struct LyricScreenLayout: Equatable {
    let camera: CGSize
    let center: CGFloat
    let top: CGFloat
    let menuHeight: CGFloat

    var notchless: Bool { camera.height == 0 }
    var hasCapsule: Bool { !notchless && camera.width < 3 * camera.height }
    // Bounds relative to the panel's top centre. The playing capsule is wider than
    // the camera cutout. Its lower edge nearly coincides with the safe area.
    var cameraDisplayFrame: CGRect {
        guard hasCapsule else {
            return CGRect(x: -camera.width / 2, y: 0, width: camera.width, height: camera.height)
        }
        // Measured at 2x on a 40 pt safe area: 295 x 66 px, 13 px from the top.
        let unit = camera.height / 40
        let width = min(reservedWidth - 14, 147.5 * unit)
        let shift = min(7 * unit, (reservedWidth - width) / 2)
        return CGRect(x: shift - width / 2, y: 6.5 * unit, width: width, height: 33 * unit)
    }
    static let textInset: CGFloat = 8
    var reservedWidth: CGFloat { notchless ? 0 : max(camera.width + 22, 162) }

    @MainActor static var screen: NSScreen? {
        NSScreen.screens.first { $0.safeAreaInsets.top > 0 } ?? NSScreen.main
    }

    @MainActor static var current: Self? { screen.map { Self(screen: $0) } }

    @MainActor init(screen: NSScreen) {
        // The macOS 27.3 playback capsule sits two points left of camera center.
        let adjustment: CGFloat = if #available(macOS 27.3, *) { 2 } else { 0 }
        let thickness = NSStatusBar.system.thickness
        let reserved = screen.safeAreaInsets.top == 0 ? screen.frame.maxY - screen.visibleFrame.maxY : 0
        self.init(frame: screen.frame, topInset: screen.safeAreaInsets.top,
                  left: screen.auxiliaryTopLeftArea, right: screen.auxiliaryTopRightArea,
                  menuHeight: reserved > 0 ? min(thickness, reserved) : thickness, adjustment: adjustment)
    }

    init(frame: CGRect, topInset: CGFloat, left: CGRect?, right: CGRect?, menuHeight: CGFloat, adjustment: CGFloat) {
        top = frame.maxY
        self.menuHeight = menuHeight
        if topInset > 0, let left, let right, right.minX > left.maxX {
            camera = CGSize(width: right.minX - left.maxX, height: topInset)
            center = (left.maxX + right.minX) / 2 - adjustment
        } else {
            camera = .zero
            center = frame.midX
        }
    }

    func compactWidth(_ requested: CGFloat) -> CGFloat {
        notchless ? requested : max(max(camera.width, 140) + 52, requested)
    }

    // Both directions share a screen anchor, including while the backdrop changes size.
    func triggerFrame(compactWidth: CGFloat) -> CGRect {
        if notchless {
            let height = min(22, max(0, floor(menuHeight)))
            let inset = max(0, floor((menuHeight - height) / 2))
            return CGRect(x: center - compactWidth / 2 + 4, y: top - inset - height,
                          width: 22, height: height)
        }
        return CGRect(x: center - max(camera.width, 140) / 2 - 24,
                      y: top - camera.height * 0.56 - 11, width: 22, height: 22)
    }

    var expandedHeaderHeight: CGFloat { notchless ? max(28, menuHeight) : camera.height }

    func toolbarBounds(trigger: CGRect) -> (leftEnd: CGFloat, rightStart: CGFloat, midY: CGFloat) {
        if notchless { return (center - 4, center + 4, trigger.midY) }
        return (min(center - reservedWidth / 2 - 4, trigger.minX - 2),
                max(center + reservedWidth / 2 + 4, trigger.maxX + 2), trigger.midY)
    }

    // Use screen coordinates in both AppKit and the scaled settings preview.
    func headerFrames(in frame: CGRect, compactWidth: CGFloat, toolsWidth: CGFloat, sideInset: CGFloat)
        -> (tools: CGRect, sources: CGRect) {
        let trigger = triggerFrame(compactWidth: compactWidth)
        let edges = toolbarBounds(trigger: trigger)
        let height = notchless ? trigger.height : 28
        let y = edges.midY - height / 2
        let inset: CGFloat = 22
        let preferred = frame.minX + inset - sideInset
        let start: CGFloat
        if notchless {
            // Keep the whole tool group together when a wide compact panel puts
            // the arrow at the left edge of the expanded window.
            let before = trigger.minX - 6 - toolsWidth
            start = before >= frame.minX + 8 ? min(preferred, before) : trigger.maxX + 6
        } else {
            start = max(frame.minX + 8 - sideInset, min(preferred, edges.leftEnd - toolsWidth))
        }
        let width = notchless ? toolsWidth : min(toolsWidth, max(0, edges.leftEnd - start))
        let tools = CGRect(x: start, y: y, width: width, height: height)
        let right = max(edges.rightStart, tools.maxX + 8)
        return (tools, CGRect(x: right, y: y, width: max(0, frame.maxX - inset - right), height: height))
    }
}

@MainActor
final class NotchLyricsPanel {
    private let music: MusicModel
    private let appearance: AppearanceModel
    private let openLyricLibrary: () -> Void
    private let openLyricLibraryForTrack: ((Track) -> Void)?
    private let panel = NotchLyricsWindow()
    private let triggerPanel = NotchLyricsWindow(interactive: true)
    private let trigger = NotchLyricsTrigger()
    private let separateBackdrop = NotchLyricsWindow()
    private let expandedPanel = NotchLyricsWindow(interactive: true, keyable: true)
    private let leadingWing = NotchLyricsWindow(interactive: true, keyable: true)
    private let trailingWing = NotchLyricsWindow()
    private let hintPanel = NotchLyricsWindow()
    private let hintView = NotchLyricsHintView()
    private let header = AttachedLyricsHeader()
    private lazy var tools = AttachedLyricsTools(music: music, prepareMenu: { [weak self] in
        self?.hideHint()
        self?.hoverBeganAt = .now
    }, openLyricLibrary: { [weak self] in
        self?.collapse()
        self?.openLyricLibrary()
    }, openLyricImport: { [weak self] in
        guard let self else { return }
        self.collapse(animated: false)
        NSApp.activate()
        self.music.importLyrics()
    })
    private let expansion = AttachedNotchExpansion()
    private let view = NotchLyricsView()
    private let glass = NSVisualEffectView()
    private let glassGeometry = NotchGlassGeometry()
    private lazy var systemGlass = host(NotchSystemGlass(geometry: glassGeometry, expansion: expansion))
    private let content = NSView()
    private let compactClip = NSView()
    private var expandedTint: NSView?
    private var closingTint: NSView?
    private let mask = CAShapeLayer()
    private var lastBorder: NotchLyricsBorder?
    private var presentation = NotchTextLayout()
    private var fontChoice: FontChoice?
    private var font = NSFont.systemFont(ofSize: 11.5, weight: .bold)
    private var chineseFont = NSFont.systemFont(ofSize: 11.5, weight: .bold)
    private var rowHeight: CGFloat = 0
    private var textRowHeight: CGFloat = 0
    private var compactTint = CompactLyricTint()
    private var compactStyle: (inputs: CompactStyleInputs, style: NotchLyricsStyle)?
    private var dimmedForPointer = false
    private var compactOutline: CompactNotchOutline?
    private var compactOpenness: CGFloat = 0
    private var compactTransition: CompactTransition?
    private var compactDisplayLink: CADisplayLink?
    private var restoresCompactImmediately = false
    private var hoverBeganAt: Date?
    var isTrackingMenu = false {
        didSet { if isTrackingMenu { hideHint() } }
    }
    private var isExpanded = false
    private var isActive = false
    private var missingTrackSince: Date?
    private var pauseBegan: (trackKey: String, instant: ContinuousClock.Instant)?
    private var shellGeometry: ShellGeometry?
    private var transition: Task<Void, Never>?
    private var collapseToken: UUID?

    private struct FontChoice: Equatable {
        let size: CGFloat
        let typography: LyricTypography
    }

    private struct CompactStyleInputs: Equatable {
        let options: NotchLyricsOptions
        let lighting: AlbumLighting
        let dark: Bool
        let primary: Color
        let secondary: Color
        let translationAccent: Color?
        let density: Double
        let effects: LyricInkOptions
    }

    private struct ShellGeometry: Equatable {
        let camera: CGSize
        let collapsedWidth: CGFloat
        let collapsedHeight: CGFloat
        let squareTop: Bool
        let roundsTop: Bool
        let glassInsets: NotchGlassInsets

        var usesNativeGlass: Bool { glassInsets.outset > 0 }
    }

    private struct CompactTransition {
        let from: CGFloat
        let target: CGFloat
        let startedAt: CFTimeInterval

        func openness(at time: CFTimeInterval) -> CGFloat {
            let duration = max(0.07, (target == 1 ? 0.22 : 0.20) * abs(target - from))
            let progress = min(1, max(0, (time - startedAt) / duration))
            let eased = target == 1 ? 1 - pow(1 - progress, 2.35) : progress * progress * (3 - 2 * progress)
            return progress == 1 ? target : from + (target - from) * eased
        }
    }

    private var expandedControls: [NotchLyricsWindow] { [expandedPanel, leadingWing, trailingWing] }
    private var expandedBackdrop: NotchLyricsWindow { shellGeometry?.usesNativeGlass == true ? panel : separateBackdrop }
    private var expandedBackdropVisible: Bool { shellGeometry != nil && expandedBackdrop.isVisible }
    private var animatesExpansion: Bool {
        appearance.animation && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
    }

    init(music: MusicModel, appearance: AppearanceModel, openLyricLibraryForTrack: ((Track) -> Void)? = nil,
         openLyricLibrary: @escaping () -> Void) {
        self.music = music
        self.appearance = appearance
        self.openLyricLibrary = openLyricLibrary
        self.openLyricLibraryForTrack = openLyricLibraryForTrack
        content.wantsLayer = true
        compactClip.wantsLayer = true
        compactClip.layer?.mask = mask
        compactClip.autoresizingMask = [.width, .height]
        systemGlass.autoresizingMask = [.width, .height]
        systemGlass.isHidden = true
        glass.blendingMode = .behindWindow
        glass.material = .hudWindow
        glass.state = .active
        glass.autoresizingMask = [.width, .height]
        view.autoresizingMask = [.width, .height]
        content.addSubview(systemGlass)
        compactClip.addSubview(glass)
        compactClip.addSubview(view)
        content.addSubview(compactClip)
        panel.contentView = content
        panel.title = "\(NotchLyricsOptions.displayName) 速览"

        trigger.isBordered = false
        trigger.focusRingType = .none
        trigger.target = self
        trigger.action = #selector(toggle)
        trigger.setAccessibilityIdentifier("LumiBar.notchLyrics.toggle")
        trigger.autoresizingMask = [.width, .height]
        triggerPanel.hasShadow = false
        triggerPanel.level = NSWindow.Level(rawValue: NSWindow.Level.statusBar.rawValue + 1)
        triggerPanel.contentView = trigger

        separateBackdrop.title = "\(NotchLyricsOptions.displayName) 玻璃背景"
        expandedPanel.title = "\(NotchLyricsOptions.displayName) 详情"
        leadingWing.title = "\(NotchLyricsOptions.displayName) 工具"
        trailingWing.title = "\(NotchLyricsOptions.displayName) 来源"
        for window in [panel, separateBackdrop, expandedPanel, leadingWing, trailingWing] {
            window.hasShadow = false
        }
        hintPanel.title = "\(NotchLyricsOptions.displayName) 提示"
        hintPanel.level = NSWindow.Level(rawValue: NSWindow.Level.statusBar.rawValue + 1)
        hintPanel.contentView = hintView
        expandedPanel.onCancel = { [weak self] in self?.collapse() }
        leadingWing.onCancel = { [weak self] in self?.collapse() }
    }

    var canExpand: Bool {
        isActive && music.notchLyrics.enabled && !hidesForPause && (isExpanded || music.track != nil)
    }
    var expanded: Bool { isExpanded }
    var needsFrequentRefresh: Bool {
        panel.isVisible || isExpanded || expandedBackdropVisible || transition != nil || compactTransition != nil
    }

    private var hidesForPause: Bool {
        guard music.notchLyrics.hidesWhenPaused, !(isExpanded && music.awaitingTrackNavigation),
              let track = music.track, !track.playing,
              let pauseBegan, pauseBegan.trackKey == track.key else { return false }
        return pauseBegan.instant.duration(to: .now) >= .seconds(5)
    }

    @objc func toggle() {
        guard canExpand else { return }
        if isExpanded {
            collapse()
        } else {
            transition?.cancel()
            transition = nil
            collapseToken = nil
            let reopening = expandedBackdropVisible
            isExpanded = true
            expandedPanel.ignoresMouseEvents = false
            leadingWing.ignoresMouseEvents = false
            if !reopening {
                let close: () -> Void = { [weak self] in self?.collapse() }
                let manage: ((Track) -> Void)? = openLyricLibraryForTrack.map { open in
                    { track in
                        close()
                        open(track)
                    }
                }
                expandedPanel.contentView = host(MusicView(model: music, appearance: appearance, surface: .attachedLyrics(header),
                                                           openCurrentLyricLibrary: manage, toggle: close))
                leadingWing.contentView = tools
                trailingWing.contentView = host(AttachedLyricsSources(music: music, appearance: appearance, header: header))
            }
            refresh(active: isActive)
            if reopening { openExpanded() }
        }
    }

    func refresh(active: Bool) {
        let optionsAppearance = music.notchLyrics.forcedAppearance
        let dark = (optionsAppearance ?? NSApp.effectiveAppearance).bestMatch(from: [.aqua, .darkAqua]) == .darkAqua
        let snapshot = music.notchLyrics.styled(dark: dark, compact: true)
        let lighting = music.lyricLighting.styled(dark: dark)
        let reduceMotion = snapshot.enabled && NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        let phase = music.compactLyricGlowPhase(animated: snapshot.enabled && lighting.animates
                                               && appearance.animation && !reduceMotion, speed: lighting.speed)
        let screen = LyricScreenLayout.screen
        isActive = active && screen.map { !snapshot.hidesInFullScreen || !DisplaySpaces.isFullScreen(on: $0) } == true
        // Players can briefly report a paused or empty session while moving between tracks.
        if snapshot.hidesWhenPaused, let track = music.track, !track.playing {
            if pauseBegan?.trackKey != track.key { pauseBegan = (track.key, .now) }
        } else {
            pauseBegan = nil
        }
        let previousBody = glassGeometry.insets.bodyFrame(in: panel.frame)
        let animatesHide = compactStyle != nil && isActive && animatesExpansion && screen?.frame.contains(previousBody) == true
        guard isActive, snapshot.enabled, !hidesForPause, let screen,
              !music.ignoresCurrentWebPlayback,
              isExpanded || music.currentLyricKind != .playbackOnly else {
            restoresCompactImmediately = false
            hide(animateCompact: animatesHide)
            return
        }
        if music.track != nil { missingTrackSince = nil }
        else if !isExpanded {
            let since = missingTrackSince ?? .now
            missingTrackSince = since
            if panel.isVisible, compactStyle != nil, compactTransition?.target != 0,
               Date.now.timeIntervalSince(since) < 0.55 {
                view.suspendAnimation()
                compactTint.hold(at: CACurrentMediaTime())
                view.updateHalo(music.compactHaloCenters(phase: phase, height: view.bounds.height))
                return
            }
            compactTint = CompactLyricTint()
            restoresCompactImmediately = false
            hide(animateCompact: animatesHide)
            return
        }
        let placement = LyricScreenLayout(screen: screen)
        let glassInsets = NotchGlassInsets(system: snapshot.usesSystemGlassBorder)
        let width = min(screen.frame.width - 2 * glassInsets.outset, placement.compactWidth(snapshot.width))
        let choice = FontChoice(size: snapshot.fontSize,
                                typography: LyricTypography(options: snapshot, appearance: appearance))
        let fontChanged = fontChoice != choice
        if fontChanged {
            (font, chineseFont) = choice.typography.fonts(size: choice.size)
            fontChoice = choice
            (rowHeight, textRowHeight) = NotchTextLayout.rowHeights(for: font, chineseFont: chineseFont)
            presentation = NotchTextLayout()
        }
        let layout = snapshot.compactLayout(for: placement, rowHeight: rowHeight,
                                            textRowHeight: textRowHeight, fontPointSize: font.pointSize)
        let height = layout.height
        if music.minimumCompactCameraOffset != layout.minimumOffset {
            music.minimumCompactCameraOffset = layout.minimumOffset
        }
        // When a hidden menu bar gives these pixels back to the foreground app,
        // remove the button window too. Keep the lyric and toolbar layout stable.
        let barHidden = placement.notchless && !NSMenu.menuBarVisible()
        let triggerFrame = barHidden ? CGRect.zero : placement.triggerFrame(compactWidth: width)
        if isExpanded {
            showExpanded(on: screen, placement: placement, collapsedWidth: width, collapsedHeight: height,
                         triggerFrame: triggerFrame, appearance: optionsAppearance)
            if !snapshot.usesSystemGlassBorder { hideCompact() }
            return
        }
        if expandedBackdropVisible {
            updateHeader(triggerFrame: triggerFrame, screen: screen, appearance: optionsAppearance)
            return
        }
        guard let track = music.track else { return }

        let now = Date.now
        let defaultBorder: Color = dark ? .white : .black
        let fallback = CompactLyricTint.Palette(colors: neutralCoverColors, border: defaultBorder)
        let palette = music.lyricPalette(dark: dark)
        let target = CompactLyricTint.Palette(colors: palette.colors, translationAccent: palette.translationAccent,
                                             border: music.artwork == nil ? defaultBorder : palette.colors.first ?? defaultBorder)
        let usesCover = lighting.tint || snapshot.useCoverColors || snapshot.tintsBorderFromCover
        let displayed = compactTint.resolve(target: usesCover && music.artworkPending ? nil : target,
                                             fallback: fallback, time: CACurrentMediaTime(),
                                             animates: panel.isVisible && usesCover && appearance.animation && !reduceMotion)
        let daylight = LyricDaylight(music: music, dark: dark, primary: displayed.primary, secondary: displayed.secondary)
        let inputs = CompactStyleInputs(options: snapshot, lighting: lighting, dark: dark,
                                        primary: displayed.primary,
                                        secondary: displayed.secondary,
                                        translationAccent: snapshot.useCoverColors ? displayed.translation : nil,
                                        density: appearance.glassDensity,
                                        effects: LyricInkOptions(snapshot, motion: appearance.animation && !reduceMotion,
                                                                 playing: music.track?.playing == true, daylight: daylight, compact: true))
        let style: NotchLyricsStyle
        if let compactStyle, compactStyle.inputs == inputs {
            style = compactStyle.style
        } else {
            style = NotchLyricsStyle(options: inputs.options, lighting: inputs.lighting, dark: inputs.dark, primary: inputs.primary,
                                     secondary: inputs.secondary, density: inputs.density, effects: inputs.effects,
                                     translationAccent: inputs.translationAccent)
        }
        let material: NSVisualEffectView.Material = dark ? .hudWindow : .popover
        if compactStyle == nil || panel.appearance != optionsAppearance ||
           panel.presentsNativeGlass != snapshot.usesSystemGlassBorder || glass.material != material {
            panel.appearance = optionsAppearance
            panel.presentsNativeGlass = snapshot.usesSystemGlassBorder
            glass.material = material
            glass.isHidden = snapshot.usesSystemGlassBorder
            systemGlass.isHidden = !snapshot.usesSystemGlassBorder
            if snapshot.usesSystemGlassBorder { glassGeometry.compactOpenness = compactOpenness }
        }
        compactStyle = (inputs, style)

        let rows = presentation.compactContent(music: music, track: track, at: now, options: snapshot, font: font,
                                               chineseFont: chineseFont, textWidth: width - 2 * LyricScreenLayout.textInset)
        let frame = NSRect(x: placement.center - width / 2, y: placement.top - height, width: width, height: height)
        let windowFrame = glassInsets.windowFrame(around: frame)
        let resized = compactClip.bounds.size != frame.size
        if closingTint == nil, panel.frame != windowFrame { panel.setFrame(windowFrame, display: false) }
        let clipFrame = frame.offsetBy(dx: -panel.frame.minX, dy: -panel.frame.minY)
        let outline = CompactNotchOutline(cameraSize: placement.camera,
                                         roundsTop: snapshot.roundsTopCorners)
        let borderStyle = NotchLyricsBorder(color: snapshot.tintsBorderFromCover ? displayed.border : defaultBorder,
                                           opacity: snapshot.usesSystemGlassBorder ? 0 : snapshot.borderIntensity)
        if resized || compactClip.frame != clipFrame || compactOutline != outline || glassGeometry.insets != glassInsets {
            compactOutline = outline
            glassGeometry.compactOutline = outline
            glassGeometry.insets = glassInsets
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            systemGlass.frame = content.bounds
            compactClip.frame = clipFrame
            glass.frame = compactClip.bounds
            view.frame = compactClip.bounds
            mask.frame = compactClip.bounds
            CATransaction.commit()
            applyCompactAppearance(compactOpenness)
            if resized { view.needsDisplay = true }
        }
        if borderStyle != lastBorder {
            view.updateBorder(borderStyle, path: mask.path)
            lastBorder = borderStyle
        }
        view.update(style: style, lines: rows.lines, rowHeight: rowHeight,
                    padding: layout.bottomPadding, textCeiling: layout.textCeiling,
                    spacing: snapshot.lineSpacing, firstLineScale: rows.scale,
                    halo: music.compactHaloCenters(phase: phase, height: height), trackKey: track.key,
                    animatesChanges: panel.isVisible && compactOpenness == 1 && animatesExpansion && !resized && !fontChanged,
                    label: rows.label, clock: LyricFrameClock(track: track, at: now))
        view.pigmentMotion = phase != nil && !dark && style.effects.glow == .antigravity
            ? music.pigmentMotion(height: height) : nil
        let pointer = NSEvent.mouseLocation
        let localPointer = CGPoint(x: pointer.x - frame.minX, y: pointer.y - frame.minY)
        let shouldDim = snapshot.fadesOnHover && (mask.path?.contains(localPointer) == true)
            && !(placement.notchless && triggerFrame.contains(pointer))
        if shouldDim != dimmedForPointer || !panel.isVisible {
            dimmedForPointer = shouldDim
            let alpha: CGFloat = shouldDim ? 0.36 : 1
            if reduceMotion || !panel.isVisible {
                panel.alphaValue = alpha
            } else {
                NSAnimationContext.runAnimationGroup { context in
                    context.duration = 0.26
                    context.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut)
                    panel.animator().alphaValue = alpha
                }
            }
        }
        setCompactVisible(true, animated: animatesExpansion && !restoresCompactImmediately)
        restoresCompactImmediately = false
        updateHeader(triggerFrame: compactOpenness == 1 ? triggerFrame : nil, screen: screen, appearance: optionsAppearance)
    }

    private func updateHeader(triggerFrame: NSRect?, screen: NSScreen, appearance: NSAppearance?,
                              leading: NSRect = .zero, trailing: NSRect = .zero) {
        let hit = headerHit(at: NSEvent.mouseLocation, trigger: triggerFrame, leading: leading, trailing: trailing)
        if header.hovered != hit?.item {
            header.hovered = hit?.item
            hoverBeganAt = hit == nil ? nil : .now
            hideHint()
        }
        if header.pressed != nil, NSEvent.pressedMouseButtons & 1 == 0 { header.pressed = nil }
        if isExpanded, !isTrackingMenu, let hit, hit.item != .trigger,
           header.pressed == nil || (hit.item.offsetDelta != nil && header.pressed == hit.item), let hoverBeganAt,
           Date.now.timeIntervalSince(hoverBeganAt) >= 0.34 {
            showHint(for: hit.item, anchor: hit.frame, frame: screen.visibleFrame, appearance: appearance)
        } else {
            hideHint()
        }
        let dark = (appearance ?? NSApp.effectiveAppearance).bestMatch(from: [.aqua, .darkAqua]) == .darkAqua
        let cover = AttachedLyricsHeader.coverColor(music: music, dark: dark)
        if isExpanded { tools.update(header: header, cover: cover, animated: animatesExpansion) }
        guard let triggerFrame, !triggerFrame.isEmpty else {
            if triggerPanel.isVisible { triggerPanel.orderOut(nil) }
            return
        }
        triggerPanel.appearance = appearance
        if triggerPanel.frame != triggerFrame { triggerPanel.setFrame(triggerFrame, display: true) }
        trigger.update(expanded: isExpanded, header: header, cover: cover)
        if !triggerPanel.isVisible { triggerPanel.orderFrontRegardless() }
    }

    func headerMouseChanged(isDown: Bool, at point: NSPoint) {
        guard isDown, !isTrackingMenu else {
            header.pressed = nil
            return
        }
        let hit = headerHit(at: point, trigger: triggerPanel.isVisible ? triggerPanel.frame : nil,
                            leading: isExpanded && leadingWing.isVisible ? leadingWing.frame : .zero,
                            trailing: isExpanded && trailingWing.isVisible ? trailingWing.frame : .zero)
        header.pressed = hit?.item
        if let hit, hit.item.offsetDelta != nil {
            if header.hovered != hit.item { hideHint() }
            header.hovered = hit.item
            hoverBeganAt = .distantPast
        } else if hit != nil {
            hoverBeganAt = .now
            hideHint()
        }
    }

    private func headerHit(at pointer: NSPoint, trigger: NSRect?, leading: NSRect, trailing: NSRect)
        -> (item: AttachedLyricsHeader.Item, frame: NSRect)? {
        if let trigger, trigger.contains(pointer) { return (.trigger, trigger) }
        if let hit = AttachedLyricsTools.target(at: pointer, in: leading) {
            return tools.offsetUnavailableReason(for: hit.item) == nil ? hit : nil
        }
        if trailing.contains(pointer), music.track != nil {
            for item in [AttachedLyricsHeader.Item.player, .source] {
                guard let measured = header.sourceBounds[item] else { continue }
                let frame = NSRect(x: trailing.minX + measured.minX, y: trailing.maxY - measured.maxY,
                                   width: measured.width, height: measured.height).intersection(trailing)
                if frame.contains(pointer) { return (item, frame) }
            }
        }
        return nil
    }

    private func showHint(for item: AttachedLyricsHeader.Item, anchor: NSRect, frame: NSRect, appearance: NSAppearance?) {
        let label = switch item {
        case .trigger: ""
        case .options: AttachedLyricsTools.optionsTitle
        case .offsetDown, .offsetUp: item.offsetHint(at: music.offset) ?? ""
        case .player: "音乐来源 · \(music.track?.player.name ?? "无")"
        case .source: AttachedLyricsHeader.lyricSourceHint(for: music)
        }
        hintPanel.appearance = appearance
        let size = hintView.setLabel(label)
        let x = min(frame.maxX - size.width - 4, max(frame.minX + 4, anchor.midX - size.width / 2))
        let y = max(frame.minY + 4, anchor.minY - size.height - 7)
        let target = NSRect(origin: NSPoint(x: x, y: y), size: size)
        if hintPanel.frame != target { hintPanel.setFrame(target, display: true) }
        if !hintPanel.isVisible { hintPanel.orderFrontRegardless() }
    }

    private func hideHint() {
        if hintPanel.isVisible { hintPanel.orderOut(nil) }
    }

    func hide() {
        if panel.isVisible, (compactTransition?.target ?? compactOpenness) > 0 {
            restoresCompactImmediately = true
        }
        hide(animateCompact: false)
    }

    private func hide(animateCompact: Bool) {
        let shrinks = animateCompact && !isExpanded && !expandedBackdropVisible
        isExpanded = false
        header.hovered = nil
        header.pressed = nil
        hoverBeganAt = nil
        hideHint()
        removeExpandedWindows()
        hideCompact(animated: shrinks)
        if triggerPanel.isVisible { triggerPanel.orderOut(nil) }
    }

    private func hideCompact(animated: Bool = false) {
        view.suspendAnimation()
        setCompactVisible(false, animated: animated)
    }

    private func setCompactVisible(_ visible: Bool, animated: Bool) {
        let target: CGFloat = visible ? 1 : 0
        if animated, compactTransition?.target == target { return }
        guard animated, compactOutline != nil, compactOpenness != target else {
            finishCompactTransition(at: target)
            return
        }
        compactTransition = CompactTransition(from: compactOpenness, target: target, startedAt: CACurrentMediaTime())
        if visible, !panel.isVisible { panel.orderFrontRegardless() }
        if compactDisplayLink == nil {
            let link = content.displayLink(target: self, selector: #selector(advanceCompactTransition(_:)))
            link.add(to: .main, forMode: .common)
            compactDisplayLink = link
        }
    }

    @objc private func advanceCompactTransition(_ link: CADisplayLink) {
        guard let transition = compactTransition else { return }
        let amount = transition.openness(at: link.targetTimestamp)
        if amount == transition.target || !animatesExpansion {
            finishCompactTransition(at: transition.target)
        } else {
            applyCompactAppearance(amount)
        }
    }

    private func finishCompactTransition(at target: CGFloat) {
        compactTransition = nil
        compactDisplayLink?.invalidate()
        compactDisplayLink = nil
        if compactOpenness != target { applyCompactAppearance(target) }
        if target == 0 {
            if panel.isVisible { panel.orderOut(nil) }
        } else if !panel.isVisible {
            panel.orderFrontRegardless()
        }
    }

    private func applyCompactAppearance(_ amount: CGFloat) {
        compactOpenness = amount
        guard let outline = compactOutline else { return }
        let path = outline.path(in: compactClip.bounds, openness: amount)
        let glassOpacity = min(1, amount / 0.34)
        let lyricsOpacity = min(1, max(0, (amount - 0.72) / 0.25))
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        mask.path = path
        if !systemGlass.isHidden { glassGeometry.compactOpenness = amount }
        content.layer?.opacity = Float(glassOpacity * glassOpacity * (3 - 2 * glassOpacity))
        view.moveBorder(to: path)
        view.setLyricsOpacity(lyricsOpacity * lyricsOpacity * (3 - 2 * lyricsOpacity))
        CATransaction.commit()
    }

    func dismissIfOutside(_ point: NSPoint) {
        guard isExpanded, isTrackingMenu == false, !tools.isShowingOptions else { return }
        guard
              let geometry = shellGeometry, expandedBackdrop.isVisible,
              !(triggerPanel.isVisible && triggerPanel.frame.contains(point)),
              !(leadingWing.isVisible && leadingWing.frame.contains(point)) else { return }
        let frame = expandedBackdrop.frame
        let local = CGPoint(x: point.x - frame.minX, y: frame.maxY - point.y)
        let outline = AttachedNotchOutline(openness: 1, collapsedWidth: geometry.collapsedWidth,
                                          collapsedHeight: geometry.collapsedHeight, squareTop: geometry.squareTop,
                                          roundsTop: geometry.roundsTop, glassInsets: geometry.glassInsets)
        if !outline.path(in: CGRect(origin: .zero, size: frame.size)).contains(local) { collapse() }
    }

    private func collapse(animated: Bool = true) {
        guard isExpanded else { return }
        isExpanded = false
        header.pressed = nil
        hideHint()
        expandedPanel.ignoresMouseEvents = true
        leadingWing.ignoresMouseEvents = true
        transition?.cancel()
        refresh(active: isActive)
        guard animated, animatesExpansion, expandedBackdropVisible else {
            finishCollapse(blendingTint: false)
            return
        }
        fadeControls(to: 0, duration: 0.12)
        let token = UUID()
        collapseToken = token
        transition = Task { @MainActor [weak self] in
            do { try await Task.sleep(for: .milliseconds(85)) } catch { return }
            guard let self, !self.isExpanded else { return }
            withAnimation(.timingCurve(0.22, 0.76, 0.33, 1, duration: 0.31), completionCriteria: .removed) {
                self.expansion.openness = 0
            } completion: { [weak self] in
                guard let self, self.collapseToken == token, !self.isExpanded else { return }
                self.finishCollapse(blendingTint: true)
            }
        }
    }

    private func finishCollapse(blendingTint: Bool) {
        removeExpandedWindows(blendingTint: blendingTint && animatesExpansion && music.track != nil)
        restoresCompactImmediately = true
        refresh(active: isActive)
        guard let closingTint else { return }
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.18
            context.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut)
            compactClip.animator().alphaValue = 1
            closingTint.animator().alphaValue = 0
        } completionHandler: { [weak self, weak closingTint] in
            Task { @MainActor in
                guard let self, let closingTint, self.closingTint === closingTint else { return }
                self.clearClosingTint()
                self.refresh(active: self.isActive)
            }
        }
    }

    private func clearClosingTint() {
        if let closingTint {
            closingTint.removeFromSuperview()
            self.closingTint = nil
            glassGeometry.expandedOutline = nil
            compactClip.alphaValue = 1
        }
    }

    private func removeExpandedWindows(blendingTint: Bool = false) {
        transition?.cancel()
        transition = nil
        collapseToken = nil
        clearClosingTint()
        for window in expandedControls where window.contentView != nil {
            window.orderOut(nil)
            window.contentView = nil
        }
        if let shellGeometry {
            detachExpandedBackdrop(shellGeometry, blendingTint: blendingTint)
        }
        shellGeometry = nil
        header.sourceBounds.removeAll()
        expansion.openness = 0
    }

    private func detachExpandedBackdrop(_ geometry: ShellGeometry, blendingTint: Bool = false) {
        if geometry.usesNativeGlass {
            panel.title = "\(NotchLyricsOptions.displayName) 速览"
            if blendingTint, let expandedTint {
                // Preserve the rendered shape and its backing size until the
                // tint has faded. Resizing here re-samples the glass mid-fade.
                expandedTint.autoresizingMask = []
                closingTint = expandedTint
                compactClip.alphaValue = 0
            } else {
                expandedTint?.removeFromSuperview()
                glassGeometry.expandedOutline = nil
                compactClip.alphaValue = 1
            }
            expandedTint = nil
            compactClip.isHidden = false
            compactStyle = nil
        } else {
            separateBackdrop.orderOut(nil)
            separateBackdrop.contentView = nil
        }
    }

    private func host<Content: View>(_ rootView: Content) -> NSView {
        let view = NotchLyricsHostingView(rootView: rootView)
        view.sizingOptions = []
        return view
    }

    private func showExpanded(on screen: NSScreen, placement: LyricScreenLayout,
                              collapsedWidth: CGFloat, collapsedHeight: CGFloat, triggerFrame: NSRect,
                              appearance: NSAppearance?) {
        let safeFrame = screen.visibleFrame
        let top = placement.top
        let center = placement.center
        let cameraHeight = placement.camera.height
        if header.notchless != placement.notchless { header.notchless = placement.notchless }
        let headerHeight = placement.expandedHeaderHeight
        let toolbar = placement.toolbarBounds(trigger: triggerFrame)
        let leftEnd = toolbar.leftEnd
        let leadingWidth = AttachedLyricsTools.width
        let leadingMargin = 8 - AttachedLyricsTools.sideInset
        let widthForLeadingTools = 2 * (center - leftEnd + leadingMargin + leadingWidth)
        let dark = (appearance ?? NSApp.effectiveAppearance).bestMatch(from: [.aqua, .darkAqua]) == .darkAqua
        let nativeGlass = music.notchLyrics.styled(dark: dark).usesSystemGlassBorder
        let glassInsets = NotchGlassInsets(system: nativeGlass)
        let horizontalMargin = max(16, 2 * glassInsets.outset)
        let bottom = max(safeFrame.minY + 8, screen.frame.minY + glassInsets.outset)
        let width = min(max(music.notchLyrics.expandedWidth, collapsedWidth, widthForLeadingTools), safeFrame.width - horizontalMargin)
        let height = min(music.notchLyrics.expandedHeight, top - bottom)
        guard width > 0, height > headerHeight + 90 else { return }
        let x = min(safeFrame.maxX - width - glassInsets.outset,
                    max(safeFrame.minX + glassInsets.outset, center - width / 2))
        let frame = NSRect(x: x, y: top - height, width: width, height: height)
        let body = NSRect(x: x, y: frame.minY, width: width, height: height - headerHeight)
        let (left, right) = placement.headerFrames(in: frame, compactWidth: collapsedWidth,
                                                   toolsWidth: leadingWidth, sideInset: AttachedLyricsTools.sideInset)
        updateHeader(triggerFrame: triggerFrame, screen: screen, appearance: appearance,
                     leading: left, trailing: right)
        let geometry = ShellGeometry(camera: placement.camera, collapsedWidth: collapsedWidth,
                                     collapsedHeight: max(cameraHeight + 22, collapsedHeight),
                                     squareTop: true, roundsTop: music.notchLyrics.roundsTopCorners,
                                     glassInsets: glassInsets)
        let opening = !expandedBackdropVisible
        let geometryChanged = shellGeometry != geometry
        if geometryChanged {
            if let old = shellGeometry, old.usesNativeGlass != nativeGlass {
                detachExpandedBackdrop(old)
            }
            shellGeometry = geometry
            expandedBackdrop.presentsNativeGlass = nativeGlass
            // The controls sit above the glass. They still accept clicks and may
            // request keyboard input, while the backdrop supplies the native optics.
            expandedPanel.becomesKeyOnlyIfNeeded = nativeGlass
            leadingWing.becomesKeyOnlyIfNeeded = nativeGlass
            let outline = AttachedNotchOutline(openness: 0, collapsedWidth: geometry.collapsedWidth,
                                               collapsedHeight: geometry.collapsedHeight, squareTop: geometry.squareTop,
                                               roundsTop: geometry.roundsTop, glassInsets: glassInsets)
            let shell = host(AttachedNotchShell(expansion: expansion, music: music, outline: outline) {
                AttachedLyricsBackdrop(music: music, appearance: self.appearance, placement: placement)
            })
            if nativeGlass {
                // The same glass view renders both outlines. The lyrics and tint
                // can change without replacing the WindowServer glass surface.
                compactTransition = nil
                compactDisplayLink?.invalidate()
                compactDisplayLink = nil
                view.suspendAnimation()
                clearClosingTint()
                compactClip.isHidden = true
                systemGlass.isHidden = false
                CATransaction.begin()
                CATransaction.setDisableActions(true)
                content.layer?.opacity = 1
                CATransaction.commit()
                glassGeometry.expandedOutline = outline
                expandedTint?.removeFromSuperview()
                expandedTint = shell
                shell.frame = content.bounds
                shell.autoresizingMask = [.width, .height]
                content.addSubview(shell, positioned: .below, relativeTo: compactClip)
                panel.title = "\(NotchLyricsOptions.displayName) 玻璃背景"
                dimmedForPointer = false
                panel.alphaValue = 1
            } else {
                separateBackdrop.contentView = shell
            }
        }
        let windows: [(NotchLyricsWindow, NSRect)] = [(expandedBackdrop, geometry.glassInsets.windowFrame(around: frame)), (expandedPanel, body),
                                                     (leadingWing, left), (trailingWing, right)]
        for (window, windowFrame) in windows {
            window.appearance = appearance
            if window.frame != windowFrame { window.setFrame(windowFrame, display: window !== panel) }
            if !window.isVisible {
                window.alphaValue = window === expandedBackdrop || !animatesExpansion ? 1 : 0
                window.orderFrontRegardless()
            }
        }
        if opening || geometryChanged {
            for window in expandedControls where window.isVisible {
                window.order(.above, relativeTo: expandedBackdrop.windowNumber)
            }
        }
        if opening { openExpanded() }
    }

    private func openExpanded() {
        guard animatesExpansion else {
            expansion.openness = 1
            for window in expandedControls { window.alphaValue = 1 }
            return
        }
        transition = Task { @MainActor [weak self] in
            do { try await Task.sleep(for: .milliseconds(36)) } catch { return }
            guard let self, self.isExpanded else { return }
            withAnimation(.spring(response: 0.47, dampingFraction: 0.75)) { self.expansion.openness = 1 }
            do { try await Task.sleep(for: .milliseconds(225)) } catch { return }
            guard self.isExpanded else { return }
            self.fadeControls(to: 1, duration: 0.22)
            self.transition = nil
        }
    }

    private func fadeControls(to opacity: CGFloat, duration: TimeInterval) {
        NSAnimationContext.runAnimationGroup { context in
            context.duration = duration
            context.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut)
            for window in expandedControls { window.animator().alphaValue = opacity }
        }
    }

    fileprivate static func lyrics(_ lyrics: [Lyric], track: Track, playbackPosition: Double, offset: Double,
                               options: NotchLyricsOptions,
                               acceptsManualText: Bool, loading: Bool,
                               cache: LyricCueIndex.Cache = .init()) -> (items: [NotchTextRow], countdown: LyricCountdown?) {
        let position = playbackPosition + offset
        let cues = cache.index(for: lyrics, track: track, manual: acceptsManualText, compact: true)
        let firstVocal = cues.first
        let countdown = options.showCountdown ? cues.countdown(track: track, position: position, offset: offset) : nil
        let interlude = countdown.flatMap { $0.isIntro ? nil : $0 }
        if let first = firstVocal {
            let firstVocal = first.time
            let awaitingVocal = position < firstVocal
            // Allow for rounding when applying the playback and lyric offsets.
            let shortIntro = firstVocal - offset <= 2.000_001
            if !awaitingVocal || shortIntro {
                let usesVocalTiming = options.showCountdown && cues.isVocal(first.index)
                func displaysCue(_ index: Int) -> Bool {
                    usesVocalTiming ? cues.isVocal(index) : !Lyric.isCreditText(lyrics[index].text)
                }
                func start(_ index: Int) -> Double {
                    usesVocalTiming ? cues.starts[index] : lyrics[index].time
                }
                let current = interlude?.nextIndex ?? (awaitingVocal ? first.index : lyrics.indices.dropFirst(first.index).last {
                    start($0) <= position && displaysCue($0)
                } ?? first.index)
                let line = lyrics[current]
                let next = lyrics.indices.dropFirst(current + 1).first(where: displaysCue)
                let lineStart = start(current)
                let lineEnd = next.map(start) ?? max(track.duration, lineStart + 1)
                var rows = [NotchTextRow(text: line.text, words: line.words,
                                         kind: awaitingVocal || interlude != nil ? .following : .current,
                                         start: lineStart, end: lineEnd, countdownProgress: interlude?.progress,
                                         progressDuration: interlude?.duration ?? 0)]
                if options.showTranslation, let translation = line.translation, !translation.isEmpty,
                   !Lyric.isCreditText(translation) {
                    rows.append(NotchTextRow(text: translation, kind: .translation, start: lineStart, end: lineEnd))
                } else if let next {
                    let nextCue = lyrics[next]
                    rows.append(NotchTextRow(text: nextCue.text, words: nextCue.words, kind: .following,
                                             start: lineEnd))
                }
                return (rows, interlude)
            }
        } else if loading {
            // Until the first cue is known, avoid flashing a title over a song that starts immediately.
            return ([], nil)
        }
        guard options.showIntroMetadata else { return ([], nil) }
        let titleProgress: Double? = if firstVocal == nil, options.showCountdown, track.duration.isFinite,
                                       track.duration > 0, playbackPosition.isFinite {
            min(1, max(0, playbackPosition / track.duration))
        } else {
            countdown?.progress
        }
        let title = NotchTextRow(text: track.title, kind: .introTitle, canSplit: false,
                                introProgress: titleProgress, progressDuration: countdown?.duration ?? track.duration)
        let artist = NotchTextRow(text: track.artist, kind: .secondary, canSplit: false)
        return (track.artist.isEmpty ? [title] : [title, artist], nil)
    }
}

private final class NotchLyricsWindow: NSPanel {
    private let keyable: Bool
    var presentsNativeGlass = false
    var onCancel: (() -> Void)?

    init(interactive: Bool = false, keyable: Bool = false) {
        self.keyable = keyable
        super.init(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        isOpaque = false
        backgroundColor = .clear
        isReleasedWhenClosed = false
        hidesOnDeactivate = false
        ignoresMouseEvents = !interactive
        isMovable = false
        hasShadow = true
        level = .statusBar
        collectionBehavior = [.moveToActiveSpace, .stationary, .fullScreenAuxiliary, .ignoresCycle]
        animationBehavior = .none
    }

    // Passive glass needs key eligibility for full specular highlights. Its
    // nonactivating window ignores mouse events and is ordered without requesting key.
    override var canBecomeKey: Bool { keyable || presentsNativeGlass }
    override var canBecomeMain: Bool { false }
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }
    override func cancelOperation(_ sender: Any?) { onCancel?() }
}

@MainActor
private final class NotchLyricsTrigger: NSButton {
    private var expanded: Bool?
    private var headerHighlighted: Bool?
    private var coverTint: NSColor?
    private var backgroundOpacity = 0.0

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func draw(_ dirtyRect: NSRect) {
        if backgroundOpacity > 0 {
            NSColor.labelColor.withAlphaComponent(backgroundOpacity).setFill()
            NSBezierPath(roundedRect: bounds.insetBy(dx: 2, dy: 2), xRadius: 5, yRadius: 5).fill()
        }
        super.draw(dirtyRect)
    }

    func update(expanded: Bool, header: AttachedLyricsHeader, cover: NSColor?) {
        let label = NotchLyricsOptions.expansionLabel(expanded: expanded)
        if self.expanded != expanded {
            self.expanded = expanded
            image = NSImage(systemSymbolName: expanded ? "chevron.up" : "chevron.down", accessibilityDescription: label)?
                .withSymbolConfiguration(.init(pointSize: 9, weight: .semibold))
            setAccessibilityLabel(label)
        }
        let hovered = header.hovered == .trigger
        if headerHighlighted != hovered || coverTint != cover {
            headerHighlighted = hovered
            coverTint = cover
            contentTintColor = header.tint(for: .trigger, cover: cover)
        }
        let opacity = header.backgroundOpacity(for: .trigger)
        if backgroundOpacity != opacity {
            backgroundOpacity = opacity
            needsDisplay = true
        }
    }
}

private final class NotchLyricsHintView: NSVisualEffectView {
    private let label = NSTextField(wrappingLabelWithString: "")
    private var hintSize = CGSize.zero

    override init(frame: NSRect) {
        super.init(frame: frame)
        material = .popover
        blendingMode = .behindWindow
        state = .active
        wantsLayer = true
        layer?.cornerRadius = 6
        layer?.masksToBounds = true
        label.font = .systemFont(ofSize: 11, weight: .medium)
        label.lineBreakMode = .byClipping
        label.setAccessibilityElement(false)
        addSubview(label)
    }

    required init?(coder: NSCoder) { nil }

    func setLabel(_ text: String) -> CGSize {
        if label.stringValue != text {
            label.stringValue = text
            label.sizeToFit()
            label.setFrameOrigin(CGPoint(x: 7, y: 4))
            hintSize = CGSize(width: ceil(label.frame.width) + 14, height: ceil(label.frame.height) + 8)
        }
        return hintSize
    }
}

@MainActor
private final class NotchLyricsHostingView<Content: View>: NSHostingView<Content> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

@MainActor @Observable
private final class AttachedNotchExpansion {
    var openness: CGFloat = 0
}

@MainActor @Observable
private final class NotchGlassGeometry {
    var compactOutline: CompactNotchOutline?
    var compactOpenness: CGFloat = 0
    var expandedOutline: AttachedNotchOutline?
    var insets = NotchGlassInsets(system: false)
}

private struct NotchSystemGlassShape: Shape {
    let compact: CompactNotchOutline?
    let expanded: AttachedNotchOutline?
    let insets: NotchGlassInsets
    var openness: CGFloat

    var animatableData: CGFloat {
        get { openness }
        set { openness = newValue }
    }

    func path(in bounds: CGRect) -> Path {
        if let expanded {
            return expanded.atOpenness(openness).path(in: bounds)
        }
        if let compact {
            return CompactNotchGlassShape(outline: compact, openness: openness, glassInsets: insets).path(in: bounds)
        }
        return Path()
    }
}

private struct NotchSystemGlass: View {
    let geometry: NotchGlassGeometry
    let expansion: AttachedNotchExpansion

    var body: some View {
        let outline = geometry.expandedOutline
        let shape = NotchSystemGlassShape(compact: geometry.compactOutline, expanded: outline, insets: geometry.insets,
                                          openness: outline == nil ? geometry.compactOpenness : expansion.openness)
        Color.clear
            .glassEffect(.regular, in: shape)
            .modifier(InactiveGlassCompensation(shape: shape, expansion: outline == nil ? 0 : expansion.openness))
            .allowsHitTesting(false)
            .accessibilityHidden(true)
    }
}

@MainActor
private struct CompactLyricTint {
    struct Palette: Equatable {
        let primary: Color
        let secondary: Color
        let translation: Color
        let border: Color

        init(colors: [Color], translationAccent: Color? = nil, border: Color) {
            primary = colors.first ?? .accentColor
            secondary = colors.dropFirst().first ?? primary
            translation = translationAccent ?? secondary
            self.border = border
        }
    }

    private struct Transition {
        let from: Palette
        let to: Palette
        let start: CFTimeInterval

        static let duration: CFTimeInterval = 0.36

        @MainActor func sample(at time: CFTimeInterval) -> Palette {
            let progress = min(1, max(0, (time - start) / Self.duration))
            if progress == 0 { return from }
            if progress == 1 { return to }
            let fraction = progress * progress * (3 - 2 * progress)
            func mix(_ a: Color, _ b: Color) -> Color {
                guard a != b, let first = NSColor(a).usingColorSpace(.sRGB),
                      let second = NSColor(b).usingColorSpace(.sRGB),
                      let result = first.blended(withFraction: fraction, of: second) else { return a }
                return Color(nsColor: result)
            }
            return Palette(colors: [mix(from.primary, to.primary), mix(from.secondary, to.secondary)],
                           translationAccent: mix(from.translation, to.translation),
                           border: mix(from.border, to.border))
        }
    }

    private var settled: Palette?
    private var transition: Transition?

    mutating func hold(at time: CFTimeInterval) {
        guard let transition else { return }
        settled = transition.sample(at: time)
        self.transition = nil
    }

    mutating func resolve(target: Palette?, fallback: Palette, time: CFTimeInterval, animates: Bool) -> Palette {
        if let transition, time - transition.start >= Transition.duration {
            settled = transition.to
            self.transition = nil
        }
        // A nil target is an in-flight artwork request. Keep the displayed color while it resolves.
        guard let target else {
            hold(at: time)
            if settled == nil { settled = fallback }
            return settled ?? fallback
        }
        guard animates, let settled else {
            transition = nil
            self.settled = target
            return target
        }
        if let transition, transition.to == target { return transition.sample(at: time) }
        let from = transition?.sample(at: time) ?? settled
        transition = from == target ? nil : Transition(from: from, to: target, start: time)
        self.settled = from
        return from
    }
}

struct NotchLyricsBorder: Equatable {
    let color: Color
    let opacity: Double

    init(color: Color, opacity: Double) {
        self.color = color
        self.opacity = opacity
    }

    @MainActor init(music: MusicModel, dark: Bool) {
        let options = music.notchLyrics.styled(dark: dark)
        let cover = options.tintsBorderFromCover && music.artwork != nil ? music.lyricPalette(dark: dark).colors.first : nil
        color = cover ?? (dark ? .white : .black)
        opacity = options.usesSystemGlassBorder ? 0 : options.borderIntensity
    }
}

private struct AttachedNotchShell<Content: View>: View {
    let expansion: AttachedNotchExpansion
    let music: MusicModel
    let outline: AttachedNotchOutline
    @ViewBuilder var content: Content
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let shape = outline.atOpenness(expansion.openness)
        let tint = content.frame(maxWidth: .infinity, maxHeight: .infinity)
            .padding(.horizontal, outline.glassInsets.outset)
            .padding(.bottom, outline.glassInsets.outset)
            .clipShape(shape)
        Group {
            if outline.glassInsets.outset > 0 {
                tint
            } else {
                let border = NotchLyricsBorder(music: music, dark: scheme == .dark)
                tint.glassEffect(.regular, in: shape).overlay {
                    if border.opacity > 0 {
                        shape.stroke(border.color.opacity(border.opacity), lineWidth: 2).clipShape(shape)
                    }
                }
            }
        }
        .accessibilityHidden(true)
    }
}

private struct NotchLyricsStyle: Equatable {
    let base: NSColor
    let halo: NSColor
    let companionHalo: NSColor
    let primary: NSColor
    let secondary: NSColor
    let current: NSColor
    let translation: NSColor
    let unsung: NSColor
    let shadows: CGFloat
    let hdr: Bool
    let hdrBrightness: NotchLyricsOptions.HDRBrightness
    let effects: LyricInkOptions

    @MainActor
    init(options: NotchLyricsOptions, lighting: AlbumLighting, dark: Bool, primary: Color, secondary: Color, density: Double,
         effects: LyricInkOptions, translationAccent: Color? = nil) {
        self.effects = effects
        let mainLight = CoverPalette.vividColor(primary) ?? .white
        let secondLight = CoverPalette.vividColor(secondary) ?? mainLight
        let tint = options.useCoverColors ? mainLight : (CoverPalette.vividColor(.accentColor) ?? .white)
        let alternate = options.useCoverColors ? secondLight : tint
        let ink: NSColor = dark ? .white : NSColor(srgbRed: 0.07, green: 0.11, blue: 0.16, alpha: 1)
        let baseAlpha = options.usesSystemGlassBorder ? 0.26 + density * 0.18 : (dark ? 0.68 : 0.72) + density * 0.18
        base = dark ? NSColor(srgbRed: 0.07, green: 0.11, blue: 0.15, alpha: baseAlpha)
                    : NSColor(srgbRed: 0.93, green: 0.95, blue: 0.99, alpha: baseAlpha)
        func light(_ color: NSColor, alpha: CGFloat) -> NSColor {
            let level = alpha * lighting.opacity
            if lighting.saturation == 1 { return color.withAlphaComponent(level) }
            let gray = color.redComponent * 0.2126 + color.greenComponent * 0.7152 + color.blueComponent * 0.0722
            let neutral = NSColor(srgbRed: gray, green: gray, blue: gray, alpha: 1)
            return (color.blended(withFraction: 1 - lighting.saturation, of: neutral) ?? color).withAlphaComponent(level)
        }
        halo = light(mainLight, alpha: dark ? 0.57 : 0.44)
        companionHalo = light(secondLight, alpha: dark ? 0.46 : 0.34)
        let automatic = tint.blended(withFraction: dark ? 0.42 : 0.73, of: ink) ?? ink
        let companion = CoverPalette.companionInk(alternate, dark: dark)
        self.primary = (options.useCoverColors ? nil : Self.color(options.lyricColor)) ?? automatic
        self.secondary = companion.withAlphaComponent(0.83)
        if options.useCoverColors {
            current = tint.blended(withFraction: dark ? 0.35 : 0.67, of: ink) ?? automatic
        } else {
            current = self.primary
        }
        if options.compactTranslationColor == .original {
            translation = current.withAlphaComponent(options.translationOpacity)
        } else if options.useCoverColors, let translationAccent, translationAccent != secondary,
                  let accent = CoverPalette.vividColor(translationAccent) {
            translation = CoverPalette.companionInk(accent, dark: dark).withAlphaComponent(self.secondary.alphaComponent)
        } else {
            translation = self.secondary
        }
        unsung = current.withAlphaComponent(dark ? 0.58 : 0.50)
        shadows = options.textShadow(dark: dark)
        hdr = dark && options.usesHDRLyricHighlights
        hdrBrightness = options.hdrBrightness
    }

    private static func color(_ hex: String) -> NSColor? {
        let digits = hex.hasPrefix("#") ? String(hex.dropFirst()) : hex
        guard digits.count == 6, let value = UInt32(digits, radix: 16) else { return nil }
        return NSColor(srgbRed: CGFloat((value >> 16) & 255) / 255, green: CGFloat((value >> 8) & 255) / 255,
                       blue: CGFloat(value & 255) / 255, alpha: 1)
    }
}

private struct NotchTextRow {
    static let note = "♪"
    static let titleNoteGap: CGFloat = 3
    static let countdownPrefixWidth = LyricCountdownDots.size.width + 6
    enum Kind: Equatable { case primary, secondary, introTitle, current, translation, following }

    var text: String
    var words: [Lyric.Word] = []
    var kind = Kind.primary
    var canSplit = true
    var start: Double = 0
    var end: Double = 0
    var introProgress: Double?
    var countdownProgress: Double?
    var progressDuration: Double = 0
}

struct ExpandedLyricSegments {
    private var layout = NotchTextLayout()

    // Stable ranges include zero-width slots for the words ahead of the playhead.
    mutating func fragment(text: String, words: [Lyric.Word] = [], start: Double, end: Double, position: Double,
                           font: NSFont, width: CGFloat, split: Bool, karaoke: Bool)
        -> (text: String, sungFraction: Double?, sungRanges: [ClosedRange<Double>]?,
            previousFragment: String?, nextFragment: String?) {
        let row = NotchTextRow(text: text, words: words, kind: .current, start: start, end: end)
        let visible = layout.shape(row, font: font, width: width, position: position, split: split, karaoke: karaoke,
                                   keepsWordSlots: true)
        let fragmentWidth = visible.shaping.width
        let sungRanges = visible.activeMarks.map { marks -> [ClosedRange<Double>] in
            guard fragmentWidth > 0 else { return [] }
            return marks.map { Double($0.lowerBound / fragmentWidth)...Double($0.upperBound / fragmentWidth) }
        }
        let sungFraction = sungRanges?.reduce(0) { max($0, $1.upperBound) }
        let source = visible.source as NSString
        let previous = visible.previousFragment.map { source.substring(with: $0.range) }
        let next = visible.nextFragment.map { source.substring(with: $0.range) }
        return (visible.text, sungFraction, sungRanges, previous, next)
    }
}

private struct NotchTextLayout {
    struct Shaped {
        let line: CTLine
        let width: CGFloat
        let height: CGFloat
        let descent: CGFloat
        let inkBounds: CGRect
        let range: NSRange
        let effects: LyricInkLine
    }

    struct VisibleRow {
        let shaping: Shaped
        let source: String
        let kind: NotchTextRow.Kind
        var cueStart: Double? = nil
        var activeMarks: [ClosedRange<CGFloat>]? = nil
        var previousFragment: Shaped? = nil
        var nextFragment: Shaped? = nil
        var intro: IntroTitle? = nil
        var countdownProgress: Double? = nil
        var layoutScale: CGFloat = 1
        var progressDuration: Double = 0
        var slices: [LyricWordSlice] = []
        var effectPosition: Double?
        var effectEnd: Double?
        var lightCue: LyricLightCue?

        var hasMovingInk: Bool {
            if let progress = countdownProgress ?? intro?.progress {
                return progressDuration > 0 && progress < 1
            }
            guard let position = effectPosition, let end = effectEnd else { return false }
            return position < end
        }

        func advanced(by elapsed: Double) -> Self {
            guard elapsed > 0 else { return self }
            var result = self
            result.lightCue?.time += elapsed
            guard hasMovingInk else { return result }
            if let progress = countdownProgress {
                result.countdownProgress = min(1, progress + elapsed / progressDuration)
            } else if let progress = intro?.progress {
                let next = min(1, progress + elapsed / progressDuration)
                result.intro?.progress = next
                result.effectPosition = next * progressDuration
            } else if let position = effectPosition, let end = effectEnd {
                let next = min(position + elapsed, end)
                result.effectPosition = next
                result.activeMarks = slices.compactMap { $0.fraction(at: next) > 0 ? $0.mark(at: next) : nil }
            }
            return result
        }

        var hasLyricHighlight: Bool { kind == .current && activeMarks?.isEmpty != true }

        var text: String { (source as NSString).substring(with: shaping.range) }

        func matchesCue(_ other: Self) -> Bool {
            cueStart == other.cueStart && source == other.source && shaping.range == other.shaping.range
        }

        func showsSameText(as other: Self) -> Bool {
            let sameRole = kind == other.kind || (kind == .following && other.kind == .current)
                || (kind == .current && other.kind == .following)
            return sameRole && matchesCue(other) &&
                (countdownProgress == nil) == (other.countdownProgress == nil)
        }
    }

    struct IntroTitle {
        let note: Shaped
        let viewportWidth: CGFloat
        var progress: Double?
        let rightToLeft: Bool
    }

    private struct Key: Hashable {
        let text: String
        let font: NSFont
        let chineseFont: NSFont?
        let width: CGFloat
        let split: Bool
        let normalizesSpacing: Bool
        var preservesMarkedPhrases = false

        static func == (lhs: Key, rhs: Key) -> Bool {
            // Core Text uses the original UTF-16 indices even for canonically equivalent text.
            lhs.font == rhs.font && lhs.chineseFont == rhs.chineseFont && lhs.width == rhs.width &&
                lhs.split == rhs.split && lhs.normalizesSpacing == rhs.normalizesSpacing &&
                lhs.preservesMarkedPhrases == rhs.preservesMarkedPhrases &&
                lhs.text.utf8.elementsEqual(rhs.text.utf8)
        }
    }

    private struct CachedLine {
        let display: LyricDisplayText
        let shapes: [Shaped]
    }

    private var cache: [Key: CachedLine] = [:]
    private let cueCache = LyricCueIndex.Cache()

    static func rowHeights(for font: NSFont, chineseFont: NSFont) -> (row: CGFloat, text: CGFloat) {
        func height(of text: String) -> CGFloat {
            let sample = LyricTypography.attributedText(text, westernFont: font, chineseFont: chineseFont)
            let line = CTLineCreateWithAttributedString(sample)
            var ascent: CGFloat = 0
            var descent: CGFloat = 0
            CTLineGetTypographicBounds(line, &ascent, &descent, nil)
            return max(10, ceil(max(font.ascender - font.descender, ascent + descent)))
        }
        // Keep the canvas sized for common fallback glyphs while using normal text to set the slider's range.
        return (height(of: "Ag 声音 かな 한글 🙂"), height(of: "Ag 声音 かな 한글"))
    }

    // The live window and Settings lay out the same glyphs at full size before any preview scale.
    @MainActor mutating func compactContent(music: MusicModel, track: Track, at time: Date,
                                            options: NotchLyricsOptions, font: NSFont, chineseFont: NSFont,
                                            textWidth: CGFloat) -> (lines: [VisibleRow], scale: CGFloat, label: String) {
        let offset = music.playbackCalibration + music.offset
        let position = track.presentationPosition(at: time)
        let rows = NotchLyricsPanel.lyrics(music.lyrics, track: track, playbackPosition: position, offset: offset,
                                           options: options, acceptsManualText: music.lyricsAreLocal,
                                           loading: music.lyricsLoading, cache: cueCache)
        let scale = 1 + options.firstLineExtraSize / font.pointSize
        let lines = compactRows(rows.items, font: font, chineseFont: chineseFont, width: max(1, textWidth),
                                firstLineScale: scale, position: position + offset, split: options.splitLongLines,
                                karaoke: options.karaoke)
        let label = ([rows.countdown?.caption].compactMap { $0 } + lines.map(\.text)).joined(separator: "\n")
        return (lines, scale, label)
    }

    mutating func compactRows(_ items: [NotchTextRow], font: NSFont, chineseFont: NSFont, width: CGFloat,
                              firstLineScale: CGFloat, position: Double, split: Bool, karaoke: Bool) -> [VisibleRow] {
        let rows = items.enumerated().map { index, item in
            // Shape upcoming lyrics at the same width they will have in the singing row.
            let usesSingingWidth = index == 0 || item.kind == .following
            let lineWidth = usesSingingWidth ? width / firstLineScale : width
            var row = shape(item, font: font, chineseFont: chineseFont, width: lineWidth, position: position,
                            split: split && item.canSplit, karaoke: karaoke, preservesMarkedPhrases: true)
            if item.countdownProgress != nil {
                // Preserve the same lyric split when the cue changes from preview to singing.
                row.layoutScale = min(1, lineWidth / (row.shaping.width + NotchTextRow.countdownPrefixWidth))
            }
            return row
        }
        guard let current = rows.first, (current.kind == .current || current.kind == .following),
              let following = current.nextFragment,
              !rows.contains(where: { $0.kind == .translation }) else { return rows }
        return [current, VisibleRow(shaping: following, source: current.source, kind: .following,
                                    cueStart: current.cueStart)]
    }

    mutating func shape(_ item: NotchTextRow, font: NSFont, chineseFont: NSFont? = nil, width: CGFloat, position: Double,
                        split: Bool, karaoke: Bool, keepsWordSlots: Bool = false,
                        preservesMarkedPhrases: Bool = false) -> VisibleRow {
        let raw = item.words.isEmpty ? item.text.components(separatedBy: .newlines).joined(separator: " ") : item.words.map(\.text).joined()
        if item.kind == .introTitle {
            let note = cachedLine(Key(text: NotchTextRow.note, font: font, chineseFont: chineseFont,
                                      width: .greatestFiniteMagnitude, split: false, normalizesSpacing: false)).shapes[0]
            let viewport = max(1, width - 2 * (note.width + NotchTextRow.titleNoteGap))
            let title = cachedLine(Key(text: raw, font: font, chineseFont: chineseFont,
                                       width: item.introProgress == nil ? viewport : .greatestFiniteMagnitude,
                                       split: false, normalizesSpacing: false))
            let shaped = title.shapes[0]
            let rightToLeft = CTLineGetOffsetForStringIndex(shaped.line, 0, nil) > shaped.width / 2
            let intro = IntroTitle(note: note, viewportWidth: min(viewport, shaped.width),
                                   progress: item.introProgress, rightToLeft: rightToLeft)
            var row = VisibleRow(shaping: shaped, source: title.display.string, kind: item.kind, intro: intro)
            if let progress = item.introProgress, item.progressDuration.isFinite, item.progressDuration > 0 {
                row.slices = [LyricWordSlice(range: shaped.range, time: 0, duration: item.progressDuration,
                                              left: rightToLeft ? shaped.width : 0, right: rightToLeft ? 0 : shaped.width)]
                row.progressDuration = item.progressDuration
                row.effectPosition = progress * item.progressDuration
            }
            return row
        }
        let normalizesSpacing = item.kind == .current || item.kind == .following || item.kind == .translation
        let key = Key(text: raw, font: font, chineseFont: chineseFont, width: width, split: split,
                      normalizesSpacing: normalizesSpacing, preservesMarkedPhrases: preservesMarkedPhrases)
        let line = cachedLine(key)
        let source = line.display.string
        let shapes = line.shapes
        let words = line.display.timedWords(item.words)
        var index = 0
        if shapes.count > 1, item.kind != .following {
            if words.isEmpty {
                let duration = max(0.2, item.end - item.start)
                let progress = min(1, max(0, (position - item.start) / duration))
                let totalWidth = shapes.reduce(0) { $0 + $1.width }
                var distance = progress * totalWidth
                for (piece, shape) in shapes.enumerated() {
                    index = piece
                    distance -= shape.width
                    if distance < 0 { break }
                }
            } else {
                var wordOffset = 0
                var activeOffset = 0
                for word in words where !word.text.isEmpty {
                    let count = word.text.utf16.count
                    if word.time <= position {
                        let progress = word.duration > 0 ? min(1, max(0, (position - word.time) / word.duration)) : 0
                        activeOffset = wordOffset + min(count - 1, Int(progress * Double(count)))
                    }
                    wordOffset += count
                }
                // A timed token can include the spaces trimmed from the previous segment.
                index = shapes.lastIndex { $0.range.location <= activeOffset } ?? 0
            }
        }
        let shaped = shapes[index]
        var row = VisibleRow(shaping: shaped, source: source, kind: item.kind,
                             cueStart: item.start,
                             previousFragment: index > 0 ? shapes[index - 1] : nil,
                             nextFragment: shapes.indices.contains(index + 1) ? shapes[index + 1] : nil,
                             countdownProgress: item.countdownProgress, progressDuration: item.progressDuration)
        if item.kind == .current {
            var start = item.start, end = item.end
            if words.isEmpty && shapes.count > 1 {
                // Follow the existing width-based page boundaries, including on seeks.
                let perPoint = max(0.2, item.end - item.start) / max(1, shapes.reduce(0) { $0 + $1.width })
                start += perPoint * shapes.prefix(index).reduce(0) { $0 + $1.width }
                end = start + perPoint * shaped.width
            }
            row.lightCue = LyricLightCue(time: position, start: start, release: end)
        }
        guard !words.isEmpty, karaoke, item.kind != .following else { return row }
        row.slices = LyricWordSlice.make(words, line: shaped.line, range: shaped.range, width: shaped.width)
        row.activeMarks = row.slices.compactMap { slice in
            guard keepsWordSlots || slice.fraction(at: position) > 0 else { return nil }
            return slice.mark(at: position)
        }
        // Finish light and spring tails, then avoid redrawing an unchanged final word.
        let tail = row.slices.map { $0.time + $0.duration }.max().map { $0 + 1 }
        row.effectEnd = tail
        row.effectPosition = min(position, tail ?? position)
        return row
    }

    private mutating func cachedLine(_ key: Key) -> CachedLine {
        if let cached = cache[key] { return cached }
        if cache.count >= 45 { cache.removeAll(keepingCapacity: true) }
        let display = LyricDisplayText(key.text, normalizesSpacing: key.normalizesSpacing)
        let line = CachedLine(display: display, shapes: Self.lines(display.string, font: key.font,
                              chineseFont: key.chineseFont, width: key.width, split: key.split,
                              preservesMarkedPhrases: key.preservesMarkedPhrases))
        cache[key] = line
        return line
    }

    private static func lines(_ text: String, font: NSFont, chineseFont: NSFont?, width: CGFloat, split: Bool,
                              preservesMarkedPhrases: Bool) -> [Shaped] {
        let marked = LyricTypography.attributedText(text, westernFont: font, chineseFont: chineseFont)
        let whole = CTLineCreateWithAttributedString(marked)
        func shaped(_ line: CTLine, range: NSRange) -> Shaped {
            var ascent: CGFloat = 0
            var descent: CGFloat = 0
            let width = CTLineGetTypographicBounds(line, &ascent, &descent, nil)
            let inkBounds = CTLineGetImageBounds(line, nil)
            return .init(line: line, width: width, height: ascent + descent, descent: descent,
                         inkBounds: inkBounds, range: range,
                         effects: LyricInkLine(line, text: text, size: font.pointSize))
        }
        let fullWidth = CTLineGetTypographicBounds(whole, nil, nil, nil)
        if fullWidth <= width {
            return [shaped(whole, range: NSRange(location: 0, length: marked.length))]
        }
        if !split {
            let token = CTLineCreateWithAttributedString(LyricTypography.attributedText("…", westernFont: font, chineseFont: nil))
            let line = CTLineCreateTruncatedLine(whole, width, .end, token) ?? token
            return [shaped(line, range: NSRange(location: 0, length: marked.length))]
        }
        let typesetter = CTTypesetterCreateWithAttributedString(marked)
        if let ranges = NotchLyricBreaks.ranges(for: text, using: typesetter, width: width, fullWidth: fullWidth,
                                              preservesMarkedPhrases: preservesMarkedPhrases) {
            return ranges.map { range in
                shaped(CTTypesetterCreateLine(typesetter, CFRange(location: range.location, length: range.length)), range: range)
            }
        }
        var result: [Shaped] = []
        var start = 0
        while start < marked.length {
            let count = min(marked.length - start, max(1, CTTypesetterSuggestLineBreak(typesetter, start, width)))
            let line = CTTypesetterCreateLine(typesetter, CFRange(location: start, length: count))
            result.append(shaped(line, range: NSRange(location: start, length: count)))
            start += count
        }
        return result
    }
}

extension NotchLyricsOptions {
    var forcedAppearance: NSAppearance? {
        switch theme {
        case "Light": NSAppearance(named: .aqua)
        case "Dark": NSAppearance(named: .darkAqua)
        default: nil
        }
    }
}

struct CompactLyricSettingsPreview: View {
    let music: MusicModel
    let appearance: AppearanceModel
    let maxSize: CGSize
    let placement: LyricScreenLayout
    var previewDark: Bool? = nil
    @ViewState private var systemDark = false
    @Environment(\.appearsActive) private var active
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let dark = previewDark ?? (music.notchLyrics.forcedAppearance.map {
            $0.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua
        } ?? systemDark)
        let options = music.notchLyrics.styled(dark: dark, compact: true)
        let typography = LyricTypography(options: options, appearance: appearance)
        let (font, chineseFont) = typography.fonts(size: options.fontSize)
        let rows = NotchTextLayout.rowHeights(for: font, chineseFont: chineseFont)
        let layout = options.compactLayout(for: placement, rowHeight: rows.row,
                                           textRowHeight: rows.text, fontPointSize: font.pointSize)
        let size = CGSize(width: placement.compactWidth(options.width), height: layout.height)
        let scale = min(1, max(1, maxSize.width) / size.width, max(1, maxSize.height) / size.height)
        let palette = music.lyricPalette(dark: dark)
        let animated = active && appearance.animation && !reduceMotion
        let outline = CompactNotchGlassShape(outline: CompactNotchOutline(cameraSize: placement.camera,
                                                                        roundsTop: options.roundsTopCorners),
                                             openness: 1, glassInsets: NotchGlassInsets(system: false))
        let border = NotchLyricsBorder(music: music, dark: dark)
        TimelineView(.animation(minimumInterval: animated ? 1.0 / 30 : 0.2,
                                paused: !active || music.track?.playing != true)) { context in
            LiveRows(music: music, active: active, options: options, lighting: music.lyricLighting.styled(dark: dark),
                     font: font, chineseFont: chineseFont, palette: palette,
                     dark: dark, density: appearance.glassDensity,
                     textWidth: size.width - 2 * LyricScreenLayout.textInset, panelHeight: size.height, rowHeight: rows.row,
                     padding: layout.bottomPadding, textCeiling: layout.textCeiling,
                     time: context.date, animated: animated)
        }
            .frame(width: size.width, height: size.height)
            .clipShape(outline)
            .glassEffect(options.usesSystemGlassBorder ? .regular : .identity, in: outline)
            .overlay {
                if border.opacity > 0 {
                    outline.stroke(border.color.opacity(border.opacity), lineWidth: 2).clipShape(outline)
                }
            }
            .overlay { LyricPreviewCamera(placement: placement, compactWidth: size.width, expanded: false, music: music) }
            .scaleEffect(scale)
            .frame(width: size.width * scale, height: size.height * scale)
            .environment(\.colorScheme, dark ? .dark : .light)
            .accessibilityElement(children: .contain)
            .accessibilityLabel("收起歌词预览")
            .onReceive(NSApp.publisher(for: \.effectiveAppearance, options: [.initial, .new])) {
                systemDark = $0.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua
            }
    }

    private struct LiveRows: NSViewRepresentable {
        let music: MusicModel
        let active: Bool
        let options: NotchLyricsOptions
        let lighting: AlbumLighting
        let font: NSFont
        let chineseFont: NSFont
        let palette: CoverPalette
        let dark: Bool
        let density: Double
        let textWidth: CGFloat
        let panelHeight: CGFloat
        let rowHeight: CGFloat
        let padding: CGFloat
        let textCeiling: CGFloat?
        let time: Date
        let animated: Bool

        @MainActor final class Coordinator {
            var layout = NotchTextLayout()
            var tint = CompactLyricTint()
        }

        func makeCoordinator() -> Coordinator { Coordinator() }
        func makeNSView(context: Context) -> NSView { NotchLyricsView() }

        func updateNSView(_ nsView: NSView, context: Context) {
            guard let view = nsView as? NotchLyricsView, let track = music.track else { return }
            let rows = context.coordinator.layout.compactContent(music: music, track: track, at: time,
                                                                   options: options, font: font,
                                                                   chineseFont: chineseFont, textWidth: textWidth)
            let target = CompactLyricTint.Palette(colors: palette.colors, translationAccent: palette.translationAccent,
                                                 border: .clear)
            let tint = context.coordinator.tint.resolve(target: music.artworkPending ? nil : target,
                                                       fallback: .init(colors: neutralCoverColors, border: .clear),
                                                       time: CACurrentMediaTime(), animates: animated && track.playing)
            let daylight = LyricDaylight(music: music, dark: dark, primary: tint.primary, secondary: tint.secondary)
            let style = NotchLyricsStyle(options: options, lighting: lighting, dark: dark, primary: tint.primary,
                                         secondary: tint.secondary, density: density,
                                         effects: LyricInkOptions(options, motion: animated, playing: track.playing,
                                                                  daylight: daylight, compact: true),
                                         translationAccent: tint.translation)
            let phase = music.previewLyricGlowPhase(animated: animated && lighting.animates, speed: lighting.speed)
            view.update(style: style, lines: rows.lines, rowHeight: rowHeight, padding: padding, textCeiling: textCeiling,
                        spacing: options.lineSpacing, firstLineScale: rows.scale,
                        halo: music.compactHaloCenters(phase: phase, height: panelHeight, preview: true), trackKey: track.key,
                        animatesChanges: animated, label: rows.label,
                        clock: LyricFrameClock(track: track, at: time, active: active))
            view.pigmentMotion = phase != nil && !dark && style.effects.glow == .antigravity
                ? music.pigmentMotion(height: panelHeight, preview: true) : nil
        }
    }
}

private final class NotchLyricsView: NSView {
    private struct Fade {
        let lines: [NotchTextLayout.VisibleRow]
        let startedAt: TimeInterval
        let shiftsVertically: Bool
        let endsCountdown: Bool
    }

    private struct PositionedRow {
        let row: NotchTextLayout.VisibleRow
        let baseline: CGFloat
        let scale: CGFloat

        func interpolated(from old: Self, fraction: CGFloat) -> Self {
            Self(row: row, baseline: old.baseline + (baseline - old.baseline) * fraction,
                 scale: old.scale + (scale - old.scale) * fraction)
        }
    }

    private let dotLayout = LyricInkLine(compactDots: true)

    private struct DepartingDots {
        let duration: Double
        let progress: Double
        let scale: CGFloat
        let opacity: CGFloat
    }

    private struct HDRColors {
        let lyric: CGColor?
        let intro: CGColor?
        let countdown: CGColor?
    }

    private static let fadeDuration: TimeInterval = 0.11
    private var style: NotchLyricsStyle?
    private var lines: [NotchTextLayout.VisibleRow] = []
    private var rowHeight: CGFloat = 0
    private var padding: CGFloat = 0
    private var textCeiling: CGFloat?
    private var spacing: CGFloat = 0
    private var firstLineScale: CGFloat = 1
    private var halo = LyricHalo.stationary
    private var pigment: CompactPigment?
    var pigmentMotion: ((TimeInterval) -> LyricHalo.Flow)?
    private var presentationUptime: TimeInterval?
    private var trackKey: String?
    private var caption = ""
    private var fade: Fade?
    // The text crossfade lasts 110 ms. Keep only the optical source after
    // that, on the playback clock, without retaining or repainting old ink.
    private struct RetiringLight {
        let placement: PositionedRow
        let start: Double
        let duration: Double
        let travel: CGFloat
    }
    private var retiringLight: RetiringLight?
    private var inkDisplayLink: CADisplayLink?
    private var playbackClock: LyricFrameClock?
    private var presentationDate: Date?
    private var hdrInk: HDRLyricView?
    private var borderPath: CGPath?
    private var borderColor: CGColor?
    private var lyricsOpacity: CGFloat = 1

    func update(style: NotchLyricsStyle, lines: [NotchTextLayout.VisibleRow], rowHeight: CGFloat,
                padding: CGFloat, textCeiling: CGFloat?, spacing: CGFloat, firstLineScale: CGFloat,
                halo: LyricHalo.Centers, trackKey: String? = nil, animatesChanges: Bool, label: String,
                clock: LyricFrameClock? = nil) {
        func animatingLine(_ row: NotchTextLayout.VisibleRow) -> Bool {
            guard row.effectPosition == nil, let cue = row.lightCue else { return false }
            return style.effects.animatesLine(at: cue.elapsed)
        }
        let wholeLight = lines.contains(where: animatingLine)
        if !style.effects.hasTrailingLight || !animatesChanges || self.trackKey != trackKey || self.textCeiling != textCeiling ||
            self.spacing != spacing || self.rowHeight != rowHeight || self.padding != padding {
            retiringLight = nil
        } else if let next = lines.first?.lightCue, let old = self.lines.first, let cue = old.lightCue {
            if !old.showsSameText(as: lines[0]), next.start > cue.start, next.elapsed >= 0,
               next.elapsed < 0.5, abs(next.time - cue.time) < 0.5,
               let placement = positionedRows(presentedRows()).first {
                let shifts = self.lines.count == 2 && self.lines[1].kind == .following &&
                    !lines.contains { $0.kind == .translation } && self.lines[1].showsSameText(as: lines[0])
                let duration = style.effects.daylight != nil ? LightAEDTuning.postPhraseDriftDuration
                    : (old.effectPosition == nil ? LyricEffectsV2Tuning.lineExitFadeDuration : LyricEffectsV2Tuning.wordLineEndRelease)
                retiringLight = RetiringLight(placement: placement, start: next.start, duration: duration,
                                              travel: shifts ? 2 : 0)
            }
            if let tail = retiringLight, next.time < tail.start || next.time >= tail.start + tail.duration {
                retiringLight = nil
            }
        } else { retiringLight = nil }
        let sampledClock = (wholeLight || retiringLight != nil || lines.contains(where: \.hasMovingInk)) ? clock : nil
        defer {
            playbackClock = sampledClock
            updateDisplayLink()
        }
        if label != caption {
            caption = label
            setAccessibilityElement(true)
            setAccessibilityLabel(label)
        }
        let sameLines = self.lines.count == lines.count && zip(self.lines, lines).allSatisfy { old, new in
            old.shaping.line === new.shaping.line && old.kind == new.kind && old.activeMarks == new.activeMarks &&
                old.cueStart == new.cueStart && old.effectPosition == new.effectPosition &&
                ((!wholeLight && !animatingLine(old) && retiringLight == nil) || old.lightCue == new.lightCue) &&
                old.progressDuration == new.progressDuration && old.slices == new.slices &&
                old.intro?.progress == new.intro?.progress && old.intro?.viewportWidth == new.intro?.viewportWidth &&
                old.countdownProgress == new.countdownProgress && old.layoutScale == new.layoutScale
        }
        let sameText = self.lines.count == lines.count && zip(self.lines, lines).allSatisfy { old, new in
            old.showsSameText(as: new)
        }
        let changedTypeLayout = self.firstLineScale != firstLineScale || self.spacing != spacing || self.padding != padding
            || self.textCeiling != textCeiling
        if !animatesChanges || changedTypeLayout || self.lines.isEmpty || lines.isEmpty {
            cancelFade()
        } else if !sameText {
            if fade != nil {
                cancelFade()
            } else {
                let shiftsVertically = self.trackKey == trackKey && self.lines.count == 2 &&
                    self.lines[1].kind == .following && !lines.contains { $0.kind == .translation } &&
                    self.lines[1].showsSameText(as: lines[0])
                let endsCountdown = self.trackKey == trackKey && self.lines.count == lines.count &&
                    self.lines[0].countdownProgress != nil && lines[0].countdownProgress == nil &&
                    self.lines[0].kind == .following && lines[0].kind == .current &&
                    self.lines[0].matchesCue(lines[0]) &&
                    zip(self.lines.dropFirst(), lines.dropFirst()).allSatisfy { $0.showsSameText(as: $1) }
                fade = Fade(lines: presentedRows(), startedAt: CACurrentMediaTime(), shiftsVertically: shiftsVertically,
                            endsCountdown: endsCountdown)
            }
        }
        if self.trackKey != trackKey || style.effects.daylight == nil || style.effects.glow != .antigravity {
            pigment = nil
        }
        self.trackKey = trackKey
        guard self.style != style || !sameLines || self.rowHeight != rowHeight || self.padding != padding ||
                self.textCeiling != textCeiling || self.spacing != spacing || self.firstLineScale != firstLineScale ||
                self.halo != halo else { return }
        self.style = style
        self.lines = lines
        self.rowHeight = rowHeight
        self.padding = padding
        self.textCeiling = textCeiling
        self.spacing = spacing
        self.firstLineScale = firstLineScale
        self.halo = halo
        if style.hdr, hdrInk == nil {
            let ink = HDRLyricView(frame: bounds)
            ink.autoresizingMask = [.width, .height]
            ink.alphaValue = lyricsOpacity
            addSubview(ink)
            hdrInk = ink
        } else if !style.hdr {
            hdrInk?.removeFromSuperview()
            hdrInk = nil
        }
        // A display tick will paint the newest snapshot. Let the slower
        // model/halo refresh replace the data without painting a duplicate.
        if inkDisplayLink == nil || sampledClock == nil { needsDisplay = true }
    }

    private func cancelFade() {
        guard fade != nil else { return }
        fade = nil
        needsDisplay = true
    }

    func suspendAnimation() {
        pigmentMotion = nil
        retiringLight = nil
        cancelFade()
        playbackClock = nil
        updateDisplayLink()
    }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        updateDisplayLink()
    }

    override func viewDidHide() {
        super.viewDidHide()
        updateDisplayLink()
    }

    override func viewDidUnhide() {
        super.viewDidUnhide()
        updateDisplayLink()
    }

    private func updateDisplayLink() {
        guard window != nil, !isHiddenOrHasHiddenAncestor, lyricsOpacity > 0,
              fade != nil || playbackClock != nil else {
            inkDisplayLink?.invalidate()
            inkDisplayLink = nil
            presentationDate = nil
            presentationUptime = nil
            return
        }
        guard inkDisplayLink == nil else { return }
        let link = displayLink(target: self, selector: #selector(redrawInk(_:)))
        link.preferredFrameRateRange = CAFrameRateRange(minimum: 60, maximum: 120, preferred: 120)
        link.add(to: .main, forMode: .common)
        inkDisplayLink = link
    }

    private func presentedRows() -> [NotchTextLayout.VisibleRow] {
        guard let playbackClock else { return lines }
        let elapsed = playbackClock.elapsed(at: presentationDate ?? .now)
        return lines.map { $0.advanced(by: elapsed) }
    }

    func updateHalo(_ halo: LyricHalo.Centers) {
        guard self.halo != halo else { return }
        self.halo = halo
        needsDisplay = true
    }

    func setLyricsOpacity(_ opacity: CGFloat) {
        guard lyricsOpacity != opacity else { return }
        lyricsOpacity = opacity
        hdrInk?.alphaValue = opacity
        updateDisplayLink()
        needsDisplay = true
    }

    func updateBorder(_ border: NotchLyricsBorder, path: CGPath?) {
        borderPath = path
        borderColor = border.opacity > 0 ? NSColor(border.color).withAlphaComponent(border.opacity).cgColor : nil
        needsDisplay = true
    }

    func moveBorder(to path: CGPath) {
        guard borderColor != nil else { return }
        borderPath = path
        needsDisplay = true
    }

    @objc private func redrawInk(_ link: CADisplayLink) {
        // Only invalidate the ink. Do not drive player discovery, pointer
        // polling, panel layout or album color extraction at the display rate.
        let lead = link.targetTimestamp - CACurrentMediaTime()
        presentationDate = Date.now.addingTimeInterval(lead)
        presentationUptime = ProcessInfo.processInfo.systemUptime + lead
        if let fade, link.timestamp - fade.startedAt >= Self.fadeDuration {
            cancelFade()
            updateDisplayLink()
        }
        needsDisplay = true
    }

    private func drawBackdrop(_ style: NotchLyricsStyle, in context: CGContext, centers: LyricHalo.Centers? = nil) {
        let halo = centers ?? self.halo
        context.setFillColor(style.base.cgColor)
        context.fill(bounds)
        if style.halo.alphaComponent > 0 {
            drawHalo(style.halo, center: .init(x: bounds.width * halo.x, y: halo.y), in: context)
            drawHalo(style.companionHalo, center: .init(x: bounds.width * halo.z, y: halo.w), in: context)
        }
    }

    override func draw(_ dirtyRect: NSRect) {
        guard let context = NSGraphicsContext.current?.cgContext, let style else { return }
        func border() {
            if let borderPath, let borderColor {
                context.setStrokeColor(borderColor)
                context.setLineWidth(2)
                context.addPath(borderPath)
                context.strokePath()
            }
        }
        guard lyricsOpacity > 0 else {
            drawBackdrop(style, in: context)
            border()
            return
        }
        let sampled = presentedRows()
        let current = positionedRows(sampled)
        let previous = fade.map { positionedRows($0.lines) } ?? []
        let progress = fade.map { min(1, max(0, (CACurrentMediaTime() - $0.startedAt) / Self.fadeDuration)) } ?? 1
        let blend = CGFloat(progress * progress * (3 - 2 * progress))
        let shiftsVertically = fade?.shiftsVertically == true
        func paint(_ target: CGContext, _ pass: CompactPigment.Pass) {
            if let tail = retiringLight, let now = sampled.first?.lightCue?.time {
                drawRetiringLight(tail, time: now, blend: blend, style: style, in: target, caustic: pass)
            }
            drawChange(from: previous, to: current, blend: blend, shiftsVertically: shiftsVertically,
                       style: style, in: target, opacity: lyricsOpacity, caustic: pass)
        }
        // Only the album material enters the fluid field. Core Text and the
        // prism stay on the original device context at its exact pixel phase.
        var foreground = CompactPigment.Pass.standard
        if style.effects.daylight != nil, style.effects.glow == .antigravity, !bounds.isEmpty {
            if pigment?.size != bounds.size { pigment = CompactPigment(size: bounds.size) }
            if let pigment, let dye = LyricDaylight.rgb(style.halo.withAlphaComponent(1).cgColor) {
                let motion = pigmentMotion?(presentationUptime ?? ProcessInfo.processInfo.systemUptime)
                let centers = motion?.centers ?? halo
                pigment.begin(halo: centers, dye: dye, velocity: motion?.velocity)
                drawBackdrop(style, in: pigment.paper, centers: centers)
                paint(pigment.paper, .background(pigment, lyricsOpacity))
                if pigment.present(in: context) { foreground = .foreground }
            }
        }
        if foreground.drawsRibbon { drawBackdrop(style, in: context) }
        border()
        paint(context, foreground)
        if let hdrInk {
            let visibleFrames = [sampled, fade?.lines ?? []]
            let hasLyric = visibleFrames.contains { $0.contains(where: \.hasLyricHighlight) }
            let hasIntro = visibleFrames.contains { $0.contains { ($0.intro?.progress ?? 0) > 0 } }
            let hasCountdown = visibleFrames.contains { $0.contains { ($0.countdownProgress ?? 0) > 0 } }
            // Use the display's potential range. The compositor manages momentary EDR changes.
            let peakLimit = window?.screen?.maximumPotentialExtendedDynamicRangeColorComponentValue
            let sungInk = hasLyric || hasCountdown ? HDRLyricView.highlightColor(style.current, brightness: style.hdrBrightness, compactPeakLimit: peakLimit) : nil
            let titleInk = hasIntro ? HDRLyricView.highlightColor(style.primary, brightness: style.hdrBrightness, compactPeakLimit: peakLimit) : nil
            let colors = HDRColors(lyric: hasLyric ? sungInk : nil,
                                   intro: titleInk,
                                   countdown: hasCountdown ? sungInk : nil)
            if colors.lyric != nil || colors.intro != nil || colors.countdown != nil {
                // During the transition both tints may contribute to a single HDR frame.
                let headroom = max(sungInk?.components?.prefix(3).max().map(Float.init) ?? 0,
                                   titleInk?.components?.prefix(3).max().map(Float.init) ?? 0)
                hdrInk.render(size: bounds.size, contentHeadroom: headroom, alignToBacking: true) { cg in
                    drawChange(from: previous, to: current, blend: blend, shiftsVertically: shiftsVertically,
                               style: style, in: cg, opacity: 1, hdrColors: colors)
                }
            } else { hdrInk.clear() }
        }
    }

    private func positionedRows(_ lines: [NotchTextLayout.VisibleRow]) -> [PositionedRow] {
        let stackHeight = 2 * rowHeight + spacing
        let rowStep = max(rowHeight - 5, lines.last?.shaping.height ?? rowHeight) + spacing
        let upperHeight = (lines.first?.shaping.height ?? rowHeight) * (lines.first?.layoutScale ?? 1) * firstLineScale
        let rowInset = (stackHeight - rowStep - upperHeight) / 2
        let placements = lines.enumerated().map { index, row in
            let scale = (index == 0 ? firstLineScale : 1) * row.layoutScale
            let verticalOffset = lines.count == 1 ? (stackHeight - upperHeight) / 2
                : rowInset + CGFloat(lines.count - 1 - index) * rowStep
            return PositionedRow(row: row, baseline: padding + verticalOffset + row.shaping.descent * scale, scale: scale)
        }
        guard let textCeiling else { return placements }
        // Keep fallback glyphs in the same fixed text area used for the scrolling transition.
        var inkBottom = CGFloat.infinity
        var inkTop = -CGFloat.infinity
        for placement in placements {
            let row = placement.row
            if row.countdownProgress != nil {
                let y = dotsY(placement)
                inkBottom = min(inkBottom, y)
                inkTop = max(inkTop, y + LyricCountdownDots.size.height * placement.scale)
            }
            let ink = row.intro.map { row.shaping.inkBounds.union($0.note.inkBounds) } ?? row.shaping.inkBounds
            if !ink.isNull, !ink.isEmpty {
                inkBottom = min(inkBottom, placement.baseline + ink.minY * placement.scale)
                inkTop = max(inkTop, placement.baseline + ink.maxY * placement.scale)
            }
        }
        guard inkBottom.isFinite, inkTop.isFinite else { return placements }
        let inkHeight = inkTop - inkBottom
        let scale = min(1, max(1, textCeiling - 1) / max(1, inkHeight))
        let fittedBottom = max(1, min(inkBottom, textCeiling - inkHeight * scale))
        return placements.map {
            PositionedRow(row: $0.row, baseline: fittedBottom + ($0.baseline - inkBottom) * scale, scale: $0.scale * scale)
        }
    }

    private func dotsY(_ placement: PositionedRow) -> CGFloat {
        let shape = placement.row.shaping
        return placement.baseline + (shape.height / 2 - shape.descent - LyricCountdownDots.size.height / 2) * placement.scale
    }

    private func drawChange(from previous: [PositionedRow], to current: [PositionedRow], blend: CGFloat, shiftsVertically: Bool,
                            style: NotchLyricsStyle, in context: CGContext, opacity: CGFloat, hdrColors: HDRColors? = nil,
                            caustic: CompactPigment.Pass = .standard) {
        // The same cue stays on screen. Draw each line once, keeping live word marks
        // while the space reserved for the dots contracts to zero.
        if fade?.endsCountdown == true, let first = previous.first, let progress = first.row.countdownProgress {
            let dots = DepartingDots(duration: first.row.progressDuration, progress: progress,
                                     scale: first.scale * (1 - blend), opacity: 1 - blend)
            context.saveGState()
            context.setAlpha(opacity)
            for i in current.indices {
                let index = style.effects.daylight == nil ? current.count - 1 - i : i
                let placement = current[index].interpolated(from: previous[index], fraction: blend)
                drawRow(placement, style: style, in: context, hdrColors: hdrColors, departing: index == 0 ? dots : nil,
                        caustic: caustic)
            }
            context.restoreGState()
            return
        }
        func draw(_ rows: ArraySlice<PositionedRow>, opacity amount: CGFloat, offset: CGFloat) {
            guard amount > 0, !rows.isEmpty else { return }
            context.saveGState()
            context.setAlpha(amount * opacity)
            for placement in rows.reversed() {
                let shifted = PositionedRow(row: placement.row, baseline: placement.baseline + offset, scale: placement.scale)
                drawRow(shifted, style: style, in: context, hdrColors: hdrColors,
                        scrollCeiling: shiftsVertically ? textCeiling : nil, caustic: caustic.faded(by: amount))
            }
            context.restoreGState()
        }
        let travel: CGFloat = shiftsVertically ? 2 : 0
        let oldOffset = travel * blend, newOffset = -travel * (1 - blend)
        if style.effects.daylight != nil {
            // Paint both originals before either lower line. Their projections
            // can overlap the lower ink, even during a crossfade, without
            // moving a single baseline or slicing off the soft edge.
            draw(previous.prefix(1), opacity: 1 - blend, offset: oldOffset)
            draw(current.prefix(1), opacity: blend, offset: newOffset)
            draw(previous.dropFirst(), opacity: 1 - blend, offset: oldOffset)
            draw(current.dropFirst(), opacity: blend, offset: newOffset)
        } else {
            draw(previous[...], opacity: 1 - blend, offset: oldOffset)
            draw(current[...], opacity: blend, offset: newOffset)
        }
    }

    private func drawRetiringLight(_ tail: RetiringLight, time: Double, blend: CGFloat,
                                   style: NotchLyricsStyle, in context: CGContext, caustic: CompactPigment.Pass) {
        let old = tail.placement, row = old.row
        guard let start = row.lightCue?.start, time >= tail.start, time < tail.start + tail.duration,
              old.scale > 0 else { return }
        var optics = style.effects
        optics.cue = LyricLightCue(time: time, start: start, release: tail.start)
        guard let frame = row.shaping.effects.frame(slices: row.slices, position: row.effectPosition,
                                                     options: optics, compact: true, opacity: 1 - blend) else { return }
        context.saveGState()
        context.setAlpha(lyricsOpacity)
        if let textCeiling { LyricInkFrame.clipLight(in: context, ceiling: textCeiling) }
        context.translateBy(x: bounds.midX - row.shaping.width * old.scale / 2,
                            y: old.baseline + tail.travel * blend)
        context.scaleBy(x: old.scale, y: old.scale)
        if let light = optics.daylight {
            frame.drawDaylight(in: context, light: light, ink: style.current.cgColor, retiring: true, caustic: caustic)
        } else {
            frame.nightGlare(in: context, color: style.current.cgColor)
        }
        context.restoreGState()
    }

    private func drawRow(_ placement: PositionedRow, style: NotchLyricsStyle, in context: CGContext,
                         hdrColors: HDRColors?, departing: DepartingDots? = nil,
                         scrollCeiling: CGFloat? = nil, caustic: CompactPigment.Pass) {
        let row = placement.row
        if caustic.collecting, row.kind != .current, row.intro == nil, row.countdownProgress == nil, departing == nil { return }
        let line = row.shaping.line
        let scale = placement.scale
        let countdown = departing?.progress ?? row.countdownProgress
        let dotScale = departing?.scale ?? scale
        let prefix = countdown == nil ? 0 : NotchTextRow.countdownPrefixWidth * dotScale
        let left = bounds.midX - (row.shaping.width * scale + prefix) / 2
        let rightToLeft = prefix > 0 &&
            CTLineGetOffsetForStringIndex(line, row.shaping.range.location, nil) > row.shaping.width / 2
        if let progress = countdown, dotScale > 0,
           let ink = hdrColors == nil ? style.current.cgColor : hdrColors?.countdown {
            let dotsX = rightToLeft ? left + row.shaping.width * scale + 6 * dotScale : left
            let y = dotsY(placement) + LyricCountdownDots.size.height * (scale - dotScale) / 2
            let dotsInk = departing.flatMap { ink.copy(alpha: ink.alpha * $0.opacity) } ?? ink
            LyricCountdownDots.draw(in: context,
                                   origin: CGPoint(x: dotsX, y: y),
                                   scale: dotScale, progress: progress, ink: dotsInk, highlightOnly: hdrColors != nil,
                                   duration: departing?.duration ?? row.progressDuration, layout: dotLayout,
                                   options: style.effects, compact: true, lightCeiling: textCeiling, caustic: caustic)
        }
        let origin = CGPoint(x: left + (rightToLeft ? 0 : prefix),
                             y: placement.baseline)
        if let intro = row.intro {
            if hdrColors == nil || hdrColors?.intro != nil {
                drawIntroTitle(row, intro: intro, baseline: origin.y, scale: scale,
                               style: style, in: context, hdrInk: hdrColors?.intro, caustic: caustic)
            }
            return
        }
        let ink = switch row.kind {
        case .primary, .introTitle: style.primary
        case .secondary: style.secondary
        case .current:
            if let departing, row.activeMarks == nil {
                style.current.withAlphaComponent(1 - (1 - style.unsung.alphaComponent) * departing.opacity)
            } else {
                style.current
            }
        case .translation: style.translation
        case .following: style.unsung
        }
        guard scale > 0, hdrColors == nil || (row.hasLyricHighlight && hdrColors?.lyric != nil) else { return }
        let strength = 1 - (departing?.opacity ?? 0)
        var optics = style.effects
        optics.cue = row.lightCue
        if let tail = retiringLight, row.lightCue?.start == tail.placement.row.lightCue?.start {
            optics.suppressGlare = true
        }
        let frame = row.kind == .current
            ? row.shaping.effects.frame(slices: row.slices, position: row.effectPosition, options: optics,
                                        compact: true, opacity: strength) : nil
        context.saveGState()
        context.translateBy(x: origin.x, y: origin.y)
        context.scaleBy(x: scale, y: scale)
        let base = hdrColors == nil ? (row.activeMarks == nil ? ink : style.unsung).cgColor : nil
        let sung = hdrColors?.lyric ?? ink.cgColor
        let highlight = hdrColors != nil && row.activeMarks == nil ? sung.copy(alpha: strength) ?? sung : sung
        let clips = row.activeMarks?.map { mark in
            CGRect(x: mark.lowerBound, y: -origin.y / scale, width: mark.upperBound - mark.lowerBound,
                   height: bounds.height / scale)
        }
        let viewport = scrollCeiling.map {
            CGRect(x: -origin.x / scale, y: -origin.y / scale, width: bounds.width / scale, height: $0 / scale)
        }
        LyricInkFrame.paint(in: context, line: line, frame: frame, base: base, ink: highlight,
                            clips: clips, shadow: style.shadows, compact: true, textViewport: viewport,
                            lightCeiling: textCeiling.map { ($0 - origin.y) / scale }, caustic: caustic)
        context.restoreGState()
    }

    private func drawIntroTitle(_ row: NotchTextLayout.VisibleRow, intro: NotchTextLayout.IntroTitle,
                                baseline: CGFloat, scale: CGFloat, style: NotchLyricsStyle, in context: CGContext,
                                hdrInk: CGColor?, caustic: CompactPigment.Pass) {
        let ink = style.primary
        let noteWidth = intro.note.width * scale
        let gap = NotchTextRow.titleNoteGap * scale
        let viewport = intro.viewportWidth * scale
        let titleWidth = row.shaping.width * scale
        let left = bounds.midX - (2 * (noteWidth + gap) + viewport) / 2
        let titleLeft = left + noteWidth + gap
        let rightNote = titleLeft + viewport + gap
        func draw(_ line: CTLine, x: CGFloat, color: CGColor, shadow: Bool) {
            context.saveGState()
            if shadow && style.shadows > 0 {
                context.setShadow(offset: CGSize(width: 0, height: -1), blur: 4 * style.shadows,
                                  color: NSColor.black.withAlphaComponent(0.48 * style.shadows).cgColor)
            }
            context.setFillColor(color)
            context.translateBy(x: x, y: baseline)
            context.scaleBy(x: scale, y: scale)
            context.textMatrix = .identity
            context.textPosition = .zero
            CTLineDraw(line, context)
            context.restoreGState()
        }
        let titleProgress = intro.progress.map { CGFloat(min(1, max(0, $0))) }
        let titleFill = titleWidth * (titleProgress ?? 0)
        let offset = titleProgress.map { (titleWidth - viewport) * (intro.rightToLeft ? 1 - $0 : $0) } ?? 0
        let titleOrigin = titleLeft - offset
        let restingInk = ink.withAlphaComponent(ink.alphaComponent * 0.66)
        if !caustic.collecting, hdrInk == nil {
            draw(intro.note.line, x: left, color: restingInk.cgColor, shadow: true)
            draw(intro.note.line, x: rightNote, color: restingInk.cgColor, shadow: true)
        }
        context.saveGState()
        let titleViewport = CGRect(x: offset / scale, y: -baseline / scale,
                                   width: viewport / scale, height: bounds.height / scale)
        context.translateBy(x: titleOrigin, y: baseline)
        context.scaleBy(x: scale, y: scale)
        let frame = row.effectPosition.flatMap {
            row.shaping.effects.frame(slices: row.slices, position: $0, options: style.effects, compact: true)
        }
        let base = hdrInk == nil ? (titleProgress == nil ? ink : restingInk).cgColor : nil
        let fillStart = intro.rightToLeft ? titleWidth - titleFill : 0
        let clips = titleProgress.map { _ in
            [CGRect(x: fillStart / scale, y: -baseline / scale, width: titleFill / scale, height: bounds.height / scale)]
        }
        LyricInkFrame.paint(in: context, line: row.shaping.line, frame: frame, base: base, ink: hdrInk ?? ink.cgColor,
                            clips: clips, shadow: style.shadows, compact: true, textViewport: titleViewport,
                            lightCeiling: textCeiling.map { ($0 - baseline) / scale },
                            focusAllowed: false, caustic: caustic)
        context.restoreGState()
    }

    private func drawHalo(_ color: NSColor, center: CGPoint, in context: CGContext) {
        let colors = [color.cgColor, color.withAlphaComponent(color.alphaComponent * 0.34).cgColor,
                      color.withAlphaComponent(0).cgColor] as CFArray
        guard let gradient = CGGradient(colorsSpace: nil, colors: colors, locations: [0, 0.36, 1]) else { return }
        context.drawRadialGradient(gradient, startCenter: center, startRadius: 0,
                                   endCenter: center, endRadius: bounds.width * 0.62, options: [])
    }
}
