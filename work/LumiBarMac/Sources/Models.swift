import AppKit
import ApplicationServices
import CoreLocation
import SwiftUI

@MainActor
@Observable
final class WeatherModel: NSObject, CLLocationManagerDelegate {
    static let favoriteLimit = 30
    private static let extendedCacheLifetime: TimeInterval = 1800
    private static let extendedCacheLimit = favoriteLimit + 1
    private static let defaultTintStrength = 0.65
    private enum LocationState { case idle, awaitingAuthorization, requestingCoordinates, resolvingDistrict }

    private struct ExtendedCacheKey: Hashable {
        let cityID: String
        let proxyKey: String
    }

    private struct CachedWeather: Codable {
        let weather: Weather
        let proxyKey: String
    }

    private let defaults: UserDefaults
    private var locator: CLLocationManager?
    private var refreshTask: Task<Void, Never>?
    @ObservationIgnored private var extendedTask: Task<Void, Never>?
    @ObservationIgnored private var extendedCache: [ExtendedCacheKey: (fetchedAt: Date, weather: Weather)] = [:]
    @ObservationIgnored private var weatherProxyKey: String?
    @ObservationIgnored private var extendedFetchedAt: Date?
    @ObservationIgnored private var fetchGeneration: UInt64 = 0
    // Both endpoints return the base forecast. Their tasks may finish out of order.
    @ObservationIgnored private var requestSequence: UInt64 = 0
    @ObservationIgnored private var lastSuccess: UInt64 = 0
    @ObservationIgnored private var lastRefreshFailure: UInt64 = 0
    @ObservationIgnored private var locationTask: Task<Void, Never>?
    private var locationState = LocationState.idle

    var isPreview = false
    var weather: Weather?
    var error: String?
    var locationError: String?
    var locating: Bool { locationState != .idle }
    var loading = false
    var loadingExtended = false
    var extendedAttempted = false
    var extendedError: String?
    var showWeather: Bool {
        didSet { defaults.set(showWeather, forKey: "weather.enabled"); onChange?() }
    }
    var capsuleGlow: Bool {
        didSet { defaults.set(capsuleGlow, forKey: "weather.capsuleGlow"); onChange?() }
    }
    var capsuleTint: Bool {
        didSet { defaults.set(capsuleTint, forKey: "weather.capsuleTint"); onChange?() }
    }
    var capsuleTintStrength: Double {
        didSet { defaults.set(capsuleTintStrength, forKey: "weather.capsuleTintStrength"); onChange?() }
    }
    var capsuleTintSaturation: Double {
        didSet { defaults.set(capsuleTintSaturation, forKey: "weather.capsuleTintSaturation"); onChange?() }
    }
    var tintScale: Double { capsuleTint ? capsuleTintStrength / Self.defaultTintStrength : 0 }
    var liteCapsule: Bool {
        didSet {
            defaults.set(liteCapsule, forKey: "weather.liteCapsule")
            onChange?()
        }
    }
    var fahrenheit: Bool {
        didSet { defaults.set(fahrenheit, forKey: "weather.fahrenheit"); onChange?() }
    }
    var windUnit: WeatherWindUnit {
        didSet { defaults.set(windUnit.rawValue, forKey: "weather.windUnit") }
    }
    private(set) var hiddenDetailItems: Set<WeatherDetailItem> {
        didSet { defaults.set(hiddenDetailItems.map(\.rawValue).sorted(), forKey: "weather.hiddenDetailItems") }
    }
    var locatedCity: City?
    var usingLocation: Bool {
        didSet { defaults.set(usingLocation, forKey: "weather.location.selected") }
    }
    var city: City?
    var favorites: [City] {
        didSet { defaults.set(try? JSONEncoder().encode(favorites), forKey: "weather.favorites") }
    }
    var proxy: String {
        didSet { defaults.set(proxy, forKey: "weather.proxy") }
    }
    var proxyEnabled: Bool {
        didSet { defaults.set(proxyEnabled, forKey: "weather.proxy.enabled") }
    }
    var onChange: (() -> Void)?

    init(defaults: UserDefaults) {
        self.defaults = defaults
        showWeather = defaults.object(forKey: "weather.enabled") as? Bool ?? true
        capsuleGlow = defaults.object(forKey: "weather.capsuleGlow") as? Bool ?? true
        capsuleTint = defaults.object(forKey: "weather.capsuleTint") as? Bool ?? true
        capsuleTintStrength = Self.tintValue(defaults.object(forKey: "weather.capsuleTintStrength") as? Double,
                                             fallback: Self.defaultTintStrength)
        capsuleTintSaturation = Self.tintValue(defaults.object(forKey: "weather.capsuleTintSaturation") as? Double, fallback: 1)
        liteCapsule = defaults.bool(forKey: "weather.liteCapsule")
        fahrenheit = defaults.bool(forKey: "weather.fahrenheit")
        windUnit = defaults.string(forKey: "weather.windUnit").flatMap(WeatherWindUnit.init(rawValue:))
            ?? (defaults.bool(forKey: "weather.windMetersPerSecond") ? .metersPerSecond : .kilometersPerHour)
        hiddenDetailItems = Set((defaults.stringArray(forKey: "weather.hiddenDetailItems") ?? [])
            .compactMap(WeatherDetailItem.init(rawValue:)))
        let wasLocated = defaults.bool(forKey: "weather.location.selected")
        usingLocation = wasLocated
        let decoder = JSONDecoder()
        let savedCity = defaults.data(forKey: "weather.city").flatMap { try? decoder.decode(City.self, from: $0) }
        city = savedCity
        let savedFavorites = defaults.data(forKey: "weather.favorites").flatMap { try? decoder.decode([City].self, from: $0) } ?? []
        favorites = Array(savedFavorites.uniqued().prefix(Self.favoriteLimit))
        if wasLocated { locatedCity = savedCity }
        if savedCity != nil, let data = defaults.data(forKey: "weather.cached") {
            if let cached = try? decoder.decode(CachedWeather.self, from: data) {
                weather = cached.weather
                weatherProxyKey = cached.proxyKey
            } else {
                // Legacy weather can be shown until refresh, but its proxy is unknown.
                weather = try? decoder.decode(Weather.self, from: data)
            }
        }
        proxy = defaults.string(forKey: "weather.proxy") ?? WeatherAPI.defaultProxy
        proxyEnabled = defaults.object(forKey: "weather.proxy.enabled") as? Bool ?? true
        super.init()
    }

    private static func tintValue(_ value: Double?, fallback: Double) -> Double {
        guard let value, value.isFinite else { return fallback }
        return min(1, max(0, value))
    }

    func temperature(_ celsius: Double) -> String {
        let physical = fahrenheit ? celsius * 1.8 + 32 : celsius
        let value = physical.rounded(.toNearestOrEven)
        return (value == 0 ? "0" : value.formatted(.number.precision(.fractionLength(0)).grouping(.never))) + "°"
    }

    func saveAndSelect(_ city: City) {
        addFavorite(city)
        select(city)
    }

    func showsDetail(_ item: WeatherDetailItem) -> Bool { !hiddenDetailItems.contains(item) }

    func setDetail(_ item: WeatherDetailItem, visible: Bool) {
        if visible { hiddenDetailItems.remove(item) }
        else { hiddenDetailItems.insert(item) }
    }

    func select(_ city: City, automatic: Bool = false) {
        if automatic { locatedCity = city }
        usingLocation = automatic
        stopLocating()
        locationError = nil
        if self.city?.id != city.id {
            fetchGeneration &+= 1
            weather = nil
            weatherProxyKey = nil
            extendedTask?.cancel()
            extendedTask = nil
            loadingExtended = false
            extendedAttempted = false
            extendedFetchedAt = nil
            extendedError = nil
            defaults.removeObject(forKey: "weather.cached")
        }
        self.city = city
        defaults.set(try? JSONEncoder().encode(city), forKey: "weather.city")
        refresh()
    }

    func isFavorite(_ city: City) -> Bool { favorites.contains { $0.id == city.id } }

    func addFavorite(_ city: City) {
        guard favorites.count < Self.favoriteLimit, !isFavorite(city) else { return }
        favorites.append(city)
    }

    func removeFavorite(_ city: City) {
        favorites.removeAll { $0.id == city.id }
    }

    func moveFavorite(_ city: City, by offset: Int) {
        guard let index = favorites.firstIndex(where: { $0.id == city.id }),
              favorites.indices.contains(index + offset) else { return }
        favorites.swapAt(index, index + offset)
    }

    func toggleFavorite(_ city: City) {
        if isFavorite(city) { removeFavorite(city) }
        else { addFavorite(city) }
    }

    var effectiveProxyKey: String {
        guard proxyEnabled, let url = WeatherAPI.proxyURL(proxy) else { return "" }
        return url.absoluteString
    }

    func applyProxySettings(enabled: Bool, proxy: String) {
        let trimmed = proxy.trimmingCharacters(in: .whitespacesAndNewlines)
        let changed = proxyEnabled != enabled || self.proxy != trimmed
        proxyEnabled = enabled
        self.proxy = trimmed
        if changed {
            fetchGeneration &+= 1
            refreshTask?.cancel()
            extendedTask?.cancel()
            extendedTask = nil
            loadingExtended = false
            extendedAttempted = false
            extendedFetchedAt = nil
            extendedError = nil
            extendedCache.removeAll()
        }
        refresh()
    }

    private func persistWeather(_ value: Weather, proxyKey: String) {
        weather = value
        weatherProxyKey = proxyKey
        let cached = CachedWeather(weather: value, proxyKey: proxyKey)
        if let data = try? JSONEncoder().encode(cached) { defaults.set(data, forKey: "weather.cached") }
    }

    private func acceptForecast(_ result: Weather, request: UInt64, key: ExtendedCacheKey, extended: Bool) {
        let current = weatherProxyKey == key.proxyKey ? weather : nil
        let sameSource = current?.source == result.source
        let latest = request > lastSuccess
        guard latest || sameSource else { return }

        var merged = result
        if let current, sameSource {
            merged = current.mergingExtended(from: result, preferIncomingOnTie: latest)
        }
        if extended {
            let fetchedAt = Date.now
            cacheExtendedForecast(merged, for: key, at: fetchedAt)
            extendedFetchedAt = fetchedAt
            extendedAttempted = true
        } else {
            if let cached = cachedExtendedForecast(for: key), cached.weather.source == merged.source {
                merged = merged.mergingExtended(from: cached.weather, preferIncomingOnTie: false)
                // Keep alert revisions on a return visit without extending the modules' TTL.
                extendedCache[key] = (cached.fetchedAt, merged)
            }
            if !sameSource {
                extendedFetchedAt = nil
                extendedAttempted = false
            }
        }
        lastSuccess = max(lastSuccess, request)
        if request > lastRefreshFailure { error = nil }
        persistWeather(merged, proxyKey: key.proxyKey)
    }

    func refresh() {
        guard !isPreview, let city else { return }
        let generation = fetchGeneration
        let targetCityID = city.id
        let proxyKey = effectiveProxyKey
        let cacheKey = ExtendedCacheKey(cityID: targetCityID, proxyKey: proxyKey)
        refreshTask?.cancel()
        requestSequence &+= 1
        let request = requestSequence
        loading = true
        error = nil
        onChange?()
        refreshTask = Task {
            do {
                let result = try await WeatherAPI.forecast(city, proxy: proxyKey)
                try Task.checkCancellation()
                guard self.fetchGeneration == generation, self.city?.id == targetCityID,
                      self.effectiveProxyKey == proxyKey else { return }
                acceptForecast(result, request: request, key: cacheKey, extended: false)
            } catch {
                guard !Task.isCancelled, self.fetchGeneration == generation, self.city?.id == targetCityID else { return }
                if request > lastSuccess {
                    lastRefreshFailure = request
                    self.error = "天气更新失败，请检查网络后重试。"
                }
            }
            if self.fetchGeneration == generation, self.city?.id == targetCityID {
                loading = false
                onChange?()
            }
        }
    }

    var canLoadExtended: Bool {
        proxyEnabled && WeatherAPI.proxyURL(proxy) != nil
    }

    func loadExtendedIfNeeded(force: Bool = false) {
        guard !isPreview, let city else { return }
        guard canLoadExtended else {
            extendedError = nil
            loadingExtended = false
            return
        }
        let generation = fetchGeneration
        let targetCityID = city.id
        let proxyKey = effectiveProxyKey
        let cacheKey = ExtendedCacheKey(cityID: targetCityID, proxyKey: proxyKey)
        if !force {
            if loadingExtended { return }
            let sameProxy = weatherProxyKey == proxyKey
            let isFresh = extendedFetchedAt.map { Date.now.timeIntervalSince($0) < Self.extendedCacheLifetime } ?? false
            if sameProxy && isFresh && (weather?.hasExtendedData == true || (extendedAttempted && extendedError == nil)) {
                return
            }
            if let cached = cachedExtendedForecast(for: cacheKey),
               weather == nil || (sameProxy && weather?.source == cached.weather.source) {
                let merged = weather?.mergingExtended(from: cached.weather, preferIncomingOnTie: false) ?? cached.weather
                extendedFetchedAt = cached.fetchedAt
                extendedAttempted = true
                extendedError = nil
                persistWeather(merged, proxyKey: proxyKey)
                return
            }
        }
        extendedTask?.cancel()
        requestSequence &+= 1
        let request = requestSequence
        loadingExtended = true
        extendedError = nil
        extendedTask = Task {
            do {
                let result = try await WeatherAPI.extendedForecast(city, proxy: proxyKey)
                try Task.checkCancellation()
                guard self.fetchGeneration == generation, self.city?.id == targetCityID,
                      self.effectiveProxyKey == proxyKey else { return }
                acceptForecast(result, request: request, key: cacheKey, extended: true)
                onChange?()
            } catch {
                guard !Task.isCancelled, self.fetchGeneration == generation, self.city?.id == targetCityID else { return }
                extendedError = "扩展气象数据加载失败，请稍后重试。"
            }
            if self.fetchGeneration == generation, self.city?.id == targetCityID {
                loadingExtended = false
            }
        }
    }

