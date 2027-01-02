import SwiftUI

@MainActor
enum WeatherGlyph {
    private static let atlas: CGImage? = {
        guard let url = Bundle.main.url(forResource: "weather-icons-clean", withExtension: "png"),
              let image = NSImage(contentsOf: url) else { return nil }
        return image.cgImage(forProposedRect: nil, context: nil, hints: nil)
    }()
    private static var atlasCells: [Int: NSImage] = [:]
    private static var fallbackImages: [String: NSImage] = [:]
    private static var centeredImages: [ObjectIdentifier: NSImage] = [:]

    private static func atlasImage(_ code: Int, day: Bool?) -> NSImage? {
        guard let atlas else { return nil }
        let index: Int = switch code {
        case 0, 1: day == false ? 1 : 0
        case 2: day == false ? 3 : 2
        case 3: 5
        case -1, 45, 48: 12
        case -2: 13
        case 56, 57, 66, 67: 10
        case 71, 73, 75, 77, 85, 86: 9
        case 95, 96, 99: 11
        case 65, 82: 7
        case 51...82: 6
        default: 4
        }
        if let cached = atlasCells[index] { return cached }
        let width = atlas.width / 4
        let height = atlas.height / 4
        let rect = CGRect(x: (index % 4) * width, y: (index / 4) * height, width: width, height: height)
        guard let bitmap = atlas.cropping(to: rect) else { return nil }
        let image = NSImage(cgImage: bitmap, size: NSSize(width: width, height: height))
        atlasCells[index] = image
        return image
    }

    static func image(_ code: Int, day: Bool? = nil) -> NSImage? {
        if let artwork = atlasImage(code, day: day) { return artwork }
        let filename: String = switch Weather.appearance(code, day: day).symbol {
        case "sun.max.fill": "sun"
        case "moon.stars.fill": "crescent_moon"
        case "cloud.sun.fill": "sun_behind_small_cloud"
        case "cloud.bolt.rain.fill": "cloud_with_lightning_and_rain"
        case "cloud.rain.fill": "cloud_with_rain"
        case "cloud.snow.fill": "cloud_with_snow"
        case "cloud.fog.fill": "fog"
        case "cloud.fill": "cloud"
        default: ""
        }
        if let cached = fallbackImages[filename] { return cached }
        guard !filename.isEmpty, let url = Bundle.main.url(forResource: filename, withExtension: "png", subdirectory: "Weather")
        else { return nil }
        let image = NSImage(contentsOf: url)
        fallbackImages[filename] = image
        return image
    }

    static func centered(_ original: NSImage) -> NSImage {
        let key = ObjectIdentifier(original)
        if let image = centeredImages[key] { return image }
        guard let bitmap = original.cgImage(forProposedRect: nil, context: nil, hints: nil) else { return original }
        let width = bitmap.width
        let height = bitmap.height
        let stride = width * 4
        guard let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                      bytesPerRow: stride, space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let pixels = context.data?.assumingMemoryBound(to: UInt8.self) else { return original }
        let canvas = CGRect(x: 0, y: 0, width: width, height: height)
        context.draw(bitmap, in: canvas)
        var left = width, top = height, right = -1, bottom = -1
        for y in 0..<height {
            for x in 0..<width where pixels[y * stride + x * 4 + 3] >= 16 {
                left = min(left, x)
                top = min(top, y)
                right = max(right, x)
                bottom = max(bottom, y)
            }
        }
        guard right >= left, bottom >= top else { return original }
        let visible = CGRect(x: left, y: top, width: right - left + 1, height: bottom - top + 1)
        guard let cropped = context.makeImage()?.cropping(to: visible) else { return original }
        context.clear(canvas)
        context.draw(cropped, in: CGRect(x: (canvas.width - visible.width) / 2, y: (canvas.height - visible.height) / 2,
                                        width: visible.width, height: visible.height))
        guard let centered = context.makeImage() else { return original }
        let image = NSImage(cgImage: centered, size: original.size)
        centeredImages[key] = image
        return image
    }
}

struct WeatherIcon: View {
    let code: Int
    var day: Bool? = nil
    let size: CGFloat
    var centersArtwork = false

    var body: some View {
        Group {
            if let original = WeatherGlyph.image(code, day: day) {
                Image(nsImage: centersArtwork ? WeatherGlyph.centered(original) : original).resizable().scaledToFit()
            } else {
                Image(systemName: Weather.appearance(code, day: day).symbol)
                    .symbolRenderingMode(.multicolor)
                    .font(.system(size: size * 0.75))
            }
        }
        .frame(width: size, height: size)
        .accessibilityLabel(Weather.appearance(code, day: day).name)
    }
}

@MainActor @Observable
final class WeatherFlyoutLayout {
    enum Phase { case quick, fadingQuick, expanding, revealingDetails, details }
    static let quickRadius: CGFloat = 16.5
    static let detailRadius: CGFloat = 21

    // The display link already interpolates the panel's frame in both directions.
    // Use that same progress for the rim, including an interrupted expansion.
    func cornerRadius(for size: CGSize) -> CGFloat {
        if returnStage == .revealingHover { return Self.quickRadius }
        if phase == .expanding || returnStage == .movingGlass {
            let quick = WeatherView.hoverSize
            let progress = detailSize.width > quick.width
                ? (size.width - quick.width) / (detailSize.width - quick.width)
                : (size.height - quick.height) / max(1, detailSize.height - quick.height)
            return Self.quickRadius + (Self.detailRadius - Self.quickRadius) * min(1, max(0, progress))
        }
        return phase == .quick || phase == .fadingQuick ? Self.quickRadius : Self.detailRadius
    }

    private struct WeakPlotPointer {
        weak var view: WeatherPlotPointer.TrackingView?
    }

    var phase: Phase = .quick
    var returnStage: FlyoutReturnStage?
    var detailSize = CGSize.zero
    var dataCenterAnchor: DataCenterAnchor?
    var showingDataCenter: Bool { dataCenterAnchor != nil }
    var isDismissing = false
    var hasMeasuredForecast = false
    @ObservationIgnored private var plotPointers: [WeakPlotPointer] = []

    func registerPlotPointer(_ view: WeatherPlotPointer.TrackingView) {
        plotPointers.removeAll { $0.view == nil || $0.view === view }
        plotPointers.append(WeakPlotPointer(view: view))
    }

    func unregisterPlotPointer(_ view: WeatherPlotPointer.TrackingView) {
        plotPointers.removeAll { $0.view == nil || $0.view === view }
    }

    func sampleRainPointer() {
        plotPointers.removeAll { $0.view == nil }
        for entry in plotPointers { entry.view?.samplePointer() }
    }
}

struct WeatherView: View {
    private struct CityScrollEdges: Equatable {
        var leading = false
        var trailing = false
    }
    // Leave a clear margin at the sides and foot so the glass can sit directly under the menu bar.
    nonisolated static let hoverSize = CGSize(width: 272 + 32, height: 104 + 16)

    @Bindable var model: WeatherModel
    let appearance: AppearanceModel
    let compact: Bool
    let width: CGFloat?
    let height: CGFloat?
    var flyout: WeatherFlyoutLayout? = nil
    var referenceDate: Date? = nil
    var measured: (CGFloat) -> Void = { _ in }
    var alertWindowChanged: (NSWindow?) -> Void = { _ in }
    var showSettings: () -> Void
    var quit: () -> Void
    @ViewState private var searching = false
    @ViewState private var showSources = false
    @ViewState private var cityScrollEdges = CityScrollEdges()
    @ViewState private var localDataCenterAnchor: DataCenterAnchor?
    @ViewState private var topHeaderHeight: CGFloat = 0
    @ViewState private var mainScrollHeight: CGFloat = 0
    @ViewState private var mainCanScroll = false
    @ViewState private var bottomBarHeight: CGFloat = 0
    @ViewState private var lastReportedHeight: CGFloat = 0
    private var dataCenterAnchor: DataCenterAnchor? {
        if let flyout { return flyout.dataCenterAnchor }
        return localDataCenterAnchor
    }

    private var showingDataCenter: Bool {
        dataCenterAnchor != nil
    }

    private func setDataCenterAnchor(_ anchor: DataCenterAnchor?) {
        let animation: Animation? = reduceMotion ? nil : .spring(response: 0.28, dampingFraction: 0.88)
        if anchor != nil {
            searching = false
            showSources = false
            alertWindowChanged(nil)
        }
        withAnimation(animation) {
            // Publish the destination and open the page in the same update.
            if let flyout { flyout.dataCenterAnchor = anchor }
            else { localDataCenterAnchor = anchor }
        }
    }

