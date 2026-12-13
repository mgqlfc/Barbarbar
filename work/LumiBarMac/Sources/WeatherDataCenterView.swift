import AppKit
import SwiftUI

// MARK: - Shared Coordination Models

enum DataCenterAnchor: String, CaseIterable, Identifiable {
    case trend = "逐时趋势"
    case indices = "生活指数"
    case tenDay = "十日详报"

    var id: String { rawValue }
}

// Move the native scroll view at the cadence of the screen hosting this panel.
@MainActor private final class WeatherDirectoryScroll: NSObject {
    private var markers: [DataCenterAnchor: NSView] = [:]
    private var link: CADisplayLink?
    private var step: ((CADisplayLink) -> Void)?
    let duration: TimeInterval = 0.38
    var isRunning: Bool { link != nil }

    func register(_ marker: NSView, at anchor: DataCenterAnchor) {
        markers[anchor] = marker
    }

    func unregister(_ marker: NSView, at anchor: DataCenterAnchor) {
        if markers[anchor] === marker { markers[anchor] = nil }
    }

    func move(to anchor: DataCenterAnchor) -> Bool {
        stop()
        guard let marker = markers[anchor], let scroll = marker.enclosingScrollView,
              let screen = scroll.window?.screen else { return false }
        let clip = scroll.contentView
        let origin = clip.bounds.origin
        let start = CACurrentMediaTime()
        step = { [weak self, weak marker, weak scroll] link in
            guard let self, let marker, let scroll, scroll.window?.isVisible == true else {
                self?.stop()
                return
            }
            let clip = scroll.contentView
            let rect = clip.convert(marker.bounds, from: marker)
            let lowerEdge = (anchor == .tenDay) == clip.isFlipped
            let rawY = lowerEdge ? rect.maxY - clip.bounds.height : rect.minY
            let target = clip.constrainBoundsRect(NSRect(origin: NSPoint(x: origin.x, y: rawY),
                                                         size: clip.bounds.size)).origin
            let time = min(1, max(0, (link.targetTimestamp - start) / self.duration))
            let progress = time * time * (3 - 2 * time)
            let y = origin.y + (target.y - origin.y) * progress
            if y != clip.bounds.minY {
                clip.scroll(to: NSPoint(x: origin.x, y: y))
                scroll.reflectScrolledClipView(clip)
            }
            if time == 1 { self.stop() }
        }
        let link = screen.displayLink(target: self, selector: #selector(advance(_:)))
        link.preferredFrameRateRange = CAFrameRateRange(minimum: 60, maximum: 120, preferred: 120)
        self.link = link
        link.add(to: .main, forMode: .common)
        return true
    }

    func stop() {
        link?.invalidate()
        link = nil
        step = nil
    }

    @objc private func advance(_ link: CADisplayLink) {
        if self.link === link { step?(link) }
    }
}

private struct WeatherDirectoryScrollMarker: NSViewRepresentable {
    let driver: WeatherDirectoryScroll
    let anchor: DataCenterAnchor

    func makeCoordinator() -> WeatherDirectoryScroll { driver }

    func makeNSView(context: Context) -> Marker {
        let marker = Marker(anchor: anchor)
        context.coordinator.register(marker, at: anchor)
        return marker
    }

    func updateNSView(_ view: Marker, context: Context) {}

    static func dismantleNSView(_ view: Marker, coordinator: WeatherDirectoryScroll) {
        coordinator.unregister(view, at: view.anchor)
    }

    final class Marker: NSView {
        let anchor: DataCenterAnchor

        init(anchor: DataCenterAnchor) {
            self.anchor = anchor
            super.init(frame: .zero)
        }

        required init?(coder: NSCoder) { nil }
        override func hitTest(_ point: NSPoint) -> NSView? { nil }
    }
}

private struct TrendLinkedReading: Identifiable, Equatable {
    let id: String
    let title: String
    let value: String
    let icon: String
    let note: String?
    let help: String?
    var usesNearestForecast = false
}

// MARK: - Shared Non-Activating Plot Pointer Tracking

struct WeatherPlotPointer: NSViewRepresentable {
    let flyout: WeatherFlyoutLayout?
    let onMove: (CGPoint?, CGFloat) -> Void

    func makeNSView(context: Context) -> TrackingView {
        let view = TrackingView()
        view.clipsToBounds = true
        view.flyout = flyout
        return view
    }

    func updateNSView(_ view: TrackingView, context: Context) {
        view.onMove = onMove
        view.flyout = flyout
    }

    static func dismantleNSView(_ view: TrackingView, coordinator: ()) {
        view.onMove = nil
        view.flyout = nil
    }

    final class TrackingView: NSView {
        var onMove: ((CGPoint?, CGFloat) -> Void)?
        weak var flyout: WeatherFlyoutLayout? {
            didSet {
                guard oldValue !== flyout else { return }
                oldValue?.unregisterPlotPointer(self)
                flyout?.registerPlotPointer(self)
                updateTrackingAreas()
            }
        }
        private var area: NSTrackingArea?
        private var lastPointer: CGPoint?

        override var isFlipped: Bool { true }
        override func hitTest(_ point: NSPoint) -> NSView? { nil }

        override func updateTrackingAreas() {
            super.updateTrackingAreas()
            if let area { removeTrackingArea(area) }
            area = nil
            guard flyout == nil else { return }
            let next = NSTrackingArea(rect: .zero,
                                      options: [.activeAlways, .inVisibleRect, .mouseEnteredAndExited, .mouseMoved],
                                      owner: self, userInfo: nil)
            addTrackingArea(next)
            area = next
        }

        override func mouseEntered(with event: NSEvent) { mouseMoved(with: event) }
        override func mouseMoved(with event: NSEvent) {
            reportPointer(convert(event.locationInWindow, from: nil))
        }
        override func mouseExited(with event: NSEvent) { reportPointer(nil) }

        func samplePointer() {
            guard let window, window.isVisible, !window.ignoresMouseEvents, !isHiddenOrHasHiddenAncestor else {
                reportPointer(nil)
                return
            }
            let location = window.convertPoint(fromScreen: NSEvent.mouseLocation)
            reportPointer(convert(location, from: nil))
        }

        private func reportPointer(_ local: CGPoint?) {
            let visible = local.flatMap { visibleRect.contains($0) ? $0 : nil }
            guard visible != lastPointer else { return }
            lastPointer = visible
            onMove?(visible, bounds.width)
        }
    }
}

// MARK: - Stationary In-Place Morphing Toggle Button (48×46pt, Tinted Liquid Glass Entry ⇄ Translucent Floating Return)

struct WeatherDataCenterToggleButton: View {
    static let fixedWidth: CGFloat = 48
    static let fixedHeight: CGFloat = 46
    static let bottomInset: CGFloat = 19
    static let scrollClearance: CGFloat = fixedHeight + bottomInset + 4

    let isReturn: Bool
    let appearance: AppearanceModel
    let action: () -> Void

    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency
    @ViewState private var hovering = false

    private var dark: Bool { colorScheme == .dark }
    private var accent: Color { Color.accentColor }

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 12)
        let glassTintOpacity: Double = if isReturn {
            hovering ? (dark ? 0.28 : 0.23) : (dark ? 0.16 : 0.13)
        } else {
            hovering ? (dark ? 0.32 : 0.26) : (dark ? 0.24 : 0.19)
        }
        let iconColor: Color = if isReturn {
            hovering
                ? (dark ? Color.white : accent)
                : (dark ? Color.white.opacity(0.88) : accent.opacity(0.88))
        } else {
            dark ? Color.white.opacity(hovering ? 1.0 : 0.95) : accent
        }
        let labelColor: Color = if !dark {
            Color.primary.opacity(hovering ? 1 : 0.78)
        } else if isReturn {
            Color.white.opacity(hovering ? 0.96 : 0.76)
        } else {
            Color.white.opacity(hovering ? 0.98 : 0.90)
        }
        let rimGradient = LinearGradient(
            colors: [
                Color.white.opacity(hovering ? (dark ? 0.28 : 0.56) : (dark ? 0.18 : 0.42)),
                accent.opacity(hovering ? (dark ? 0.26 : 0.22) : (dark ? 0.16 : 0.14)),
                accent.opacity(hovering ? (dark ? 0.16 : 0.14) : (dark ? 0.09 : 0.08))
            ],
            startPoint: .topLeading,
            endPoint: .bottomTrailing
        )
        let sheenOpacity: Double = if isReturn {
            hovering ? (dark ? 0.11 : 0.22) : (dark ? 0.06 : 0.14)
        } else {
            hovering ? (dark ? 0.13 : 0.26) : (dark ? 0.08 : 0.18)
        }

        Button(action: action) {
            VStack(spacing: 4) {
                // Synchronized crossfade + subtle scale avoids SF Symbol MagicReplace splitting
                // the two dots of chart.xyaxis.line out of phase with arrow.uturn.backward.
                ZStack {
                    Image(systemName: "chart.xyaxis.line")
                        .opacity(isReturn ? 0 : 1)
                        .scaleEffect(isReturn ? 0.72 : 1)
                    Image(systemName: "arrow.uturn.backward")
                        .opacity(isReturn ? 1 : 0)
                        .scaleEffect(isReturn ? 1 : 0.72)
                }
                .font(.system(size: 13.5, weight: .medium))
                .foregroundStyle(iconColor)
                .frame(height: 16)
                .accessibilityHidden(true)
                Text(isReturn ? "返回" : "数据")
                    .font(.system(size: 9.5, weight: .medium))
                    .foregroundStyle(labelColor)
                    .lineLimit(1)
            }
            .frame(width: Self.fixedWidth, height: Self.fixedHeight)
            .background {
                if reduceTransparency {
                    shape.fill(isReturn
                               ? (dark ? Color.black.opacity(hovering ? 0.74 : 0.56) : Color.white.opacity(hovering ? 0.92 : 0.76))
                               : accent.opacity(hovering ? (dark ? 0.34 : 0.22) : (dark ? 0.24 : 0.15)))
                } else if isReturn {
                    // Subtle backing veil keeps the floating return button legible over dense trend cards.
                    shape.fill(hovering
                               ? (dark ? Color.black.opacity(0.24) : Color.white.opacity(0.46))
                               : (dark ? Color.black.opacity(0.10) : Color.white.opacity(0.22)))
                } else {
                    shape.fill(Color.white.opacity(dark ? 0.08 : 0.20))
                }
            }
            .glassEffect(reduceTransparency ? .identity : .regular.tint(accent.opacity(glassTintOpacity)).interactive(),
                         in: shape)
            .overlay {
                if !reduceTransparency {
                    shape
                        .fill(
                            RadialGradient(
                                colors: [
                                    Color.white.opacity(sheenOpacity),
                                    accent.opacity(hovering ? (dark ? 0.06 : 0.04) : (dark ? 0.03 : 0.02)),
                                    .clear
                                ],
                                center: UnitPoint(x: 0.24, y: 0.10),
                                startRadius: 1,
                                endRadius: 42
                            )
                        )
                        .allowsHitTesting(false)
                }
            }
            .overlay {
                shape.strokeBorder(rimGradient, lineWidth: hovering ? 0.65 : 0.5)
                    .allowsHitTesting(false)
            }
            .shadow(color: isReturn && !reduceTransparency
                    ? Color.black.opacity(hovering ? (dark ? 0.18 : 0.09) : (dark ? 0.08 : 0.04))
                    : .clear,
                    radius: hovering ? 3 : 1.5,
                    y: hovering ? 1 : 0.5)
            .opacity(isReturn && !hovering && !reduceTransparency ? 0.55 : 1.0)
            .contentShape(shape)
        }
        .buttonStyle(DataCenterPressStyle(drawsPressedState: reduceTransparency))
        .onHover { next in
            withAnimation(reduceMotion ? nil : .easeOut(duration: 0.16)) {
                hovering = next
            }
        }
        .animation(reduceMotion ? nil : .spring(response: 0.28, dampingFraction: 0.88), value: isReturn)
        .help(isReturn ? "返回天气详情 (Esc)" : "打开气象数据中心（24h 曲线、空气、生活指数与十日详报）")
        .accessibilityLabel(isReturn ? "返回天气详情" : "打开气象数据中心")
        .accessibilityIdentifier(isReturn ? "weather-datacenter-back" : "weather-datacenter-entry")
    }
}

private struct WeatherSelectionButtonStyle: ButtonStyle {
    let selected: Bool
    @ViewState private var hovered = false

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .background {
                if !selected && (hovered || configuration.isPressed) {
                    Capsule().fill(Color.secondary.opacity(configuration.isPressed ? 0.14 : 0.085))
                }
            }
            .onHover { hovered = $0 }
            .accessibilityAddTraits(selected ? .isSelected : [])
    }
}

private struct DataCenterPressStyle: ButtonStyle {
    let drawsPressedState: Bool

    func makeBody(configuration: Configuration) -> some View {
        configuration.label.overlay {
            if drawsPressedState && configuration.isPressed {
                RoundedRectangle(cornerRadius: 12)
                    .fill(.primary.opacity(0.09))
                    .allowsHitTesting(false)
            }
        }
    }
}

// MARK: - Unified Matte Segmented Control (Zero Nested Glass)

private struct DataCenterSegments<Choice: Hashable>: View {
    @Binding var selection: Choice
    let choices: [Choice]
    var fullWidth = false
    var unavailable: Set<Choice> = []
    let title: (Choice) -> String
    @Namespace private var motion
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency

    private var dark: Bool { colorScheme == .dark }
    private var accent: Color { Color.accentColor }

    var body: some View {
        HStack(spacing: 2) {
            ForEach(choices, id: \.self) { value in
                let selected = selection == value
                let enabled = !unavailable.contains(value)
                Button { selection = value } label: {
                    Text(title(value))
                        .font(.system(size: fullWidth ? 11 : 10.5, weight: selected ? .medium : .regular))
                        .lineLimit(1)
                        .minimumScaleFactor(0.85)
                        .padding(.horizontal, fullWidth ? 4 : 8)
                        .frame(maxWidth: fullWidth ? .infinity : nil)
                        .frame(height: fullWidth ? 24 : 21)
                        .foregroundStyle(selected ? WeatherReadability.selectedInk(tint: accent, dark: dark) : .primary.opacity(enabled ? 0.76 : 0.42))
                        .background {
                            if selected {
                                Capsule()
                                    .fill(accent.opacity(dark ? 0.28 : 0.17))
                                    .overlay {
                                        Capsule()
                                            .strokeBorder(
                                                LinearGradient(
                                                    colors: [
                                                        Color.white.opacity(dark ? 0.26 : 0.62),
                                                        accent.opacity(dark ? 0.30 : 0.24),
                                                        accent.opacity(dark ? 0.14 : 0.12)
                                                    ],
                                                    startPoint: .topLeading,
                                                    endPoint: .bottomTrailing
                                                ),
                                                lineWidth: 0.5
                                            )
                                    }
                                    .matchedGeometryEffect(id: "segment", in: motion)
                            }
                        }
                        .contentShape(Capsule())
                }
                .disabled(!enabled)
                .buttonStyle(.plain)
            }
        }
        .padding(2.5)
        .background(fullWidth
                    ? WeatherReadability.sectionCard(dark: dark, opaque: reduceTransparency)
                    : WeatherReadability.matte(dark: dark, opaque: reduceTransparency), in: Capsule())
        .overlay {
            Capsule()
                .strokeBorder(Color.primary.opacity(dark ? 0.095 : 0.08), lineWidth: 0.5)
                .allowsHitTesting(false)
        }
        .animation(reduceMotion ? nil : .easeInOut(duration: 0.18), value: selection)
    }
}

// MARK: - Unified Section Container (Title ALWAYS Outside, Single Flat Card)

private struct WeatherPeriodCardBounds: PreferenceKey {
    static var defaultValue: [Anchor<CGRect>] { [] }

    static func reduce(value: inout [Anchor<CGRect>], nextValue: () -> [Anchor<CGRect>]) {
        value.append(contentsOf: nextValue())
    }
}

private struct DataCenterSection<Content: View>: View {
    let title: String
    @ViewBuilder let content: Content
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency

    private var dark: Bool { colorScheme == .dark }

    init(_ title: String, @ViewBuilder content: () -> Content) {
        self.title = title
        self.content = content()
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title)
                .font(.system(size: 12.5, weight: .medium))
                .foregroundStyle(WeatherReadability.readingInk(dark: dark))
                .accessibilityAddTraits(.isHeader)
                .lineLimit(1)
                .fixedSize()
                .padding(.horizontal, 2)