    func locate() {
        guard !isPreview, !locating else { return }
        locationError = nil
        locationState = .awaitingAuthorization
        let locator = CLLocationManager()
        self.locator = locator
        locator.desiredAccuracy = kCLLocationAccuracyKilometer
        locator.delegate = self
        updateLocationAuthorization()
    }

    private func updateLocationAuthorization(requestPermission: Bool = true) {
        guard let locator else { return }
        switch locator.authorizationStatus {
        case .notDetermined:
            if requestPermission {
                startLocationTimeout(for: .awaitingAuthorization, after: .seconds(30))
                locator.requestWhenInUseAuthorization()
            }
        case .authorizedAlways, .authorizedWhenInUse:
            guard locationState == .awaitingAuthorization else { return }
            locationState = .requestingCoordinates
            startLocationTimeout(for: .requestingCoordinates, after: .seconds(15))
            locator.requestLocation()
        default:
            stopLocating()
            locationError = "定位权限不可用，可以在系统设置中开启，或搜索城市。"
        }
    }

    private func cachedExtendedForecast(for key: ExtendedCacheKey) -> (fetchedAt: Date, weather: Weather)? {
        pruneExtendedCache(at: .now)
        return extendedCache[key]
    }

    private func cacheExtendedForecast(_ result: Weather, for key: ExtendedCacheKey, at now: Date) {
        pruneExtendedCache(at: now)
        extendedCache[key] = (now, result)
        if extendedCache.count > Self.extendedCacheLimit,
           let oldest = extendedCache.min(by: { $0.value.fetchedAt < $1.value.fetchedAt })?.key {
            extendedCache.removeValue(forKey: oldest)
        }
    }

    private func pruneExtendedCache(at now: Date) {
        extendedCache = extendedCache.filter { now.timeIntervalSince($0.value.fetchedAt) < Self.extendedCacheLifetime }
    }

    private func startLocationTimeout(for stage: LocationState, after delay: Duration) {
        locationTask?.cancel()
        locationTask = Task { [weak self] in
            do { try await Task.sleep(for: delay) } catch { return }
            guard !Task.isCancelled, let self, self.locationState == stage else { return }
            if stage == .awaitingAuthorization {
                self.stopLocating()
                self.locationError = "等待定位授权超时。请允许定位后重试，或搜索城市。"
            } else {
                self.locationFailed()
            }
        }
    }

    private func stopLocating() {
        locator?.delegate = nil
        locator?.stopUpdatingLocation()
        locator = nil
        locationTask?.cancel()
        locationTask = nil
        locationState = .idle
    }

    private func locationFailed() {
        stopLocating()
        locationError = "无法获取位置。请检查定位权限，或搜索城市。"
    }

    nonisolated func locationManagerDidChangeAuthorization(_ manager: CLLocationManager) {
        let sender = ObjectIdentifier(manager)
        Task { @MainActor [weak self] in
            guard let self, let locator = self.locator, ObjectIdentifier(locator) == sender else { return }
            self.updateLocationAuthorization(requestPermission: false)
        }
    }

    nonisolated func locationManager(_ manager: CLLocationManager, didUpdateLocations locations: [CLLocation]) {
        let sender = ObjectIdentifier(manager)
        let location = locations.last
        Task { @MainActor [weak self] in
            guard let self, let locator = self.locator, ObjectIdentifier(locator) == sender,
                  self.locationState == .requestingCoordinates else { return }
            guard let location else { self.locationFailed(); return }
            self.locationState = .resolvingDistrict
            self.locationTask?.cancel()
            self.locationTask = Task { [weak self] in
                let city = await WeatherAPI.district(for: location)
                guard !Task.isCancelled, let self else { return }
                self.locationTask = nil
                if let city { self.select(city, automatic: true) }
                else { self.locationFailed() }
            }
        }
    }

    nonisolated func locationManager(_ manager: CLLocationManager, didFailWithError error: any Error) {
        let sender = ObjectIdentifier(manager)
        Task { @MainActor [weak self] in
            guard let self, let locator = self.locator, ObjectIdentifier(locator) == sender,
                  self.locationState == .requestingCoordinates else { return }
            self.locationFailed()
        }
    }
}

private struct LyricGlowClock {
    private var anchorTime = Date.now.timeIntervalSinceReferenceDate
    private var anchorUptime = ProcessInfo.processInfo.systemUptime

    func time(at uptime: TimeInterval, speed: Double) -> TimeInterval {
        anchorTime + (uptime - anchorUptime) * speed
    }

    mutating func reanchor(at uptime: TimeInterval, previousSpeed: Double) {
        // Carry the current phase forward before changing how fast it advances.
        anchorTime = time(at: uptime, speed: previousSpeed)
        anchorUptime = uptime
    }
}

private struct CompactLyricGlowClock {
    private static let rampDuration: TimeInterval = 0.4
    private var anchorPhase = Date.now.timeIntervalSinceReferenceDate
    private var anchorUptime = ProcessInfo.processInfo.systemUptime
    private var initialSpeed = 0.0
    private var targetSpeed = 0.0
    private var previousTrackKey: String?
    private var handoffUntil = -Double.infinity

    mutating func phase(at uptime: TimeInterval, animated: Bool, speed: Double,
                        trackKey: String?, playing: Bool, navigating: Bool) -> TimeInterval? {
        if trackKey != previousTrackKey {
            if targetSpeed > 0 {
                // Keep the glow moving through an empty session or a new track starting up.
                handoffUntil = uptime + (trackKey == nil ? 0.55 : 0.28)
            }
            previousTrackKey = trackKey
        }
        if playing { handoffUntil = -.infinity }

        guard animated else {
            if initialSpeed != 0 || targetSpeed != 0 {
                anchorPhase = sample(at: uptime).phase
                anchorUptime = uptime
                initialSpeed = 0
                targetSpeed = 0
            }
            return nil
        }

        let movingThroughHandoff = targetSpeed > 0 && (navigating || uptime < handoffUntil)
        let requestedSpeed = playing || movingThroughHandoff ? speed : 0
        let current = sample(at: uptime)
        if requestedSpeed != targetSpeed {
            anchorPhase = current.phase
            anchorUptime = uptime
            initialSpeed = current.speed
            targetSpeed = requestedSpeed
        }
        return current.phase
    }

    private func sample(at uptime: TimeInterval) -> (phase: TimeInterval, speed: Double) {
        let elapsed = max(0, uptime - anchorUptime)
        guard initialSpeed != targetSpeed else { return (anchorPhase + elapsed * targetSpeed, targetSpeed) }
        let duration = Self.rampDuration
        if elapsed >= duration {
            let rampTravel = duration * (initialSpeed + targetSpeed) / 2
            return (anchorPhase + rampTravel + (elapsed - duration) * targetSpeed, targetSpeed)
        }

        // Integrate the eased speed so a new target can start from the current position and speed.
        let t = elapsed / duration
        let delta = targetSpeed - initialSpeed
        let travel = elapsed * initialSpeed + duration * delta * t * t * t * (1 - t / 2)
        return (anchorPhase + travel, initialSpeed + delta * t * t * (3 - 2 * t))
    }
}

@MainActor
@Observable
final class MusicModel {
    enum LyricSource: String, CaseIterable, Sendable, Codable {
        case automatic, netease, amll, qqMusic, kugou, kuwo, lrclib, megalobiz, migu, soda, deezer, appleMusic, local

        static let defaultOrder: [Self] = [.appleMusic, .amll, .netease, .kugou, .qqMusic, .soda, .deezer, .migu, .lrclib, .kuwo, .megalobiz]
        fileprivate static let previousDefaultOrder: [Self] = [.netease, .amll, .kugou, .qqMusic, .kuwo, .lrclib, .megalobiz, .migu]

        var supportsWordTiming: Bool {
            switch self {
            case .netease, .amll, .kugou, .qqMusic, .soda, .deezer, .appleMusic: true
            default: false
            }
        }

        var title: String {
            switch self {
            case .automatic: "自动选择"
            case .netease: "网易云音乐"
            case .amll: "AMLL"
            case .qqMusic: "QQ 音乐"
            case .kugou: "酷狗音乐"
            case .kuwo: "酷我音乐"
            case .lrclib: "LRCLIB"
            case .megalobiz: "Megalobiz"
            case .migu: "咪咕音乐"
            case .soda: "汽水音乐"
            case .deezer: "Deezer"
            case .appleMusic: "Apple Music"
            case .local: "本地歌词"
            }
        }
    }
    private struct LockedLyrics: Codable, Sendable {
        let source: LyricSource
        let candidateID: String
        let lines: [Lyric]
        let translationSource: LyricSource?
    }
    private actor LyricFileStore {
        func read(for track: Track, keys: [String], readsImport: Bool,
                  source: LyricSource, rejectedIDs: Set<String>) -> (local: ([Lyric], Bool)?, lock: LockedLyrics?) {
            guard !Task.isCancelled, let folder = lyricFolder() else { return (nil, nil) }
            let local = readsImport ? readLocalLyrics(for: track, keys: keys, folder: folder) : nil
            let lock = source == .automatic || source == .local || Task.isCancelled ? nil : keys.lazy
                .compactMap { readLyricLock(track, key: $0, folder: folder) }
                .first { $0.source == source && !rejectedIDs.contains($0.candidateID) }
            return (local, lock)
        }

        func importFile(at url: URL, for track: Track, key: String) throws -> ImportedLyrics {
            guard let format = LocalLyricFile(rawValue: url.pathExtension.lowercased()),
                  let values = try? url.resourceValues(forKeys: [.fileSizeKey]),
                  let size = values.fileSize, size <= LocalLyricFile.maximumBytes,
                  let data = try? Data(contentsOf: url), data.count <= LocalLyricFile.maximumBytes else {
                throw LyricFileError.unreadable
            }
            let decoded = format.decode(data)
            guard Lyric.hasSyncedVocals(in: decoded.lines, for: track, acceptsManualText: decoded.isLumiBarExport || format == .ttml) else {
                throw LyricFileError.unsynced
            }
            try put(data, named: lyricFilename(key, format: format))
            return ImportedLyrics(lines: decoded.lines, usesFileTimeline: decoded.isLumiBarExport)
        }

        func saveEdited(_ lines: [Lyric], for track: Track, key: String) throws {
            guard Lyric.hasSyncedVocals(in: lines, for: track, acceptsManualText: true) else { throw LyricFileError.unsynced }
            try writeJSON(lines, named: editedLyricFilename(key))
        }

        func lock(_ selection: LockedLyrics, key: String) throws {
            try writeJSON(selection, named: lyricCacheKey(key) + ".selected.json")
        }

        private func writeJSON(_ value: some Encodable, named filename: String) throws {
            let data = try JSONEncoder().encode(value)
            guard data.count <= lyricLockByteLimit else { throw LyricFileError.tooLarge }
            try put(data, named: filename)
        }

        private func put(_ data: Data, named filename: String) throws {
            guard let folder = lyricFolder() else { throw CocoaError(.fileWriteUnknown) }
            try data.write(to: folder.appending(path: filename), options: .atomic)
        }
    }

    private enum LyricFileError: Error {
        case unreadable, unsynced, tooLarge
    }

    private struct ImportedLyrics: Sendable {
        let lines: [Lyric]
        let usesFileTimeline: Bool
    }

    private let lyricFileStore = LyricFileStore()
    nonisolated private static let lyricLockByteLimit = 4_194_304
    static let playbackCalibrationRange = -3.0...3.0
    static let spectrumResponseRange = 0.5...2.0
    private let defaults: UserDefaults
    private var polling: Task<Void, Never>?
    private var artworkTask: Task<Void, Never>?
    @ObservationIgnored private var acceptedArtwork: (album: String, pixels: [UInt8])?
    private var lyricsTask: Task<Void, Never>?
    private var importedLyrics: [Lyric] = []
    private var importedLyricsEdited = false
    private var localLyricsLoaded = false
    private var removedCurrentLyrics: LyricLibraryEntry?
    private var removingLyrics: LyricLibraryEntry?
    private var localLyricWrites: [UUID: Set<String>] = [:]