    private func reportMainDetailHeightIfNeeded(showsBottomBar: Bool) {
        guard !showingDataCenter, !holdsForecastSize, topHeaderHeight > 0, mainScrollHeight > 0 else { return }
        if model.weather != nil, let flyout, !flyout.hasMeasuredForecast { flyout.hasMeasuredForecast = true }
        let footer = showsBottomBar ? bottomBarHeight : 0
        let measuredHeight = topHeaderHeight + mainScrollHeight + footer + verticalInsets
        let minimum: CGFloat = model.weather != nil && model.showsDetail(.dataCenter) ? 420 : 0
        let target = max(measuredHeight, minimum)
        if abs(target - lastReportedHeight) >= 1.5 {
            lastReportedHeight = target
            measured(target)
        }
    }

    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        GeometryReader { geometry in
            let phase = flyout?.phase
            let returnStage = flyout?.returnStage
            let size = geometry.size
            let detailSize = phase == .details ? size : (flyout?.detailSize ?? size)
            let innerSize = inner(size)
            let innerDetailSize = inner(detailSize)
            let detailsVisible = phase == nil || phase == .revealingDetails || phase == .details
            ZStack {
                if returnStage == .revealingHover || returnStage != .movingGlass &&
                    (phase == .quick || phase == .fadingQuick || (phase == nil && compact)) {
                    hoverBody
                        .frame(width: innerSize.width, height: innerSize.height)
                        .opacity(returnStage == .revealingHover || (returnStage == nil && phase != .fadingQuick) ? 1 : 0)
                        .accessibilityHidden(phase == .fadingQuick && returnStage != .revealingHover)
                        .transition(returnStage == .revealingHover ? .opacity : .identity)
                }
                if returnStage != .movingGlass && returnStage != .revealingHover &&
                    phase != .quick && phase != .expanding && (phase != nil || !compact) {
                    detailBody
                        .frame(width: innerDetailSize.width, height: innerDetailSize.height)
                        .opacity(detailsVisible && returnStage == nil ? 1 : 0)
                        .allowsHitTesting(returnStage == nil && (phase == nil || phase == .details))
                        .accessibilityHidden(returnStage != nil || !(phase == nil || phase == .details))
                        .transition(phase == .revealingDetails ? .opacity : .identity)
                }
            }
            .frame(width: innerSize.width, height: innerSize.height)
            .modifier(FlyoutChrome(appearance: appearance, hasShadow: false, topInset: topInset,
                                   cornerRadius: flyout?.cornerRadius(for: size)
                                       ?? (compact ? WeatherFlyoutLayout.quickRadius : WeatherFlyoutLayout.detailRadius)))
        }
        .frame(width: width, height: height, alignment: .top)
        .onChange(of: flyout?.isDismissing == true) { _, dismissing in
            if dismissing { resetDetailOverlays() }
        }
        .onChange(of: flyout?.returnStage) { _, stage in
            if stage == .movingGlass { resetDetailOverlays() }
        }
    }

    private func resetDetailOverlays() {
        searching = false
        showSources = false
    }

    private var topInset: CGFloat { flyout == nil ? FlyoutChrome.inset : 0 }
    private var verticalInsets: CGFloat { FlyoutChrome.inset + topInset }

    private func inner(_ size: CGSize) -> CGSize {
        CGSize(width: max(1, size.width - 2 * FlyoutChrome.inset), height: max(1, size.height - verticalInsets))
    }

    private var needsCity: Bool { model.city == nil && model.weather == nil }
    private var holdsForecastSize: Bool {
        model.city != nil && model.weather == nil && flyout?.hasMeasuredForecast == true
    }

    private var detailBody: some View {
        let entryAnchor = needsCity ? nil : dataCenterAnchor
        let inDataCenter = entryAnchor != nil
        let showsBottomBar = !inDataCenter && (model.weather != nil || holdsForecastSize) &&
            WeatherDetailItem.readings.contains(where: model.showsDetail)

        return VStack(spacing: 0) {
            // Shared pinned top bar: identical chrome across Weather Detail and Data Center.
            VStack(alignment: .leading, spacing: 8) {
                header(inDataCenter: inDataCenter)
                if searching || (model.city == nil && !needsCity) {
                    WeatherCitySearch(model: model, autofocus: flyout == nil ||
                        (flyout?.phase == .details && flyout?.returnStage == nil),
                        resultsHeightLimit: min(200, max(54, (flyout?.detailSize.height ?? 560) * 0.36))) { city in
                        model.saveAndSelect(city)
                        searching = false
                    }
                }
            }
            .padding(.horizontal, 22)
            .padding(.top, 16)
            .padding(.bottom, 6)
            .onGeometryChange(for: CGFloat.self, of: { $0.size.height }) { h in
                topHeaderHeight = h
                reportMainDetailHeightIfNeeded(showsBottomBar: showsBottomBar)
            }

            // Conditional switch inside clipped ZStack:
            // slides horizontally between Weather Detail (with bottom bar) and full-height Data Center,
            // automatically closes any open native alert NSPopover, and isolates hidden AX controls.
            ZStack {
                if let entryAnchor {
                    Group {
                        if let weather = model.weather {
                            WeatherDataCenterView(model: model, weather: weather, appearance: appearance,
                                                  flyout: flyout, now: now,
                                                  initialAnchor: entryAnchor,
                                                  followsClock: referenceDate == nil)
                        } else {
                            dataCenterUnavailable
                        }
                    }
                    .transition(reduceMotion ? .identity : .move(edge: .trailing).combined(with: .opacity))
                } else {
                    standardDetailBody(showsBottomBar: showsBottomBar)
                        .transition(reduceMotion || holdsForecastSize ? .identity : .move(edge: .leading).combined(with: .opacity))
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .clipped()
        }
        .overlay(alignment: .bottomTrailing) {
            if inDataCenter || (model.weather != nil && model.showsDetail(.dataCenter)) {
                // Single stationary button: stays pinned at exact (trailing: 22, bottom: 19)
                // and morphs smoothly in-place between Entry and Translucent Floating Return while pages slide!
                WeatherDataCenterToggleButton(isReturn: inDataCenter, appearance: appearance) {
                    setDataCenterAnchor(inDataCenter ? nil : .trend)
                }
                .padding(.trailing, 22)
                .padding(.bottom, WeatherDataCenterToggleButton.bottomInset)
            }
        }
        .background(alignment: .topLeading) {
            if let weather = model.weather, !needsCity, model.showsDetail(.current) {
                Color.clear
                    .frame(width: 68, height: 68)
                    .background { weatherGlow(weather, expanded: true).offset(x: 64, y: 13) }
                    .offset(x: 22, y: 67)
                    .opacity(inDataCenter ? 0.32 : 1)
                    .animation(reduceMotion ? nil : .easeInOut(duration: 0.26), value: inDataCenter)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
            }
        }
        .onChange(of: needsCity) { _, empty in
            if empty, showingDataCenter { setDataCenterAnchor(nil) }
        }
        .onChange(of: showingDataCenter) { _, open in
            if open { alertWindowChanged(nil) }
        }
    }

    private var dataCenterUnavailable: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("气象详情").font(.headline)
            if model.loading {
                Label("正在获取当前城市的气象数据…", systemImage: "clock")
                    .font(.caption).foregroundStyle(.secondary)
            } else {
                InlineNoticeBanner(kind: .warning, message: model.error ?? "暂无当前城市的气象数据。",
                                   actionTitle: "重试", action: model.refresh)
            }
            Spacer(minLength: WeatherDataCenterToggleButton.scrollClearance)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .padding(.horizontal, 22)
        .padding(.top, 10)
    }

    private func standardDetailBody(showsBottomBar: Bool) -> some View {
        let holding = holdsForecastSize
        return VStack(spacing: 0) {
            ScrollView {
                VStack(alignment: .leading, spacing: 8) {
                    if needsCity { citySetup }
                    if let message = model.locationError {
                        InlineNoticeBanner(kind: .warning, message: message, actionTitle: model.locating ? nil : "重试",
                                           action: model.locate)
                    } else if model.weather == nil, let message = model.error {
                        InlineNoticeBanner(kind: .error, message: message,
                                           actionTitle: model.city != nil && !model.loading ? "重试" : nil,
                                           action: model.refresh)
                    }
                    if let weather = model.weather {
                        if let date = WeatherAPI.date(weather.updated), now.timeIntervalSince(date) > 7200 {
                            Label("显示上次保存的天气，请刷新。", systemImage: "clock.badge.exclamationmark")
                                .font(.caption).foregroundStyle(.secondary)
                        }
                        forecastDetails(weather)
                    } else if model.loading {
                        if holding { loadingForecast }
                        else { ProgressView("正在更新天气…").frame(maxWidth: .infinity).padding(.vertical, 36) }
                    }
                }
                .padding(.horizontal, 22)
                .padding(.top, 2)
                .padding(.bottom, showsBottomBar ? 8 : 16)
                .frame(maxWidth: .infinity, alignment: .leading)
                .onGeometryChange(for: CGFloat?.self, of: { holding ? nil : $0.size.height }) { value in
                    guard let value else { return }
                    mainScrollHeight = value
                    reportMainDetailHeightIfNeeded(showsBottomBar: showsBottomBar)
                }
            }
            .scrollIndicators(.never, axes: .vertical)
            .scrollBounceBehavior(.basedOnSize, axes: .vertical)
            .scrollDisabled(holding || !mainCanScroll)
            .onScrollGeometryChange(for: Bool.self) { geometry in
                let insets = geometry.contentInsets
                return geometry.contentSize.height + insets.top + insets.bottom > geometry.containerSize.height + 1
            } action: { _, canScroll in
                mainCanScroll = canScroll
            }

            if showsBottomBar {
                VStack(spacing: 0) {
                    Rectangle().fill(Color.secondary.opacity(0.14)).frame(height: 1)
                        .padding(.horizontal, 22)
                    HStack(alignment: .center, spacing: 10) {
                        if let weather = model.weather {
                            conditions(weather)
                        } else {
                            let columns = WeatherDetailItem.readings.filter { $0 != .dataCenter && model.showsDetail($0) }
                            ForEach(columns, id: \.self) { _ in
                                VStack(spacing: 8) {
                                    loadingBar(width: 36, height: 7)
                                    loadingBar(width: 26, height: 12)
                                }.frame(maxWidth: .infinity)
                            }
                            .opacity(model.loading ? 1 : 0)
                            .accessibilityHidden(true)
                        }
                        if model.showsDetail(.dataCenter) {
                            // Reserves exact 48×46pt slot for the stationary morphing toggle button overlay.
                            Color.clear
                                .frame(width: WeatherDataCenterToggleButton.fixedWidth,
                                       height: WeatherDataCenterToggleButton.fixedHeight)
                                .accessibilityHidden(true)
                        }
                    }
                    .frame(minHeight: 52)
                    .padding(.horizontal, 22)
                    .padding(.top, 11)
                    .padding(.bottom, 16)
                }
                .onGeometryChange(for: CGFloat.self, of: { $0.size.height }) { h in
                    bottomBarHeight = h
                    reportMainDetailHeightIfNeeded(showsBottomBar: showsBottomBar)
                }
            }
        }
    }

    private func loadingBar(width: CGFloat? = nil, height: CGFloat = 8) -> some View {
        Capsule().fill(.primary.opacity(0.08)).frame(width: width, height: height)
    }

    private var loadingForecast: some View {
        VStack(alignment: .leading, spacing: 12) {
            if model.showsDetail(.current) {
                HStack(spacing: 14) {
                    Image(systemName: "cloud")
                        .font(.system(size: 34, weight: .light)).foregroundStyle(.secondary.opacity(0.55))
                        .frame(width: 68, height: 68)
                    loadingBar(width: 88, height: 30)
                    VStack(alignment: .leading, spacing: 9) {
                        loadingBar(width: 44, height: 12)
                        loadingBar(width: 110)
                    }
                }
            }
            if model.showsDetail(.precipitation) {
                RoundedRectangle(cornerRadius: 8).fill(.primary.opacity(0.04))
                    .frame(height: 94)
                    .overlay(alignment: .leading) {
                        VStack(alignment: .leading, spacing: 10) {
                            loadingBar(width: 112, height: 12)
                            loadingBar(width: 70)
                        }.padding(.leading, 14)
                    }
            }
            if model.showsDetail(.hourly) {
                section {
                    loadingBar(width: 96, height: 12).padding(.top, 5)
                    HStack(spacing: 0) {
                        ForEach(0..<8) { _ in
                            VStack(spacing: 7) {
                                Circle().fill(.primary.opacity(0.065)).frame(width: 22, height: 22)
                                loadingBar(width: 24, height: 6)
                            }.frame(maxWidth: .infinity)
                        }
                    }.padding(.vertical, 27)
                }
            }
            if model.showsDetail(.daily) {
                section {
                    loadingBar(width: 96, height: 12).padding(.top, 5)
                    ForEach(0..<5) { _ in
                        HStack(spacing: 18) {
                            loadingBar(width: 58)
                            loadingBar(height: 5)
                            loadingBar(width: 21)
                        }.frame(height: 25)
                    }
                }
            }
        }
        .padding(.top, 8)
        .accessibilityHidden(true)
        .allowsHitTesting(false)
    }

    private var citySetup: some View {
        HStack(alignment: .top, spacing: 13) {
            WeatherIcon(code: 2, day: true, size: 38, centersArtwork: true)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 7) {
                Text("设置天气地点").font(.system(size: 13, weight: .semibold))
                    .accessibilityAddTraits(.isHeader)
                Text("使用当前位置，或搜索想查看天气的城市。")
                    .font(.system(size: 11)).foregroundStyle(.secondary)
                HStack(spacing: 8) {
                    Button(model.locating ? "正在定位…" : "使用当前位置", systemImage: "location") { model.locate() }
                        .buttonStyle(.glassProminent)
                        .disabled(model.locating)
                    Button(searching ? "收起搜索" : "搜索城市", systemImage: "magnifyingglass") { searching.toggle() }
                        .buttonStyle(.glass)
                }.controlSize(.small)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(13)
        .background(.primary.opacity(0.045), in: .rect(cornerRadius: 12))
        .overlay {
            RoundedRectangle(cornerRadius: 12).strokeBorder(.primary.opacity(0.08), lineWidth: 0.5)
                .allowsHitTesting(false).accessibilityHidden(true)
        }
    }

    @ViewBuilder
    private func forecastDetails(_ weather: Weather) -> some View {
        let details = temperatureDetails(weather)
        if model.showsDetail(.current) {
            current(weather, temperatureDetails: details)
        } else {
            weatherAlerts(weather)
            if let details { temperatureDetailLabel(details) }
        }
        if model.showsDetail(.precipitation) {
            WeatherNearTermChart(series: weather.shortTermPrecipitation, now: now, appearance: appearance, flyout: flyout)
        }
        let showsHours = model.showsDetail(.hourly) && !weather.hours.isEmpty
        let dayCount = model.showsDetail(.daily) ? min(5, weather.days.count) : 0
        // The two headings, first day and bottom edge each get 2 of the default 20 pt.
        // Each of the four gaps between days gets 3 pt. Unused space stays in the hourly plot.
        let freedHeight = showsHours ? hourlyTemperatureLineHeight : 0
        let inset = freedHeight * 0.10
        let extraGap = freedHeight * 0.15
        if showsHours {
            let dailySpace = dayCount > 0 ? 3 * inset + CGFloat(dayCount - 1) * extraGap : 0
            let plotSpace = max(0, freedHeight - inset - dailySpace)
            section(headingInset: inset) { hourly(weather, plotPadding: plotSpace / 2) }
        }
        if dayCount > 0 {
            section(headingInset: inset) {
                daily(weather, edgeInset: inset, extraRowSpacing: extraGap)
            }
        }
    }

    // Match the former 13 pt temperature line and 3 pt stack spacing for the selected font.
    private var hourlyTemperatureLineHeight: CGFloat {
        let font = appearance.fontFamily(forChinese: false).flatMap {
            NSFontManager.shared.font(withFamily: $0, traits: [], weight: 5, size: 13)
        } ?? NSFont.systemFont(ofSize: 13)
        let lineHeight = ("0°" as NSString).size(withAttributes: [.font: font]).height
        return lineHeight + 3
    }

    @ViewBuilder
    private func weatherAlerts(_ weather: Weather) -> some View {
        if model.showsDetail(.alerts), weather.alerts?.isEmpty == false {
            if let referenceDate {
                weatherAlerts(weather, at: referenceDate)
            } else {
                TimelineView(.everyMinute) { context in weatherAlerts(weather, at: context.date) }
            }
        }
    }

    @ViewBuilder
    private func weatherAlerts(_ weather: Weather, at date: Date) -> some View {
        let groups = weather.currentAlertGroups(at: date)
        if !groups.isEmpty {
            let ordered = groups.filter { $0.event != "海上大风" } + groups.filter { $0.event == "海上大风" }
            WeatherAlertBadges(groups: ordered, allowsPopover: flyout?.isDismissing != true && flyout?.returnStage == nil,
                               windowChanged: alertWindowChanged)
        }
    }

    private var now: Date { referenceDate ?? .now }

    private var hoverBody: some View {
        Group {
            if let weather = model.weather {
                hoverSummary(weather)
            } else {
                VStack(spacing: 8) {
                    Text(model.city?.name ?? "Barbarbar 天气").font(.headline)
                    Text(model.error ?? (model.loading ? "正在更新天气…" : "点击选择城市"))
                        .foregroundStyle(.secondary)
                }
            }
        }
        .padding(.horizontal, 14).padding(.vertical, 10)
    }

    private var accent: Color { Color.accentColor }

    private func hoverLabel(_ text: String) -> Text {
        appearance.styledText(text, size: 12, weight: .regular)
    }

    private func hoverSummary(_ weather: Weather) -> some View {
        let condition = Weather.appearance(weather.code, day: weather.isDay)
        return HStack(spacing: 13) {
            VStack(spacing: 4) {
                hoverLabel(model.city?.name ?? "天气")
                    .lineLimit(1).minimumScaleFactor(0.85)
                HStack(spacing: 4) {
                    WeatherIcon(code: weather.code, day: weather.isDay, size: 27, centersArtwork: true)
                    appearance.styledText(degrees(weather.temperature) + (model.fahrenheit ? "F" : "C"),
                                          size: 23, weight: .regular)
                        .monospacedDigit().lineLimit(1).minimumScaleFactor(0.72)
                }.frame(height: 28)
                hoverLabel(weather.conditionText ?? condition.name)
                    .foregroundStyle(.secondary).lineLimit(1).minimumScaleFactor(0.92)
            }
            .frame(width: 90)
            .background { weatherGlow(weather) }
            VStack(spacing: 0) {
                let feelsLike = model.fahrenheit ? weather.feelsLike * 1.8 + 32 : weather.feelsLike
                hoverReading("体感温度", abs(feelsLike) < 0.5 ? 0 : feelsLike, unit: "°", symbol: "thermometer.medium",
                             accessibilityUnit: model.fahrenheit ? "℉" : "℃")
                hoverReading("临近降水", weather.rain, unit: "%", symbol: "cloud.rain")
                hoverReading("空气质量", Weather.nonnegativeReading(weather.aqi), unit: "", symbol: "leaf",
                             stateDot: aqiStateDot(weather.aqi), state: airCategory(weather))
            }
            .padding(.leading, 13)
            .overlay(alignment: .leading) { Rectangle().fill(.primary.opacity(0.12)).frame(width: 1) }
        }
    }

    private func hoverReading(_ label: String, _ value: Double?, unit: String, symbol: String,
                              accessibilityUnit: String? = nil,
                              stateDot: (fill: Color, light: Color)? = nil, state: String? = nil) -> some View {
        let reading = value.map { decimal($0).replacingOccurrences(of: "-", with: "−") } ?? "—"
        let suffix = value == nil ? "" : unit
        let degreeSize: CGFloat = 13
        let unitGlyph = stateDot == nil ? suffix : "%"
        return HStack(spacing: 2) {
            HStack(spacing: 5) {
                Image(systemName: symbol)
                    .symbolRenderingMode(.monochrome)
                    .font(.system(size: 11, weight: .light))
                    .foregroundStyle(accent)
                    .frame(width: 12, height: 12)
                hoverLabel(label).foregroundStyle(.secondary).fixedSize()
            }.frame(width: 66, alignment: .leading)
            HStack(alignment: .firstTextBaseline, spacing: 2) {
                appearance.styledText(reading, size: 17, weight: .regular)
                    .monospacedDigit().lineLimit(1).minimumScaleFactor(0.8)
                    .frame(maxWidth: .infinity, alignment: .trailing)
                appearance.styledText(unitGlyph, size: suffix == "°" ? degreeSize : 11.5, weight: .medium)
                    .foregroundStyle(.secondary.opacity(colorScheme == .dark ? 0.76 : 0.84))
                    .lineLimit(1).minimumScaleFactor(0.85)
                    .opacity(stateDot == nil ? 1 : 0)
                    .overlay(alignment: .leading) {
                        if let stateDot {
                            // Keep the percent sign's vertical alignment and use the degree sign's width.
                            appearance.styledText("°", size: degreeSize, weight: .medium)
                                .lineLimit(1).minimumScaleFactor(0.85)
                                .hidden()
                                .overlay {
                                    Circle().fill(stateDot.fill).frame(width: 5, height: 5)
                                        .shadow(color: stateDot.light, radius: 1.25)
                                        .offset(y: -0.5)
                                }
                        }
                    }
                    .frame(width: 13, alignment: .leading)
            }
        }.frame(height: 23)
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(label)
            .accessibilityValue(value == nil ? "暂无数据" : reading + (accessibilityUnit ?? suffix) + (state.map { "，" + $0 } ?? ""))
    }

    private func header(inDataCenter: Bool) -> some View {
        VStack(alignment: .leading, spacing: 5) {
            HStack(spacing: 7) {
                if needsCity {
                    Text("天气").font(.system(size: 15, weight: .semibold))
                        .accessibilityAddTraits(.isHeader)
                    Spacer(minLength: 0)
                } else {
                    citySwitcher.frame(height: 28)
                    refreshButton(inDataCenter: inDataCenter)
                }
                Menu {
                    Button("选择城市") { searching.toggle() }
                    if let city = model.city {
                        Button(model.isFavorite(city) ? "从收藏移除" : "收藏当前城市") {
                            model.toggleFavorite(city)
                        }.disabled(!model.isFavorite(city) && model.favorites.count >= WeatherModel.favoriteLimit)
                    }
                    Button("设置…", action: showSettings)
                    Divider()
                    Button("退出 Barbarbar", action: quit)
                } label: {
                    Image(systemName: "ellipsis").font(.system(size: 14, weight: .semibold)).frame(width: 25, height: 25)
                }
                .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize().accessibilityLabel("更多选项")
            }
            let updating = model.loading || (inDataCenter && model.loadingExtended)
            let status = weatherStatus(updating: updating)
            if model.weather != nil || !status.isEmpty {
                HStack(alignment: .firstTextBaseline, spacing: 0) {
                    if let weather = model.weather {
                        sourceLabel(weather)
                    }
                    if !status.isEmpty {
                        Text(model.weather == nil ? status : "·" + status)
                    }
                    if !updating, model.weather != nil, let message = model.error {
                        Text("·").accessibilityHidden(true)
                        Text("更新失败")
                            .foregroundStyle(.red)
                            .fixedSize(horizontal: true, vertical: false)
                            .help(message)
                    }
                }
                .font(.caption2).foregroundStyle(.secondary).lineLimit(1)
                .frame(maxWidth: .infinity, alignment: .trailing)
            }
        }
    }

    private func refreshButton(inDataCenter: Bool) -> some View {
        let busy = model.loading || (inDataCenter && model.loadingExtended)
        let refreshesExtended = inDataCenter && model.weather != nil && model.canLoadExtended
        return Button {
            if refreshesExtended {
                // One unified extended request refreshes both base weather and extended modules together.
                model.loadExtendedIfNeeded(force: true)
            } else {
                model.refresh()
            }
        } label: {
            Group {
                if busy && (model.weather != nil || holdsForecastSize) && !reduceMotion {
                    ProgressView().controlSize(.mini).accessibilityHidden(true)
                } else {
                    Image(systemName: "arrow.clockwise").font(.system(size: 13, weight: .medium))
                }
            }.frame(width: 25, height: 25).contentShape(Rectangle())
        }.buttonStyle(GlassIconButtonStyle())
            .help(refreshesExtended ? "更新全部气象数据" : "更新天气")
            .accessibilityLabel(busy ? "正在更新天气" : "更新天气")
            .disabled(model.city == nil || busy)
    }

    @ViewBuilder
    private func sourceLabel(_ weather: Weather) -> some View {
        let notes = ((weather.attributions ?? []) + (weather.providerNote ?? []))
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.isEmpty }
        let pricingNote = weather.pricing?.note?.trimmingCharacters(in: .whitespacesAndNewlines)
        if notes.isEmpty && (pricingNote?.isEmpty ?? true) {
            Text(weather.source).fixedSize()
        } else {
            Button(weather.source) { showSources.toggle() }
                .buttonStyle(.plain).fixedSize().help("数据来源")
                .popover(isPresented: $showSources) {
                    VStack(alignment: .leading, spacing: 7) {
                        Text(weather.source).font(.headline)
                        ForEach(Array(notes.enumerated()), id: \.offset) { _, line in
                            Text(line).font(.caption).foregroundStyle(.secondary)
                        }
                        if let pricingNote, !pricingNote.isEmpty {
                            if !notes.isEmpty { Divider() }
                            Text(pricingNote).font(.caption).foregroundStyle(.secondary)
                        }
                    }.padding(16).frame(maxWidth: 300, alignment: .leading)
                }
                .onDisappear { showSources = false }
        }
    }

    private func weatherStatus(updating: Bool) -> String {
        if updating { return "正在更新…" }
        guard let weather = model.weather else { return model.error == nil ? "" : "更新失败" }
        if let updated = WeatherAPI.date(weather.updated) {
            let timeFormat = Date.VerbatimFormatStyle(
                format: "\(hour: .twoDigits(clock: .twentyFourHour, hourCycle: .zeroBased)):\(minute: .twoDigits)",
                timeZone: .current,
                calendar: .current
            )
            return "上次更新" + (referenceDate == nil ? updated.formatted(timeFormat) : "12:00")
        }
        return ""
    }

    private func section<Content: View>(headingInset: CGFloat = 0, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 5 + headingInset) {
            Rectangle().fill(Color.secondary.opacity(0.14)).frame(height: 1)
            content()
        }
    }

    private func iconButton(_ symbol: String, _ label: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol).font(.system(size: 13, weight: .medium)).frame(width: 25, height: 25)
                .contentShape(Rectangle())
        }.buttonStyle(GlassIconButtonStyle()).help(label).accessibilityLabel(label)
    }

    private var citySwitcher: some View {
        let current = model.usingLocation ? [] : [model.city].compactMap { $0 }
        let cities = (model.favorites + current).uniqued()
        return ViewThatFits(in: .horizontal) {
            HStack(spacing: 6) {
                cityChoices(cities)
                addCityButton
            }.fixedSize(horizontal: true, vertical: false)
            HStack(spacing: 6) {
                ScrollView(.horizontal) {
                    HStack(spacing: 6) { cityChoices(cities) }
                        .nativeOverlayScrollIndicator()
                }.scrollIndicators(.never, axes: .horizontal)
                    .onScrollGeometryChange(for: CityScrollEdges.self) { geometry in
                        CityScrollEdges(leading: geometry.visibleRect.minX > 1,
                                        trailing: geometry.visibleRect.maxX < geometry.contentSize.width - 1)
                    } action: { _, edges in cityScrollEdges = edges }
                    .mask {
                        HStack(spacing: 0) {
                            if cityScrollEdges.leading {
                                LinearGradient(colors: [.clear, .white], startPoint: .leading, endPoint: .trailing).frame(width: 9)
                            }
                            Color.white
                            if cityScrollEdges.trailing {
                                LinearGradient(colors: [.white, .clear], startPoint: .leading, endPoint: .trailing).frame(width: 9)
                            }
                        }
                    }
                addCityButton
            }
        }.frame(maxWidth: .infinity, alignment: .leading)
    }

    private var addCityButton: some View {
        iconButton("plus", "添加城市") { searching.toggle() }
    }

    private func cityGlass(_ label: some View, selected: Bool) -> some View {
        let dark = colorScheme == .dark
        return label
            .background(.white.opacity(dark ? 0.10 : 0.24), in: Capsule())
            .glassEffect(selected ? .regular.tint(accent.opacity(dark ? 0.30 : 0.23)) : .regular, in: Capsule())
    }

    @ViewBuilder
    private func cityChoices(_ cities: [City]) -> some View {
        Button { model.locate() } label: {
            let label = HStack(spacing: 5) {
                if model.locating {
                    ProgressView().controlSize(.mini).frame(width: 12, height: 12)
                } else {
                    Image(systemName: model.usingLocation ? "location.circle" : "location")
                }
                if let city = model.locatedCity { Text(city.name) }
            }.font(.system(size: 12))
            .padding(.horizontal, model.locatedCity == nil ? 0 : 9)
            .frame(minWidth: 28, minHeight: 28)
            cityGlass(label, selected: model.usingLocation)
        }.buttonStyle(GlassPillButtonStyle()).disabled(model.locating)
            .help("定位当前位置").accessibilityLabel(model.locating ? "正在定位" : "定位当前位置")
        ForEach(cities) { city in
            Button { model.select(city) } label: {
                let label = Text(city.name).font(.system(size: 12)).padding(.horizontal, 10).frame(height: 28)
                cityGlass(label, selected: !model.usingLocation && model.city?.id == city.id)
            }
            .buttonStyle(GlassPillButtonStyle())
            .contextMenu {
                if model.isFavorite(city) {
                    Button("移除已保存城市") { model.removeFavorite(city) }
                }
            }
        }
    }

    private func current(_ weather: Weather, temperatureDetails: Text?) -> some View {
        let condition = Weather.appearance(weather.code, day: weather.isDay)
        return HStack(spacing: 12) {
            WeatherIcon(code: weather.code, day: weather.isDay, size: 68, centersArtwork: true)
                .offset(y: -3)
            appearance.styledText(degrees(weather.temperature) + (model.fahrenheit ? "F" : "C"), size: 52, weight: .light)
                .fixedSize().accessibilityLabel("实况温度 " + degrees(weather.temperature))
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 4) {
                    appearance.styledText(weather.conditionText ?? condition.name, size: 20, weight: .medium)
                        .lineLimit(1).layoutPriority(1)
                    weatherAlerts(weather)
                }
                if let temperatureDetails { temperatureDetailLabel(temperatureDetails) }
            }
            Spacer(minLength: 0)
        }
    }

    private func temperatureDetails(_ weather: Weather) -> Text? {
        var details = AttributedString()
        func append(_ value: String, color: Color = .secondary) {
            var text = appearance.styledTextContent(value, size: 12)
            text.foregroundColor = color
            details += text
        }
        if model.showsDetail(.temperatureRange), let today = weather.days.first {
            append("最低 ")
            append(degrees(today.min), color: .primary)
            append("  最高 ")
            append(degrees(today.max), color: .primary)
        }
        if model.showsDetail(.feelsLike) {
            if !details.characters.isEmpty {
                var gap = AttributedString("\u{2002}")
                gap.font = .system(size: 10)
                gap.foregroundColor = .secondary
                details += gap
                append("·")
                details += gap
            }
            append("体感 ")
            append(degrees(weather.feelsLike), color: .primary)
        }
        return details.characters.isEmpty ? nil : Text(details)
    }

    private func temperatureDetailLabel(_ text: Text) -> some View {
        text.lineLimit(1).minimumScaleFactor(0.76)
    }

    private func weatherGlow(_ weather: Weather, expanded: Bool = false) -> some View {
        let tones = WeatherLight.colors(code: weather.code, day: weather.isDay, saturation: model.capsuleTintSaturation)
        let opacity = expanded ? (colorScheme == .dark ? 0.47 : 0.34) : (colorScheme == .dark ? 0.29 : 0.18)
        let strength = opacity * model.tintScale
        let moving = strength > 0 && expanded && model.capsuleGlow && appearance.animation && !reduceMotion
        let field = expanded ? CGSize(width: 334, height: 244) : CGSize(width: 194, height: 190)
        return TimelineView(.animation(minimumInterval: 1 / 24, paused: !moving)) { context in
            let phase = context.date.timeIntervalSinceReferenceDate * 2 * .pi / 11
            let sweep = moving ? sin(phase) * 0.11 : 0
            let drift = moving ? cos(phase) * 0.08 : 0
            ZStack {
                glowSpot(tones.1, strength: strength * (expanded ? 0.72 : 0.58),
                         startRadius: 2, endRadius: expanded ? 152 : 89)
                    .offset(x: field.width * ((expanded ? 0.61 : 0.54) + sweep - 0.5),
                            y: field.height * (0.49 - drift - 0.5))
                glowSpot(tones.0, strength: strength, startRadius: 3, endRadius: expanded ? 124 : 72)
                    .offset(x: field.width * ((expanded ? 0.31 : 0.50) + sweep * 0.5 - 0.5),
                            y: field.height * drift)
            }
        }
        .allowsHitTesting(false)
    }

    private func glowSpot(_ color: Color, strength: Double, startRadius: CGFloat, endRadius: CGFloat) -> some View {
        // The gradient reaches zero opacity within its own frame as the spot moves.
        RadialGradient(colors: [color.opacity(strength), color.opacity(0)], center: .center,
                       startRadius: startRadius, endRadius: endRadius)
            .frame(width: endRadius * 2, height: endRadius * 2)
    }

    private func aqiStateDot(_ value: Double?) -> (fill: Color, light: Color)? {
        guard let value, value.isFinite, value >= 0 else { return nil }
        let dark = colorScheme == .dark
        if value > 300 {
            return (.black, dark ? .white.opacity(0.64) : .black.opacity(0.18))
        }
        return (AirQualityStyle(value, dark: dark).tint, .clear)
    }

    private func airCategory(_ weather: Weather) -> String? {
        guard let value = weather.aqi, value.isFinite, value >= 0 else { return nil }
        return weather.aqiCaption
    }

    private func ultravioletCategory(_ value: Double?) -> String? {
        guard let value, value.isFinite, value >= 0 else { return nil }
        let labels = ["弱", "中等", "强", "很强", "极强"]
        return labels[[3.0, 6, 8, 11].firstIndex { value < $0 } ?? 4]
    }

    private func temperatureCurve(_ points: [CGPoint]) -> Path {
        var curve = Path()
        guard let first = points.first else { return curve }
        curve.move(to: first)
        guard points.count > 1 else { return curve }

        // The chart spaces all displayed hours evenly. A harmonic mean keeps
        // the shared tangent moving on a trend and flat at a true turning point.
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

    private func hourly(_ weather: Weather, plotPadding: CGFloat) -> some View {
        let (hours, representsNow) = weather.displayedHours(at: now, cityTimeZone: model.city?.timezone)
        let count = min(8, hours.count)
        let entries = (0..<count).map { index in
            hours[count == 1 ? 0 : Int((Double(index) * Double(hours.count - 1) / Double(count - 1)).rounded())]
        }
        let low = entries.map(\.temperature).min() ?? 0
        let span = max(3, (entries.map(\.temperature).max() ?? 0) - low)
        return VStack(alignment: .leading, spacing: 5) {
            Text("未来 24 小时").font(.system(size: 16, weight: .medium))
            Canvas { context, size in
                guard !entries.isEmpty else { return }
                let column = size.width / CGFloat(entries.count)
                let points = entries.enumerated().map { index, hour in
                    CGPoint(x: column * (Double(index) + 0.5), y: 48 - (hour.temperature - low) / span * 25)
                }
                let curve = temperatureCurve(points)
                if let end = points.last, points.count > 1 {
                    var area = curve
                    area.addLine(to: CGPoint(x: end.x, y: size.height))
                    area.addLine(to: CGPoint(x: points[0].x, y: size.height))
                    area.closeSubpath()
                    let warm = WeatherTemperaturePalette.color(at: 1)
                    context.fill(area, with: .linearGradient(Gradient(colors: [warm.opacity(0.18), warm.opacity(0)]),
                                                             startPoint: .zero, endPoint: CGPoint(x: 0, y: size.height)))
                    context.stroke(curve, with: .linearGradient(WeatherTemperaturePalette.gradient,
                                                                 startPoint: CGPoint(x: 0, y: 48), endPoint: CGPoint(x: 0, y: 23)),
                                   style: StrokeStyle(lineWidth: 1.8, lineCap: .round))
                }
                for (index, pair) in zip(points, entries).enumerated() {
                    let (point, hour) = pair
                    let isCurrent = representsNow && index == 0
                    let dot = Path(ellipseIn: CGRect(x: point.x - 2.5, y: point.y - 2.5, width: 5, height: 5))
                    let pointColor = WeatherTemperaturePalette.color(at: (hour.temperature - low) / span)
                    let center = isCurrent ? pointColor : Color(white: colorScheme == .dark ? 0.22 : 0.96)
                    context.fill(dot, with: .color(center))
                    context.stroke(dot, with: .color(pointColor), lineWidth: 1.25)
                    context.draw(Text(degrees(hour.temperature)).font(.system(size: 12, weight: .medium)),
                                 at: CGPoint(x: point.x, y: point.y - 13))
                }
            }.frame(height: 64)
                .padding(.vertical, plotPadding)
                .accessibilityHidden(true)
            HStack(spacing: 0) {
                ForEach(Array(entries.enumerated()), id: \.offset) { index, hour in
                    VStack(spacing: 3) {
                        WeatherIcon(code: hour.code, day: hour.isDay, size: 26, centersArtwork: true)
                        Text(representsNow && index == 0 ? "现在" :
                             hour.time.count >= 16 ? String(hour.time.dropFirst(11).prefix(5)) : hour.time)
                            .font(.system(size: 11)).foregroundStyle(.secondary)
                            .offset(y: representsNow && index == 0 ? -1 : 0)
                            .accessibilityValue(Text(degrees(hour.temperature)))
                    }.frame(maxWidth: .infinity)
                }
            }.padding(.vertical, 3)
        }
    }

    private func daily(_ weather: Weather, edgeInset: CGFloat, extraRowSpacing: CGFloat) -> some View {
        let minTemp = weather.days.map(\.min).min() ?? 0
        let span = max(1, (weather.days.map(\.max).max() ?? 0) - minTemp)
        let items = Array(weather.days.prefix(5))
        let extremeTemperatures: [Double] = model.fahrenheit ? [(-128 - 32) / 1.8, (134 - 32) / 1.8] : [-90, 60]
        let values = (weather.days.flatMap { [$0.min, $0.max] } + extremeTemperatures).map(degrees)
        let widestDigit = Set("0123456789" + values.joined().filter(\.isNumber))
            .map { appearance.textWidth(String($0), size: 14) }.max() ?? 0
        let temperatureWidth = values.reduce(CGFloat(0)) { width, value in
            let signAndUnit = String(value.filter { !$0.isNumber })
            let tabularWidth = widestDigit * CGFloat(value.count - signAndUnit.count) + appearance.textWidth(signAndUnit, size: 14)
            return max(width, ceil(max(tabularWidth, appearance.textWidth(value, size: 14)) + 2))
        }
        let twoDigitWidth = 2 * widestDigit + appearance.textWidth("°", size: 14)
        let lowInset = max(0, temperatureWidth - twoDigitWidth)
        let lowColumnWidth = max(58, temperatureWidth + lowInset)
        let columnSpacing: CGFloat = 10
        let barSpacing: CGFloat = 12
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = weather.resolvedTimeZone(cityTimeZone: model.city?.timezone)
        let reference = now
        let labels: [(weekday: String, date: String)] = weather.days.map { day in
            guard let date = Weather.forecastDate(day.date, calendar: calendar) else { return ("", day.date) }
            return Weather.forecastDayLabel(for: date, now: reference, calendar: calendar)
        }
        let weekdayFont = NSFont.systemFont(ofSize: 14)
        let dateFont = NSFont.systemFont(ofSize: 11)
        let weekdayWidth = labels.map { ($0.weekday as NSString).size(withAttributes: [.font: weekdayFont]).width }.max() ?? 0
        let dateWidth = labels.map { ($0.date as NSString).size(withAttributes: [.font: dateFont]).width }.max() ?? 0
        // The unused part of the low column also sets the gap on the date side of the icon.
        let dateInset = lowColumnWidth - lowInset - twoDigitWidth
        return VStack(alignment: .leading, spacing: 4) {
            HStack {
                Text("\(items.count) 日天气预报").font(.system(size: 16, weight: .medium))
                Spacer()
                if weather.days.count > 5 && model.showsDetail(.dataCenter) {
                    Button { setDataCenterAnchor(.tenDay) } label: {
                        HStack(spacing: 2) {
                            Text("十日详报")
                            Image(systemName: "chevron.right")
                                .font(.system(size: 9.5, weight: .semibold))
                        }
                        .font(.system(size: 11.5, weight: .medium))
                        .foregroundStyle(.secondary)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 3)
                    }
                    .buttonStyle(GlassPillButtonStyle())
                    .help("在气象数据中心查看未来 10 天逐日详报与天文历法")
                }
            }
            ForEach(Array(items.enumerated()), id: \.offset) { index, day in
                let label = labels[index]
                HStack(spacing: columnSpacing) {
                    HStack(spacing: 4) {
                        Text(label.weekday).font(.system(size: 14))
                            .frame(width: ceil(weekdayWidth), alignment: .leading)
                        Text(label.date).font(.system(size: 11)).foregroundStyle(.secondary)
                            .frame(width: ceil(dateWidth), alignment: .trailing)
                    }.padding(.trailing, dateInset)
                    WeatherIcon(code: day.code, size: 24, centersArtwork: true).frame(width: 32)
                    HStack(spacing: barSpacing) {
                        dailyTemperature(day.min, width: temperatureWidth)
                            .foregroundStyle(.secondary)
                            .padding(.trailing, lowInset)
                            .frame(width: lowColumnWidth, alignment: .trailing)
                        GeometryReader { proxy in
                            let low = (day.min - minTemp) / span
                            let high = (day.max - minTemp) / span
                            Capsule().fill(Color.secondary.opacity(0.12)).overlay(alignment: .leading) {
                                Capsule().fill(.linearGradient(WeatherTemperaturePalette.gradient(from: low, to: high),
                                                              startPoint: .leading, endPoint: .trailing))
                                    .frame(width: max(2, proxy.size.width * max(0, high - low)))
                                    .offset(x: proxy.size.width * low)
                            }
                        }.frame(height: 5)
                        dailyTemperature(day.max, width: temperatureWidth)
                    }
                }
                .frame(minHeight: 28)
                .font(.system(size: 14))
                .padding(.top, index == 0 ? edgeInset : extraRowSpacing)
            }
        }
        .padding(.bottom, edgeInset)
    }

    private func dailyTemperature(_ celsius: Double, width: CGFloat) -> some View {
        appearance.styledText(degrees(celsius), size: 14).monospacedDigit()
            .lineLimit(1).fixedSize(horizontal: true, vertical: false)
            .frame(width: width, alignment: .trailing)
    }

    private func conditions(_ weather: Weather) -> some View {
        HStack(spacing: 8) {
            if model.showsDetail(.humidity) { humidityReading(weather.humidity) }
            if model.showsDetail(.wind) { windReading(weather) }
            if model.showsDetail(.airQuality) {
                reading("空气 · \(weather.aqiStandard ?? "AQI")",
                        Weather.nonnegativeReading(weather.aqi).map { decimal($0) } ?? "—", "leaf",
                        note: airCategory(weather)?.replacingOccurrences(of: "污染", with: ""))
                    .help([weather.pm25.map { "PM₂.₅ " + decimal($0) },
                           weather.pm10.map { "PM₁₀ " + decimal($0) }].compactMap { $0 }.joined(separator: "  "))
            }
            if model.showsDetail(.ultraviolet) {
                reading("紫外线 · UVI", Weather.nonnegativeReading(weather.uvIndex).map { decimal($0, digits: 1) } ?? "—", "sun.max",
                        note: ultravioletCategory(weather.uvIndex))
            }
        }
    }

    @ViewBuilder
    private func humidityReading(_ humidity: Double) -> some View {
        if (0...100).contains(humidity) {
            let percent = humidity.rounded()
            let note = switch percent {
            case ..<40: "干燥"
            case 40...70: "适度"
            default: "潮湿"
            }
            reading("湿度 · 相对", "\(decimal(percent))%", "drop", note: note)
        } else {
            reading("湿度 · 相对", "—", "drop")
        }
    }

    @ViewBuilder
    private func windReading(_ weather: Weather) -> some View {
        let unit = model.windUnit
        let level = weather.windLevel
        let note = weather.windDirection.flatMap { angle in
            level != 0 && angle.isFinite && angle >= 0 ? direction(angle) : nil
        }
        if unit == .beaufort {
            let text = level.map { $0 > 17 ? ">17" : String($0) } ?? "—"
            reading("风级 · 蒲氏", text, "wind", note: note).help("按蒲氏风级换算")
        } else {
            let wind = unit == .metersPerSecond ? weather.wind / 3.6 : weather.wind
            reading("风速 · \(unit.title)", decimal(wind, digits: 1), "wind", note: note)
        }
    }

    private func reading(_ title: String, _ value: String, _ icon: String, note: String? = nil) -> some View {
        let heading = Text(title).foregroundStyle(.secondary)
        let symbol = Image(systemName: icon).foregroundStyle(accent)
        return VStack(spacing: 4) {
            // Reserve the original column width. Center the visible title over the whole reading.
            HStack(spacing: 4) {
                symbol
                heading
            }.font(.system(size: 10)).lineLimit(1).minimumScaleFactor(0.75).frame(height: 20)
                .hidden().accessibilityHidden(true)
            HStack(alignment: .firstTextBaseline, spacing: 3) {
                appearance.styledText(value, size: 16)
                if let note { appearance.styledText(note, size: 10).foregroundStyle(.secondary) }
            }.lineLimit(1).minimumScaleFactor(0.74).frame(height: 28)
        }
        .frame(maxWidth: .infinity)
        .overlay(alignment: .top) {
            heading
                .font(.system(size: 10)).lineLimit(1).minimumScaleFactor(0.75).frame(height: 20)
                .overlay(alignment: .leading) {
                    symbol.font(.system(size: 10)).fixedSize()
                        .alignmentGuide(.leading) { $0[.trailing] + 4 }
                        .accessibilityHidden(true)
                }
                .allowsHitTesting(false)
        }
    }

    private func degrees(_ temperature: Double) -> String { model.temperature(temperature) }

    private func decimal(_ value: Double, digits: Int = 0) -> String {
        value.formatted(.number.precision(.fractionLength(digits)).grouping(.never))
    }

    private func direction(_ value: Double) -> String {
        let labels = ["北风", "东北风", "东风", "东南风", "南风", "西南风", "西风", "西北风"]
        return labels[Int((max(0, min(360, value)) / 45).rounded()) % 8]
    }
}