            content
                .padding(12)
                .frame(maxWidth: .infinity, alignment: .leading)
                .backgroundPreferenceValue(WeatherPeriodCardBounds.self) { cards in
                    if cards.isEmpty {
                        RoundedRectangle(cornerRadius: 12)
                            .fill(WeatherReadability.sectionCard(dark: dark, opaque: reduceTransparency))
                    } else {
                        periodCardSurface(cards)
                    }
                }
                .overlay {
                    RoundedRectangle(cornerRadius: 12)
                        .strokeBorder(Color.primary.opacity(dark ? 0.095 : 0.085), lineWidth: 0.5)
                        .allowsHitTesting(false)
                }
        }
    }

    private func periodCardSurface(_ anchors: [Anchor<CGRect>]) -> some View {
        GeometryReader { proxy in
            Canvas { context, size in
                var surface = Path(roundedRect: CGRect(origin: .zero, size: size), cornerRadius: 12)
                let cards = anchors.map { proxy[$0] }
                // Give each inset its own fill against the weather glass, without stacking opacity.
                for card in cards {
                    surface.addPath(Path(roundedRect: card, cornerRadius: 8))
                }
                context.fill(surface, with: .color(WeatherReadability.sectionCard(dark: dark, opaque: reduceTransparency)),
                             style: FillStyle(eoFill: true))

                for card in cards {
                    let inset = Path(roundedRect: card, cornerRadius: 8)
                    if reduceTransparency {
                        context.fill(inset, with: .color(Color.rgb(dark ? 0x303038 : 0xF4F2F7)))
                    } else {
                        let tint = Color.rgb(dark ? 0x25252A : 0xFFFFFF)
                        context.fill(inset, with: .linearGradient(
                            Gradient(colors: [tint.opacity(dark ? 0.51 : 0.46), tint.opacity(dark ? 0.40 : 0.37)]),
                            startPoint: CGPoint(x: card.midX, y: card.minY),
                            endPoint: CGPoint(x: card.midX, y: card.maxY)
                        ))
                    }
                }
            }
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

}

// MARK: - Meteorological Data Center View (v2 Unified Mirror Architecture)

struct WeatherDataCenterView: View {
    enum HourlyMetric: String, CaseIterable, Identifiable {
        case temperature = "温度"
        case precipitation = "降水"
        case wind = "风力"
        case pressure = "气压"
        case humidity = "湿度"
        case uv = "紫外"
        case air = "空气"

        var id: String { rawValue }

        func tint(dark: Bool) -> Color {
            switch self {
            case .temperature: Color.rgb(dark ? 0xFFA54F : 0xD46B17)
            case .precipitation: Color.rgb(dark ? 0x4A9EFF : 0x0A7AE6)
            case .wind: Color.rgb(dark ? 0x58C4DC : 0x168AA3)
            case .pressure: Color.rgb(dark ? 0xA99CE3 : 0x6755B8)
            case .humidity: Color.rgb(dark ? 0x5EA8FF : 0x1A73D9)
            case .uv: Color.rgb(dark ? 0xF4A067 : 0xC45B1A)
            case .air: Color.rgb(dark ? 0x82D1A7 : 0x257956)
            }
        }

        func secondaryTint(dark: Bool) -> Color {
            switch self {
            case .temperature: Color.rgb(dark ? 0x75B4FF : 0x2B7DE9)
            case .precipitation: Color.rgb(dark ? 0x90C9FF : 0x3D8AE0)
            case .wind: Color.rgb(dark ? 0xA8E3F2 : 0x4DA4BA)
            case .humidity: Color.rgb(dark ? 0x7AE2B5 : 0x21966A)
            case .uv: Color.rgb(dark ? 0x9FAEC2 : 0x5D6E82)
            case .air: Color.rgb(dark ? 0x6DD3B3 : 0x1C8B6A)
            default: tint(dark: dark)
            }
        }
    }

    @Bindable var model: WeatherModel
    let weather: Weather
    let appearance: AppearanceModel
    let flyout: WeatherFlyoutLayout?
    let now: Date
    var initialAnchor: DataCenterAnchor = .trend
    var followsClock = true

    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Namespace private var metricTabMotion
    @Namespace private var threeDayMotion
    @Namespace private var tenDayMotion

    private struct ScrollEdges: Equatable {
        var fadesTop = false
        var fadesBottom = false
        var isNearBottom = false
    }

    @ViewState private var activeAnchor: DataCenterAnchor = .trend
    @ViewState private var directoryScroll = WeatherDirectoryScroll()
    @ViewState private var passedAnchors: Set<DataCenterAnchor> = []
    @ViewState private var tenDayTopFadeHeight = Self.topFadeHeight
    @ViewState private var sectionBottoms: [DataCenterAnchor: CGFloat] = [:]
    @ViewState private var scrollEdges = ScrollEdges()
    @ViewState private var contentHeight: CGFloat = 0
    @ViewState private var viewportHeight: CGFloat = 0
    @ViewState private var anchorLockUntil: Date = .distantPast
    @ViewState private var hourlyMetric: HourlyMetric = .temperature
    @ViewState private var hoveredHourIndex: Int? = nil
    @ViewState private var hoveredAirHourIndex: Int? = nil
    @ViewState private var selectedDayIndex = 0
    @ViewState private var selectedIndexDateIndex = 0
    @ViewState private var expandedIndexType: String? = nil

    nonisolated private static let topFadeHeight: CGFloat = 9
    private static let headingScrollInset = topFadeHeight + 4
    nonisolated private static let directoryThreshold: CGFloat = 56
    private static let scrollEndID = "weather-data-center-end"

    private var dark: Bool { colorScheme == .dark }
    private var animatesAstronomyHalo: Bool {
        appearance.animation && !reduceMotion && (flyout?.showingDataCenter ?? true) && flyout?.isDismissing != true
    }
    private var accent: Color { Color.accentColor }
    private var selectedInk: Color { WeatherReadability.selectedInk(tint: accent, dark: dark) }
    private var readingInk: Color { WeatherReadability.readingInk(dark: dark) }
    private var hairline: Color { Color.primary.opacity(dark ? 0.095 : 0.085) }
    private var cityTimeZone: TimeZone { weather.resolvedTimeZone(cityTimeZone: model.city?.timezone) }
    private var upcomingAir: [Weather.AirQualityPoint] {
        weather.upcomingAirQualityHours(at: now, cityTimeZone: model.city?.timezone)
    }
    private var bottomScrollPadding: CGFloat {
        let lastAnchor: DataCenterAnchor = weather.days.isEmpty ? .indices : .tenDay
        let clearance = lastAnchor == .tenDay
            ? WeatherDataCenterToggleButton.fixedHeight + WeatherDataCenterToggleButton.bottomInset
            : WeatherDataCenterToggleButton.scrollClearance
        return Self.bottomScrollPadding(contentHeight: contentHeight, viewportHeight: viewportHeight,
                                        lastCardBottom: sectionBottoms[lastAnchor] ?? 0, clearance: clearance)
    }

    private var visibleTopFadeHeight: CGFloat {
        activeAnchor == .tenDay && !scrollEdges.fadesBottom ? tenDayTopFadeHeight : Self.topFadeHeight
    }

    private static func bottomScrollPadding(contentHeight: CGFloat, viewportHeight: CGFloat,
                                            lastCardBottom: CGFloat, clearance: CGFloat) -> CGFloat {
        guard viewportHeight > 0, lastCardBottom > 0 else { return 0 }
        // At the natural scroll limit, any space already below the last card is usable clearance.
        let existingClearance = max(viewportHeight, contentHeight) - lastCardBottom
        let buttonTopInset = WeatherDataCenterToggleButton.fixedHeight + WeatherDataCenterToggleButton.bottomInset
        guard existingClearance < buttonTopInset else { return 0 }
        return max(0, lastCardBottom + clearance - contentHeight)
    }

    var body: some View {
        let bottomPadding = bottomScrollPadding
        let canScroll = viewportHeight > 0 && contentHeight + bottomPadding > viewportHeight + 1
        ScrollViewReader { proxy in
            VStack(spacing: 0) {
                // Sleek matte 3-anchor directory strip (zero nested Liquid Glass).
                directoryStrip(proxy: proxy)
                    .padding(.horizontal, 22)
                    .padding(.top, 2)
                    .padding(.bottom, 8)

                ScrollView {
                    VStack(spacing: 0) {
                        VStack(alignment: .leading, spacing: 1) {
                            if let extError = model.extendedError {
                                InlineNoticeBanner(kind: .warning, message: extError,
                                                   actionTitle: model.loadingExtended ? nil : "重试",
                                                   action: { model.loadExtendedIfNeeded(force: true) })
                                    .padding(.top, 12)
                            }

                            // Chronological Order: 24h -> 3d -> 10d
                            anchoredSection(hourlyTrendSection, at: .trend)
                            anchoredSection(lifeIndicesSection, at: .indices)
                            if !weather.days.isEmpty { anchoredSection(tenDayDetailSection, at: .tenDay) }
                        }
                        .animation(reduceMotion ? nil : .spring(response: 0.30, dampingFraction: 0.86), value: hourlyMetric)
                        .padding(.horizontal, 22)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .coordinateSpace(name: "dcContent")
                        .onGeometryChange(for: CGFloat.self, of: { $0.size.height }) { contentHeight = $0 }
                        Color.clear
                            .frame(height: max(1, bottomPadding))
                            .background { WeatherDirectoryScrollMarker(driver: directoryScroll, anchor: .tenDay) }
                            .accessibilityHidden(true)
                            .id(Self.scrollEndID)
                    }
                }
                .coordinateSpace(name: "dcScroll")
                .scrollIndicators(.never, axes: .vertical)
                .scrollBounceBehavior(.basedOnSize, axes: .vertical)
                .scrollDisabled(!canScroll)
                .onChange(of: bottomPadding) {
                    if !directoryScroll.isRunning, activeAnchor == .tenDay,
                       scrollEdges.isNearBottom || Date.now < anchorLockUntil {
                        scrollToDirectoryAnchor(.tenDay, proxy: proxy)
                    }
                }
                .onScrollPhaseChange { _, phase in
                    if phase == .tracking || phase == .interacting, directoryScroll.isRunning {
                        directoryScroll.stop()
                        anchorLockUntil = .distantPast
                        syncActiveAnchorFromScroll()
                    }
                }
                .onGeometryChange(for: CGFloat.self, of: { $0.size.height }) { viewportHeight = $0 }
                .onScrollGeometryChange(for: ScrollEdges.self) { geometry in
                    let insets = geometry.contentInsets
                    let limit = max(0, geometry.contentSize.height + insets.top + insets.bottom
                                    - geometry.containerSize.height)
                    let offset = max(0, min(limit, geometry.contentOffset.y + insets.top))
                    let remaining = limit - offset
                    return ScrollEdges(fadesTop: offset > 1,
                                       fadesBottom: remaining > 1,
                                       isNearBottom: limit > 20 && offset > 1 && remaining <= 24)
                } action: { previous, next in
                    scrollEdges = next
                    if previous.isNearBottom != next.isNearBottom { syncActiveAnchorFromScroll() }
                }
                .mask {
                    VStack(spacing: 0) {
                        LinearGradient(colors: [.white.opacity(scrollEdges.fadesTop ? 0 : 1), .white],
                                       startPoint: .top, endPoint: .bottom)
                            .frame(height: visibleTopFadeHeight)
                        Rectangle().fill(.white)
                        LinearGradient(colors: [.white, .white.opacity(scrollEdges.fadesBottom ? 0 : 1)],
                                       startPoint: .top, endPoint: .bottom)
                            .frame(height: 12)
                    }
                    .animation(reduceMotion ? nil : .easeOut(duration: 0.12), value: scrollEdges)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .onAppear {
                if initialAnchor != .trend, initialAnchor != .tenDay || !weather.days.isEmpty {
                    activeAnchor = initialAnchor
                    anchorLockUntil = Date.now.addingTimeInterval(0.5)
                    DispatchQueue.main.async {
                        withAnimation(reduceMotion ? nil : .easeInOut(duration: 0.24)) {
                            scrollToDirectoryAnchor(initialAnchor, proxy: proxy)
                        }
                    }
                }
            }
            .onChange(of: initialAnchor) { _, next in
                guard next != .tenDay || !weather.days.isEmpty else { return }
                activeAnchor = next
                anchorLockUntil = Date.now.addingTimeInterval(0.5)
                withAnimation(reduceMotion ? nil : .easeInOut(duration: 0.24)) {
                    scrollToDirectoryAnchor(next, proxy: proxy)
                }
            }
        }
        .onChange(of: model.effectiveProxyKey, initial: true) {
            if !model.loading { model.loadExtendedIfNeeded() }
        }
        .onChange(of: model.loading) { _, loading in
            // Refresh expanded fields after the base response establishes the new source.
            if !loading { model.loadExtendedIfNeeded() }
        }
        .onChange(of: model.city?.id) {
            directoryScroll.stop()
            selectedDayIndex = 0
            selectedIndexDateIndex = 0
            expandedIndexType = nil
            hoveredHourIndex = nil
            hoveredAirHourIndex = nil
        }
        .onChange(of: flyout?.isDismissing) { _, dismissing in
            if dismissing == true { directoryScroll.stop() }
        }
        .onDisappear { directoryScroll.stop() }
        .onChange(of: weather.days.isEmpty) { _, empty in
            if empty {
                passedAnchors.remove(.tenDay)
                tenDayTopFadeHeight = Self.topFadeHeight
                sectionBottoms[.tenDay] = nil
                if activeAnchor == .tenDay { activeAnchor = .indices }
            }
        }
    }

    private func anchoredSection<Section: View>(_ section: Section, at anchor: DataCenterAnchor) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            Color.clear
                .frame(height: Self.headingScrollInset)
                .background {
                    if anchor != .tenDay { WeatherDirectoryScrollMarker(driver: directoryScroll, anchor: anchor) }
                }
                .accessibilityHidden(true)
                .id(anchor)
            section
                .onGeometryChange(for: Bool.self, of: {
                    $0.frame(in: .named("dcScroll")).minY <= Self.directoryThreshold
                }) { passed in
                    // Record only boundary crossings, so animated scrolling doesn't
                    // invalidate all the charts and cards on each position sample.
                    if passed { passedAnchors.insert(anchor) }
                    else { passedAnchors.remove(anchor) }
                    syncActiveAnchorFromScroll()
                }
                .onGeometryChange(for: CGFloat.self, of: { proxy in
                    guard anchor == .tenDay else { return Self.topFadeHeight }
                    let heading = proxy.frame(in: .named("dcScroll")).minY
                    // At the stop, fade only the preceding content above the heading.
                    return heading >= 0 ? min(Self.topFadeHeight, max(0, heading - 3)).rounded(.down) : Self.topFadeHeight
                }) { height in
                    if anchor == .tenDay { tenDayTopFadeHeight = height }
                }
                .onGeometryChange(for: CGFloat.self, of: { $0.frame(in: .named("dcContent")).maxY }) { y in
                    sectionBottoms[anchor] = y
                }
        }
    }

    private func syncActiveAnchorFromScroll() {
        guard Date.now >= anchorLockUntil else { return }
        let next: DataCenterAnchor
        if scrollEdges.isNearBottom {
            next = weather.days.isEmpty ? .indices : .tenDay
        } else {
            next = DataCenterAnchor.allCases.last {
                ($0 != .tenDay || !weather.days.isEmpty) && passedAnchors.contains($0)
            } ?? .trend
        }
        if activeAnchor != next {
            withAnimation(reduceMotion ? nil : .easeInOut(duration: 0.18)) {
                activeAnchor = next
            }
        }
    }

    private func scrollToDirectoryAnchor(_ anchor: DataCenterAnchor, proxy: ScrollViewProxy) {
        if anchor == .tenDay {
            proxy.scrollTo(Self.scrollEndID, anchor: .bottom)
        } else {
            proxy.scrollTo(anchor, anchor: .top)
        }
    }

    // MARK: - Top Directory Strip (3 Anchors, Matte Capsule)

    private func directoryStrip(proxy: ScrollViewProxy) -> some View {
        DataCenterSegments(selection: Binding(
            get: { activeAnchor },
            set: { next in
                activeAnchor = next
                let animate = !reduceMotion && appearance.animation
                anchorLockUntil = Date.now.addingTimeInterval(animate ? directoryScroll.duration + 0.08 : 0.1)
                if animate, directoryScroll.move(to: next) { return }
                directoryScroll.stop()
                withAnimation(animate ? .easeInOut(duration: 0.30) : nil) {
                    scrollToDirectoryAnchor(next, proxy: proxy)
                }
            }
        ), choices: DataCenterAnchor.allCases, fullWidth: true,
            unavailable: weather.days.isEmpty ? [.tenDay] : []) { $0.rawValue }
    }

    // MARK: - Section 1 (24h): 气象趋势 · 未来 24 小时 (7 Physical-Logic Tabs, Integrated Air Quality)

    private var hourlyTrendSection: some View {
        let entries = weather.dataCenterHours(at: now, cityTimeZone: model.city?.timezone)
        let liveAqi = weather.airQuality?.aqi ?? weather.aqi
        let liveAir = AirQualityStyle(liveAqi, dark: dark)
        let hourlyAir = upcomingAir
        let hoveredAirPoint = hoveredAirHourIndex.flatMap { hourlyAir.indices.contains($0) ? hourlyAir[$0] : nil }
        let activeAir = AirQualityStyle(hoveredAirPoint?.aqi ?? liveAqi, dark: dark)
        let metricColor = hourlyMetric == .air ? activeAir.tint : hourlyMetric.tint(dark: dark)
        let metricInk = hourlyMetric == .air ? activeAir.ink : metricColor
        let linkedReadings = Self.buildTrendLinkedReadings(
            metric: hourlyMetric, weather: weather, model: model, now: now,
            hoveredHourIndex: hoveredHourIndex, hoveredAirHourIndex: hoveredAirHourIndex
        )

        let trendContext = trendReadoutContext(entries: entries, readings: linkedReadings)

        return DataCenterSection("气象趋势 · 未来 24 小时") {
            VStack(alignment: .leading, spacing: 9) {
                // Single-row 7 natural-word tabs with smooth sliding pill (zero scroll, zero invented words).
                HStack(spacing: 3) {
                    ForEach(HourlyMetric.allCases) { metric in
                        let selected = hourlyMetric == metric
                        let tint = metric == .air ? liveAir.tint : metric.tint(dark: dark)
                        let tabInk = (metric == .air ? liveAir.limeInk : nil)
                            ?? WeatherReadability.selectedInk(tint: metric.tint(dark: dark), dark: dark)
                        Button {
                            withAnimation(reduceMotion ? nil : .spring(response: 0.30, dampingFraction: 0.86)) {
                                hourlyMetric = metric
                                hoveredHourIndex = nil
                                hoveredAirHourIndex = nil
                            }
                        } label: {
                            HStack(spacing: 3.5) {
                                if metric == .air, liveAqi != nil {
                                    Circle()
                                        .fill(liveAir.tint)
                                        .frame(width: 5, height: 5)
                                }
                                Text(metric.rawValue)
                                    .font(.system(size: 10.5, weight: selected ? .semibold : .medium))
                                    .lineLimit(1)
                                    .minimumScaleFactor(0.8)
                            }
                            .frame(maxWidth: .infinity)
                            .frame(height: 23)
                            .background {
                                if selected {
                                    Capsule()
                                        .fill(tint.opacity(dark ? 0.28 : 0.17))
                                        .matchedGeometryEffect(id: "metricTab", in: metricTabMotion)
                                }
                            }
                            .foregroundStyle(selected ? tabInk : .primary.opacity(0.80))
                            .contentShape(Capsule())
                        }
                        .buttonStyle(WeatherSelectionButtonStyle(selected: selected))
                    }
                }

                metricLegendRow(liveAqiColor: liveAir.tint)

                if hourlyMetric == .air {
                    airChartArea(entries: entries)
                } else {
                    hourlyChart(entries: entries)
                }

                Rectangle().fill(hairline).frame(height: 0.5)

                VStack(alignment: .leading, spacing: 6) {
                    HStack(spacing: 5) {
                        semanticTag(trendContext.badge,
                                    color: trendContext.isObservation ? accent : metricColor,
                                    ink: trendContext.isObservation ? selectedInk : metricInk)
                        Text(trendContext.stripCaption)
                            .font(.system(size: 10))
                            .foregroundStyle(readingInk)
                            .monospacedDigit()
                            .lineLimit(1)
                        Spacer(minLength: 0)
                    }
                    trendLinkedStrip(readings: linkedReadings, accentColor: metricColor)
                }
                .animation(reduceMotion ? nil : .easeOut(duration: 0.16), value: hoveredAirHourIndex)

                if hourlyMetric == .precipitation {
                    WeatherNearTermChart(series: weather.shortTermPrecipitation, now: now,
                                         appearance: appearance, flyout: flyout)
                        .transition(reduceMotion ? .identity : .opacity.combined(with: .move(edge: .top)))
                }
                if hourlyMetric == .air {
                    VStack(alignment: .leading, spacing: 9) {
                        Rectangle().fill(hairline).frame(height: 0.5)
                        airCurrentPanoramaBlock
                    }
                    .transition(reduceMotion ? .identity : .opacity.combined(with: .move(edge: .top)))
                }
            }
            .clipped()
        }
    }

    private func trendReadoutContext(
        entries: [Weather.ChartHourEntry], readings: [TrendLinkedReading]
    ) -> (isObservation: Bool, badge: String, stripCaption: String) {
        let isFreshObservation = WeatherAPI.date(weather.updated).map {
            (-300..<7200).contains(now.timeIntervalSince($0))
        } ?? false
        let hovered = hoveredHourIndex.flatMap { entries.indices.contains($0) ? entries[$0] : nil }

        func observation(_ condition: String) -> (Bool, String, String) {
            let timed = readings.filter { $0.usesNearestForecast && $0.value != "—" }
            guard !timed.isEmpty, let next = entries.first(where: { !$0.isObservation }) else {
                return (true, "当前实况", condition)
            }
            let time = formattedHourWithCrossDay(next)
            let names = timed.map(\.title).joined(separator: "、")
            return (true, "当前实况", "\(condition) · \(names)为 \(time) 预报")
        }

        if hourlyMetric == .air {
            let slice = upcomingAir
            if let index = hoveredAirHourIndex, slice.indices.contains(index) {
                return (false, "预报时段", "\(formattedTimestamp(slice[index].time)) · 空气质量与能见度")
            }
            if slice.isEmpty, let hovered, !hovered.isObservation {
                let airNote = isFreshObservation ? "空气质量为实况" : "空气观测已过期，请刷新"
                return (false, "能见度预报", "\(formattedHourWithCrossDay(hovered)) · \(airNote)")
            }
            guard isFreshObservation else {
                return (false, "历史数据", "空气观测已过期，请点击顶部刷新")
            }
            return observation(weather.conditionText ?? Weather.appearance(weather.code, day: weather.isDay).name)
        }

        if let hovered, !hovered.isObservation {
            let hour = hovered.hour
            let condition = hour.conditionText ?? Weather.appearance(hour.code, day: hour.isDay).name
            return (false, "预报时段", "\(formattedHourWithCrossDay(hovered)) · \(condition)")
        }
        if hourlyMetric == .precipitation, let next = entries.first(where: { !$0.isObservation }) {
            return (false, "近时预报", "\(formattedHourWithCrossDay(next)) · 降水")
        }
        if isFreshObservation, entries.first?.isObservation == true {
            return observation(weather.conditionText ?? Weather.appearance(weather.code, day: weather.isDay).name)
        }
        if let first = entries.first {
            return (false, "历史预报", "\(formattedHourWithCrossDay(first)) · 实况已过期，请点击顶部刷新")
        }
        return (false, "历史数据", "实况已过期，请点击顶部刷新")
    }

    private func trendLinkedStrip(readings: [TrendLinkedReading], accentColor: Color) -> some View {
        HStack(spacing: 0) {
            ForEach(Array(readings.enumerated()), id: \.element.id) { idx, item in
                if idx > 0 {
                    Rectangle().fill(hairline).frame(width: 0.5, height: 28)
                }
                VStack(spacing: 3) {
                    HStack(spacing: 3.5) {
                        Image(systemName: item.icon)
                            .font(.system(size: 9.5, weight: .medium))
                            .foregroundStyle(accentColor)
                        Text(item.title)
                            .font(.system(size: 10))
                            .foregroundStyle(.secondary)
                    }
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)

                    HStack(alignment: .firstTextBaseline, spacing: 2.5) {
                        appearance.styledText(item.value, size: 14.5, weight: .medium)
                            .monospacedDigit()
                            .contentTransition(.numericText())
                            .lineLimit(1)
                            .minimumScaleFactor(0.78)
                        if let note = item.note, !note.isEmpty {
                            Text(note)
                                .font(.system(size: 9.5))
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                        }
                    }
                }
                .frame(maxWidth: .infinity)
                .help(item.help ?? "")
            }
        }
        .padding(.vertical, 1)
        .animation(reduceMotion ? nil : .easeOut(duration: 0.16), value: readings)
    }

    @ViewBuilder
    private func metricLegendRow(liveAqiColor: Color) -> some View {
        let pColor = hourlyMetric == .air ? liveAqiColor : hourlyMetric.tint(dark: dark)
        let sColor = hourlyMetric.secondaryTint(dark: dark)
        HStack(spacing: 10) {
            switch hourlyMetric {
            case .temperature:
                legendItem(label: model.fahrenheit ? "气温 (°F)" : "气温 (°C)", color: pColor, kind: .solid)
                legendItem(label: "体感", color: sColor, kind: .dashed)
            case .precipitation:
                legendItem(label: "降水量 (mm)", color: pColor, kind: .bar)
                legendItem(label: "概率 (%)", color: sColor, kind: .dashed)
            case .wind:
                let unitSuffix: String = switch model.windUnit {
                case .beaufort: "蒲氏级"
                case .metersPerSecond: "m/s"
                case .kilometersPerHour: "km/h"
                }
                legendItem(label: "持续风 (\(unitSuffix))", color: pColor, kind: .solid)
                legendItem(label: "阵风 (\(unitSuffix))", color: sColor, kind: .dashed)
            case .pressure:
                legendItem(label: "海平面气压 (hPa)", color: pColor, kind: .solid)
            case .humidity:
                legendItem(label: "相对湿度 (%)", color: pColor, kind: .solid)
                legendItem(label: model.fahrenheit ? "露点 (°F)" : "露点 (°C)", color: sColor, kind: .dashed)
            case .uv:
                legendItem(label: "紫外线 (UVI)", color: pColor, kind: .bar)
                legendItem(label: "总云量 (%)", color: sColor, kind: .dashed)
            case .air:
                legendItem(label: "24h AQI", color: pColor, kind: .bar)
                legendItem(label: "能见度 (km)", color: sColor, kind: .dashed)
            }
            Spacer(minLength: 0)
        }
    }

    private enum LegendKind { case solid, dashed, bar }

    private func legendItem(label: String, color: Color, kind: LegendKind) -> some View {
        HStack(spacing: 4) {
            switch kind {
            case .solid:
                Capsule().fill(color).frame(width: 10, height: 2)
            case .dashed:
                HStack(spacing: 2) {
                    Capsule().fill(color).frame(width: 4, height: 1.8)
                    Capsule().fill(color).frame(width: 4, height: 1.8)
                }
            case .bar:
                RoundedRectangle(cornerRadius: 1.5).fill(color).frame(width: 7, height: 7)
            }
            Text(label)
                .font(.system(size: 10))
                .foregroundStyle(readingInk)
        }
    }

    private func hourlyChart(entries: [Weather.ChartHourEntry]) -> some View {
        let metric = hourlyMetric
        let showsRightAxis = metric == .precipitation || metric == .humidity || metric == .uv
        let left: CGFloat = 34
        let right: CGFloat = showsRightAxis ? 32 : 8
        let top: CGFloat = 10
        let bottom: CGFloat = 84
        let primaryColor = metric.tint(dark: dark)
        let secondaryColor = metric.secondaryTint(dark: dark)

        let primaryValues: [Double?] = entries.map { primaryMetricValue($0.hour, metric: metric) }
        let secondaryValues: [Double?] = entries.map { secondaryMetricValue($0.hour, metric: metric) }
        let drawsColumns = metric == .precipitation || metric == .uv
        let dates = entries.map(\.date)
        let finitePrimary = primaryValues.compactMap { $0 }.filter(\.isFinite)
        let finiteSecondary = secondaryValues.compactMap { $0 }.filter(\.isFinite)

        let range: (lo: Double, hi: Double) = {
            let sharedSecondary = (metric == .temperature || metric == .wind) ? finiteSecondary : []
            var lo = (finitePrimary + sharedSecondary).min() ?? 0
            var hi = (finitePrimary + sharedSecondary).max() ?? 1
            switch metric {
            case .precipitation:
                lo = 0
                hi = max(2.0, hi * 1.2)
            case .wind:
                lo = 0
                if model.windUnit == .beaufort {
                    hi = max(6, ceil(hi / 2) * 2)
                } else {
                    hi = max(4, ceil(hi))
                }
            case .uv:
                lo = 0
                hi = max(8, hi + 1)
            case .humidity:
                lo = 0
                hi = 100
            default:
                if hi - lo < 2 { hi += 1; lo -= 1 }
            }
            return (lo, hi)
        }()

        let secondaryRange: (lo: Double, hi: Double) = {
            switch metric {
            case .precipitation, .uv:
                return (0, 100)
            case .humidity:
                let lo = min(0, (finiteSecondary.min() ?? 0) - 2)
                let hi = max(lo + 6, (finiteSecondary.max() ?? 15) + 2)
                return (lo, hi)
            default:
                return range
            }
        }()

        let focusIdx = hoveredHourIndex.flatMap { entries.indices.contains($0) ? $0 : nil } ?? 0
        let axValue: String = entries.indices.contains(focusIdx)
            ? "\(hourlySubtitle(for: entries[focusIdx]))，\(hourlyReadout(for: entries[focusIdx].hour, metric: metric))"
            : "暂无数据"

        return Canvas { context, size in
            let plotW = max(1, size.width - left - right)
            let plotH = bottom - top
            let labelColor = readingInk

            for tick in 0...2 {
                let fraction = Double(tick) / 2
                let y = bottom - fraction * plotH
                var grid = Path()
                grid.move(to: CGPoint(x: left, y: y))
                grid.addLine(to: CGPoint(x: left + plotW, y: y))
                context.stroke(grid, with: .color(.secondary.opacity(0.14)), lineWidth: 1)
                let tickVal = range.lo + fraction * (range.hi - range.lo)
                let text: String = if metric == .precipitation {
                    decimal(tickVal, digits: 1)
                } else if metric == .wind && model.windUnit == .beaufort {
                    "\(decimal(tickVal, digits: 0))级"
                } else {
                    decimal(tickVal, digits: 0)
                }
                context.draw(Text(text).font(.system(size: 9)).monospacedDigit().foregroundStyle(labelColor),
                             at: CGPoint(x: left - 5, y: y), anchor: .trailing)

                if showsRightAxis, tick != 1 {
                    let rightLabel: String = switch metric {
                    case .precipitation, .uv:
                        tick == 0 ? "0%" : "100%"
                    case .humidity:
                        "\(decimal(tick == 0 ? secondaryRange.lo : secondaryRange.hi, digits: 0))°"
                    default:
                        ""
                    }
                    context.draw(Text(rightLabel).font(.system(size: 8.5)).monospacedDigit().foregroundStyle(labelColor),
                                 at: CGPoint(x: left + plotW + 4, y: y), anchor: .leading)
                }
            }

            guard !entries.isEmpty else {
                context.draw(Text("暂无逐时数据").font(.system(size: 10)).foregroundStyle(labelColor),
                             at: CGPoint(x: left + plotW / 2, y: (top + bottom) / 2))
                return
            }

            let barW = Self.hourColumnWidth(plotWidth: plotW, count: entries.count)
            let edge = drawsColumns ? barW / 2 : 0
            let step = entries.count > 1 ? (plotW - 2 * edge) / CGFloat(entries.count - 1) : plotW
            let xAt: (Int) -> CGFloat = { idx in
                entries.count > 1 ? left + edge + CGFloat(idx) * step : left + plotW / 2
            }
            let yAt: (Double) -> CGFloat = { value in
                let f = min(1, max(0, (value - range.lo) / max(0.0001, range.hi - range.lo)))
                return bottom - f * plotH
            }
            let ySecAt: (Double) -> CGFloat = { value in
                let f = min(1, max(0, (value - secondaryRange.lo) / max(0.0001, secondaryRange.hi - secondaryRange.lo)))
                return bottom - f * plotH
            }

            let tickIndices = entries.count <= 6
                ? Array(entries.indices)
                : [0, entries.count / 4, entries.count / 2, (entries.count * 3) / 4, entries.count - 1]
            var markedNextDay = false
            for idx in tickIndices {
                let item = entries[idx]
                let label = axisTickLabel(for: item, markedNextDay: &markedNextDay)
                let anchor: UnitPoint = idx == 0 ? .leading : (idx == entries.count - 1 ? .trailing : .center)
                context.draw(Text(label).font(.system(size: 9)).monospacedDigit().foregroundStyle(labelColor),
                             at: CGPoint(x: xAt(idx), y: bottom + 12), anchor: anchor)
            }

            guard max(finitePrimary.count, finiteSecondary.count) >= 2 else {
                context.draw(Text("当前数据源未提供足够的逐时数据").font(.system(size: 10)).foregroundStyle(labelColor),
                             at: CGPoint(x: left + plotW / 2, y: (top + bottom) / 2))
                return
            }

            if drawsColumns {
                for idx in entries.indices {
                    guard let val = primaryValues[idx], val.isFinite else { continue }
                    let h = val > 0 ? max(3, bottom - yAt(val)) : 0
                    guard h > 0 else { continue }
                    let rect = CGRect(x: xAt(idx) - barW / 2, y: bottom - h, width: barW, height: h)
                    let fill: Color = if metric == .uv {
                        uvTierColor(val, dark: dark)
                    } else {
                        precipitationColor(entries[idx].hour.precipitationType, dark: dark)
                    }
                    context.fill(Path(roundedRect: rect, cornerRadius: min(3, barW / 2)),
                                 with: .color(fill.opacity(hoveredHourIndex == idx ? 1 : 0.78)))
                }
                // Secondary dashed curve: precip probability (%) or cloud cover (%)
                for segment in Self.hourSegments(secondaryValues, dates: dates, x: xAt, y: ySecAt) where segment.count > 1 {
                    context.stroke(monotonicCurve(segment), with: .color(secondaryColor.opacity(0.85)),
                                   style: StrokeStyle(lineWidth: 1.35, lineCap: .round, dash: [3, 3]))
                }
            } else {
                let segments = Self.hourSegments(primaryValues, dates: dates, x: xAt, y: yAt)
                for (index, segment) in segments.enumerated() {
                    guard let first = segment.first, let last = segment.last else { continue }
                    if segment.count > 1 {
                        let curve = monotonicCurve(segment)
                        var area = curve
                        area.addLine(to: CGPoint(x: last.x, y: bottom))
                        area.addLine(to: CGPoint(x: first.x, y: bottom))
                        area.closeSubpath()
                        context.fill(area, with: .linearGradient(Gradient(colors: [primaryColor.opacity(0.24), .clear]),
                                                                 startPoint: CGPoint(x: 0, y: top), endPoint: CGPoint(x: 0, y: bottom)))
                        context.stroke(curve, with: .color(primaryColor), style: StrokeStyle(lineWidth: 1.8, lineCap: .round))
                    }
                    if index == 0 || segment.count == 1 {
                        let dot = Path(ellipseIn: CGRect(x: first.x - 3, y: first.y - 3, width: 6, height: 6))
                        context.fill(dot, with: .color(primaryColor))
                    }
                }

                if metric == .temperature || metric == .wind || metric == .humidity {
                    let secondaryY = metric == .humidity ? ySecAt : yAt
                    for segment in Self.hourSegments(secondaryValues, dates: dates, x: xAt, y: secondaryY)
                        where segment.count > 1 {
                        context.stroke(monotonicCurve(segment), with: .color(secondaryColor.opacity(0.84)),
                                       style: StrokeStyle(lineWidth: 1.35, lineCap: .round, dash: [3, 3]))
                    }
                }
            }

            if let hovered = hoveredHourIndex, entries.indices.contains(hovered) {
                let x = xAt(hovered)
                var line = Path()
                line.move(to: CGPoint(x: x, y: top))
                line.addLine(to: CGPoint(x: x, y: bottom))
                context.stroke(line, with: .color(primaryColor.opacity(0.65)),
                               style: StrokeStyle(lineWidth: 1, dash: [2, 3]))
                if let val = primaryValues[hovered], val.isFinite {
                    let y = yAt(val)
                    let dot = Path(ellipseIn: CGRect(x: x - 3.5, y: y - 3.5, width: 7, height: 7))
                    context.fill(dot, with: .color(primaryColor))
                    context.stroke(dot, with: .color(.white.opacity(0.9)), lineWidth: 1.2)
                }
            }
        }
        .frame(height: 104)
        .overlay {
            WeatherPlotPointer(flyout: flyout) { point, width in
                guard !entries.isEmpty else { hoveredHourIndex = nil; return }
                let next = point.flatMap { pos -> Int? in
                    guard (top - 6...bottom + 14).contains(pos.y) else { return nil }
                    let plotW = max(1, width - left - right)
                    let edge = drawsColumns ? Self.hourColumnWidth(plotWidth: plotW, count: entries.count) / 2 : 0
                    let frac = min(1, max(0, (pos.x - left - edge) / max(1, plotW - 2 * edge)))
                    return Int((frac * CGFloat(entries.count - 1)).rounded())
                }
                if hoveredHourIndex != next { hoveredHourIndex = next }
            }
            .accessibilityHidden(true)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("24 小时\(metric.rawValue)曲线")
        .accessibilityValue(axValue)
        .accessibilityAdjustableAction { direction in
            guard !entries.isEmpty else { return }
            let current = hoveredHourIndex ?? 0
            switch direction {
            case .increment: hoveredHourIndex = min(entries.count - 1, current + 1)
            case .decrement: hoveredHourIndex = max(0, current - 1)
            @unknown default: break
            }
        }
    }

    // MARK: - Integrated Air Quality + Visibility Tab (24h AQI + Visibility Dual-Axis + 240° Gauge + 6 Pollutants)

    @ViewBuilder
    private func airChartArea(entries: [Weather.ChartHourEntry]) -> some View {
        let hourlyAir = upcomingAir
        if !hourlyAir.isEmpty {
            airAndVisibilityChart(points: hourlyAir, entries: entries)
        } else {
            VStack(alignment: .leading, spacing: 8) {
                visibilityFallbackChart(entries: entries)
                if model.loadingExtended {
                    HStack(spacing: 6) {
                        ProgressView().controlSize(.mini)
                        Text("正在加载 24 小时 AQI 预报…")
                            .font(.system(size: 10))
                            .foregroundStyle(.secondary)
                    }
                } else if !model.canLoadExtended {
                    Text("开启 Barbarbar 天气代理可叠加 24 小时 AQI 预报。")
                        .font(.system(size: 10))
                        .foregroundStyle(.secondary)
                } else {
                    HStack(spacing: 6) {
                        Text(model.extendedError != nil ? "24 小时 AQI 预报加载失败。" : "上游暂未返回 24 小时 AQI，当前展示逐时能见度。")
                            .font(.system(size: 10))
                            .foregroundStyle(.secondary)
                        Spacer(minLength: 4)
                        chipButton("刷新", selected: false, tint: accent) {
                            model.loadExtendedIfNeeded(force: true)
                        }
                    }
                }
            }
        }
    }

    private var airCurrentPanoramaBlock: some View {
        let air = weather.airQuality
        let aqi = air?.aqi ?? weather.aqi
        let aqiDisplay = air?.aqiDisplay ?? aqi.map { decimal($0, digits: 0) } ?? "—"
        let standard = air?.standard ?? weather.aqiStandard ?? "AQI"
        let category = air?.category ?? (aqi != nil ? weather.aqiCaption : "暂无数据")
        let style = AirQualityStyle(aqi, dark: dark)
        let pollutants: [Weather.Pollutant] = {
            if let list = air?.pollutants, !list.isEmpty { return list }
            var fallback: [Weather.Pollutant] = []
            if let pm25 = weather.pm25 { fallback.append(.init(code: "pm2p5", name: "PM 2.5", value: pm25, unit: "μg/m³")) }
            if let pm10 = weather.pm10 { fallback.append(.init(code: "pm10", name: "PM 10", value: pm10, unit: "μg/m³")) }
            return fallback
        }()

        let primaryPollutant = air?.primaryPollutant ?? weather.primaryPollutant

        return VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 6) {
                semanticTag("空气实况", color: style.tint, ink: style.ink)
                if !pollutants.isEmpty {
                    Text("\(pollutants.count) 项污染物")
                        .font(.system(size: 10.5, weight: .medium))
                        .foregroundStyle(.secondary)
                }
                Spacer(minLength: 4)
                if let primary = primaryPollutant?.name, !primary.isEmpty {
                    Text("首要 \(formattedPollutantName(primary))")
                        .font(.system(size: 10))
                        .foregroundStyle(style.ink)
                }
            }

            HStack(alignment: .center, spacing: 12) {
                aqiGaugeRing(aqi: aqi, display: aqiDisplay, category: category, standard: standard, style: style)
                    .frame(width: 100, height: 86)

                Rectangle().fill(hairline).frame(width: 0.5, height: 70)

                if !pollutants.isEmpty {
                    let columns = Array(repeating: GridItem(.flexible(), spacing: 10), count: 3)
                    LazyVGrid(columns: columns, spacing: 9) {
                        ForEach(pollutants) { item in
                            pollutantColumn(item)
                        }
                    }
                    .frame(maxWidth: .infinity)
                } else {
                    VStack(alignment: .leading, spacing: 4) {
                        Text("当前标准：\(standard)")
                            .font(.system(size: 11.5, weight: .medium))
                        Text("上游未提供细分污染物浓度。")
                            .font(.system(size: 10.5))
                            .foregroundStyle(.secondary)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
            }
        }
    }

    private func airAndVisibilityChart(points: [Weather.AirQualityPoint], entries: [Weather.ChartHourEntry]) -> some View {
        let peakAqi = max(100, (points.compactMap(\.aqi).max() ?? 100) * 1.15)
        let matchedVis: [Double?] = points.map { pt in
            Self.matchingVisibility(forAirTime: pt.time, entries: entries, cityTimeZone: cityTimeZone)
        }
        let dates = points.map { WeatherAPI.date($0.time, in: cityTimeZone) }
        let finiteVis = matchedVis.compactMap { $0 }.filter(\.isFinite)
        let visMax = max(10, ceil((finiteVis.max() ?? 10) / 5) * 5)
        let visColor = HourlyMetric.air.secondaryTint(dark: dark)
        let left: CGFloat = 30
        let right: CGFloat = finiteVis.isEmpty ? 6 : 34
        let top: CGFloat = 10
        let bottom: CGFloat = 84

        let focused = hoveredAirHourIndex.flatMap { points.indices.contains($0) ? points[$0] : nil }
        let axValue: String = {
            guard let pt = focused else { return "24 小时空气质量与能见度走势" }
            let t = formattedTimestamp(pt.time)
            let a = pt.aqi.map { decimal($0, digits: 0) } ?? "暂无"
            let v = hoveredAirHourIndex.flatMap { matchedVis.indices.contains($0) ? matchedVis[$0] : nil }
                .map { "，能见度 \(decimal($0, digits: 1)) 公里" } ?? ""
            return "\(t)，AQI \(a)\(v)"
        }()

        return Canvas { context, size in
            let plotW = max(1, size.width - left - right)
            let plotH = bottom - top
            let labelColor = readingInk

            for tick in 0...2 {
                let frac = Double(tick) / 2
                let y = bottom - frac * plotH
                var grid = Path()
                grid.move(to: CGPoint(x: left, y: y))
                grid.addLine(to: CGPoint(x: left + plotW, y: y))
                context.stroke(grid, with: .color(.secondary.opacity(0.14)), lineWidth: 1)
                context.draw(Text(decimal(peakAqi * frac, digits: 0)).font(.system(size: 8.5)).monospacedDigit().foregroundStyle(labelColor),
                             at: CGPoint(x: left - 5, y: y), anchor: .trailing)
                if !finiteVis.isEmpty, tick != 1 {
                    let lbl = tick == 0 ? "0km" : "\(decimal(visMax, digits: 0))km"
                    context.draw(Text(lbl).font(.system(size: 8.5)).monospacedDigit().foregroundStyle(visColor.opacity(0.88)),
                                 at: CGPoint(x: left + plotW + 4, y: y), anchor: .leading)
                }
            }

            guard !points.isEmpty else { return }
            let step = plotW / CGFloat(points.count)
            let barW = min(14, step, max(4, step - 3.5))
            let ticks = Self.airAxisTicks(pointCount: points.count, plotWidth: plotW)
            let xAt: (Int) -> CGFloat = { left + (CGFloat($0) + 0.5) * step }

            var markedNextDay = false
            for (idx, pt) in points.enumerated() {
                let cx = xAt(idx)
                if let val = pt.aqi, val.isFinite, val >= 0 {
                    let h = max(3, min(1, val / peakAqi) * plotH)
                    let rect = CGRect(x: cx - barW / 2, y: bottom - h, width: barW, height: h)
                    let col = AirQualityStyle(val, dark: dark).tint
                    context.fill(Path(roundedRect: rect, cornerRadius: min(2.5, barW / 2)),
                                 with: .color(col.opacity(hoveredAirHourIndex == idx ? 1 : 0.78)))
                }
                if ticks.contains(idx) {
                    let anchor: UnitPoint = idx == 0 ? .leading : (idx == points.count - 1 ? .trailing : .center)
                    let label = axisTickLabel(clock: pt.time, date: WeatherAPI.date(pt.time, in: cityTimeZone),
                                              markedNextDay: &markedNextDay)
                    context.draw(Text(label).font(.system(size: 8.5)).monospacedDigit().foregroundStyle(labelColor),
                                 at: CGPoint(x: cx, y: bottom + 12), anchor: anchor)
                }
            }

            // Visibility dashed curve on right axis
            let visibilityY: (Double) -> CGFloat = { bottom - min(1, max(0, $0 / visMax)) * plotH }
            for segment in Self.hourSegments(matchedVis, dates: dates, x: xAt, y: visibilityY) where segment.count > 1 {
                context.stroke(monotonicCurve(segment), with: .color(visColor.opacity(0.9)),
                               style: StrokeStyle(lineWidth: 1.5, lineCap: .round, dash: [3, 3]))
            }

            if let hovered = hoveredAirHourIndex, points.indices.contains(hovered) {
                let cx = left + (CGFloat(hovered) + 0.5) * step
                let hoverColor = points[hovered].aqi.map { AirQualityStyle($0, dark: dark).tint } ?? visColor
                var line = Path()
                line.move(to: CGPoint(x: cx, y: top))
                line.addLine(to: CGPoint(x: cx, y: bottom))
                context.stroke(line, with: .color(hoverColor.opacity(0.68)),
                               style: StrokeStyle(lineWidth: 1, dash: [2, 3]))
                if let v = matchedVis[hovered], v.isFinite {
                    let y = bottom - min(1, max(0, v / visMax)) * plotH
                    let dot = Path(ellipseIn: CGRect(x: cx - 3, y: y - 3, width: 6, height: 6))
                    context.fill(dot, with: .color(visColor))
                    context.stroke(dot, with: .color(.white.opacity(0.9)), lineWidth: 1)
                }
            }
        }
        .frame(height: 104)
        .overlay {
            WeatherPlotPointer(flyout: flyout) { point, width in
                guard !points.isEmpty else { hoveredAirHourIndex = nil; return }
                let next = point.flatMap { pos -> Int? in
                    guard (top - 6...bottom + 14).contains(pos.y) else { return nil }
                    let plotW = max(1, width - left - right)
                    let idx = Int(floor((pos.x - left) / plotW * CGFloat(points.count)))
                    return points.indices.contains(idx) ? idx : nil
                }
                if hoveredAirHourIndex != next { hoveredAirHourIndex = next }
            }
            .accessibilityHidden(true)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("24 小时空气质量与能见度图")
        .accessibilityValue(axValue)
        .accessibilityAdjustableAction { direction in
            guard !points.isEmpty else { return }
            let current = hoveredAirHourIndex ?? 0
            switch direction {
            case .increment: hoveredAirHourIndex = min(points.count - 1, current + 1)
            case .decrement: hoveredAirHourIndex = max(0, current - 1)
            @unknown default: break
            }
        }
    }

    private func visibilityFallbackChart(entries: [Weather.ChartHourEntry]) -> some View {
        let visValues = entries.map(\.hour.visibilityKm)
        let finite = visValues.compactMap { $0 }.filter(\.isFinite)
        let visMax = max(10, ceil((finite.max() ?? 10) / 5) * 5)
        let visColor = HourlyMetric.air.secondaryTint(dark: dark)
        let left: CGFloat = 34
        let right: CGFloat = 8
        let top: CGFloat = 10
        let bottom: CGFloat = 76

        return Canvas { context, size in
            let plotW = max(1, size.width - left - right)
            let plotH = bottom - top
            let labelColor = readingInk

            for tick in 0...2 {
                let frac = Double(tick) / 2
                let y = bottom - frac * plotH
                var grid = Path()
                grid.move(to: CGPoint(x: left, y: y))
                grid.addLine(to: CGPoint(x: left + plotW, y: y))
                context.stroke(grid, with: .color(.secondary.opacity(0.14)), lineWidth: 1)
                let lbl = "\(decimal(visMax * frac, digits: 0))km"
                context.draw(Text(lbl).font(.system(size: 8.5)).monospacedDigit().foregroundStyle(labelColor),
                             at: CGPoint(x: left - 5, y: y), anchor: .trailing)
            }

            guard finite.count >= 2 else {
                context.draw(Text("暂无逐时空气与能见度趋势").font(.system(size: 10)).foregroundStyle(labelColor),
                             at: CGPoint(x: left + plotW / 2, y: (top + bottom) / 2))
                return
            }

            let step = entries.count > 1 ? plotW / CGFloat(entries.count - 1) : plotW
            let xAt: (Int) -> CGFloat = { idx in entries.count > 1 ? left + CGFloat(idx) * step : left + plotW / 2 }
            let yAt: (Double) -> CGFloat = { val in bottom - min(1, max(0, val / visMax)) * plotH }

            let tickIndices = entries.count <= 6
                ? Array(entries.indices)
                : [0, entries.count / 4, entries.count / 2, (entries.count * 3) / 4, entries.count - 1]
            var markedNextDay = false
            for idx in tickIndices {
                let label = axisTickLabel(for: entries[idx], markedNextDay: &markedNextDay)
                let anchor: UnitPoint = idx == 0 ? .leading : (idx == entries.count - 1 ? .trailing : .center)
                context.draw(Text(label).font(.system(size: 8.5)).monospacedDigit().foregroundStyle(labelColor),
                             at: CGPoint(x: xAt(idx), y: bottom + 11), anchor: anchor)
            }

            let dates = entries.map(\.date)
            for segment in Self.hourSegments(visValues, dates: dates, x: xAt, y: yAt) where segment.count > 1 {
                guard let first = segment.first, let last = segment.last else { continue }
                let curve = monotonicCurve(segment)
                var area = curve
                area.addLine(to: CGPoint(x: last.x, y: bottom))
                area.addLine(to: CGPoint(x: first.x, y: bottom))
                area.closeSubpath()
                context.fill(area, with: .linearGradient(Gradient(colors: [visColor.opacity(0.22), .clear]),
                                                         startPoint: CGPoint(x: 0, y: top), endPoint: CGPoint(x: 0, y: bottom)))
                context.stroke(curve, with: .color(visColor), style: StrokeStyle(lineWidth: 1.7, lineCap: .round))
            }

            if let hovered = hoveredHourIndex, entries.indices.contains(hovered) {
                let x = xAt(hovered)
                var line = Path()
                line.move(to: CGPoint(x: x, y: top))
                line.addLine(to: CGPoint(x: x, y: bottom))
                context.stroke(line, with: .color(visColor.opacity(0.65)),
                               style: StrokeStyle(lineWidth: 1, dash: [2, 3]))
                if let v = visValues[hovered], v.isFinite {
                    let y = yAt(v)
                    let dot = Path(ellipseIn: CGRect(x: x - 3.5, y: y - 3.5, width: 7, height: 7))
                    context.fill(dot, with: .color(visColor))
                    context.stroke(dot, with: .color(.white.opacity(0.9)), lineWidth: 1.2)
                }
            }
        }
        .frame(height: 94)
        .overlay {
            WeatherPlotPointer(flyout: flyout) { point, width in
                guard !entries.isEmpty else { hoveredHourIndex = nil; return }
                let next = point.flatMap { pos -> Int? in
                    guard (top - 6...bottom + 14).contains(pos.y) else { return nil }
                    let plotW = max(1, width - left - right)
                    let frac = min(1, max(0, (pos.x - left) / plotW))
                    return Int((frac * CGFloat(entries.count - 1)).rounded())
                }
                if hoveredHourIndex != next { hoveredHourIndex = next }
            }
            .accessibilityHidden(true)
        }
    }

    private static func matchingVisibility(
        forAirTime time: String,
        entries: [Weather.ChartHourEntry],
        cityTimeZone: TimeZone
    ) -> Double? {
        guard let targetDate = WeatherAPI.date(time, in: cityTimeZone) else { return nil }
        return entries.first(where: { entry in
            guard !entry.isObservation, let entryDate = entry.date else { return false }
            return abs(entryDate.timeIntervalSince(targetDate)) < 1800
        })?.hour.visibilityKm
    }

    private func aqiGaugeRing(aqi: Double?, display: String, category: String, standard: String, style: AirQualityStyle) -> some View {
        let fraction = aqi.map { min(1, max(0.05, $0 / 300)) } ?? 0
        return ZStack {
            Canvas { context, size in
                let center = CGPoint(x: size.width / 2, y: size.height * 0.56)
                let radius = min(size.width, size.height) * 0.42
                let startAngle = Angle.degrees(150)
                let endAngle = Angle.degrees(390)
                let activeEnd = Angle.degrees(150 + 240 * fraction)

                var track = Path()
                track.addArc(center: center, radius: radius, startAngle: startAngle, endAngle: endAngle, clockwise: false)
                context.stroke(track, with: .color(.secondary.opacity(0.18)),
                               style: StrokeStyle(lineWidth: 5.5, lineCap: .round))

                if fraction > 0 {
                    var fill = Path()
                    fill.addArc(center: center, radius: radius, startAngle: startAngle, endAngle: activeEnd, clockwise: false)
                    context.stroke(fill, with: .color(style.tint),
                                   style: StrokeStyle(lineWidth: 5.5, lineCap: .round))
                }
            }
            VStack(spacing: 1) {
                Text(display)
                    .font(.system(size: 22, weight: .medium))
                    .monospacedDigit()
                    .lineLimit(1)
                    .minimumScaleFactor(0.75)
                Text(category)
                    .font(.system(size: 10, weight: .semibold))
                    .foregroundStyle(style.ink)
                    .lineLimit(1)
                    .minimumScaleFactor(0.75)
                Text(standard)
                    .font(.system(size: 8.5))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            .offset(y: 6)
        }
    }

    private func pollutantColumn(_ item: Weather.Pollutant) -> some View {
        let limit = pollutantReferenceLimit(item.code)
        let ratio = min(1, max(0.04, item.value / limit))
        let barColor: Color = ratio < 0.5
            ? Color.rgb(dark ? 0x82D1A7 : 0x257956)
            : (ratio < 0.85 ? Color.rgb(dark ? 0xE4C76E : 0x8C6B19) : Color.rgb(dark ? 0xF4A067 : 0xB65016))
        let formattedValue = item.value >= 10 ? decimal(item.value, digits: 0) : decimal(item.value, digits: 1)

        return VStack(alignment: .leading, spacing: 3) {
            HStack(alignment: .firstTextBaseline, spacing: 2) {
                Text(formattedPollutantName(item.name))
                    .font(.system(size: 10, weight: .medium))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                Spacer(minLength: 2)
                Text(item.unit)
                    .font(.system(size: 8))
                    .foregroundStyle(.secondary.opacity(0.75))
                    .lineLimit(1)
            }
            Text(formattedValue)
                .font(.system(size: 13.5, weight: .medium))
                .monospacedDigit()
                .lineLimit(1)
            GeometryReader { geo in
                Capsule()
                    .fill(Color.secondary.opacity(0.15))
                    .overlay(alignment: .leading) {
                        Capsule()
                            .fill(barColor)
                            .frame(width: max(3, geo.size.width * ratio))
                    }
            }
            .frame(height: 3)
        }
    }

    // MARK: - Section 3 (3d): 空气与生活指数 · 未来 3 天 (3-Day AQI Merged Cleanly Into Selected Day!)

    private var lifeIndicesSection: some View {
        let allIndices = weather.indices ?? []
        let dailyAir = weather.airQualityForecast?.daily ?? []
        let indexDates = allIndices.compactMap { cityDayKey($0.date) }
        let airDates = dailyAir.compactMap { cityDayKey($0.start) }
        let dates = Array(Set(indexDates + airDates)).sorted()
        let safeDateIdx = min(selectedIndexDateIndex, max(0, dates.count - 1))
        let activeDate = dates.indices.contains(safeDateIdx) ? dates[safeDateIdx] : nil

        // Match strictly by city-local YYYY-MM-DD day key; never fall back to array index.
        let matchedAirDay: Weather.AirQualityDay? = activeDate.flatMap { key in
            dailyAir.first { cityDayKey($0.start) == key }
        }

        let dayItems = activeDate.map { key in allIndices.filter { cityDayKey($0.date) == key } } ?? []
        let featured = dayItems.filter { $0.type == "3" || $0.type == "1" }
            .sorted { ($0.type == "3" ? 0 : 1) < ($1.type == "3" ? 0 : 1) }
        let rest = dayItems.filter { $0.type != "3" && $0.type != "1" }
            .sorted { indexSortOrder($0.type) < indexSortOrder($1.type) }
        let pairs: [[Weather.LifeIndex]] = stride(from: 0, to: rest.count, by: 2).map {
            Array(rest[$0..<min($0 + 2, rest.count)])
        }

        return DataCenterSection("空气与生活指数 · 未来 3 天") {
            if dayItems.isEmpty && matchedAirDay == nil {
                if model.loadingExtended {
                    HStack(spacing: 8) {
                        ProgressView().controlSize(.mini)
                        Text("正在加载空气预报与生活指数…")
                            .font(.system(size: 11))
                            .foregroundStyle(.secondary)
                    }
                } else if !model.canLoadExtended {
                    Text("开启 Barbarbar 天气代理可查看未来 3 天空气预报与穿衣、运动等生活指数。")
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                } else {
                    HStack(spacing: 8) {
                        Text(model.extendedError != nil ? "生活指数加载失败。" : "上游暂未返回未来 3 天空气预报与生活指数。")
                            .font(.system(size: 11))
                            .foregroundStyle(.secondary)
                        Spacer(minLength: 4)
                        chipButton("刷新", selected: false, tint: accent) {
                            model.loadExtendedIfNeeded(force: true)
                        }
                    }
                }
            } else {
                VStack(alignment: .leading, spacing: 10) {
                    if dates.count > 1 {
                        HStack(spacing: 5) {
                            ForEach(Array(dates.enumerated()), id: \.offset) { idx, dateStr in
                                let lbl = cityDayLabel(dateStr)
                                let selected = safeDateIdx == idx
                                Button {
                                    withAnimation(reduceMotion ? nil : .spring(response: 0.28, dampingFraction: 0.88)) {
                                        selectedIndexDateIndex = idx
                                        expandedIndexType = nil
                                    }
                                } label: {
                                    HStack(spacing: 4) {
                                        Text(lbl.weekday)
                                            .font(.system(size: 10.5, weight: selected ? .semibold : .medium))
                                        Text(lbl.date)
                                            .font(.system(size: 9.5))
                                            .monospacedDigit()
                                            .opacity(selected ? 1 : 0.82)
                                    }
                                    .frame(maxWidth: .infinity)
                                    .frame(height: 23)
                                    .background {
                                        if selected {
                                            Capsule()
                                                .fill(accent.opacity(dark ? 0.28 : 0.18))
                                                .matchedGeometryEffect(id: "threeDayPill", in: threeDayMotion)
                                        }
                                    }
                                    .foregroundStyle(selected ? selectedInk : .primary.opacity(0.84))
                                    .contentShape(Capsule())
                                }
                                .buttonStyle(WeatherSelectionButtonStyle(selected: selected))
                            }
                        }
                    } else if let activeDate {
                        let label = cityDayLabel(activeDate)
                        Text("\(label.weekday) \(label.date)")
                            .font(.system(size: 10.5, weight: .medium))
                            .monospacedDigit()
                            .foregroundStyle(readingInk)
                    }

                    if let airDay = matchedAirDay {
                        let style = AirQualityStyle(airDay.aqi, dark: dark)
                        let display = airDay.aqiDisplay ?? airDay.aqi.map { decimal($0, digits: 0) } ?? "—"
                        HStack(spacing: 7) {
                            Image(systemName: "leaf.fill")
                                .font(.system(size: 10.5))
                                .foregroundStyle(style.tint)
                            Text("空气质量预报")
                                .font(.system(size: 11, weight: .medium))
                                .foregroundStyle(.secondary)
                            HStack(spacing: 4) {
                                Circle().fill(style.tint).frame(width: 6, height: 6)
                                Text(display)
                                    .font(.system(size: 12, weight: .semibold))
                                    .monospacedDigit()
                                if let cat = airDay.category, !cat.isEmpty {
                                    Text(cat)
                                        .font(.system(size: 11, weight: .medium))
                                        .foregroundStyle(style.ink)
                                }
                            }
                            Spacer(minLength: 4)
                            Text(airDay.primaryPollutant?.name.map { "首要 \(formattedPollutantName($0))" } ?? "无首要污染物")
                                .font(.system(size: 10.5))
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                        }
                        if !dayItems.isEmpty {
                            Rectangle().fill(hairline).frame(height: 0.5)
                        }
                    }

                    if !dayItems.isEmpty {
                        lifeIndexList(featured: featured, pairs: pairs)
                    } else if model.loadingExtended {
                        HStack(spacing: 6) {
                            ProgressView().controlSize(.mini)
                            Text("正在加载当日生活指数…").font(.system(size: 10.5)).foregroundStyle(.secondary)
                        }
                    } else {
                        Text("上游暂未返回当日生活指数。").font(.system(size: 10.5)).foregroundStyle(.secondary)
                    }
                }
            }
        }
    }

    private static let indexRowInset: CGFloat = 7

    private func lifeIndexList(featured: [Weather.LifeIndex], pairs: [[Weather.LifeIndex]]) -> some View {
        VStack(spacing: Self.indexRowInset) {
            if !featured.isEmpty {
                HStack(alignment: .top, spacing: 0) {
                    ForEach(Array(featured.enumerated()), id: \.element.id) { idx, item in
                        if idx > 0 { Rectangle().fill(hairline).frame(width: 0.5) }
                        featuredIndexColumn(item)
                            .padding(.horizontal, 8)
                    }
                }
                .fixedSize(horizontal: false, vertical: true)
            }

            if !pairs.isEmpty {
                VStack(spacing: 0) {
                    ForEach(Array(pairs.enumerated()), id: \.offset) { rowIdx, pair in
                        let expandedInRow = pair.first { $0.type == expandedIndexType }
                        if rowIdx > 0 || !featured.isEmpty { Rectangle().fill(hairline).frame(height: 0.5) }
                        VStack(spacing: 0) {
                            HStack(spacing: 0) {
                                ForEach(Array(pair.enumerated()), id: \.element.id) { colIdx, item in
                                    if colIdx > 0 { Rectangle().fill(hairline).frame(width: 0.5, height: 22) }
                                    compactIndexRowItem(item, selected: expandedIndexType == item.type)
                                }
                                if pair.count == 1 {
                                    Rectangle().fill(hairline).frame(width: 0.5, height: 22)
                                    Color.clear.frame(maxWidth: .infinity)
                                }
                            }
                            if let detail = expandedInRow {
                                expandedIndexInlineDrawer(detail)
                                    .transition(reduceMotion ? .identity : .opacity.combined(with: .move(edge: .top)))
                            }
                        }
                    }
                }
                .clipped()
                .animation(reduceMotion ? nil : .spring(response: 0.26, dampingFraction: 0.88), value: expandedIndexType)
                .animation(reduceMotion ? nil : .easeInOut(duration: 0.20), value: selectedIndexDateIndex)
            }
        }
    }

    private func indexCategoryLabel(_ item: Weather.LifeIndex) -> String {
        guard item.type == "11" else { return item.category }
        switch item.category.filter({ !$0.isWhitespace }) {
        case "长时间开启", "长时开启": return "长时开启"
        case "部分时间开启", "部分开启": return "部分开启"
        case "较少开启": return "较少开启"
        case "开启制暖空调", "开启制暖": return "开启制暖"
        case "开启制冷空调", "开启制冷": return "开启制冷"
        default: return item.category
        }
    }

    private func indexCategoryTag(_ item: Weather.LifeIndex, tone: Color) -> some View {
        // Reserve four Chinese characters so short values share a center and longer ones can grow.
        Text(indexCategoryLabel(item))
            .font(.system(size: 10.5, weight: .medium))
            .lineLimit(1)
            .frame(minWidth: 44)
            .padding(.horizontal, 6)
            .padding(.vertical, 1.5)
            .background(tone.opacity(dark ? 0.18 : 0.12), in: Capsule())
            .foregroundStyle(dark ? tone : tone.mix(with: .black, by: 0.14))
            .fixedSize(horizontal: true, vertical: false)
    }

    private func featuredIndexColumn(_ item: Weather.LifeIndex) -> some View {
        let tone = indexToneColor(item, dark: dark)
        return VStack(alignment: .leading, spacing: 5) {
            HStack(spacing: 6) {
                Image(systemName: indexSymbol(item.type))
                    .font(.system(size: 11.5, weight: .medium))
                    .foregroundStyle(tone)
                    .frame(width: 14)
                Text(shortIndexName(item))
                    .font(.system(size: 11.5, weight: .semibold))
                    .lineLimit(1)
                Spacer(minLength: 2)
                indexCategoryTag(item, tone: tone)
            }
            Text(item.text)
                .font(.system(size: 10.5))
                .foregroundStyle(readingInk)
                .fixedSize(horizontal: false, vertical: true)
                .lineSpacing(1.5)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func compactIndexRowItem(_ item: Weather.LifeIndex, selected: Bool) -> some View {
        let tone = indexToneColor(item, dark: dark)
        return Button {
            expandedIndexType = selected ? nil : item.type
        } label: {
            HStack(spacing: 6) {
                Image(systemName: indexSymbol(item.type))
                    .font(.system(size: 11, weight: .medium))
                    .foregroundStyle(tone)
                    .frame(width: 14)
                Text(shortIndexName(item))
                    .font(.system(size: 11.5, weight: selected ? .semibold : .medium))
                    .foregroundStyle(selected ? selectedInk : .primary)
                    .lineLimit(1)
                Spacer(minLength: 4)
                indexCategoryTag(item, tone: tone)
            }
            .padding(.horizontal, 8)
            .padding(.vertical, Self.indexRowInset)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(selected ? accent.opacity(dark ? 0.14 : 0.09) : .clear, in: RoundedRectangle(cornerRadius: 7))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(item.name)
    }

    private func expandedIndexInlineDrawer(_ item: Weather.LifeIndex) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            HStack(spacing: 5) {
                Image(systemName: indexSymbol(item.type))
                    .font(.system(size: 10.5, weight: .medium))
                    .foregroundStyle(accent)
                Text("\(item.name) · \(indexCategoryLabel(item))")
                    .font(.system(size: 11, weight: .semibold))
                Spacer(minLength: 4)
                Button {
                    expandedIndexType = nil
                } label: {
                    Image(systemName: "xmark")
                        .font(.system(size: 9, weight: .semibold))
                        .foregroundStyle(.secondary)
                        .frame(width: 18, height: 18)
                }
                .buttonStyle(.plain)
                .accessibilityLabel("收起说明")
            }
            Text(item.text)
                .font(.system(size: 10.5))
                .foregroundStyle(readingInk)
                .fixedSize(horizontal: false, vertical: true)
                .lineSpacing(1.5)
            if item.type == "7" {
                Text("过敏风险建议 · 非花粉颗粒浓度")
                    .font(.system(size: 9))
                    .foregroundStyle(.secondary.opacity(0.75))
            }
        }
        .padding(.horizontal, 9)
        .padding(.vertical, 8)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(accent.opacity(dark ? 0.10 : 0.065), in: RoundedRectangle(cornerRadius: 8))
        .padding(.vertical, 4)
    }

    // MARK: - Section 4 (10d): 逐日详报与天文 · 未来 10 天

    @ViewBuilder
    private var tenDayDetailSection: some View {
        let days = weather.days
        if !days.isEmpty {
            let safeIdx = min(selectedDayIndex, days.count - 1)
            let day = days[safeIdx]
            let overallMin = days.map(\.min).min() ?? day.min
            let overallSpan = max(1, (days.map(\.max).max() ?? day.max) - overallMin)

            DataCenterSection("逐日详报与天文 · 未来 \(days.count) 天") {
                VStack(alignment: .leading, spacing: 11) {
                    // 5+5 capsule date selector grid (all 10 days visible at a glance)
                    daySelectorBar(days: days, selectedIndex: safeIdx)

                    // Full-width temperature range bar (matches main Weather Detail's rhythm)
                    dayRangeOverviewStrip(day: day, overallMin: overallMin, overallSpan: overallSpan)

                    Rectangle().fill(hairline).frame(height: 0.5)

                    if day.daytime != nil || day.nighttime != nil {
                        HStack(alignment: .top, spacing: 20) {
                            if let daytime = day.daytime {
                                periodHalf(title: "白天", symbol: "sun.max.fill", period: daytime, isDay: true, fallbackCode: day.code)
                            }
                            if let nighttime = day.nighttime {
                                periodHalf(title: "夜间", symbol: "moon.stars.fill", period: nighttime, isDay: false, fallbackCode: day.code)
                            }
                        }
                        .fixedSize(horizontal: false, vertical: true)
                    }

                    if day.astro != nil && (day.daytime != nil || day.nighttime != nil) {
                        Rectangle().fill(hairline).frame(height: 0.5)
                    }

                    if let astro = day.astro {
                        HStack(alignment: .top, spacing: 20) {
                            sunHalf(astro: astro, day: day.date)
                            moonHalf(astro: astro, day: day.date)
                        }
                        .fixedSize(horizontal: false, vertical: true)
                    }

                    if day.rain != nil || day.windGustMaxKmh != nil || day.uvIndexMax != nil {
                        Rectangle().fill(hairline).frame(height: 0.5)
                        daySummaryFooterStrip(day: day)
                    }
                }
            }
        }
    }

    private func dayRangeOverviewStrip(day: Weather.Day, overallMin: Double, overallSpan: Double) -> some View {
        let lowFrac = min(1, max(0, (day.min - overallMin) / overallSpan))
        let highFrac = min(1, max(lowFrac, (day.max - overallMin) / overallSpan))
        let condName: String = {
            let d = day.daytime?.text?.trimmingCharacters(in: .whitespacesAndNewlines)
            let n = day.nighttime?.text?.trimmingCharacters(in: .whitespacesAndNewlines)
            if let d, !d.isEmpty, let n, !n.isEmpty, d != n {
                return "\(d)转\(n)"
            }
            if let d, !d.isEmpty { return d }
            if let n, !n.isEmpty { return n }
            return Weather.appearance(day.code, day: true).name
        }()
        return HStack(spacing: 8) {
            WeatherIcon(code: day.code, day: true, size: 22, centersArtwork: true)
            Text(condName)
                .font(.system(size: 12, weight: .medium))
                .lineLimit(1)
                .minimumScaleFactor(0.85)
                .frame(minWidth: 38, alignment: .leading)
            Text(degrees(day.min))
                .font(.system(size: 12))
                .monospacedDigit()
                .contentTransition(.numericText())
                .foregroundStyle(readingInk)
            GeometryReader { geo in
                Capsule()
                    .fill(Color.secondary.opacity(0.14))
                    .overlay(alignment: .leading) {
                        Capsule()
                            .fill(.linearGradient(WeatherTemperaturePalette.gradient(from: lowFrac, to: highFrac),
                                                  startPoint: .leading, endPoint: .trailing))
                            .frame(width: max(6, geo.size.width * max(0.04, highFrac - lowFrac)))
                            .offset(x: geo.size.width * lowFrac)
                    }
            }
            .frame(height: 5)
            Text(degrees(day.max))
                .font(.system(size: 12, weight: .medium))
                .monospacedDigit()
                .contentTransition(.numericText())
        }
        .animation(reduceMotion ? nil : .spring(response: 0.28, dampingFraction: 0.88), value: selectedDayIndex)
    }

    private func daySummaryFooterStrip(day: Weather.Day) -> some View {
        let rainValue = day.rain.flatMap { $0.isFinite ? "\(decimal($0, digits: 0))%" : nil } ?? "—"
        let gustParts: (value: String, note: String?) = {
            guard let gust = day.windGustMaxKmh else { return ("—", nil) }
            switch model.windUnit {
            case .beaufort:
                let lvl = Weather.beaufortLevel(forKmh: gust)
                return (lvl.map { $0 > 17 ? ">17" : String($0) } ?? "—", lvl == nil ? nil : "级")
            case .metersPerSecond:
                return (decimal(gust / 3.6, digits: 1), "m/s")
            case .kilometersPerHour:
                return (decimal(gust, digits: 1), "km/h")
            }
        }()
        let uvValue = day.uvIndexMax.map { decimal($0, digits: 1) } ?? "—"
        let uvNote: String? = day.uvIndexMax.map { v in
            let labels = ["弱", "中等", "强", "很强", "极强"]
            return labels[[3.0, 6, 8, 11].firstIndex { v < $0 } ?? 4]
        }

        return HStack(spacing: 0) {
            daySummaryColumn(
                title: "降水概率",
                icon: "drop",
                iconColor: HourlyMetric.precipitation.tint(dark: dark),
                value: rainValue,
                note: nil
            )
            Rectangle().fill(hairline).frame(width: 0.5, height: 26)
            daySummaryColumn(
                title: "最高阵风",
                icon: "wind",
                iconColor: HourlyMetric.wind.tint(dark: dark),
                value: gustParts.value,
                note: gustParts.note
            )
            Rectangle().fill(hairline).frame(width: 0.5, height: 26)
            daySummaryColumn(
                title: "最高紫外",
                icon: "sun.max",
                iconColor: HourlyMetric.uv.tint(dark: dark),
                value: uvValue,
                note: uvNote
            )
        }
        .padding(.vertical, 1)
        .animation(reduceMotion ? nil : .easeOut(duration: 0.18), value: selectedDayIndex)
    }

    private func daySummaryColumn(title: String, icon: String, iconColor: Color, value: String, note: String?) -> some View {
        VStack(spacing: 3) {
            HStack(spacing: 3.5) {
                Image(systemName: icon)
                    .font(.system(size: 9.5, weight: .medium))
                    .foregroundStyle(iconColor)
                Text(title)
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
            }
            .lineLimit(1)
            HStack(alignment: .firstTextBaseline, spacing: 2.5) {
                appearance.styledText(value, size: 13.5, weight: .medium)
                    .monospacedDigit()
                    .contentTransition(.numericText())
                    .lineLimit(1)
                if let note, !note.isEmpty {
                    Text(note)
                        .font(.system(size: 9.5))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
            }
        }
        .frame(maxWidth: .infinity)
    }

    private func daySelectorBar(days: [Weather.Day], selectedIndex: Int) -> some View {
        let columns = Array(repeating: GridItem(.flexible(), spacing: 4), count: 5)
        return LazyVGrid(columns: columns, spacing: 5) {
            ForEach(Array(days.enumerated()), id: \.offset) { idx, item in
                let lbl = cityDayLabel(item.date)
                let selected = selectedIndex == idx
                Button {
                    withAnimation(reduceMotion ? nil : .spring(response: 0.28, dampingFraction: 0.88)) {
                        selectedDayIndex = idx
                    }
                } label: {
                    HStack(spacing: 2.5) {
                        Text(lbl.weekday)
                        Text(lbl.date)
                            .monospacedDigit()
                            .opacity(selected ? 1 : 0.82)
                    }
                    .font(.system(size: 10, weight: selected ? .semibold : .medium))
                    .lineLimit(1)
                    .minimumScaleFactor(0.75)
                    .padding(.horizontal, 4)
                    .frame(maxWidth: .infinity)
                    .frame(height: 23)
                    .background {
                        if selected {
                            Capsule()
                                .fill(accent.opacity(dark ? 0.28 : 0.18))
                                .matchedGeometryEffect(id: "tenDayPill", in: tenDayMotion)
                        }
                    }
                    .foregroundStyle(selected ? selectedInk : .primary.opacity(0.84))
                    .contentShape(Capsule())
                }
                .buttonStyle(WeatherSelectionButtonStyle(selected: selected))
            }
        }
    }

    @ViewBuilder
    private func sunHalf(astro: Weather.Day.Astro, day: String) -> some View {
        let sunrise = astro.sunrise.flatMap { WeatherAPI.date($0, in: cityTimeZone) }
        let sunset = astro.sunset.flatMap { WeatherAPI.date($0, in: cityTimeZone) }

        if followsClock, isSameCityDay(day, as: now) {
            TimelineView(.everyMinute) { tick in
                daylightCard(astro: astro, sunrise: sunrise, sunset: sunset,
                             time: isSameCityDay(day, as: tick.date) ? tick.date : nil)
            }
        } else {
            daylightCard(astro: astro, sunrise: sunrise, sunset: sunset,
                         time: isSameCityDay(day, as: now) ? now : nil)
        }
    }

    private func daylightCard(astro: Weather.Day.Astro, sunrise: Date?, sunset: Date?, time: Date?) -> some View {
        let duration: String? = {
            guard let sunrise, let sunset, sunset > sunrise else { return nil }
            let minutes = Int(sunset.timeIntervalSince(sunrise) / 60)
            return "\(minutes / 60) 时 \(minutes % 60) 分"
        }()
        let sun = WeatherAstronomyArtwork.sunPosition(at: time, sunrise: sunrise, sunset: sunset)

        return VStack(alignment: .leading, spacing: 8) {
            Label("日出日落", systemImage: "sun.horizon.fill")
                .font(.system(size: 11, weight: .medium))
                .foregroundStyle(Color.rgb(dark ? 0xFFC078 : 0x9F5320))

            VStack(spacing: 4) {
                Canvas { context, size in
                    WeatherAstronomyArtwork.drawDaylight(in: context, size: size, sun: sun, dark: dark)
                }
                .frame(height: 55)
                HStack(spacing: 4) {
                    Text("日照").foregroundStyle(readingInk)
                    Text(duration ?? "—").fontWeight(.medium)
                }
                .font(.system(size: 10.5))
                .monospacedDigit()
            }
            .frame(height: 77)

            astronomyTimes("日出", astro.sunrise, "日落", astro.sunset)
                .padding(.horizontal, 10)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func moonHalf(astro: Weather.Day.Astro, day: String) -> some View {
        let localNoon = Weather.forecastDate(day, calendar: cityCalendar).flatMap {
            cityCalendar.date(bySettingHour: 12, minute: 0, second: 0, of: $0)
        }
        let phase = WeatherAstronomyArtwork.moonPhase(astro.moonPhase, at: localNoon)
        let illumination: String = {
            guard let phase else { return "—" }
            let percent = Int((WeatherAstronomyArtwork.lunarIllumination(phase.cycle) * 100).rounded())
            return phase.estimated ? "约 \(percent)%" : "\(percent)%"
        }()

        return VStack(alignment: .leading, spacing: 8) {
            Label("月相历法", systemImage: "moonphase.first.quarter")
                .font(.system(size: 11, weight: .medium))
                .foregroundStyle(Color.rgb(dark ? 0xA9BCFF : 0x4B59A0))

            HStack(spacing: 8) {
                Group {
                    if let phase {
                        WeatherMoonPhaseArtwork(cycle: phase.cycle, dark: dark)
                            .animation(reduceMotion || !appearance.animation ? nil : .easeInOut(duration: 0.27), value: phase.cycle)
                    } else {
                        Canvas { context, size in
                            WeatherAstronomyArtwork.drawMoonWithLight(in: context, size: size, phase: nil, dark: dark)
                        }
                    }
                }
                .frame(width: 91, height: 91)
                .frame(width: 73, height: 73)
                .accessibilityHidden(true)

                VStack(alignment: .leading, spacing: 5) {
                    Text(astro.moonPhaseLabel ?? "—")
                        .font(.system(size: 12, weight: .medium))
                        .lineLimit(1)
                    VStack(alignment: .leading, spacing: 2) {
                        Text("照明度").font(.system(size: 10)).foregroundStyle(readingInk)
                        Text(illumination).font(.system(size: 11, weight: .medium)).monospacedDigit()
                    }
                }
            }
            .frame(height: 77)

            astronomyTimes("月出", astro.moonrise, "月落", astro.moonset)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func astronomyTimes(_ left: String, _ first: String?, _ right: String, _ second: String?) -> some View {
        HStack {
            astronomyTime(left, time: first, alignment: .leading)
            Spacer(minLength: 4)
            astronomyTime(right, time: second, alignment: .trailing)
        }
    }

    private func astronomyTime(_ label: String, time: String?, alignment: HorizontalAlignment) -> some View {
        VStack(alignment: alignment, spacing: 2) {
            Text(label).font(.system(size: 10)).foregroundStyle(readingInk)
            Text(shortClock(time)).font(.system(size: 11, weight: .medium)).monospacedDigit()
        }
    }

    private func periodHalf(title: String, symbol: String, period: Weather.Day.Period, isDay: Bool, fallbackCode: Int) -> some View {
        let tint = isDay ? Color.rgb(dark ? 0xFFC078 : 0x9F5320) : Color.rgb(dark ? 0xA9BCFF : 0x4B59A0)
        let code = Weather.forecastPeriodCode(period.conditionCode) ?? fallbackCode
        let condition = period.text ?? Weather.appearance(code, day: isDay).name
        let tempText: String = {
            if let lo = period.min, let hi = period.max { return "\(degrees(lo))～\(degrees(hi))" }
            if let hi = period.max { return degrees(hi) }
            if let lo = period.min { return degrees(lo) }
            return "—"
        }()
        let amount = period.precipitationMm.map { "\(decimal($0, digits: 1)) mm" }
        let precipitationKind = (period.precipitationMm ?? 0) > 0 ? precipitationKindLabel(period.precipitationType) : nil
        let precipitation = [precipitationKind, amount].compactMap { $0 }.joined(separator: " · ")
        let probability = period.precipitationProbability.map { "概率 \(decimal($0, digits: 0))%" }
        let direction = period.windDirection.flatMap { $0.isFinite && $0 >= 0 ? Self.compassDirection($0) : nil }
        let scale = period.windScale.map { "\($0) 级" }
        let speed = period.windKmh.map(formattedWindSpeed)
        let wind = [direction, model.windUnit == .beaufort ? (scale ?? speed) : (speed ?? scale)]
            .compactMap { $0 }.joined(separator: " ")
        let gust = period.windGustMaxKmh.map { "阵风 \(formattedWindSpeed($0))" }

        return VStack(alignment: .leading, spacing: 7) {
            Label(title, systemImage: symbol)
                .font(.system(size: 11, weight: .medium))
                .foregroundStyle(tint)

            HStack(alignment: .center, spacing: 5) {
                WeatherIcon(code: code, day: isDay, size: 18, centersArtwork: true)
                    .background {
                        WeatherAstronomyHalo(colors: WeatherLight.colors(code: code, day: isDay, saturation: 0.90),
                                             radius: 14, strength: dark ? 0.31 : 0.24,
                                             phaseOffset: isDay ? 0.9 : 3.2, allowsMotion: animatesAstronomyHalo)
                    }
                WeatherPeriodCondition(text: condition, animates: appearance.animation && !reduceMotion)
                Text(tempText)
                    .font(.system(size: 13, weight: .medium))
                    .monospacedDigit()
                    .contentTransition(.numericText())
                    .lineLimit(1)
                    .fixedSize(horizontal: true, vertical: false)
            }

            HStack(spacing: 6) {
                periodReading("湿度", period.humidity)
                Spacer(minLength: 4)
                periodReading("云量", period.cloudCover)
            }
            .lineLimit(1)
            .minimumScaleFactor(0.85)

            periodMetricCard("风力", icon: "wind", main: wind, detail: gust)
            periodMetricCard("降水", icon: "drop", main: precipitation, detail: probability)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func periodReading(_ label: String, _ value: Double?) -> some View {
        HStack(spacing: 3) {
            Text(label).foregroundStyle(readingInk)
            Text(value.map { "\(decimal($0, digits: 0))%" } ?? "—").fontWeight(.medium)
        }
        .font(.system(size: 10.5))
        .monospacedDigit()
        .contentTransition(.numericText())
    }

    private func periodMetricCard(_ label: String, icon: String, main: String, detail: String?) -> some View {
        HStack(spacing: 8) {
            HStack(spacing: 5) {
                Image(systemName: icon).frame(width: 13)
                Text(label)
            }
            .foregroundStyle(readingInk)
            .fixedSize(horizontal: true, vertical: false)

            VStack(alignment: .leading, spacing: 3) {
                Text(main.isEmpty ? "—" : main).fontWeight(.medium)
                if let detail {
                    Text(detail).foregroundStyle(readingInk)
                }
            }
            .monospacedDigit()
            .contentTransition(.numericText())
            .fixedSize(horizontal: false, vertical: true)
        }
        .font(.system(size: 10.5))
        .padding(.horizontal, 8)
        .padding(.vertical, 5)
        .frame(maxWidth: .infinity, minHeight: 36, alignment: .leading)
        .anchorPreference(key: WeatherPeriodCardBounds.self, value: .bounds) { [$0] }
    }

    // MARK: - Dynamic Trend-Linked Readings Builder (Displayed Inside 24h Card)

    private static func buildTrendLinkedReadings(
        metric: HourlyMetric,
        weather: Weather,
        model: WeatherModel,
        now: Date,
        hoveredHourIndex: Int?,
        hoveredAirHourIndex: Int?
    ) -> [TrendLinkedReading] {
        let entries = weather.dataCenterHours(at: now, cityTimeZone: model.city?.timezone)
        let cityZone = weather.resolvedTimeZone(cityTimeZone: model.city?.timezone)
        let hoveredEntry = hoveredHourIndex.flatMap { entries.indices.contains($0) ? entries[$0] : nil }
        let isHoveringForecast = hoveredEntry.map { !$0.isObservation } ?? false
        let hasFreshObservation = entries.first?.isObservation == true
        let nearestForecast = entries.first { !$0.isObservation }
        let focusHour: Weather.Hour? = if let hoveredEntry {
            hoveredEntry.hour
        } else if hasFreshObservation {
            entries.first?.hour
        } else {
            nearestForecast?.hour
        }
        let hours = entries.map(\.hour)

        let usesNearest = !isHoveringForecast && nearestForecast != nil
        func fmt(_ v: Double, digits: Int = 0) -> String {
            v.formatted(.number.precision(.fractionLength(digits)).grouping(.never))
        }
        func deg(_ c: Double) -> String { model.temperature(c) }
        func windVal(_ kmh: Double) -> (value: String, unit: String) {
            switch model.windUnit {
            case .beaufort:
                let level = Weather.beaufortLevel(forKmh: kmh)
                let text = level.map { $0 > 17 ? ">17" : String($0) } ?? "—"
                return (text, "级")
            case .metersPerSecond:
                return (fmt(kmh / 3.6, digits: 1), "m/s")
            case .kilometersPerHour:
                return (fmt(kmh, digits: 1), "km/h")
            }
        }
        func uvLabel(_ v: Double) -> String {
            let labels = ["弱", "中等", "强", "很强", "极强"]
            return labels[[3.0, 6, 8, 11].firstIndex { v < $0 } ?? 4]
        }
        func humidityNote(_ h: Double) -> String {
            switch h.rounded() {
            case ..<40: "干燥"
            case 40...70: "适度"
            default: "潮湿"
            }
        }
        func fmtPollutant(_ raw: String) -> String {
            switch raw.lowercased().replacingOccurrences(of: " ", with: "") {
            case "pm2.5", "pm2p5": "PM₂.₅"
            case "pm10": "PM₁₀"
            case "o3": "O₃"
            case "no2": "NO₂"
            case "so2": "SO₂"
            case "co": "CO"
            default: raw
            }
        }

        switch metric {
        case .temperature:
            let temp = isHoveringForecast ? focusHour?.temperature : (hasFreshObservation ? weather.temperature : focusHour?.temperature)
            let feels = isHoveringForecast ? focusHour?.feelsLike : (hasFreshObservation ? weather.feelsLike : focusHour?.feelsLike)
            let dew = isHoveringForecast ? focusHour?.dewPointC : nearestForecast?.hour.dewPointC
            return [
                .init(id: "temp", title: "气温", value: temp.map(deg) ?? "—", icon: "thermometer.medium", note: nil, help: nil),
                .init(id: "feels", title: "体感", value: feels.map(deg) ?? "—", icon: "thermometer.sun", note: nil, help: nil),
                .init(id: "dew", title: "露点", value: dew.map(deg) ?? "—", icon: "humidity", note: nil,
                      help: isHoveringForecast ? "空气达到饱和结露的温度" : "近时预报参考（实况接口未提供露点）", usesNearestForecast: usesNearest)
            ]

        case .precipitation:
            let targetHour = isHoveringForecast ? focusHour : nearestForecast?.hour
            let mm = targetHour?.precipitationMm
            let prob = targetHour?.precipitationProbability ?? targetHour?.rain
            let kind: String = {
                guard let mm else { return "—" }
                return mm > 0 ? (precipitationKindLabel(targetHour?.precipitationType) ?? "降水") : "无降水"
            }()
            return [
                .init(id: "precip-mm", title: "降水量", value: mm.map { fmt($0, digits: 1) } ?? "—", icon: "cloud.rain", note: mm == nil ? nil : "mm", help: nil),
                .init(id: "precip-prob", title: "降水概率", value: prob.map { "\(fmt($0))%" } ?? "—", icon: "drop", note: nil, help: nil),
                .init(id: "precip-type", title: "类型", value: kind, icon: "cloud.drizzle", note: nil, help: nil)
            ]

        case .wind:
            let speedKmh = isHoveringForecast ? focusHour?.windKmh : (hasFreshObservation ? weather.wind : focusHour?.windKmh)
            let gustKmh = isHoveringForecast ? focusHour?.windGustKmh : nearestForecast?.hour.windGustKmh
            let speedPair = speedKmh.map(windVal)
            let gustPair = gustKmh.map(windVal)
            let speedLevel = speedKmh.flatMap(Weather.beaufortLevel(forKmh:))
            let direction: String? = if let angle = focusHour?.windDirection, (0...360).contains(angle), speedLevel != 0 {
                Self.compassDirection(angle)
            } else {
                nil
            }
            if model.windUnit == .beaufort {
                var items: [TrendLinkedReading] = [
                    .init(id: "wind-level", title: "持续风级", value: speedPair?.value ?? "—", icon: "wind", note: speedPair?.unit, help: "按蒲氏风级换算"),
                    .init(id: "wind-gust-level", title: "阵风", value: gustPair?.value ?? "—", icon: "gauge.with.needle", note: gustPair?.unit,
                          help: isHoveringForecast ? "按蒲氏风级换算" : "近时预报阵风参考（实况接口未提供阵风）", usesNearestForecast: usesNearest)
                ]
                if let direction {
                    items.append(.init(id: "wind-dir", title: "风向", value: direction, icon: "safari", note: nil, help: nil))
                }
                return items
            }
            let speedNote = isHoveringForecast || !hasFreshObservation
                ? [speedPair?.unit, direction].compactMap { $0 }.joined(separator: " · ")
                : speedPair?.unit
            return [
                .init(id: "wind-speed", title: "持续风速", value: speedPair?.value ?? "—", icon: "wind", note: speedNote, help: nil),
                .init(id: "wind-gust", title: "阵风", value: gustPair?.value ?? "—", icon: "wind", note: gustPair?.unit,
                      help: isHoveringForecast ? nil : "近时预报阵风参考（实况接口未提供阵风）", usesNearestForecast: usesNearest),
                .init(id: "wind-level", title: "风力等级", value: speedLevel.map { $0 > 17 ? ">17 级" : "\($0) 级" } ?? "—", icon: "gauge.with.needle", note: "蒲氏", help: "按蒲氏风级换算")
            ]

        case .pressure:
            let hasLivePressure = hasFreshObservation && weather.pressureHpa != nil
            let p = isHoveringForecast ? focusHour?.pressureHpa : (hasLivePressure ? weather.pressureHpa : nearestForecast?.hour.pressureHpa)
            let pTitle = (!isHoveringForecast && hasFreshObservation && !hasLivePressure) ? "气压" : "海平面气压"
            let trendInfo: (value: String, note: String?) = {
                let vals = hours.filter { $0.pressureHpa != nil }.prefix(6).compactMap(\.pressureHpa)
                guard let firstP = vals.first, let lastP = vals.last, vals.count >= 2 else { return ("—", nil) }
                let delta = lastP - firstP
                let deltaText = (delta >= 0 ? "+" : "") + fmt(delta, digits: 1)
                if delta > 0.8 { return ("上升 ↑", deltaText) }
                if delta < -0.8 { return ("下降 ↓", deltaText) }
                return ("平稳 →", deltaText)
            }()
            return [
                .init(id: "pressure", title: pTitle, value: p.map { fmt($0) } ?? "—", icon: "gauge.medium", note: p == nil ? nil : "hPa", help: nil, usesNearestForecast: usesNearest && !hasLivePressure),
                .init(id: "pressure-trend", title: "未来 6h 趋势", value: trendInfo.value, icon: "chart.line.uptrend.xyaxis", note: trendInfo.note, help: "未来 6 小时气压变化")
            ]

        case .humidity:
            let hum = isHoveringForecast ? focusHour?.humidity : (hasFreshObservation ? weather.humidity : focusHour?.humidity)
            let dew = isHoveringForecast ? focusHour?.dewPointC : nearestForecast?.hour.dewPointC
            return [
                .init(id: "humidity", title: "相对湿度", value: hum.map { "\(fmt($0))%" } ?? "—", icon: "drop", note: hum.map(humidityNote), help: nil),
                .init(id: "dew-point", title: "露点", value: dew.map(deg) ?? "—", icon: "humidity", note: nil,
                      help: isHoveringForecast ? "气温接近露点时易起雾结露" : "近时预报参考（实况接口未提供露点）", usesNearestForecast: usesNearest)
            ]

        case .uv:
            let hasLiveUV = hasFreshObservation && weather.uvIndex != nil
            let uv = isHoveringForecast ? focusHour?.uvIndex : (hasLiveUV ? weather.uvIndex : nearestForecast?.hour.uvIndex)
            let uvTitle = (!isHoveringForecast && hasFreshObservation && !hasLiveUV) ? "紫外" : "紫外线"
            let cloud = isHoveringForecast ? focusHour?.cloudCover : nearestForecast?.hour.cloudCover
            return [
                .init(id: "uv", title: uvTitle, value: uv.map { fmt($0, digits: 1) } ?? "—", icon: "sun.max", note: uv == nil ? nil : "UVI", help: nil, usesNearestForecast: usesNearest && !hasLiveUV),
                .init(id: "uv-tier", title: "防护等级", value: uv.map(uvLabel) ?? "—", icon: "shield", note: nil, help: nil),
                .init(id: "cloud", title: "云量", value: cloud.map { "\(fmt($0))%" } ?? "—", icon: "cloud", note: nil,
                      help: isHoveringForecast ? "云层遮挡直接影响紫外线强度" : "近时预报参考（实况接口未提供总云量）", usesNearestForecast: usesNearest)
            ]

        case .air:
            let hourlyAir = weather.upcomingAirQualityHours(at: now, cityTimeZone: model.city?.timezone)
            if let airIdx = hoveredAirHourIndex, hourlyAir.indices.contains(airIdx) {
                let pt = hourlyAir[airIdx]
                let aqiVal = pt.aqiDisplay ?? pt.aqi.map { fmt($0) } ?? "—"
                let cat = pt.category?.replacingOccurrences(of: "污染", with: "") ?? "—"
                let primary = pt.primaryPollutant?.name.map(fmtPollutant) ?? "无"
                let vis = Self.matchingVisibility(forAirTime: pt.time, entries: entries, cityTimeZone: cityZone)
                return [
                    .init(id: "aqi", title: "AQI", value: aqiVal, icon: "leaf", note: pt.standard ?? weather.aqiStandard, help: nil),
                    .init(id: "aqi-cat", title: "空气等级", value: cat, icon: "aqi.medium", note: nil, help: nil),
                    .init(id: "aqi-primary", title: "首要污染物", value: primary, icon: "smoke", note: nil, help: pt.primaryPollutant?.fullName),
                    .init(id: "vis", title: "能见度", value: vis.map { fmt($0, digits: 1) } ?? "—", icon: "eye", note: vis == nil ? nil : "km", help: nil)
                ]
            }
            let air = weather.airQuality
            let aqi = air?.aqi ?? weather.aqi
            let aqiVal = air?.aqiDisplay ?? aqi.map { fmt($0) } ?? "—"
            let cat = (air?.category ?? (aqi != nil ? weather.aqiCaption : nil))?.replacingOccurrences(of: "污染", with: "") ?? "—"
            let primary = (air?.primaryPollutant?.name ?? weather.primaryPollutant?.name).map(fmtPollutant) ?? "无"
            let vis = isHoveringForecast ? focusHour?.visibilityKm : nearestForecast?.hour.visibilityKm
            return [
                .init(id: "aqi", title: "AQI", value: aqiVal, icon: "leaf", note: air?.standard ?? weather.aqiStandard, help: nil),
                .init(id: "aqi-cat", title: "空气等级", value: cat, icon: "aqi.medium", note: nil, help: nil),
                .init(id: "aqi-primary", title: "首要污染物", value: primary, icon: "smoke", note: nil, help: air?.primaryPollutant?.fullName),
                .init(id: "vis", title: "能见度", value: vis.map { fmt($0, digits: 1) } ?? "—", icon: "eye", note: vis == nil ? nil : "km",
                      help: isHoveringForecast ? nil : "近时预报参考（实况接口未提供能见度）", usesNearestForecast: usesNearest)
            ]
        }
    }

    // MARK: - Shared Controls, Metric Helpers, Calendar & Formatters

    private func chipButton(_ label: String, selected: Bool, tint: Color, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(label)
                .font(.system(size: 10.5, weight: selected ? .semibold : .medium))
                .padding(.horizontal, 8)
                .frame(height: 22)
                .background(selected ? tint.opacity(dark ? 0.28 : 0.18) : Color.secondary.opacity(0.09), in: Capsule())
                .foregroundStyle(selected ? WeatherReadability.selectedInk(tint: tint, dark: dark) : .primary.opacity(0.80))
        }
        .buttonStyle(.plain)
    }

    private func semanticTag(_ text: String, color: Color, ink: Color? = nil) -> some View {
        Text(text)
            .font(.system(size: 9.5, weight: .medium))
            .padding(.horizontal, 6)
            .padding(.vertical, 1.5)
            .background(color.opacity(dark ? 0.18 : 0.12), in: Capsule())
            .foregroundStyle(ink ?? color)
            .lineLimit(1)
    }

    private func primaryMetricValue(_ hour: Weather.Hour, metric: HourlyMetric) -> Double? {
        switch metric {
        case .temperature: model.fahrenheit ? hour.temperature * 1.8 + 32 : hour.temperature
        case .precipitation: hour.precipitationMm
        case .wind: hour.windKmh.map { convertedWindSpeed($0) }
        case .pressure: hour.pressureHpa
        case .humidity: hour.humidity
        case .uv: hour.uvIndex
        case .air: nil
        }
    }

    private func secondaryMetricValue(_ hour: Weather.Hour, metric: HourlyMetric) -> Double? {
        switch metric {
        case .temperature: hour.feelsLike.map { model.fahrenheit ? $0 * 1.8 + 32 : $0 }
        case .precipitation: hour.precipitationProbability ?? hour.rain
        case .wind: hour.windGustKmh.map { convertedWindSpeed($0) }
        case .humidity: hour.dewPointC.map { model.fahrenheit ? $0 * 1.8 + 32 : $0 }
        case .uv: hour.cloudCover
        default: nil
        }
    }

    private func hourlyReadout(for hour: Weather.Hour, metric: HourlyMetric) -> String {
        switch metric {
        case .temperature:
            let t = degrees(hour.temperature)
            if let feels = hour.feelsLike { return "\(t) · 体感 \(degrees(feels))" }
            return t
        case .precipitation:
            let mm = hour.precipitationMm.map { "\(decimal($0, digits: 1)) mm" } ?? "—"
            let prob = (hour.precipitationProbability ?? hour.rain).map { " · \(decimal($0, digits: 0))%" } ?? ""
            let kind = (hour.precipitationMm ?? 0) > 0 ? precipitationKindLabel(hour.precipitationType).map { " · \($0)" } ?? "" : ""
            return mm + prob + kind
        case .wind:
            let w = hour.windKmh.map { formattedWindSpeed($0) } ?? "—"
            let g = hour.windGustKmh.map { " · 阵风 \(formattedWindSpeed($0))" } ?? ""
            return w + g
        case .pressure:
            return hour.pressureHpa.map { "\(decimal($0, digits: 0)) hPa" } ?? "—"
        case .humidity:
            let h = hour.humidity.map { "\(decimal($0, digits: 0))%" } ?? "—"
            let d = hour.dewPointC.map { " · 露点 \(degrees($0))" } ?? ""
            return h + d
        case .uv:
            let u = hour.uvIndex.map { "\(decimal($0, digits: 1)) UVI" } ?? "—"
            let c = hour.cloudCover.map { " · 云量 \(decimal($0, digits: 0))%" } ?? ""
            return u + c
        case .air:
            return "—"
        }
    }

    private func hourlySubtitle(for entry: Weather.ChartHourEntry) -> String {
        let cond = entry.hour.conditionText ?? Weather.appearance(entry.hour.code, day: entry.hour.isDay).name
        if entry.isObservation {
            return "实况 · \(cond)"
        }
        let clock = formattedHourWithCrossDay(entry)
        return "\(clock) · \(cond)"
    }

    private func axisTickLabel(for entry: Weather.ChartHourEntry, markedNextDay: inout Bool) -> String {
        if entry.isObservation { return "实况" }
        return axisTickLabel(clock: entry.hour.time, date: entry.date, markedNextDay: &markedNextDay)
    }

    private func axisTickLabel(clock text: String, date: Date?, markedNextDay: inout Bool) -> String {
        let clock = date.map { Self.clockLabel($0, in: cityTimeZone) } ?? shortHourLabel(text)
        if let date, !isSameCityDay(date, as: now), !markedNextDay {
            markedNextDay = true
            let dayText = cityDayLabel(for: date).weekday
            return "\(dayText) \(clock)"
        }
        return clock
    }

    private func formattedHourWithCrossDay(_ entry: Weather.ChartHourEntry) -> String {
        formattedTimestamp(entry.hour.time, date: entry.date)
    }

    private func formattedTimestamp(_ text: String, date: Date? = nil) -> String {
        guard let date = date ?? WeatherAPI.date(text, in: cityTimeZone) else { return shortHourLabel(text) }
        let clock = Self.clockLabel(date, in: cityTimeZone)
        if !isSameCityDay(date, as: now) {
            let lbl = cityDayLabel(for: date)
            return "\(lbl.weekday) \(clock)"
        }
        return clock
    }

    static func hourColumnWidth(plotWidth: CGFloat, count: Int) -> CGFloat {
        min(plotWidth, 13, max(4, plotWidth / CGFloat(max(1, count)) * 0.56))
    }

    static func airAxisTicks(pointCount: Int, plotWidth: CGFloat) -> Set<Int> {
        guard pointCount > 1 else { return pointCount == 1 ? [0] : [] }
        let count = min(pointCount, max(2, Int(plotWidth / 64)))
        return Set((0..<count).map { Int((Double($0 * (pointCount - 1)) / Double(count - 1)).rounded()) })
    }

    static func hourSegments(_ values: [Double?], dates: [Date?],
                             x: (Int) -> CGFloat, y: (Double) -> CGFloat) -> [[CGPoint]] {
        var segments: [[CGPoint]] = []
        var run: [CGPoint] = []
        for (index, value) in values.enumerated() {
            let crossesGap: Bool
            if index > 0, let previous = dates[index - 1], let next = dates[index] {
                crossesGap = next.timeIntervalSince(previous) > 90 * 60
            } else {
                crossesGap = false
            }
            if crossesGap || value?.isFinite != true {
                if !run.isEmpty { segments.append(run) }
                run.removeAll(keepingCapacity: true)
            }
            if let value, value.isFinite { run.append(CGPoint(x: x(index), y: y(value))) }
        }
        if !run.isEmpty { segments.append(run) }
        return segments
    }

    private func monotonicCurve(_ points: [CGPoint]) -> Path {
        var curve = Path()
        guard let first = points.first else { return curve }
        curve.move(to: first)
        guard points.count > 1 else { return curve }
        let deltas = zip(points, points.dropFirst()).map { $1.y - $0.y }
        let tangents = points.indices.map { index -> CGFloat in
            if index == 0 { return deltas[0] }
            if index == deltas.count { return deltas[index - 1] }
            let before = deltas[index - 1], after = deltas[index]
            guard before * after > 0 else { return 0 }
            return 2 * before * after / (before + after)
        }
        for index in deltas.indices {
            let start = points[index], end = points[index + 1]
            let third = (end.x - start.x) / 3
            curve.addCurve(to: end,
                           control1: CGPoint(x: start.x + third, y: start.y + tangents[index] / 3),
                           control2: CGPoint(x: end.x - third, y: end.y - tangents[index + 1] / 3))
        }
        return curve
    }

    private func degrees(_ celsius: Double) -> String { model.temperature(celsius) }

    private func convertedWindSpeed(_ kmh: Double) -> Double {
        switch model.windUnit {
        case .beaufort: Double(Weather.beaufortLevel(forKmh: kmh) ?? 0)
        case .metersPerSecond: kmh / 3.6
        case .kilometersPerHour: kmh
        }
    }

    private func formattedWindSpeed(_ kmh: Double) -> String {
        switch model.windUnit {
        case .beaufort:
            guard let level = Weather.beaufortLevel(forKmh: kmh) else { return "—" }
            return level > 17 ? ">17 级" : "\(level) 级"
        case .metersPerSecond:
            return "\(decimal(kmh / 3.6, digits: 1)) m/s"
        case .kilometersPerHour:
            return "\(decimal(kmh, digits: 1)) km/h"
        }
    }

    private func decimal(_ value: Double, digits: Int) -> String {
        value.formatted(.number.precision(.fractionLength(digits)).grouping(.never))
    }

    private func shortHourLabel(_ text: String) -> String {
        if text.count >= 16, let idx = text.firstIndex(of: "T") {
            let after = text.index(after: idx)
            return String(text[after...].prefix(5))
        }
        return text
    }

    private static func clockLabel(_ date: Date, in timeZone: TimeZone) -> String {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        let parts = calendar.dateComponents([.hour, .minute], from: date)
        return String(format: "%02d:%02d", parts.hour ?? 0, parts.minute ?? 0)
    }

    private func shortClock(_ text: String?) -> String {
        guard let text, !text.isEmpty else { return "—" }
        if let date = WeatherAPI.date(text) { return Self.clockLabel(date, in: cityTimeZone) }
        return shortHourLabel(text)
    }

    private var cityCalendar: Calendar {
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = cityTimeZone
        return cal
    }

    private func isSameCityDay(_ date: Date, as reference: Date) -> Bool {
        cityCalendar.isDate(date, inSameDayAs: reference)
    }

    private func isSameCityDay(_ text: String, as reference: Date) -> Bool {
        guard let date = parseCityDate(text) else { return false }
        return cityCalendar.isDate(date, inSameDayAs: reference)
    }

    private func parseCityDate(_ text: String) -> Date? {
        WeatherAPI.date(text) ?? Weather.forecastDate(text, calendar: cityCalendar)
    }

    private func cityDayLabel(_ text: String) -> (weekday: String, date: String) {
        guard let date = Weather.forecastDate(text, calendar: cityCalendar) else { return ("", text) }
        return cityDayLabel(for: date)
    }

    private func cityDayLabel(for date: Date) -> (weekday: String, date: String) {
        Weather.forecastDayLabel(for: date, now: now, calendar: cityCalendar, includesDayAfterTomorrow: true)
    }

    private static func compassDirection(_ value: Double) -> String {
        let labels = ["北风", "东北风", "东风", "东南风", "南风", "西南风", "西风", "西北风"]
        return labels[Int((max(0, min(360, value)) / 45).rounded()) % 8]
    }

    private func cityDayKey(_ text: String) -> String? {
        guard let date = parseCityDate(text) else {
            let trimmed = text.prefix(10)
            return trimmed.count == 10 ? String(trimmed) : nil
        }
        let comps = cityCalendar.dateComponents([.year, .month, .day], from: date)
        guard let y = comps.year, let m = comps.month, let d = comps.day else { return nil }
        return String(format: "%04d-%02d-%02d", y, m, d)
    }

    private func uvTierColor(_ value: Double, dark: Bool) -> Color {
        let rank = [3.0, 6, 8, 11].firstIndex { value < $0 } ?? 4
        let colors: [UInt32] = dark
            ? [0x82D1A7, 0xE4C76E, 0xF4A067, 0xF58E95, 0xCE9AEB]
            : [0x257956, 0x8C6B19, 0xB65016, 0xAE3C4A, 0x7C438B]
        return Color.rgb(colors[rank])
    }

    private func precipitationColor(_ type: String?, dark: Bool) -> Color {
        switch type?.lowercased() {
        case "snow": Color.rgb(dark ? 0x7EE0FF : 0x1A8FB8)
        case "ice": Color.rgb(dark ? 0xC59CFF : 0x7A49C4)
        case "mixed": Color.rgb(dark ? 0x82B8FF : 0x3A6FD8)
        default: Color.rgb(dark ? 0x4A9EFF : 0x0A7AE6)
        }
    }

    private func formattedPollutantName(_ raw: String) -> String {
        switch raw.lowercased().replacingOccurrences(of: " ", with: "") {
        case "pm2.5", "pm2p5": "PM₂.₅"
        case "pm10": "PM₁₀"
        case "o3": "O₃"
        case "no2": "NO₂"
        case "so2": "SO₂"
        case "co": "CO"
        default: raw
        }
    }

    private func pollutantReferenceLimit(_ code: String) -> Double {
        switch code.lowercased() {
        case "pm2p5": 115
        case "pm10": 150
        case "o3": 160
        case "no2": 80
        case "so2": 50
        case "co": 4
        default: 100
        }
    }

    /// Grouped display order: Travel (4) -> Health & Protection (6) -> Home & Activity (4)
    private func indexSortOrder(_ type: String) -> Int {
        let ordered = [
            // 出行交通 (3 穿衣已置顶；太阳镜紧接下一排健康防护的紫外线与防晒)
            "15", "6", "2", "12",
            // 健康防护（紫外线、防晒前置，紧接出行交通的太阳镜）
            "5", "16", "9", "7", "8", "10",
            // 居家活动 (1 运动已置顶)
            "14", "11", "13", "4"
        ]
        return ordered.firstIndex(of: type) ?? (ordered.count + (Int(type) ?? 99))
    }

    private func shortIndexName(_ item: Weather.LifeIndex) -> String {
        switch item.type {
        case "10": "空气扩散"
        case "11": "空调"
        default: item.name.replacingOccurrences(of: "指数", with: "")
        }
    }

    private func indexSymbol(_ type: String) -> String {
        switch type {
        case "1": "figure.run"
        case "2": "car.fill"
        case "3": "tshirt.fill"
        case "4": "fish.fill"
        case "5": "sun.max.fill"
        case "6": "suitcase.fill"
        case "7": "allergens"
        case "8": "face.smiling"
        case "9": "cross.case.fill"
        case "10": "wind"
        case "11": "snowflake"
        case "12": "sunglasses.fill"
        case "13": "sparkles"
        case "14": "sun.dust.fill"
        case "15": "car.2.fill"
        case "16": "umbrella.fill"
        default: "info.circle"
        }
    }

    private func indexToneColor(_ item: Weather.LifeIndex, dark: Bool) -> Color {
        let orange = Color.rgb(dark ? 0xF4A067 : 0xB65016)
        let green = Color.rgb(dark ? 0x82D1A7 : 0x257956)
        let blue = Color.rgb(dark ? 0x75B4FF : 0x0A7AE6)
        if item.type == "11" {
            switch indexCategoryLabel(item) {
            case "开启制暖": return orange
            case "较少开启": return green
            case "长时开启", "部分开启", "开启制冷": return blue
            default: break
            }
        }
        let cat = item.category.filter { !$0.isWhitespace }
        // Match negated descriptions before their positive substrings. “不易” remains favorable.
        let unfavorable = ["不适", "不舒适", "不太适宜", "不太舒适", "欠舒适", "欠佳", "不利", "不宜"]
        if unfavorable.contains(where: { cat.contains($0) }) || cat.contains("极易") || cat.contains("强") || cat.contains("重") || cat.contains("冷") {
            return orange
        }
        if cat.contains("较易") || cat.contains("中等") || cat.contains("一般") || cat.contains("基本") {
            return Color.rgb(dark ? 0xE4C76E : 0x8C6B19)
        }
        if cat.contains("适宜") || cat.contains("舒适") || cat.contains("优") || cat.contains("良") || cat.contains("弱") || cat.contains("不易") || cat.contains("少发") {
            return green
        }
        return blue
    }
}

private func precipitationKindLabel(_ type: String?) -> String? {
    switch type?.lowercased() {
    case "rain": "降雨"
    case "snow": "降雪"
    case "ice": "冰雹"
    case "mixed": "雨夹雪"
    default: nil
    }
}


private struct WeatherPeriodCondition: View {
    let text: String
    let animates: Bool
    @ViewState private var visible = false

    var body: some View {
        let width = (text as NSString).size(withAttributes: [.font: NSFont.systemFont(ofSize: 12, weight: .medium)]).width
        ScrollingLine(text: text, label: Text(text).font(.system(size: 12, weight: .medium)),
                      textWidth: width, height: 18, scroll: animates && visible)
            .onScrollVisibilityChange(threshold: 0.1) { visible = $0 }
            .help(text)
    }
}