    var isWritingLocalLyrics: Bool { !localLyricWrites.isEmpty }
    private var lastSystemSnapshot: SystemMedia.Snapshot?
    @ObservationIgnored private var lastSystemEventSnapshot: SystemMedia.Snapshot?
    @ObservationIgnored private var systemPlaybackRevision: UInt64 = 0
    @ObservationIgnored private var lastSystemClockUpdate: ContinuousClock.Instant?
    @ObservationIgnored private var confirmingPlaybackSeeks = 0
    private var deniedPlayers = Set<Player>()
    private var lastSpectrumPID: pid_t?
    var track: Track?
    @ObservationIgnored private var ignoredWebTrack: Track?
    private struct CompetingPlayback {
        let id = UUID()
        var alternate: Track?
        var lastConfirmation: ContinuousClock.Instant = .now
    }
    @ObservationIgnored private var competingPlayback: CompetingPlayback?
    private var observedTrack: Track? {
        if let interruption = competingPlayback { return interruption.alternate }
        return track ?? ignoredWebTrack
    }
    var ignoresCurrentWebPlayback: Bool { ignoredWebTrack != nil }
    var artwork: NSImage? {
        didSet {
            haloProfile = artwork.map { LyricHalo.Profile.analyze($0) } ?? .fallback
            palettes.removeAll(keepingCapacity: true)
            for mode in [capsuleLighting.mode, lyricLighting.mode, lyricLighting.styled(dark: true).mode] {
                preparePalette(mode)
            }
        }
    }
    private var haloProfile = LyricHalo.Profile.fallback
    private var palettes: [CoverColorMode: CoverPalette] = [:]
    var capsulePalette: CoverPalette { palettes[capsuleLighting.mode] ?? .neutral }
    func lyricPalette(dark: Bool) -> CoverPalette {
        palettes[lyricLighting.styled(dark: dark).mode] ?? .neutral
    }

    var capsuleLighting: AlbumLighting {
        didSet { lightingChanged(.capsule, from: oldValue, to: capsuleLighting) }
    }
    var lyricLighting: AlbumLighting {
        didSet { lightingChanged(.lyrics, from: oldValue, to: lyricLighting) }
    }

    private func preparePalette(_ mode: CoverColorMode) {
        guard palettes[mode] == nil, let artwork else { return }
        palettes[mode] = extractCoverPalette(artwork, mode: mode)
    }

    func setReferencePalette(_ palette: CoverPalette) {
        for mode in [capsuleLighting.mode, lyricLighting.mode, lyricLighting.styled(dark: true).mode] {
            palettes[mode] = palette
        }
    }

    private func lightingChanged(_ surface: AlbumLighting.Surface, from old: AlbumLighting, to new: AlbumLighting) {
        guard old != new else { return }
        if old.speed != new.speed {
            let now = ProcessInfo.processInfo.systemUptime
            switch surface {
            case .capsule: capsuleClock.reanchor(at: now, previousSpeed: old.speed)
            case .lyrics:
                // The compact clock already ramps speed changes on its next frame.
                expandedGlowClock.reanchor(at: now, previousSpeed: old.speed)
            }
        }
        if old.mode != new.mode { preparePalette(new.mode) }
        if surface == .lyrics {
            let previous = old.styled(dark: true)
            let next = new.styled(dark: true)
            if previous.mode != next.mode { preparePalette(next.mode) }
            if previous.speed != next.speed {
                nightGlowClock.reanchor(at: ProcessInfo.processInfo.systemUptime, previousSpeed: previous.speed)
            }
        }
        new.save(surface, to: defaults)
        onDisplayChange?()
    }

    @ObservationIgnored private(set) var artworkPending = false
    var lyrics: [Lyric] = []
    var previewSpectrum: [Double]?
    var lyricsProvider: String?
    var lyricsAreLocal: Bool {
        lyricsProvider?.trimmingCharacters(in: .whitespaces) == LyricSource.local.title
    }
    private(set) var lyricSourceFeedback: LyricOperationFeedback?
    var lyricSourceMessage: String? { lyricSourceFeedback?.message }
    private(set) var rankedLyrics: [RankedLyric] = []
    private(set) var activeLyricCandidateID: String?
    private(set) var activeLyricTranslationSource: LyricSource?
    private(set) var lyricCandidateLocked = false
    let appleMusicLogin = AppleMusicLoginSession()
    private(set) var appleMusicLyricConnection = AppleMusicLyrics.Connection.disconnected

    private var availableOnlineLyricSources: [LyricSource] {
        lyricSourceOrder.filter { $0 != .appleMusic || appleMusicLyricConnection.canSearch }
    }

    private var manuallySearchedTrack: Track?

    private func lyricKind(for track: Track) -> LyricMediaKind {
        track.lyricKind(onlyVerifiedWebMusic: notchLyrics.onlyAcceptsVerifiedWebMusic)
    }

    private func allowsLyrics(for track: Track) -> Bool {
        lyricKind(for: track).allowsLyrics(manualSearch: manuallySearchedTrack?.key == track.key
                                         && manuallySearchedTrack?.pid == track.pid)
    }

    var currentLyricKind: LyricMediaKind? { track.map { lyricKind(for: $0) } }
    var currentTrackAllowsLyrics: Bool { track.map { allowsLyrics(for: $0) } ?? false }
    var currentTrackIsInstrumental: Bool { track.map(isInstrumental) ?? false }

    private func isInstrumental(_ track: Track) -> Bool {
        lyricLibrary.entries[lyricLibrary.id(for: track)]?.isInstrumental == true
    }

    var currentLyricLibraryTrack: Track? {
        guard let track, allowsLyrics(for: track) else { return nil }
        if lyricKind(for: track) == .uncertain, lyricLibrary.entries[lyricLibrary.id(for: track)]?.lines.isEmpty != false {
            return nil
        }
        return track
    }

    func findLyrics(for requested: Track) {
        guard previewSpectrum == nil, let track, track.key == requested.key, track.pid == requested.pid,
              lyricKind(for: track) == .uncertain, !lyricsLoading, !libraryEntryIsRemoved(track),
              !isInstrumental(track) else { return }
        manuallySearchedTrack = track
        reloadTrackLyrics()
        checkAppleMusicWebPlayback()
    }

    func markCurrentTrackInstrumental(_ requested: Track) {
        guard let track, track.key == requested.key, track.pid == requested.pid,
              lyricKind(for: track) == .music, lyrics.isEmpty, !lyricsLoading,
              !libraryEntryIsRemoved(track), !isInstrumental(track) else { return }
        let id = lyricLibrary.id(for: track)
        setLibraryInstrumental(true, for: [lyricLibrary.entries[id] ?? LyricLibraryEntry(track: track)])
    }

    var lyricSourceChoices: [LyricSource] {
        guard currentTrackAllowsLyrics, !currentTrackIsInstrumental else { return [] }
        return [.automatic] + availableOnlineLyricSources + (importedLyrics.isEmpty ? [] : [.local])
    }
    var selectedLyricSource: LyricSource {
        guard let track, let source = lyricSourcePreference(for: track),
              source != .local || !importedLyrics.isEmpty else { return .automatic }
        return source
    }
    var lyricsCaption: String {
        if currentTrackIsInstrumental { return "纯音乐" }
        if lyricsLoading && lyrics.isEmpty { return "查找歌词中" }
        if currentLyricKind == .playbackOnly { return "仅播放" }
        if lyrics.isEmpty { return "暂无歌词" }
        if lyricsAreLocal { return LyricSource.local.title }
        return (lyricsProvider ?? "同步") + "歌词"
    }
    var lyricsLoading = false
    var automationError: String?
    var neteaseStatus: String?
    private var playbackCommand: SystemMedia.Command?
    @ObservationIgnored private var trackNavigationDeadline: ContinuousClock.Instant?
    @ObservationIgnored private var capsuleClock = LyricGlowClock()
    @ObservationIgnored private var compactGlowClock = CompactLyricGlowClock()
    @ObservationIgnored private var previewGlowClock = CompactLyricGlowClock()
    @ObservationIgnored private var compactHalo = LyricHalo()
    @ObservationIgnored private var standalonePreviewHalo = LyricHalo()
    @ObservationIgnored private var expandedGlowClock = LyricGlowClock()
    @ObservationIgnored private var nightGlowClock = LyricGlowClock()
    @ObservationIgnored private var webDurationProbe: Task<Void, Never>?
    @ObservationIgnored private var urgentWebProbePending = false
    @ObservationIgnored private var lastWebDurationProbe: (track: Track, time: Date)?
    var awaitingTrackNavigation: Bool {
        playbackCommand == .previous || playbackCommand == .next || (trackNavigationDeadline.map { .now < $0 } ?? false)
    }
    var audioError: String?
    var onTrackChange: (() -> Void)?
    var onDisplayChange: (() -> Void)?
    let spectrum = Spectrum()
    let lyricLibrary = LyricLibrary()

    var showMusic: Bool {
        didSet {
            defaults.set(showMusic, forKey: "music.enabled")
            if showMusic != oldValue { updatePlaybackObservation() }
        }
    }
    private var savedExpandedSpectrumResponse: Double
    var expandedSpectrumResponse: Double {
        get { savedExpandedSpectrumResponse }
        set {
            savedExpandedSpectrumResponse = Self.boundedSpectrumResponse(newValue)
            defaults.set(savedExpandedSpectrumResponse, forKey: "music.expandedSpectrumResponse")
        }
    }

    private var savedCapsuleSpectrumResponse: Double
    var capsuleSpectrumResponse: Double {
        get { savedCapsuleSpectrumResponse }
        set {
            savedCapsuleSpectrumResponse = Self.boundedSpectrumResponse(newValue)
            defaults.set(savedCapsuleSpectrumResponse, forKey: "music.capsuleSpectrumResponse")
        }
    }
    var minimumCompactCameraOffset = NotchLyricsOptions.compactCameraOffsetRange.lowerBound
    var notchLyrics: NotchLyricsOptions {
        didSet {
            notchLyrics.save(to: defaults)
            if notchLyrics.enabled != oldValue.enabled { updatePlaybackObservation() }
            if notchLyrics.onlyAcceptsVerifiedWebMusic != oldValue.onlyAcceptsVerifiedWebMusic,
               let observedTrack, observedTrack.browserLyricOrigin != nil {
                if competingPlayback == nil {
                    let previousKind = track?.lyricKind(onlyVerifiedWebMusic: oldValue.onlyAcceptsVerifiedWebMusic)
                    select(observedTrack, checksAnchorOrder: false)
                    if let previousKind, let currentLyricKind, previousKind != currentLyricKind { reloadTrackLyrics() }
                }
                checkAppleMusicWebPlayback(force: true)
            }
        }
    }

    func capsuleGlowTime() -> TimeInterval {
        capsuleClock.time(at: ProcessInfo.processInfo.systemUptime, speed: capsuleLighting.speed)
    }

    func compactLyricGlowPhase(animated: Bool, speed: Double) -> TimeInterval? {
        compactGlowClock.phase(at: ProcessInfo.processInfo.systemUptime, animated: animated,
                               speed: speed, trackKey: track?.key,
                               playing: track?.playing == true, navigating: awaitingTrackNavigation)
    }

    func compactHaloCenters(phase: TimeInterval?, height: CGFloat, preview: Bool = false) -> LyricHalo.Centers {
        guard let phase else { return LyricHalo.stationary }
        let profile = artworkPending || track == nil ? nil : haloProfile
        // Sampling a different palette or speed in Settings must not move the live halo.
        if preview {
            return standalonePreviewHalo.centers(for: profile, at: phase, height: height)
        }
        return compactHalo.centers(for: profile, at: phase, height: height)
    }

    func previewLyricGlowPhase(animated: Bool, speed: Double) -> TimeInterval? {
        previewGlowClock.phase(at: ProcessInfo.processInfo.systemUptime, animated: animated,
                               speed: speed, trackKey: track?.key, playing: track?.playing == true,
                               navigating: awaitingTrackNavigation)
    }

    func expandedLyricGlowTime(dark: Bool) -> TimeInterval {
        let clock = dark ? nightGlowClock : expandedGlowClock
        return clock.time(at: ProcessInfo.processInfo.systemUptime, speed: lyricLighting.styled(dark: dark).speed)
    }

    private var playbackDisplayEnabled: Bool { showMusic || notchLyrics.enabled }
    var spectrumEnabled: Bool {
        didSet {
            defaults.set(spectrumEnabled, forKey: "music.spectrum")
            lastSpectrumPID = nil
            updateSpectrum()
        }
    }
    var playbackCalibration: Double {
        didSet { defaults.set(playbackCalibration, forKey: "music.playbackCalibration") }
    }
    var onlineLyrics: Bool {
        didSet {
            defaults.set(onlineLyrics, forKey: "music.lyrics.online")
            loadLyrics()
        }
    }
    private static let lyricOrderKey = "music.lyrics.sourceOrder"
    private static let lyricOrderVersionKey = "music.lyrics.sourceOrder.version"
    private(set) var lyricSourceOrder: [LyricSource] {
        didSet { defaults.set(lyricSourceOrder.map(\.rawValue), forKey: Self.lyricOrderKey) }
    }
    private var lyricSourcePreferences: [String: String] {
        didSet { defaults.set(lyricSourcePreferences, forKey: "music.lyrics.sources") }
    }
    private var rejectedLyricCandidates: [String: [String]] {
        didSet { defaults.set(rejectedLyricCandidates, forKey: "music.lyrics.rejectedCandidates") }
    }
    @ObservationIgnored private var lyricSelectionRevisions: [String: UInt] = [:]
    private var offsets: [String: Double] {
        didSet { defaults.set(offsets, forKey: "music.offsets") }
    }
    var offset: Double { track.map { lyricOffset(for: lyricLibrary.id(for: $0)) } ?? 0 }

    func lyricOffset(for key: String) -> Double {
        lyricLibrary.keys(for: key).lazy.compactMap { self.offsets[$0] }.first(where: \.isFinite) ?? 0
    }