struct WeatherNearTermChart: View {
    let series: Weather.Rain?
    let now: Date
    let appearance: AppearanceModel
    let flyout: WeatherFlyoutLayout?

    @ViewState private var hoveredRainSample: Int?
    private let accent = Color.accentColor
    private static let rainPlotInset: CGFloat = 40
    private static let rainPlotTrailing: CGFloat = 3
    private static let rainPlotTop: CGFloat = 13
    private static let rainPlotBottom: CGFloat = 57

    var body: some View {
        let outlook = series?.outlook(at: now)
        let samples = outlook?.samples ?? []
        let minutes = Weather.Rain.forecastMinutes
        let peak = max(2, samples.map(\.amount).max() ?? 0)
        let sample = hoveredRainSample.flatMap { samples.indices.contains($0) ? samples[$0] : nil }
        HStack(alignment: .top, spacing: 13) {
            VStack(alignment: .leading, spacing: 6) {
                appearance.styledText(outlook?.status.title ?? Weather.Rain.Status.unavailable.title, size: 15, weight: .medium)
                    .fixedSize(horizontal: false, vertical: true)
                appearance.styledText(sample?.subtitle ?? series?.precisionNote ?? "短时预报", size: 10)
                    .monospacedDigit().foregroundStyle(sample == nil ? .secondary : .primary)
                    .lineLimit(2)
            }
            .frame(width: 144, alignment: .leading)
            Canvas { context, size in
                let left = Self.rainPlotInset, top = Self.rainPlotTop, bottom = Self.rainPlotBottom
                let width = max(1, size.width - left - Self.rainPlotTrailing)
                let label = Color.secondary
                for tick in 0...2 {
                    let fraction = Double(tick) / 2
                    let y = bottom - fraction * (bottom - top)
                    var grid = Path()
                    grid.move(to: CGPoint(x: left, y: y))
                    grid.addLine(to: CGPoint(x: left + width, y: y))
                    context.stroke(grid, with: .color(.secondary.opacity(0.16)), lineWidth: 1)
                    let amount = (peak * fraction).formatted(.number.precision(.fractionLength(0...1)).grouping(.never)) + " mm"
                    context.draw(appearance.styledText(amount, size: 9).monospacedDigit().foregroundStyle(label),
                                 at: CGPoint(x: left - 5, y: y), anchor: .trailing)
                }
                for (fraction, text, anchor) in [(0.0, "现在", UnitPoint.leading), (0.5, "30 分钟", .center), (1.0, "60 分钟", .trailing)] {
                    context.draw(appearance.styledText(text, size: 9).foregroundStyle(label),
                                 at: CGPoint(x: left + fraction * width, y: 67), anchor: anchor)
                }
                if samples.isEmpty {
                    context.draw(appearance.styledText("暂无数据", size: 10).foregroundStyle(label),
                                 at: CGPoint(x: left + width * 0.5, y: 39))
                }
                for segment in outlook?.segments ?? [] {
                    guard let first = segment.first else { continue }
                    let firstY = bottom - first.amount / peak * (bottom - top)
                    let startPoint = CGPoint(x: left + first.start / minutes * width, y: firstY)
                    let points = [startPoint] + segment.map { item in
                        CGPoint(x: left + item.end / minutes * width, y: bottom - item.amount / peak * (bottom - top))
                    }
                    guard let last = points.last else { continue }
                    let curve = smoothCurve(points)
                    var area = curve
                    area.addLine(to: CGPoint(x: last.x, y: bottom))
                    area.addLine(to: CGPoint(x: startPoint.x, y: bottom))
                    area.closeSubpath()
                    context.fill(area, with: .linearGradient(Gradient(colors: [accent.opacity(0.28), .clear]),
                                                             startPoint: CGPoint(x: 0, y: top), endPoint: CGPoint(x: 0, y: bottom)))
                    context.stroke(curve, with: .color(accent), style: StrokeStyle(lineWidth: 1.5, lineCap: .round))
                }
                if let sample {
                    let x = left + sample.end / minutes * width
                    let y = bottom - sample.amount / peak * (bottom - top)
                    var indicator = Path()
                    indicator.move(to: CGPoint(x: x, y: top))
                    indicator.addLine(to: CGPoint(x: x, y: bottom))
                    context.stroke(indicator, with: .color(accent.opacity(0.68)),
                                   style: StrokeStyle(lineWidth: 1, dash: [2, 3]))
                    let dot = Path(ellipseIn: CGRect(x: x - 3, y: y - 3, width: 6, height: 6))
                    context.fill(dot, with: .color(accent))
                }
            }.frame(height: 74)
                .overlay {
                    WeatherPlotPointer(flyout: flyout) { point, plotWidth in
                        let next = point.flatMap { position -> Int? in
                            guard (Self.rainPlotTop - 5...Self.rainPlotBottom + 11).contains(position.y) else { return nil }
                            let width = max(1, plotWidth - Self.rainPlotInset - Self.rainPlotTrailing)
                            let minute = Double((position.x - Self.rainPlotInset) / width) * minutes
                            return samples.firstIndex {
                                $0.start <= minute && (minute < $0.end || minute == minutes && $0.end == minutes)
                            }
                        }
                        if hoveredRainSample != next { hoveredRainSample = next }
                    }.accessibilityHidden(true)
                }
                .accessibilityLabel("未来一小时降水量曲线")
        }
        .padding(.horizontal, 14).padding(.vertical, 11)
        .background(Color.primary.opacity(0.062), in: RoundedRectangle(cornerRadius: 16))
        .overlay {
            RoundedRectangle(cornerRadius: 16).strokeBorder(Color.primary.opacity(0.06), lineWidth: 1)
                .allowsHitTesting(false)
        }
        .onChange(of: series?.updatedAt) { hoveredRainSample = nil }
        .onDisappear { hoveredRainSample = nil }
    }