    func libraryLyricsAreAdjusted(_ entry: LyricLibraryEntry) -> Bool {
        guard !entry.isInstrumental else { return false }
        return entry.locked || entry.edited == true || entry.manuallySelectedSource == true ||
            lyricOffset(for: entry.id) != 0 ||
            lyricSourcePreference(for: entry.track).map { $0 != .automatic } == true
    }

    func libraryRematchGroup(for entry: LyricLibraryEntry) -> LyricLibraryRematchGroup {
        if entry.locked { return .manual }
        if libraryLyricsAreAdjusted(entry) { return .adjusted }
        return entry.lines.isEmpty ? .missing : .matched
    }

    private func lyricKeys(for track: Track) -> [String] {
        let keys = lyricLibrary.keys(for: lyricLibrary.id(for: track))
        return keys.contains(track.key) ? keys : keys + [track.key]
    }

    init(defaults: UserDefaults) {
        self.defaults = defaults
        showMusic = defaults.object(forKey: "music.enabled") as? Bool ?? true
        let lyricsOptions = NotchLyricsOptions.load(from: defaults)
        capsuleLighting = .load(.capsule, defaults: defaults, lyrics: lyricsOptions)
        lyricLighting = .load(.lyrics, defaults: defaults, lyrics: lyricsOptions)
        savedCapsuleSpectrumResponse = Self.boundedSpectrumResponse(
            defaults.object(forKey: "music.capsuleSpectrumResponse") as? Double ?? 1)
        savedExpandedSpectrumResponse = Self.boundedSpectrumResponse(
            defaults.object(forKey: "music.expandedSpectrumResponse") as? Double ?? 1)
        notchLyrics = lyricsOptions
        spectrumEnabled = defaults.bool(forKey: "music.spectrum")
        let calibration = defaults.double(forKey: "music.playbackCalibration")
        playbackCalibration = calibration.isFinite ? min(3, max(-3, calibration)) : 0
        onlineLyrics = defaults.object(forKey: "music.lyrics.online") as? Bool ?? true
        let saved = (defaults.stringArray(forKey: Self.lyricOrderKey) ?? []).compactMap(LyricSource.init(rawValue:))
        var seen = Set<LyricSource>()
        let configured = saved.filter {
            LyricSource.defaultOrder.contains($0) && seen.insert($0).inserted
        }
        let shouldMigrate = defaults.integer(forKey: Self.lyricOrderVersionKey) == 0
        // Earlier releases could persist the default list before all providers were available.
        let followsOldDefault = shouldMigrate && LyricSource.previousDefaultOrder.starts(with: configured)
        let order = followsOldDefault ? LyricSource.defaultOrder : configured + LyricSource.defaultOrder.filter { !seen.contains($0) }
        lyricSourceOrder = order
        if shouldMigrate {
            if followsOldDefault && !configured.isEmpty { defaults.set(order.map(\.rawValue), forKey: Self.lyricOrderKey) }
            defaults.set(1, forKey: Self.lyricOrderVersionKey)
        }
        offsets = defaults.dictionary(forKey: "music.offsets") as? [String: Double] ?? [:]
        lyricSourcePreferences = defaults.dictionary(forKey: "music.lyrics.sources") as? [String: String] ?? [:]
        rejectedLyricCandidates = defaults.dictionary(forKey: "music.lyrics.rejectedCandidates") as? [String: [String]] ?? [:]
    }

    private static func boundedSpectrumResponse(_ value: Double) -> Double {
        guard value.isFinite else { return 1 }
        return min(spectrumResponseRange.upperBound, max(spectrumResponseRange.lowerBound, value))
    }

    func start() {
        guard previewSpectrum == nil else { return }
        guard playbackDisplayEnabled, polling == nil else { return }
        if let executable = SystemMedia.executable {
            polling = Task { [weak self] in
                guard let self else { return }
                await lyricLibrary.load()
                guard !Task.isCancelled else { return }
                async let calibration: Void = refreshSystemPlaybackClock(using: executable)
                await observeSystemMedia(using: executable)
                await calibration
            }
            return
        }
        polling = Task {
            await lyricLibrary.load()
            while !Task.isCancelled {
                await poll()
                try? await Task.sleep(for: .seconds(track == nil ? 2 : 1))
            }
        }
    }

    private func updatePlaybackObservation() {
        if playbackDisplayEnabled {
            start()
        } else if previewSpectrum == nil {
            stop()
            lastSystemSnapshot = nil
            lastSystemEventSnapshot = nil
            select(nil)
        }
        onDisplayChange?()
    }

    func stop() {
        polling?.cancel()
        polling = nil
        webDurationProbe?.cancel()
        competingPlayback = nil
    }

    private func observeSystemMedia(using executable: URL) async {
        while !Task.isCancelled {
            let stream = SystemMedia.stream(using: executable)
            let initial = await SystemMedia.snapshot(using: executable)
            guard !Task.isCancelled else { return }
            if let initial { applySystemSnapshot(initial) }
            else { handleMissingSystemPlayback() }
            var pending = Data()
            var hasSession = initial?.bundleIdentifier != nil
            for await bytes in stream {
                guard !Task.isCancelled else { return }
                pending.append(bytes)
                while let newline = pending.firstIndex(of: 10) {
                    let line = pending[..<newline]
                    pending.removeSubrange(...newline)
                    guard let event = try? JSONDecoder().decode(SystemMedia.Event.self, from: line),
                          event.type == "data" else { continue }
                    if let snapshot = event.payload, snapshot.bundleIdentifier != nil {
                        hasSession = true
                        applySystemSnapshot(snapshot)
                    } else if hasSession {
                        // The helper can emit an empty event before the next player takes over.
                        let current = await SystemMedia.snapshot(using: executable)
                        guard !Task.isCancelled else { return }
                        if let current {
                            applySystemSnapshot(current)
                        } else {
                            handleMissingSystemPlayback()
                        }
                        hasSession = current?.bundleIdentifier != nil
                    }
                }
                if pending.count > 1_048_576 { pending.removeAll() }
            }
            guard !Task.isCancelled else { return }
            neteaseStatus = "系统播放连接已中断，正在重连。"
            try? await Task.sleep(for: .seconds(2))
        }
    }

    private func refreshSystemPlaybackClock(using executable: URL) async {
        while !Task.isCancelled {
            let interval: Duration = track?.estimatedPosition == true ? .seconds(1) : .milliseconds(2_500)
            do { try await Task.sleep(for: interval) } catch { return }
            checkAppleMusicWebPlayback()
            if let interruption = competingPlayback, let current = track {
                await refreshCompetingPlayback(interruption, current: current, using: executable)
                continue
            }
            if let current = observedTrack, current.player == .netease, !current.playing,
               !Self.isRunningPlayer(current) {
                handleMissingSystemPlayback()
            }
            if ignoresCurrentWebPlayback || track?.webDurationVerified == true { continue }
            guard let current = track, current.systemSession, current.playing,
                  playbackCommand == nil, confirmingPlaybackSeeks == 0 else { continue }
            if !current.estimatedPosition, let lastSystemClockUpdate,
               ContinuousClock.now - lastSystemClockUpdate < .milliseconds(1_250) { continue }
            let revision = systemPlaybackRevision
            guard let snapshot = await SystemMedia.snapshot(using: executable, timeout: 0.65),
                  !Task.isCancelled, playbackCommand == nil, revision == systemPlaybackRevision,
                  confirmingPlaybackSeeks == 0,
                  track?.key == current.key, track?.pid == current.pid else { continue }
            // The stream still owns playback and track transitions. The probe can
            // supplement the clock if a sample was missed without replacing the session.
            applySystemSnapshot(snapshot, clockOnly: true)
        }
    }

    private static func isRunningPlayer(_ track: Track) -> Bool {
        guard track.pid > 0, let player = NSRunningApplication(processIdentifier: track.pid) else { return false }
        return !player.isTerminated && player.bundleIdentifier == track.player.rawValue
    }

    private func handleMissingSystemPlayback() {
        if observedTrack != nil { systemPlaybackRevision &+= 1 }
        lastSystemSnapshot = nil
        lastSystemEventSnapshot = nil
        selectSystemTrack(nil)
    }

    private func selectSystemTrack(_ incoming: Track?) {
        // A newly preferred system session doesn't establish that the music shown by LumiBar stopped.
        if let current = track, current.keepsSelection(over: incoming), Self.isRunningPlayer(current) {
            if competingPlayback == nil {
                competingPlayback = CompetingPlayback(alternate: incoming)
            } else {
                competingPlayback?.alternate = incoming
            }
            return
        }
        competingPlayback = nil
        select(incoming, checksAnchorOrder: false)
    }

    private func refreshCompetingPlayback(_ interruption: CompetingPlayback, current: Track,
                                         using executable: URL) async {
        guard Self.isRunningPlayer(current) else { endCompetingPlayback(); return }
        let revision = systemPlaybackRevision
        async let system = SystemMedia.snapshot(using: executable, timeout: 0.65)
        let trusted = AXIsProcessTrusted()
        let sample: (playing: Bool?, track: Track?)
        let hasPlayerState: Bool
        if current.player == .netease {
            sample = await NeteaseBridge.shared.sampleLocalPlayback(for: current, trusted: trusted)
            hasPlayerState = true
        } else if trusted, let playing = await DesktopPlaybackMenu.shared.playing(current) {
            sample = (playing, nil)
            hasPlayerState = true
        } else {
            let audio = AudioPlayback.applicationObjects(pid: current.pid, bundleID: current.player.rawValue)
            sample = (AudioPlayback.hasOutput(audio) ? true : nil, nil)
            hasPlayerState = false
        }
        let snapshot = await system
        guard !Task.isCancelled, competingPlayback?.id == interruption.id,
              let latest = track, latest.sharesPlayer(with: current), latest.key == current.key else { return }
        guard Self.isRunningPlayer(latest) else { endCompetingPlayback(); return }
        if revision == systemPlaybackRevision, let snapshot, let systemTrack = snapshot.track(at: .now),
           !latest.keepsSelection(over: systemTrack) {
            applySystemSnapshot(snapshot)
            if competingPlayback == nil { return }
        }
        guard revision == systemPlaybackRevision, playbackCommand == nil, confirmingPlaybackSeeks == 0,
              latest.playing == current.playing else { return }
        if let playing = sample.playing {
            competingPlayback?.lastConfirmation = .now
            if hasPlayerState {
                selectLocalPlayback(latest, playing: playing, live: sample.track)
            }
        } else if latest.playing,
                  ContinuousClock.now - interruption.lastConfirmation >= .seconds(2) {
            endCompetingPlayback()
        }
    }

    private func selectLocalPlayback(_ current: Track, playing: Bool, live: Track?) {
        guard live != nil || playing != current.playing else { return }
        var next = current
        if let live, !NeteaseBridge.matchesRecording(current, live) {
            next = live
            next.systemSession = true
        } else if let live, !live.estimatedPosition {
            next.setPlaybackPosition(live.position, at: live.observedAt)
            next.estimatedPosition = false
        } else if playing != next.playing {
            next.setPlaybackPosition(current.position(at: .now))
            next.estimatedPosition = true
        }
        next.playing = playing
        next.playbackRate = playing ? max(1, next.playbackRate) : 0
        if next != current { select(next, checksAnchorOrder: false) }
    }

    private func endCompetingPlayback() {
        let alternate = competingPlayback?.alternate
        competingPlayback = nil
        select(alternate, checksAnchorOrder: false)
    }

    private func applySystemSnapshot(_ snapshot: SystemMedia.Snapshot, clockOnly: Bool = false) {
        let now = Date.now
        let previous = observedTrack
        var preservesTimeline = false
        var seeksOnWebPage = false
        var next: Track?
        if clockOnly {
            guard let previous, let calibrated = snapshot.calibrating(previous, at: now) else { return }
            next = calibrated
        } else {
            next = snapshot.track(at: now)
            if next == nil, snapshot.bundleIdentifier == nil || snapshot.bundleIdentifier == Player.netease.rawValue {
                handleMissingSystemPlayback()
                return
            }
            if let incoming = next, incoming.player == .netease, !Self.isRunningPlayer(incoming) {
                if let previous, previous.player == .netease, !Self.isRunningPlayer(previous) {
                    handleMissingSystemPlayback()
                }
                return
            }
        }
        if !clockOnly, var incoming = next, AppleMusicWebPlayback.reads(incoming),
           incoming.browserLyricOrigin != .videoSite, incoming.lyricMediaKind != .playbackOnly {
            if let previous, previous.webDurationVerified, AppleMusicWebPlayback.sameTrack(previous, incoming) {
                if let lastSystemEventSnapshot {
                    seeksOnWebPage = snapshot.signalsSeek(after: lastSystemEventSnapshot)
                }
                incoming.duration = previous.duration
                incoming.webDurationVerified = true
                incoming.browserLyricOrigin = .musicSite
                // MediaRemote may publish a position from a different timeline for this same song.
                incoming.setPlaybackPosition(previous.position, at: previous.observedAt)
                incoming.estimatedPosition = true
            } else if appleMusicLyricConnection.canSearch, let previous, previous.duration > 0,
                      AppleMusicWebPlayback.sameTrack(previous, incoming), incoming.position <= previous.duration {
                // Firefox may grow the system-reported duration throughout the same web track.
                incoming.duration = previous.duration
            }
            next = incoming
        }
        if var incoming = next, let previous, incoming.player == previous.player, incoming.pid == previous.pid,
           previous.systemSession, let last = lastSystemSnapshot {
            let sameTrack = incoming.key == previous.key
            if sameTrack, incoming.lyricMediaKind == .uncertain { incoming.lyricMediaKind = previous.lyricMediaKind }
            if sameTrack, incoming.browserLyricOrigin == .unverified { incoming.browserLyricOrigin = previous.browserLyricOrigin }
            let reference = clockOnly ? last : lastSystemEventSnapshot
            let timestamp = snapshot.timestampEpochMicros
            if reference?.elapsedTimeMicros != nil, !incoming.estimatedPosition,
               let timestamp, let latest = reference?.timestampEpochMicros, timestamp < latest { return }
            let clockPredatesProbe = timestamp.flatMap { time in last.timestampEpochMicros.map { time < $0 } } ?? false
            if sameTrack, incoming.estimatedPosition || clockPredatesProbe {
                // A stream event can update playback state without supplying a
                // usable elapsed anchor. Keep the already verified clock.
                if incoming.playing != previous.playing || incoming.playbackRate != previous.playbackRate {
                    incoming.setPlaybackPosition(previous.position(at: now), at: now)
                } else {
                    incoming.setPlaybackPosition(previous.position, at: previous.observedAt)
                }
                incoming.estimatedPosition = previous.estimatedPosition
                preservesTimeline = true
            } else if sameTrack, last.elapsedTimeMicros != nil, last.timestampEpochMicros == snapshot.timestampEpochMicros {
                if last.elapsedTimeMicros == snapshot.elapsedTimeMicros {
                    if incoming.playing != previous.playing || incoming.playbackRate != previous.playbackRate {
                        incoming.setPlaybackPosition(previous.position(at: now), at: now)
                    } else {
                        incoming.setPlaybackPosition(previous.position, at: previous.observedAt)
                    }
                } else {
                    // Some players change elapsed time on seek without supplying a new timestamp.
                    incoming.setPlaybackPosition(incoming.position, at: now)
                }
            }
            next = incoming
        }
        let reportedNewAnchor = !preservesTimeline && (
            lastSystemSnapshot?.timestampEpochMicros != snapshot.timestampEpochMicros
                || lastSystemSnapshot?.elapsedTimeMicros != snapshot.elapsedTimeMicros
        )
        if previous != next || reportedNewAnchor { systemPlaybackRevision &+= 1 }
        if !preservesTimeline {
            if let next, !next.estimatedPosition,
               previous?.key != next.key || previous?.pid != next.pid
                || previous?.playing != next.playing || previous?.playbackRate != next.playbackRate
                || reportedNewAnchor {
                lastSystemClockUpdate = .now
            }
            lastSystemSnapshot = snapshot
        }
        if !clockOnly, snapshot.elapsedTimeMicros != nil || !preservesTimeline {
            lastSystemEventSnapshot = snapshot.elapsedTimeMicros == nil ? nil : snapshot
        }
        if clockOnly, previous == next { return }
        neteaseStatus = next?.player == .netease ? "已通过系统播放连接网易云音乐。"
            : "通过 macOS 正在播放自动识别播放器。"
        selectSystemTrack(next)
        checkAppleMusicWebPlayback(force: seeksOnWebPage)
    }

    func checkAppleMusicWebPlayback(force: Bool = false) {
        guard let current = observedTrack, shouldCheckAppleMusicWebPage(current, acceptsPaused: force) else { return }
        if webDurationProbe != nil {
            if force { urgentWebProbePending = true }
            return
        }
        if !force, let last = lastWebDurationProbe, AppleMusicWebPlayback.sameTrack(current, last.track),
           Date.now.timeIntervalSince(last.time) < 4 { return }
        lastWebDurationProbe = (current, .now)
        AppleMusicWebPlayback.report("Checking \(current.player.rawValue) for Apple Music")
        webDurationProbe = Task { [weak self] in
            defer { self?.finishAppleMusicWebProbe() }
            if force {
                do { try await Task.sleep(for: .milliseconds(120)) } catch { return }
            }
            let sample = await Task.detached(priority: .utility) {
                AppleMusicWebPlayback.sample(for: current)
            }.value
            guard let self else { return }
            AppleMusicWebPlayback.report("Web playback verification returned a sample: \(sample != nil)")
            guard !Task.isCancelled, !urgentWebProbePending, let sample,
                  var latest = self.observedTrack, self.shouldCheckAppleMusicWebPage(latest, acceptsPaused: force),
                  AppleMusicWebPlayback.sameTrack(latest, current),
                  latest.playing == current.playing, latest.playbackRate == current.playbackRate else { return }
            let firstVerification = !latest.webDurationVerified
            latest.duration = sample.duration
            latest.webDurationVerified = true
            latest.browserLyricOrigin = .musicSite
            latest.setPlaybackPosition(sample.position, at: sample.observedAt)
            latest.estimatedPosition = false
            if firstVerification { self.rememberLyrics(for: latest, lines: [], source: nil) }
            self.selectSystemTrack(latest)
            AppleMusicWebPlayback.report("Web playback visible: \(self.track != nil), lyrics loading: \(self.lyricsLoading)")
        }
    }

    private func finishAppleMusicWebProbe() {
        webDurationProbe = nil
        guard urgentWebProbePending else { return }
        urgentWebProbePending = false
        guard !Task.isCancelled else { return }
        checkAppleMusicWebPlayback(force: true)
    }

    private func shouldCheckAppleMusicWebPage(_ track: Track, acceptsPaused: Bool) -> Bool {
        guard AppleMusicWebPlayback.reads(track),
              track.browserLyricOrigin != .videoSite, track.lyricMediaKind != .playbackOnly else { return false }
        if track.webDurationVerified {
            return (track.playing || acceptsPaused || confirmingPlaybackSeeks > 0) && allowsLyrics(for: track)
        }
        if track.browserLyricOrigin == .unverified,
           notchLyrics.onlyAcceptsVerifiedWebMusic
            || (track.playing && (track.lyricMediaKind == .uncertain || competingPlayback != nil)) { return true }
        return appleMusicLyricConnection.canSearch && allowsLyrics(for: track)
    }

    @discardableResult
    func control(_ command: SystemMedia.Command, trackKey: String, expectedPID: pid_t? = nil) async -> Bool {
        guard previewSpectrum == nil, let executable = SystemMedia.executable else { return false }
        if case .seek = command {
            // A newer seek can abandon the last confirmation while its helper is still returning.
            while playbackCommand != nil {
                do { try await Task.sleep(for: .milliseconds(20)) } catch { return false }
            }
        }
        guard !Task.isCancelled, playbackCommand == nil, let current = track, current.key == trackKey,
              current.systemSession, expectedPID == nil || current.pid == expectedPID else { return false }
        return await sendPlayback(command, to: current, using: executable)
    }

    func controlFromCapsule(_ command: SystemMedia.Command, session: Track) async -> Bool {
        if case .seek = command { return false }
        guard previewSpectrum == nil, let executable = SystemMedia.executable else { return false }
        while playbackCommand != nil {
            do { try await Task.sleep(for: .milliseconds(20)) } catch { return false }
        }
        guard !Task.isCancelled, let current = track ?? (awaitingTrackNavigation ? session : nil),
              current.systemSession, current.player == session.player, current.pid == session.pid else { return false }
        return await sendPlayback(command, to: current, using: executable, allowingTrackChanges: true)
    }

    private func sendPlayback(_ command: SystemMedia.Command, to current: Track, using executable: URL,
                              allowingTrackChanges: Bool = false) async -> Bool {
        playbackCommand = command
        systemPlaybackRevision &+= 1
        trackNavigationDeadline = nil
        let result = await SystemMedia.send(command, to: current, using: executable, allowingTrackChanges: allowingTrackChanges,
                                            onlyVerifiedWebMusic: notchLyrics.onlyAcceptsVerifiedWebMusic)
        if let result, result.before == nil, command == .playPause, !Task.isCancelled {
            await refreshLocalAfterToggle(current)
        }
        playbackCommand = nil
        guard let receipt = result, !Task.isCancelled, !ignoresCurrentWebPlayback else { return false }
        if (command == .previous || command == .next), track == nil || track?.key == current.key {
            trackNavigationDeadline = .now + .seconds(3)
        }
        if case .seek(let target) = command {
            let reportedBaseline = current.webDurationVerified ? nil : receipt.before?.track(at: receipt.sentAt).flatMap {
                $0.key == current.key && $0.pid == current.pid && !$0.estimatedPosition && $0.duration > 0 ? $0 : nil
            }
            let confirmation = SystemMedia.SeekConfirmation(before: reportedBaseline ?? current, target: target, sentAt: receipt.sentAt)
            return await confirmSeek(confirmation, initialSnapshot: receipt.before, using: executable)
        }
        return true
    }

    private func refreshLocalAfterToggle(_ current: Track) async {
        // A successful AX press can precede a desktop player's menu title change.
        // Only retry the read, never the toggle. Stop as soon as the session changes.
        let delays = current.player == .netease ? [110, 110, 110] : [60, 100, 180, 320, 480, 600]
        for delay in delays {
            do { try await Task.sleep(for: .milliseconds(delay)) } catch { return }
            guard let visible = track, visible.sharesPlayer(with: current), visible.key == current.key,
                  visible.playing == current.playing, Self.isRunningPlayer(visible) else { return }
            let sample: (playing: Bool?, track: Track?)
            if current.player == .netease {
                sample = await NeteaseBridge.shared.sampleLocalPlayback(for: current, trusted: AXIsProcessTrusted())
            } else {
                sample = (await DesktopPlaybackMenu.shared.playing(current), nil)
            }
            guard !Task.isCancelled, let latest = track, latest.sharesPlayer(with: current),
                  latest.key == current.key else { return }
            if latest.playing != current.playing { return }
            guard let playing = sample.playing, playing != current.playing else { continue }
            selectLocalPlayback(latest, playing: playing, live: sample.track)
            return
        }
    }

    private func confirmSeek(_ seek: SystemMedia.SeekConfirmation, initialSnapshot: SystemMedia.Snapshot?,
                             using executable: URL) async -> Bool {
        confirmingPlaybackSeeks += 1
        defer { confirmingPlaybackSeeks -= 1 }
        let snapshotTime = ContinuousClock.now + .milliseconds(950)
        let deadline = snapshotTime + .milliseconds(1_350)
        if seek.before.webDurationVerified { return await confirmWebSeek(seek, until: deadline) }
        if initialSnapshot == nil { return await confirmLocalNeteaseSeek(seek, until: deadline) }
        var checkedSnapshot = false
        while !Task.isCancelled, !ignoresCurrentWebPlayback {
            if let reported = track {
                guard reported.key == seek.before.key, reported.pid == seek.before.pid else { return false }
                if seek.alreadyAtTarget || seek.accepts(reported) { return true }
            }
            let now = ContinuousClock.now
            guard now < deadline else { break }
            if !checkedSnapshot, now >= snapshotTime {
                checkedSnapshot = true
                if let snapshot = await SystemMedia.snapshot(using: executable, timeout: 0.65), !Task.isCancelled,
                   track.map({ $0.key == seek.before.key && $0.pid == seek.before.pid }) != false,
                   snapshot.matches(seek.before) {
                    let receivedAt = Date.now
                    if var reported = snapshot.track(at: receivedAt) {
                        let last = lastSystemSnapshot ?? initialSnapshot
                        if snapshot.timestampEpochMicros == last?.timestampEpochMicros,
                           snapshot.elapsedTimeMicros != last?.elapsedTimeMicros {
                            reported.setPlaybackPosition(reported.position, at: receivedAt)
                        }
                        if seek.accepts(reported) { applySystemSnapshot(snapshot) }
                    }
                }
            } else {
                do { try await Task.sleep(until: min(now + .milliseconds(80), deadline), clock: .continuous) }
                catch { break }
            }
        }
        return false
    }

    private func confirmLocalNeteaseSeek(_ seek: SystemMedia.SeekConfirmation, until deadline: ContinuousClock.Instant) async -> Bool {
        while !Task.isCancelled, ContinuousClock.now < deadline {
            guard let current = track, current.sharesPlayer(with: seek.before), current.key == seek.before.key else { return false }
            if seek.alreadyAtTarget || seek.accepts(current) { return true }
            let sample = await NeteaseBridge.shared.sampleLocalPlayback(for: current, trusted: AXIsProcessTrusted())
            guard !Task.isCancelled, let latest = track, latest.sharesPlayer(with: current), latest.key == current.key else { return false }
            if let live = sample.track, !live.estimatedPosition, NeteaseBridge.matchesRecording(latest, live) {
                selectLocalPlayback(latest, playing: live.playing, live: live)
                if let updated = track, seek.accepts(updated) { return true }
            }
            do { try await Task.sleep(for: .milliseconds(120)) } catch { return false }
        }
        return false
    }

    private func confirmWebSeek(_ seek: SystemMedia.SeekConfirmation, until deadline: ContinuousClock.Instant) async -> Bool {
        var nextSample = ContinuousClock.now
        while !Task.isCancelled, !ignoresCurrentWebPlayback {
            guard let reported = track, reported.key == seek.before.key, reported.pid == seek.before.pid else { return false }
            if seek.alreadyAtTarget || seek.accepts(reported) { return true }
            let now = ContinuousClock.now
            guard now < deadline else { return false }
            if now >= nextSample, webDurationProbe == nil {
                checkAppleMusicWebPlayback(force: true)
                nextSample = now + .milliseconds(350)
            }
            do { try await Task.sleep(until: min(now + .milliseconds(70), deadline), clock: .continuous) }
            catch { return false }
        }
        return false
    }