    private func smoothCurve(_ points: [CGPoint]) -> Path {
        var curve = Path()
        guard let first = points.first else { return curve }
        curve.move(to: first)
        for (start, end) in zip(points, points.dropFirst()) {
            let dx = (end.x - start.x) / 3
            curve.addCurve(to: end, control1: CGPoint(x: start.x + dx, y: start.y),
                           control2: CGPoint(x: end.x - dx, y: end.y))
        }
        return curve
    }

}

private let weatherAlertDetailSize = CGSize(width: 300, height: 220)

private struct WeatherAlertBadges: View {
    private enum Selection: Hashable {
        case event(String)
        case overflow(visibleCount: Int)
    }

    private struct BadgeBounds: PreferenceKey {
        static var defaultValue: [Selection: Anchor<CGRect>] { [:] }

        static func reduce(value: inout [Selection: Anchor<CGRect>], nextValue: () -> [Selection: Anchor<CGRect>]) {
            value.merge(nextValue(), uniquingKeysWith: { first, _ in first })
        }
    }

    let groups: [Weather.AlertGroup]
    let allowsPopover: Bool
    let windowChanged: (NSWindow?) -> Void
    @Environment(\.colorScheme) private var colorScheme
    @ViewState private var selection: Selection?

    var body: some View {
        ViewThatFits(in: .horizontal) {
            ForEach(Array((0...groups.count).reversed()), id: \.self) { count in
                badgeRow(visibleCount: count)
            }
        }
        .backgroundPreferenceValue(BadgeBounds.self) { bounds in
            GeometryReader { proxy in
                let target = allowsPopover ? selection.flatMap { bounds[$0] }.map { proxy[$0] } : nil
                WeatherAlertPopover(target: target, content: alertDetails,
                                    dismiss: { selection = nil }, windowChanged: windowChanged)
                    .onChange(of: Set(bounds.keys)) { _, keys in
                        if let selection, !keys.contains(selection) { self.selection = nil }
                    }
            }
            .allowsHitTesting(false)
            .accessibilityHidden(true)
        }
        .onChange(of: groups.map(\.id)) {
            if case let .event(id) = selection, !groups.contains(where: { $0.id == id }) {
                selection = nil
            }
        }
        .onChange(of: allowsPopover) { _, allowed in
            if !allowed { selection = nil }
        }
    }