    func retryAutomation() {
        deniedPlayers = []
        automationError = nil
    }

    func connectNetease() {
        guard previewSpectrum == nil else { return }
        if SystemMedia.refreshExecutable() != nil {
            start()
            neteaseStatus = track?.player == .netease ? "已通过系统播放连接网易云音乐。"
                : "请在网易云音乐里播放一首歌，Barbarbar 会通过系统播放会话识别。"
            return
        }
        let options = ["AXTrustedCheckOptionPrompt": true] as CFDictionary
        if AXIsProcessTrustedWithOptions(options) {
            neteaseStatus = "已授权。请在网易云音乐中播放一首歌。"
        } else {
            neteaseStatus = "请在「隐私与安全性 → 辅助功能」打开 Barbarbar，再在网易云音乐中播放一首歌。"
        }
    }

    func adjustOffset(_ delta: Double) {
        guard let track else { return }
        adjustOffset(delta, for: lyricLibrary.id(for: track))
    }

    func adjustOffset(_ delta: Double, for key: String) {
        guard delta.isFinite else { return }
        // Keep earlier half-second offsets while allowing the island's 0.2-second steps.
        let bounded = max(-60, min(60, lyricOffset(for: key) + delta))
        let next = (bounded * 10).rounded() / 10
        var updated = offsets
        for alias in lyricLibrary.keys(for: key) { updated.removeValue(forKey: alias) }
        updated[lyricLibrary.id(for: key)] = next == 0 ? nil : next
        offsets = updated
    }

    func chooseLyricSource(_ source: LyricSource) {
        guard previewSpectrum == nil, let track, lyricSourceChoices.contains(source),
              !isErasingLyrics(for: track), !isWritingLyrics(for: track) else { return }
        guard clearLyricLocks(for: track) else {
            lyricSourceFeedback = .error("无法取消锁定。")
            return
        }
        let key = lyricLibrary.id(for: track)
        removedCurrentLyrics = nil
        lyricLibrary.unlock(key)
        setLyricSourcePreference(source == .automatic ? nil : source, for: track)
        loadLyrics()
    }

    func unlockLibraryLyrics(for entry: LyricLibraryEntry) -> Bool {
        guard previewSpectrum == nil, entry.locked, entry.source != .local,
              !isErasingLyrics(for: entry.track), !isWritingLyrics(for: entry.track), clearLyricLocks(for: entry.track) else { return false }
        setLyricSourcePreference(.automatic, for: entry.track)
        lyricLibrary.unlock(entry.id)
        if track.map({ lyricLibrary.id(for: $0) }) == entry.id { loadLyrics() }
        return true
    }

    func lockLyricCandidate(_ selection: RankedLyric, for track: Track, results: [RankedLyric],
                            completion: @escaping (Bool) -> Void) {
        guard previewSpectrum == nil, selection.canLock(for: track),
              !lyricRejections(for: track).contains(selection.id) else { completion(false); return }

        let candidate = selection.candidate
        let lock = LockedLyrics(source: candidate.source, candidateID: candidate.id, lines: candidate.lines,
                                translationSource: selection.translationSource)
        writeLocalLyrics(for: track) { [lyricFileStore] key in
            try await lyricFileStore.lock(lock, key: key)
        } completion: { key, outcome in
            if case .failure(let error) = outcome {
                if self.isCurrentLyricTrack(track) {
                    self.lyricSourceFeedback = .error((error as? LyricFileError) == .tooLarge
                        ? "这份歌词过大，无法锁定。" : "无法保存手选歌词。")
                }
                completion(false)
                return
            }
            self.lyricLibrary.unlock(key)
            self.setLyricSourcePreference(lock.source, for: track)
            let decisions = results.contains(where: { $0.id == selection.id }) ? results : [selection]
            self.rememberLyrics(for: track, lines: lock.lines, source: lock.source, id: lock.candidateID,
                                translation: lock.translationSource, locked: true, decisions: decisions, replacingGroup: true)
            if self.isCurrentLyricTrack(track) {
                self.lyricsLoading = false
                self.lyricSourceFeedback = nil
                self.applyLyricSelection(lock.lines, source: lock.source, id: lock.candidateID,
                                         translationSource: lock.translationSource, locked: true)
                if !self.localLyricsLoaded { self.loadLyrics() }
            }
            completion(true)
        }
    }

    func lyricRejections(for track: Track) -> Set<String> {
        Set(lyricKeys(for: track).flatMap { rejectedLyricCandidates[$0] ?? [] })
    }

    private func hasRejectedLyricLock(for track: Track) -> Bool {
        guard let stored = lyricLibrary.entries[lyricLibrary.id(for: track)], stored.locked,
              let selection = stored.selectionID else { return false }
        return lyricRejections(for: track).contains(selection)
    }

    func displayedLibraryLyrics(_ entry: LyricLibraryEntry) -> LyricLibraryEntry {
        let rejected = entry.selectionID.map { lyricRejections(for: entry.track).contains($0) } ?? false
        guard entry.isInstrumental || rejected else { return entry }
        var hidden = entry
        hidden.source = nil
        hidden.translationSource = nil
        hidden.selectionID = nil
        hidden.lines = []
        hidden.locked = false
        hidden.manuallySelectedSource = nil
        if entry.isInstrumental { hidden.edited = nil }
        return hidden
    }

    func setLibraryInstrumental(_ instrumental: Bool, for songs: [LyricLibraryEntry]) {
        let songs = songs.filter { $0.isInstrumental != instrumental && !libraryEntryIsRemoved($0.track) && !isWritingLyrics(for: $0.track) }
        guard !songs.isEmpty else { return }
        let currentID = track.map { lyricLibrary.id(for: $0) }
        let updatesCurrent = songs.contains { $0.id == currentID }
        lyricLibrary.setInstrumental(instrumental, for: songs, persist: previewSpectrum == nil)
        if updatesCurrent {
            if previewSpectrum == nil {
                reloadTrackLyrics()
            } else if let currentID {
                let entry = lyricLibrary.entries[currentID].map(displayedLibraryLyrics)
                lyrics = entry?.lines ?? []
                lyricsProvider = entry?.source?.title
            }
        }
    }

    func setLyricMatchRejected(_ rejected: Bool, id: String, for entry: LyricLibraryEntry) {
        let basis = entry.track
        guard !libraryEntryIsRemoved(basis), !isWritingLyrics(for: basis), let prefix = id.split(separator: ":", maxSplits: 1).first,
              let source = LyricSource(rawValue: String(prefix)), source != .automatic, source != .local else { return }
        let key = lyricLibrary.id(for: basis)
        let stored = lyricLibrary.entries[key] ?? entry
        var excluded = lyricRejections(for: basis)
        if rejected { guard excluded.insert(id).inserted else { return } }
        else { guard excluded.remove(id) != nil else { return } }

        var updated = rejectedLyricCandidates
        for alias in lyricKeys(for: basis) {
            updated.removeValue(forKey: alias)
            lyricSelectionRevisions[alias, default: 0] &+= 1
        }
        updated[key] = excluded.isEmpty ? nil : excluded.sorted()
        rejectedLyricCandidates = updated

        let playing = track.map { lyricLibrary.id(for: $0) } == key
        if rejected, [stored.selectionID, playing ? activeLyricCandidateID : nil].contains(id) {
            setLyricSourcePreference(nil, for: basis)
            if playing { lyrics = []; lyricsProvider = nil }
        } else if !rejected, stored.locked, stored.selectionID == id {
            setLyricSourcePreference(stored.source, for: basis)
        }
        if playing { loadLyrics() }
    }

    private func applyLyricSelection(_ lines: [Lyric], source: LyricSource, id: String? = nil,
                                    translationSource: LyricSource? = nil, locked: Bool = false) {
        // A provider may correct words, timings or translations without changing its ID.
        if lyrics != lines {
            lyrics = lines
        }
        lyricsProvider = (source == .netease ? "网易云" : source.title) + " "
        activeLyricCandidateID = id
        activeLyricTranslationSource = translationSource
        lyricCandidateLocked = locked
    }

    func moveLyricSource(_ source: LyricSource, by offset: Int) {
        guard let index = lyricSourceOrder.firstIndex(of: source), lyricSourceOrder.indices.contains(index + offset) else { return }
        lyricSourceOrder.swapAt(index, index + offset)
    }

    func resetLyricSourceOrder() {
        lyricSourceOrder = LyricSource.defaultOrder
    }

    func refreshAppleMusicLyricConnection(reload: Bool = false, allowKeychainPrompt: Bool = false) async {
        guard previewSpectrum == nil else { return }
        let update = await AppleMusicLyrics.shared.connection(allowKeychainPrompt: allowKeychainPrompt)
        if appleMusicLyricConnection != update {
            appleMusicLyricConnection = update
            if reload {
                checkAppleMusicWebPlayback(force: true)
                loadLyrics()
            }
        }
    }

    func importLyrics(for requestedTrack: Track? = nil, onResult: ((LyricOperationFeedback) -> Void)? = nil) {
        guard previewSpectrum == nil, let track = requestedTrack ?? track, !isInstrumental(track),
              requestedTrack != nil || allowsLyrics(for: track) else { return }
        let picker = NSOpenPanel()
        picker.title = "导入同步歌词"
        picker.allowedContentTypes = LocalLyricFile.allCases.map(\.contentType)
        picker.begin { [weak self] response in
            MainActor.assumeIsolated {
                guard response == .OK, let url = picker.url, let self,
                      requestedTrack != nil || self.isCurrentLyricTrack(track) else { return }
                self.importLyricFile(at: url, for: track) { feedback in
                    if let onResult { onResult(feedback) }
                    else if self.isCurrentLyricTrack(track) { self.lyricSourceFeedback = feedback }
                }
            }
        }
    }

    private func importLyricFile(at url: URL, for track: Track, completion: @escaping (LyricOperationFeedback) -> Void) {
        writeLocalLyrics(for: track) { [lyricFileStore] key in
            try await lyricFileStore.importFile(at: url, for: track, key: key)
        } completion: { key, outcome in
            switch outcome {
            case .failure(let error):
                switch error as? LyricFileError {
                case .unreadable: completion(.error("无法读取这个歌词文件。"))
                case .unsynced: completion(.warning("这个文件没有可用的同步歌词。"))
                default: completion(.error("无法保存本地歌词。"))
                }
            case .success(let imported):
                let previousOffset = self.lyricOffset(for: key)
                let usedFileTimeline = imported.usesFileTimeline && previousOffset != 0
                if usedFileTimeline { self.adjustOffset(-previousOffset, for: key) }
                self.applySavedLocalLyrics(imported.lines, edited: false, for: track, key: key)
                completion(.success(usedFileTimeline ? "已导入歌词，采用文件时间轴，本曲时移已归零。" : "已导入本地歌词。"))
            }
        }
    }

    func libraryEntryIsRemoved(_ track: Track) -> Bool {
        isErasingLyrics(for: track) || removedCurrentLyrics.map { matchesRemovedEntry($0, track: track) } == true
    }

    private func isErasingLyrics(for track: Track) -> Bool {
        removingLyrics.map { matchesRemovedEntry($0, track: track) } == true
    }

    private func matchesRemovedEntry(_ entry: LyricLibraryEntry, track: Track) -> Bool {
        let key = lyricLibrary.id(for: track)
        if key == entry.id { return true }
        if lyricLibrary.entries[key] != nil { return false }
        return entry.canGroup(with: LyricLibraryEntry(track: track))
    }

    func saveEditedLyrics(_ lines: [Lyric], for entry: LyricLibraryEntry, completion: @escaping (Bool) -> Void) {
        guard previewSpectrum == nil else { completion(false); return }
        let track = entry.track
        writeLocalLyrics(for: track) { [lyricFileStore] key in
            try await lyricFileStore.saveEdited(lines, for: track, key: key)
        } completion: { key, outcome in
            guard case .success = outcome else { completion(false); return }
            self.applySavedLocalLyrics(lines, edited: true, for: track, key: key)
            completion(true)
        }
    }

    private func applySavedLocalLyrics(_ lines: [Lyric], edited: Bool, for track: Track, key: String) {
        lyricLibrary.unlock(key)
        setLyricSourcePreference(.local, for: track)
        if isCurrentLyricTrack(track) {
            removedCurrentLyrics = nil
            importedLyrics = lines
            importedLyricsEdited = edited
            localLyricsLoaded = true
            loadLyrics(replacingLocalGroup: true)
        } else {
            rememberLyrics(for: track, lines: lines, source: .local, locked: true, edited: edited, replacingGroup: true)
        }
    }

    private func isCurrentLyricTrack(_ basis: Track) -> Bool {
        guard let track, currentTrackAllowsLyrics else { return false }
        return lyricLibrary.id(for: track) == lyricLibrary.id(for: basis)
    }

    private func isWritingLyrics(for track: Track) -> Bool {
        !localLyricWrites.isEmpty && localLyricWrites.values.contains { !$0.isDisjoint(with: lyricKeys(for: track)) }
    }