    private func badgeRow(visibleCount: Int) -> some View {
        HStack(spacing: 4) {
            ForEach(groups.prefix(visibleCount)) { group in
                let item = Selection.event(group.id)
                Button { select(item) } label: {
                    badgeLabel(group.event, level: group.level, showsIcon: true)
                }
                .buttonStyle(.plain)
                .accessibilityLabel(group.event)
                .anchorPreference(key: BadgeBounds.self, value: .bounds) { [item: $0] }
            }
            let hidden = groups.dropFirst(visibleCount)
            if let highest = hidden.max(by: { $0.severityRank < $1.severityRank }) {
                let hiddenCount = groups.count - visibleCount
                let item = Selection.overflow(visibleCount: visibleCount)
                Button { select(item) } label: {
                    badgeLabel(visibleCount == 0 ? "预警" : "+\(hiddenCount)",
                               level: highest.level, showsIcon: visibleCount == 0)
                }
                .buttonStyle(.plain)
                .accessibilityLabel("查看折叠的天气预警")
                .help("查看折叠的 \(hiddenCount) 类天气预警")
                .anchorPreference(key: BadgeBounds.self, value: .bounds) { [item: $0] }
            }
        }
        .fixedSize(horizontal: true, vertical: false)
    }

    private func badgeLabel(_ title: String, level: String, showsIcon: Bool) -> some View {
        let shape = RoundedRectangle(cornerRadius: 8)
        let palette = colors(for: level)
        return HStack(spacing: 4) {
            if showsIcon {
                if let mark = palette.iconMark {
                    Image(systemName: "exclamationmark.triangle.fill")
                        .symbolRenderingMode(.palette)
                        .foregroundStyle(mark, palette.icon)
                } else {
                    Image(systemName: "exclamationmark.triangle.fill")
                        .foregroundStyle(palette.icon)
                }
            }
            Text(title).foregroundStyle(showsIcon ? palette.text : palette.count).lineLimit(1)
        }
        .font(.system(size: 10, weight: .semibold))
        .padding(.horizontal, 6)
        .padding(.vertical, 4)
        .background(palette.fill, in: shape)
        .contentShape(shape)
    }

    private func colors(for level: String) -> (iconMark: Color?, icon: Color, text: Color, count: Color, fill: Color) {
        if colorScheme == .dark {
            let tone: Color = switch level {
            case "red": .red
            case "orange": .orange
            case "blue": .blue
            default: .yellow
            }
            return (nil, tone, .primary, tone, tone.opacity(0.10))
        }

        let (mark, signal, textInk, countInk, fillAlpha): (Color, UInt32, UInt32, UInt32, Double) = switch level {
        case "red": (.white, 0xD92D20, 0x321918, 0xB42318, 0.11)
        case "orange": (.white, 0xE06208, 0x342114, 0xA64602, 0.12)
        case "blue": (.white, 0x1565C0, 0x122638, 0x1456A0, 0.11)
        default: (.rgb(0x3B2D00), 0xF5C400, 0x332E08, 0x785900, 0.17)
        }
        let icon = Color.rgb(signal)
        return (mark, icon, .rgb(textInk), .rgb(countInk), icon.opacity(fillAlpha))
    }

    private func select(_ next: Selection) {
        selection = selection == next ? nil : next
    }

    private var alertDetails: some View {
        let notices: [Weather.Alert] = switch selection {
        case let .event(id): groups.first(where: { $0.id == id })?.notices ?? []
        case let .overflow(visibleCount): groups.dropFirst(visibleCount).flatMap(\.notices)
        case nil: []
        }
        return ScrollView {
            VStack(alignment: .leading, spacing: 12) {
                ForEach(notices) { alert in
                    if alert.id != notices.first?.id { Divider() }
                    VStack(alignment: .leading, spacing: 8) {
                        Text(alert.headline).font(.headline)
                        Text(alert.description)
                        if !alert.instruction.isEmpty { Text(alert.instruction) }
                        Text(alert.source).foregroundStyle(.secondary)
                    }
                }
            }
            .font(.subheadline).padding(14)
            .frame(maxWidth: .infinity, alignment: .leading)
            .nativeOverlayScrollIndicator()
        }
        .id(selection)
        .frame(width: weatherAlertDetailSize.width, height: weatherAlertDetailSize.height)
    }
}