    private func writeLocalLyrics<Value: Sendable>(
        for track: Track, operation: @escaping @Sendable (String) async throws -> Value,
        completion: @escaping @MainActor (String, Result<Value, any Error>) -> Void
    ) {
        let key = lyricLibrary.id(for: track)
        guard !isErasingLyrics(for: track), !isInstrumental(track), !isWritingLyrics(for: track) else {
            completion(key, .failure(CocoaError(.fileWriteUnknown)))
            return
        }
        let id = UUID()
        localLyricWrites[id] = Set(lyricKeys(for: track))
        if isCurrentLyricTrack(track) {
            lyricsTask?.cancel()
            lyricsTask = nil
        }
        lyricLibrary.writeLocalLyrics({ try await operation(key) }) { [self] outcome in
            localLyricWrites[id] = nil
            if case .failure = outcome, isCurrentLyricTrack(track) { loadLyrics() }
            completion(key, outcome)
        }
    }

    func deleteLibrarySong(_ entry: LyricLibraryEntry) async -> Bool {
        guard previewSpectrum == nil, removingLyrics == nil, !isWritingLyrics(for: entry.track) else { return false }
        let folder = Self.lyricFolderURL
        let current = track.flatMap { matchesRemovedEntry(entry, track: $0) ? $0 : nil }
        let keys = Array(Set(lyricKeys(for: entry.track) + (current.map(lyricKeys(for:)) ?? [])))
        removingLyrics = entry
        if current != nil {
            lyricsTask?.cancel()
            lyricsTask = nil
            lyricsLoading = false
            artworkTask?.cancel()
            artworkTask = nil
            artworkPending = false
        }
        let files = keys.flatMap { key in
            (Self.localLyricFiles(for: key).map(\.name) + [lyricCacheKey(key) + ".selected.json"])
                .map { folder.appending(path: $0) }
        }
        do {
            try await lyricLibrary.erase(keys: keys, localFiles: files) { [weak self] in
                self?.completeLibrarySongDeletion(entry, keys: keys)
            }
        } catch {
            removingLyrics = nil
            if track.map({ matchesRemovedEntry(entry, track: $0) }) == true { loadMetadata() }
            return false
        }
        return true
    }

    private func completeLibrarySongDeletion(_ entry: LyricLibraryEntry, keys: [String]) {
        var updatedOffsets = offsets
        var updatedSources = lyricSourcePreferences
        var updatedRejections = rejectedLyricCandidates
        for key in keys {
            updatedOffsets.removeValue(forKey: key)
            updatedSources.removeValue(forKey: key)
            updatedRejections.removeValue(forKey: key)
            lyricSelectionRevisions[key, default: 0] &+= 1
        }
        offsets = updatedOffsets
        lyricSourcePreferences = updatedSources
        rejectedLyricCandidates = updatedRejections
        if track.map({ matchesRemovedEntry(entry, track: $0) }) == true {
            removedCurrentLyrics = entry
            importedLyrics = []
            importedLyricsEdited = false
            lyrics = []
            lyricsProvider = nil
            rankedLyrics = []
            activeLyricCandidateID = nil
            activeLyricTranslationSource = nil
            lyricCandidateLocked = false
            lyricSourceFeedback = nil
        }
        removingLyrics = nil
    }

    private func poll() async {
        var candidates: [Track] = []
        for player in Player.legacyReaders where !deniedPlayers.contains(player) {
            guard let running = NSRunningApplication.runningApplications(withBundleIdentifier: player.rawValue).first else { continue }
            if player == .netease {
                let trusted = AXIsProcessTrusted()
                let menuBarPID = trusted ? NSRunningApplication.runningApplications(
                    withBundleIdentifier: "com.apple.MenuBarAgent").first?.processIdentifier : nil
                if let netease = await NeteaseBridge.shared.read(pid: running.processIdentifier, trusted: trusted,
                                                                 menuBarPID: menuBarPID) {
                    candidates.append(netease)
                    if !trusted {
                        neteaseStatus = "已识别当前曲目。允许「辅助功能」后可读取播放器或系统「正在播放」的进度。"
                    } else if netease.estimatedPosition {
                        neteaseStatus = "已连接网易云音乐，正在使用估算进度。"
                    } else {
                        neteaseStatus = "已连接网易云音乐。"
                    }
                } else {
                    neteaseStatus = trusted ? "已授权，等待网易云主窗口的当前曲目。"
                                           : "网易云音乐已打开。允许「辅助功能」后可读取播放进度。"
                }
                continue
            }
            let result = await PlayerBridge.read(player, pid: running.processIdentifier)
            guard !Task.isCancelled else { return }
            switch result {
            case .success(let value):
                if let value { candidates.append(value) }
            case .failure(let error) where error.denied:
                deniedPlayers.insert(player)
                automationError = "请在系统设置的「隐私与安全性 → 自动化」允许 Barbarbar 读取\(player.name)。"
            case .failure: break
            }
        }
        guard !Task.isCancelled else { return }
        let playing = candidates.filter(\.playing)
        select(playing.first(where: { $0.player == .netease })
               ?? playing.first(where: { $0.player == track?.player }) ?? playing.first
               ?? candidates.first(where: { $0.player == track?.player }) ?? candidates.first)
    }

    private func select(_ incoming: Track?, checksAnchorOrder: Bool = true) {
        if checksAnchorOrder, let observedTrack, let incoming,
           observedTrack.key == incoming.key, observedTrack.pid == incoming.pid,
           observedTrack.observedAt > incoming.observedAt { return }
        let previous = track
        let wasIgnoring = ignoresCurrentWebPlayback
        if notchLyrics.onlyAcceptsVerifiedWebMusic, let incoming,
           incoming.browserLyricOrigin != nil, lyricKind(for: incoming) == .playbackOnly {
            ignoredWebTrack = incoming
            trackNavigationDeadline = nil
        } else {
            ignoredWebTrack = nil
        }
        let next = ignoresCurrentWebPlayback ? nil : incoming
        if let manual = manuallySearchedTrack {
            if let next, next.lyricMediaKind == .uncertain, next.pid == manual.pid,
               next.key == manual.key || (next.webDurationVerified && AppleMusicWebPlayback.sameTrack(next, manual)) {
                if next.key != manual.key { manuallySearchedTrack = next }
            } else {
                manuallySearchedTrack = nil
            }
        }
        track = next
        if let next, let removedCurrentLyrics, !matchesRemovedEntry(removedCurrentLyrics, track: next) {
            self.removedCurrentLyrics = nil
        }
        let trackChanged = previous?.key != next?.key
        let lyricEligibilityChanged = previous.map { lyricKind(for: $0) } != next.map { lyricKind(for: $0) }
            || previous?.pid != next?.pid
        if trackChanged {
            if next != nil { trackNavigationDeadline = nil }
            artwork = nil
            lyrics = []
            lyricsProvider = nil
            loadMetadata()
        } else if let next, previous?.pid != next.pid || previous?.artworkURL != next.artworkURL {
            loadArtwork(for: next)
        }
        if !trackChanged, lyricEligibilityChanged { reloadTrackLyrics() }
        if previous?.playing != next?.playing || previous?.pid != next?.pid { updateSpectrum() }
        if trackChanged || lyricEligibilityChanged || wasIgnoring != ignoresCurrentWebPlayback
            || previous?.playing != next?.playing || previous?.title != next?.title
            || previous?.artist != next?.artist || previous?.album != next?.album {
            onTrackChange?()
        }
    }

    private func loadMetadata() {
        reloadTrackLyrics()
        loadArtwork(for: track)
    }

    private func reloadTrackLyrics() {
        guard previewSpectrum == nil else { return }
        importedLyrics = []
        importedLyricsEdited = false
        localLyricsLoaded = false
        loadLyrics()
    }

    private func loadArtwork(for track: Track?) {
        artworkTask?.cancel()
        artworkTask = nil
        artworkPending = false
        guard previewSpectrum == nil, let track, !libraryEntryIsRemoved(track) else { return }
        artworkPending = true
        artworkTask = Task { [weak self] in
            guard let self else { return }
            defer {
                if !Task.isCancelled {
                    artworkTask = nil
                    if artworkPending {
                        artworkPending = false
                        onDisplayChange?()
                    }
                }
            }
            // Now Playing can announce the song before its artwork is available.
            let regularAttempts = 4
            let retries: [Duration] = track.systemSession
                ? [.zero, .milliseconds(220), .milliseconds(550), .seconds(1.1), .seconds(3)]
                : [.zero]
            var foundStaleCover = false
            for (attempt, delay) in retries.enumerated() {
                if attempt == regularAttempts {
                    guard foundStaleCover, artworkRequestIsCurrent(track) else { break }
                    if let url = await NeteaseBridge.shared.artworkURL(for: track),
                       artworkRequestIsCurrent(track),
                       let data = await PlayerBridge.downloadArtwork(at: url, timeout: 2, neteaseOnly: true),
                       artworkRequestIsCurrent(track),
                       let image = NSImage(data: data), image.isValid {
                        await publishArtwork(image, data: data, pixels: Self.artworkPixels(image), for: track)
                        return
                    }
                    guard artworkRequestIsCurrent(track) else { return }
                }
                if delay != .zero {
                    do { try await Task.sleep(for: delay) } catch { return }
                }
                guard artworkRequestIsCurrent(track) else { return }
                let timeout: TimeInterval = attempt >= regularAttempts - 1 ? 3 : 0.90
                let data = await artworkData(for: track, timeout: timeout)
                guard artworkRequestIsCurrent(track) else { return }
                guard let data, let image = NSImage(data: data), image.isValid else { continue }
                let album = track.album.trimmingCharacters(in: .whitespacesAndNewlines)
                let pixels = Self.artworkPixels(image)
                if track.systemSession, !album.isEmpty, let previous = acceptedArtwork,
                   !previous.album.isEmpty, previous.album.caseInsensitiveCompare(album) != .orderedSame,
                   let pixels, Self.sameArtwork(pixels, previous.pixels) {
                    // Some players update the title before changing the image in
                    // the same Now Playing payload. Keep waiting for this album.
                    foundStaleCover = true
                    continue
                }
                await publishArtwork(image, data: data, pixels: pixels, for: track)
                return
            }
        }
    }

    private func publishArtwork(_ image: NSImage, data: Data, pixels: [UInt8]?, for track: Track) async {
        if let pixels { acceptedArtwork = (track.album.trimmingCharacters(in: .whitespacesAndNewlines), pixels) }
        artwork = image
        artworkPending = false
        onDisplayChange?()
        if let current = self.track, allowsLyrics(for: current) {
            await lyricLibrary.storeCover(data, for: track.key)
        }
    }

    private func artworkRequestIsCurrent(_ expected: Track) -> Bool {
        !Task.isCancelled && track?.key == expected.key && track?.pid == expected.pid
            && track?.artworkURL == expected.artworkURL && !libraryEntryIsRemoved(expected)
    }