// Position the popover at the selected badge. The row still participates in
// outside-click handling so another badge can take over on a single click.
private struct WeatherAlertPopover<Content: View>: NSViewRepresentable {
    let target: CGRect?
    let content: Content
    let dismiss: () -> Void
    let windowChanged: (NSWindow?) -> Void
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    func makeNSView(context: Context) -> NSView { Anchor() }
    func makeCoordinator() -> Coordinator { Coordinator() }

    func updateNSView(_ anchor: NSView, context: Context) {
        let coordinator = context.coordinator
        coordinator.onDismiss = dismiss
        coordinator.onWindowChange = windowChanged
        let request = target.map { ($0, AnyView(content.environment(\.colorScheme, scheme))) }
        coordinator.update(request, anchor: anchor, animates: !reduceMotion)
    }

    static func dismantleNSView(_ anchor: NSView, coordinator: Coordinator) {
        coordinator.invalidate()
    }

    private final class Anchor: NSView {
        override func hitTest(_ point: NSPoint) -> NSView? { nil }
    }

    @MainActor final class Coordinator: NSObject, NSPopoverDelegate {
        var onDismiss: () -> Void = {}
        var onWindowChange: (NSWindow?) -> Void = { _ in }
        private let popover = NSPopover()
        private weak var anchor: NSView?
        private var request: (target: CGRect, content: AnyView)?
        private var host: NSHostingController<AnyView>?
        private var monitor: Any?
        private var isClosing = false

        override init() {
            super.init()
            popover.delegate = self
            popover.behavior = .applicationDefined
        }

        func update(_ request: (target: CGRect, content: AnyView)?, anchor: NSView, animates: Bool) {
            self.anchor = anchor
            self.request = request
            popover.animates = animates
            synchronizePresentation()
        }

        func invalidate() {
            request = nil
            anchor = nil
            synchronizePresentation()
            removeMonitor()
            onWindowChange(nil)
        }

        private func synchronizePresentation() {
            // AppKit can still report a closing popover as shown. Keep the latest
            // request and wait until its native window has actually closed.
            guard !isClosing else { return }
            guard let request, let anchor, anchor.window?.isVisible == true,
                  !anchor.bounds.isEmpty, !request.target.isEmpty else {
                if popover.isShown {
                    isClosing = true
                    // Release the hit target before the next rapid badge click.
                    let animateOpening = popover.animates
                    popover.animates = false
                    popover.close()
                    popover.animates = animateOpening
                }
                return
            }

            let target = CGRect(x: request.target.minX, y: anchor.bounds.height - request.target.maxY,
                                width: request.target.width, height: request.target.height)
            popover.appearance = anchor.effectiveAppearance
            if let host, popover.isShown {
                host.rootView = request.content
                popover.positioningRect = target
                return
            }

            let hosting = NSHostingController(rootView: request.content)
            host = hosting
            popover.contentViewController = hosting
            popover.contentSize = weatherAlertDetailSize
            popover.show(relativeTo: target, of: anchor, preferredEdge: .minY)
            guard popover.isShown else { return }
            onWindowChange(hosting.view.window)
            monitor = NSEvent.addLocalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown, .keyDown]) { [weak self, weak anchor] event in
                guard let self, let anchor else { return event }
                let insidePopover = event.window != nil && event.window === self.host?.view.window
                let insideParent = event.window != nil && event.window === anchor.window
                if event.type == .keyDown {
                    if event.keyCode == 53, insidePopover || insideParent {
                        self.onDismiss()
                        return nil
                    }
                } else if !insidePopover && !(insideParent && anchor.bounds.contains(anchor.convert(event.locationInWindow, from: nil))) {
                    self.onDismiss()
                }
                return event
            }
        }

        func popoverDidShow(_ notification: Notification) {
            if !isClosing { onWindowChange(host?.view.window) }
        }

        func popoverWillClose(_ notification: Notification) {
            removeMonitor()
            if !isClosing {
                isClosing = true
                request = nil
                onDismiss()
            }
        }

        func popoverDidClose(_ notification: Notification) {
            isClosing = false
            host = nil
            onWindowChange(nil)
            Task { @MainActor [weak self] in self?.synchronizePresentation() }
        }

        private func removeMonitor() {
            if let monitor {
                NSEvent.removeMonitor(monitor)
                self.monitor = nil
            }
        }
    }
}

struct WeatherCitySearch: View {
    let model: WeatherModel
    var canSelect: (City) -> Bool = { _ in true }
    var autofocus = true
    var resultsHeightLimit: CGFloat = 200
    let select: (City) -> Void
    @ViewState private var term = ""
    @ViewState private var remoteResults: [City] = []
    @ViewState private var searchStatus: String?
    @ViewState private var searchTask: Task<Void, Never>?
    @ViewState private var submittedQuery: String?
    @FocusState private var focused: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var query: String { term.trimmingCharacters(in: .whitespacesAndNewlines) }

    private var localResults: [City] {
        guard !query.isEmpty else { return [] }
        return (model.favorites + [model.city].compactMap { $0 }).uniqued().filter { city in
            city.name.localizedCaseInsensitiveContains(query) || city.region?.localizedCaseInsensitiveContains(query) == true
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                HStack(spacing: 5) {
                    TextField("搜索城市，例如：潍坊 / Weifang", text: $term)
                        .textFieldStyle(.plain).focused($focused).onSubmit(runSearch)
                    if searchTask != nil {
                        Group {
                            if reduceMotion { Image(systemName: "clock").font(.caption) }
                            else { ProgressView().controlSize(.mini) }
                        }.frame(width: 14, height: 14).accessibilityLabel("正在搜索城市")
                    }
                    if !term.isEmpty {
                        Button {
                            resetSearch()
                            term = ""
                            focused = true
                        } label: {
                            Image(systemName: "xmark.circle.fill").foregroundStyle(.secondary)
                                .frame(width: 18, height: 20).contentShape(Rectangle())
                        }.buttonStyle(.plain).help("清空搜索").accessibilityLabel("清空城市搜索")
                    }
                }.padding(.horizontal, 7).frame(minHeight: 24)
                    .background(Color.primary.opacity(0.055), in: RoundedRectangle(cornerRadius: 6))
                    .overlay {
                        RoundedRectangle(cornerRadius: 6).strokeBorder(focused ? Color.accentColor : .clear, lineWidth: 1)
                            .allowsHitTesting(false)
                    }
                Button("搜索", action: runSearch).disabled(query.isEmpty)
            }
            let cities = (localResults + remoteResults).uniqued()
            if !cities.isEmpty {
                ViewThatFits(in: .vertical) {
                    resultRows(cities)
                    ScrollView {
                        resultRows(cities)
                    }
                    .scrollBounceBehavior(.basedOnSize)
                }
                .frame(maxHeight: resultsHeightLimit, alignment: .topLeading)
            }
            if let searchStatus { Text(searchStatus).font(.caption).foregroundStyle(.secondary) }
        }
        .task(id: autofocus) {
            guard autofocus else { focused = false; return }
            await Task.yield()
            if !Task.isCancelled { focused = true }
        }
        .onChange(of: query) { _, value in
            if submittedQuery != value { resetSearch() }
        }
        .onDisappear { resetSearch() }
    }

    private func resultRows(_ cities: [City]) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            ForEach(cities) { city in
                let selectable = canSelect(city)
                Button {
                    resetSearch()
                    term = ""
                    select(city)
                } label: {
                    HStack {
                        Text(city.name).fontWeight(.medium).lineLimit(1)
                        if let region = city.displayRegion { Text(region).foregroundStyle(.secondary).lineLimit(1) }
                        Spacer()
                        Image(systemName: selectable ? "arrow.up.left" : "checkmark").foregroundStyle(.secondary)
                    }.padding(.vertical, 5).contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .disabled(!selectable)
            }
        }
    }

    private func runSearch() {
        let query = self.query
        guard !query.isEmpty, searchTask == nil || submittedQuery != query else { return }
        resetSearch()
        submittedQuery = query
        if model.isPreview {
            searchStatus = localResults.isEmpty ? "没有匹配的样例城市。" : nil
            return
        }
        searchTask = Task {
            defer {
                if !Task.isCancelled, submittedQuery == query { searchTask = nil }
            }
            do {
                let matches = try await WeatherAPI.search(query)
                try Task.checkCancellation()
                guard submittedQuery == query, self.query == query else { return }
                remoteResults = matches
                searchStatus = matches.isEmpty && localResults.isEmpty ? "没有找到这个城市。" : nil
            } catch {
                if !Task.isCancelled, submittedQuery == query, self.query == query {
                    searchStatus = "城市搜索暂不可用，请重试。"
                }
            }
        }
    }

    private func resetSearch() {
        searchTask?.cancel()
        searchTask = nil
        submittedQuery = nil
        remoteResults = []
        searchStatus = nil
    }
}