    private static func artworkPixels(_ image: NSImage) -> [UInt8]? {
        let size = 12
        guard let source = image.cgImage(forProposedRect: nil, context: nil, hints: nil),
              let context = CGContext(data: nil, width: size, height: size, bitsPerComponent: 8,
                                      bytesPerRow: size * 4, space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let bytes = context.data else { return nil }
        context.draw(source, in: CGRect(x: 0, y: 0, width: size, height: size))
        return Array(UnsafeRawBufferPointer(start: bytes, count: size * size * 4))
    }

    private static func sameArtwork(_ first: [UInt8], _ second: [UInt8]) -> Bool {
        zip(first, second).reduce(0) { $0 + abs(Int($1.0) - Int($1.1)) } <= first.count * 3
    }

    private func loadLyrics(replacingLocalGroup: Bool = false) {
        guard previewSpectrum == nil else { return }
        if let track, isWritingLyrics(for: track) {
            lyricsLoading = true
            return
        }
        lyricsTask?.cancel()
        lyricsTask = nil
        lyricsLoading = false
        lyricSourceFeedback = nil
        rankedLyrics = []
        activeLyricCandidateID = nil
        activeLyricTranslationSource = nil
        lyricCandidateLocked = false
        guard let track, allowsLyrics(for: track), !isInstrumental(track) else {
            lyrics = []
            lyricsProvider = nil
            return
        }
        guard !libraryEntryIsRemoved(track) else { return }
        let keys = lyricKeys(for: track)
        let source = lyricSourcePreference(for: track) ?? .automatic
        let rejectedIDs = lyricRejections(for: track)
        let needsImport = !localLyricsLoaded
        if !needsImport, source == .automatic || source == .local {
            applyLoadedLyrics(for: track, rejectedIDs: rejectedIDs, saved: nil, replacingLocalGroup: replacingLocalGroup)
            return
        }
        lyricsLoading = true
        lyricsTask = Task { [weak self, lyricFileStore] in
            let files = await lyricFileStore.read(for: track, keys: keys, readsImport: needsImport,
                                                  source: source, rejectedIDs: rejectedIDs)
            guard let self, !Task.isCancelled, self.track?.key == track.key, self.track?.pid == track.pid,
                  currentTrackAllowsLyrics, !currentTrackIsInstrumental, !libraryEntryIsRemoved(track) else { return }
            if let local = files.local {
                (importedLyrics, importedLyricsEdited) = local
                localLyricsLoaded = true
            }
            lyricsTask = nil
            lyricsLoading = false
            applyLoadedLyrics(for: track, rejectedIDs: rejectedIDs, saved: files.lock)
        }
    }

    private func applyLoadedLyrics(for track: Track, rejectedIDs: Set<String>, saved: LockedLyrics?,
                                   replacingLocalGroup: Bool = false) {
        let source = selectedLyricSource
        // A rejected locked version is still recoverable until the user replaces it.
        let preservesRejectedLock = hasRejectedLyricLock(for: track)
        let usesLocalByDefault = source == .automatic && lyricSourcePreference(for: track) != .automatic && !preservesRejectedLock
        if (usesLocalByDefault || source == .local), !importedLyrics.isEmpty {
            applyLyricSelection(importedLyrics, source: .local)
            rememberLyrics(for: track, lines: importedLyrics, source: .local, locked: true,
                           edited: importedLyricsEdited, replacingGroup: replacingLocalGroup)
            return
        }
        if source == .local {
            lyrics = []
            lyricsProvider = nil
            lyricSourceFeedback = .warning("本地文件没有可用的同步歌词。")
            return
        }
        if let saved, saved.source == source {
            applyLyricSelection(saved.lines, source: source, id: saved.candidateID,
                                translationSource: saved.translationSource, locked: true)
            rememberLyrics(for: track, lines: saved.lines, source: source, id: saved.candidateID,
                           translation: saved.translationSource, locked: true)
            return
        }
        // Older library records may contain a usable timeline without a scoring report.
        // Restore only this recording's selection. Local files and locks are handled above.
        let cached = lyricLibrary.entries[lyricLibrary.id(for: track)].flatMap { stored -> LyricLibraryEntry? in
            guard !preservesRejectedLock, !stored.locked, stored.edited != true,
                  !stored.isInstrumental, let id = stored.selectionID, !rejectedIDs.contains(id),
                  let provider = stored.source, provider != .local, provider != .automatic,
                  source == .automatic || source == provider,
                  Lyric.hasSyncedVocals(in: stored.lines, for: track) else { return nil }
            return stored
        }
        if let cached, let provider = cached.source {
            applyLyricSelection(cached.lines, source: provider, id: cached.selectionID,
                                translationSource: cached.translationSource)
        }
        guard onlineLyrics else {
            if cached != nil { return }
            lyrics = []
            lyricsProvider = nil
            if source != .automatic || track.lyricMediaKind == .uncertain {
                lyricSourceFeedback = .info("在线查找同步歌词已关闭。")
            }
            return
        }
        let sourceOrder = availableOnlineLyricSources
        let usesAutomaticSearch = source == .automatic || (source == .appleMusic && !appleMusicLyricConnection.canSearch)
        let sources = usesAutomaticSearch ? sourceOrder : [source]
        let restored = cached != nil
        let cachedScore = source == .automatic ? cached?.selectionScore : nil
        let verifiedArtist = lyricLibrary.verifiedLyricArtist(for: track)
        lyricsLoading = true
        lyricsTask = Task { [weak self] in
            let ranked = await LyricLookup.ranked(for: track, verifiedArtist: verifiedArtist, sources: sources,
                                                 sourceOrder: sourceOrder, rejecting: rejectedIDs) { [weak self] result in
                guard let self, !Task.isCancelled, self.track?.key == track.key, self.track?.pid == track.pid,
                      self.currentTrackAllowsLyrics, !self.currentTrackIsInstrumental, self.lyrics.isEmpty else { return }
                let candidate = result.candidate
                self.applyLyricSelection(candidate.lines, source: candidate.source, id: candidate.id)
            }
            guard let self, !Task.isCancelled, self.track?.key == track.key, self.track?.pid == track.pid,
                  self.currentTrackAllowsLyrics, !self.currentTrackIsInstrumental else { return }
            self.rankedLyrics = ranked
            self.lyricsLoading = false
            let winner = ranked.first(where: \.allowsAutomaticUse)
            if let winner {
                if let cachedScore, let score = winner.score, score.points < cachedScore { return }
                let candidate = winner.candidate
                self.applyLyricSelection(candidate.lines, source: candidate.source, id: candidate.id,
                                         translationSource: winner.translationSource)
                if !preservesRejectedLock {
                    self.rememberLyrics(for: track, lines: candidate.lines, source: candidate.source, id: candidate.id,
                                        translation: winner.translationSource, decisions: ranked)
                }
            } else if !restored {
                self.lyrics = []
                self.lyricsProvider = nil
                if !usesAutomaticSearch {
                    self.lyricSourceFeedback = .warning("未找到\(source.title)的同步歌词。")
                } else if track.lyricMediaKind == .uncertain {
                    self.lyricSourceFeedback = .info("未找到匹配的同步歌词。")
                }
                if !preservesRejectedLock { self.rememberLyrics(for: track, lines: [], source: nil, decisions: ranked) }
            }
            if sources.contains(.appleMusic) { await self.refreshAppleMusicLyricConnection() }
        }
    }

    func searchLibraryLyrics(for entry: LyricLibraryEntry, rematch: Bool,
                             batchScope: Set<LyricLibraryRematchGroup>? = nil,
                             keywords: (title: String, artist: String)? = nil) async -> (candidates: [RankedLyric], applied: Bool) {
        guard onlineLyrics, previewSpectrum == nil else { return ([], false) }
        let track = entry.track
        guard !libraryEntryIsRemoved(track), !isInstrumental(track) else { return ([], false) }
        if let batchScope,
           !batchScope.contains(libraryRematchGroup(for: displayedLibraryLyrics(lyricLibrary.entries[entry.id] ?? entry))) {
            return ([], false)
        }
        let order = availableOnlineLyricSources
        let initialRevision = lyricSelectionRevisions[entry.id, default: 0]
        let rejecting = lyricRejections(for: track)
        let customKeywords = rematch ? nil : keywords.flatMap {
            $0.title != track.title || $0.artist != track.artist ? $0 : nil
        }
        let ranked: [RankedLyric]
        if let keywords = customKeywords {
            let query = Track(player: track.player, title: keywords.title, artist: keywords.artist, album: track.album,
                              duration: track.duration, position: 0, playing: false, artworkURL: nil, pid: 0, observedAt: .now)
            ranked = await LyricLookup.ranked(for: query, manualSelectionFor: track, sources: order,
                                             sourceOrder: order, rejecting: rejecting)
        } else {
            ranked = await LyricLookup.ranked(for: track, verifiedArtist: lyricLibrary.verifiedLyricArtist(for: track),
                                             sources: order, sourceOrder: order, rejecting: rejecting)
        }
        if order.contains(.appleMusic) { await refreshAppleMusicLyricConnection() }
        guard !Task.isCancelled, !libraryEntryIsRemoved(track), !isInstrumental(track),
              !isWritingLyrics(for: track), initialRevision == lyricSelectionRevisions[entry.id, default: 0] else { return ([], false) }
        let stored = lyricLibrary.entries[entry.id] ?? entry
        let current = displayedLibraryLyrics(stored)
        let canReplace = batchScope.map { $0.contains(libraryRematchGroup(for: current)) } ?? !current.locked
        guard rematch, onlineLyrics, canReplace,
              lyricLibrary.id(for: track) == entry.id,
              let winner = ranked.first(where: \.allowsAutomaticUse) else {
            if batchScope == nil, customKeywords == nil, lyricLibrary.id(for: track) == entry.id {
                lyricLibrary.recordDecisions(ranked, for: entry)
            }
            return (ranked, false)
        }
        guard clearLyricLocks(for: track) else { return (ranked, false) }
        let candidate = winner.candidate
        // Preserve local imports for explicit selection without restoring them after an online rematch.
        setLyricSourcePreference(.automatic, for: track)
        rememberLyrics(for: track, lines: candidate.lines, source: candidate.source, id: candidate.id,
                       translation: winner.translationSource, decisions: ranked, replacingGroup: true)
        if currentTrackAllowsLyrics, self.track.map({ lyricLibrary.id(for: $0) }) == entry.id {
            lyricsTask?.cancel()
            lyricsTask = nil
            lyricsLoading = false
            lyricSourceFeedback = nil
            rankedLyrics = ranked
            applyLyricSelection(candidate.lines, source: candidate.source, id: candidate.id,
                                translationSource: winner.translationSource)
        }
        return (ranked, true)
    }

    private func lyricSourcePreference(for track: Track) -> LyricSource? {
        lyricKeys(for: track).lazy.compactMap { self.lyricSourcePreferences[$0] }
            .compactMap(LyricSource.init(rawValue:)).first
    }

    private func setLyricSourcePreference(_ source: LyricSource?, for track: Track) {
        let key = lyricLibrary.id(for: track)
        var updated = lyricSourcePreferences
        for alias in lyricKeys(for: track) {
            updated.removeValue(forKey: alias)
            lyricSelectionRevisions[alias, default: 0] &+= 1
        }
        updated[key] = source?.rawValue
        lyricSourcePreferences = updated
    }

    private func rememberLyrics(for track: Track, lines: [Lyric], source: LyricSource?, id: String? = nil,
                                translation: LyricSource? = nil, locked: Bool = false, decisions: [RankedLyric]? = nil,
                                edited: Bool = false, replacingGroup: Bool = false) {
        guard allowsLyrics(for: track), lyricKind(for: track) == .music || !lines.isEmpty,
              !libraryEntryIsRemoved(track), !isInstrumental(track) else { return }
        let chosen = lyricKeys(for: track).lazy.compactMap { self.lyricSourcePreferences[$0] }.first
        lyricLibrary.record(track: track, lines: lines, source: source, translation: translation,
                            candidateID: id, locked: locked, decisions: decisions,
                            manuallySelectedSource: source.map { $0 != .automatic && $0.rawValue == chosen } == true,
                            edited: edited, replacingGroup: replacingGroup)
    }

    private func clearLyricLocks(for track: Track) -> Bool {
        for key in lyricKeys(for: track) {
            guard let path = Self.lyricLockURL(key) else { return false }
            do {
                if FileManager.default.fileExists(atPath: path.path) { try FileManager.default.removeItem(at: path) }
            } catch { return false }
        }
        return true
    }

    private static func lyricLockURL(_ key: String) -> URL? {
        lyricFolder()?.appending(path: lyricCacheKey(key) + ".selected.json")
    }

    nonisolated private static func readLyricLock(_ track: Track, key: String, folder: URL) -> LockedLyrics? {
        let url = folder.appending(path: lyricCacheKey(key) + ".selected.json")
        guard let size = try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize, size <= Self.lyricLockByteLimit,
              let data = try? Data(contentsOf: url),
              let saved = try? JSONDecoder().decode(LockedLyrics.self, from: data),
              Lyric.hasSyncedVocals(in: saved.lines, for: track) else { return nil }
        return saved
    }

    private func artworkData(for track: Track, timeout: TimeInterval) async -> Data? {
        if track.systemSession, let executable = SystemMedia.executable {
            guard let snapshot = await SystemMedia.snapshot(using: executable, artwork: true, timeout: timeout),
                  snapshot.matchesRecording(track), let artwork = snapshot.artworkData else { return nil }
            return Data(base64Encoded: artwork)
        }
        return await PlayerBridge.artwork(for: track)
    }

    nonisolated private static var lyricFolderURL: URL {
        URL.applicationSupportDirectory.appending(path: "LumiBar/Lyrics")
    }

    nonisolated private static func lyricFolder() -> URL? {
        let folder = lyricFolderURL
        do { try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true) }
        catch { return nil }
        return folder
    }

    nonisolated private static func lyricFilename(_ key: String, format: LocalLyricFile) -> String {
        lyricCacheKey(key) + "." + format.rawValue
    }

    nonisolated private static func editedLyricFilename(_ key: String) -> String {
        lyricCacheKey(key) + ".edited.json"
    }

    nonisolated private static func localLyricFiles(for key: String) -> [(name: String, format: LocalLyricFile?)] {
        [(editedLyricFilename(key), nil)] + LocalLyricFile.allCases.map { (lyricFilename(key, format: $0), $0) }
    }

    nonisolated private static func readLocalLyrics(for track: Track, keys: [String], folder: URL) -> ([Lyric], Bool) {
        let files = keys.flatMap(Self.localLyricFiles).compactMap { name, format -> (URL, LocalLyricFile?, Date)? in
            let url = folder.appending(path: name)
            guard let info = try? url.resourceValues(forKeys: [.contentModificationDateKey, .fileSizeKey]),
                  let size = info.fileSize, size <= (format == nil ? Self.lyricLockByteLimit : LocalLyricFile.maximumBytes) else { return nil }
            return (url, format, info.contentModificationDate ?? .distantPast)
        }.sorted { $0.2 > $1.2 }
        for (file, format, _) in files {
            guard !Task.isCancelled else { break }
            let limit = format == nil ? Self.lyricLockByteLimit : LocalLyricFile.maximumBytes
            guard let data = try? Data(contentsOf: file), data.count <= limit else { continue }
            let decoded = format?.decode(data)
            let lines = decoded?.lines ?? (try? JSONDecoder().decode([Lyric].self, from: data)) ?? []
            let edited = format == nil
            let acceptsManualText = edited || format == .ttml || decoded?.isLumiBarExport == true
            if Lyric.hasSyncedVocals(in: lines, for: track, acceptsManualText: acceptsManualText) { return (lines, edited) }
        }
        return ([], false)
    }

    func restartSpectrum() {
        lastSpectrumPID = nil
        updateSpectrum()
    }

    private func updateSpectrum() {
        guard previewSpectrum == nil else { return }
        let pid = spectrumEnabled && track?.playing == true ? track?.pid : nil
        guard lastSpectrumPID != pid else {
            if pid == nil { spectrum.stop() }
            return
        }
        lastSpectrumPID = pid
        if let pid, let track {
            audioError = spectrum.start(pid: pid, bundleID: track.player.rawValue) ? nil : "频谱未能启动，请检查「屏幕与系统录音」权限。"
        } else {
            spectrum.stop()
        }
    }
}
