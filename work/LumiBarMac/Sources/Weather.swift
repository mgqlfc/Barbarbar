import CoreLocation
import Foundation
import MapKit
import SwiftUI

struct City: Codable, Hashable, Identifiable {
    let name: String
    let latitude: Double
    let longitude: Double
    var region: String?
    var timezone: String? = nil
    var id: String { String(format: "%.4f,%.4f", latitude, longitude) }
    var coordinates: CLLocationCoordinate2D { .init(latitude: latitude, longitude: longitude) }

    /// Some providers include the locality in the address. Keep the raw value for search.
    var displayRegion: String? {
        guard let region else { return nil }
        var parts = region.replacingOccurrences(of: " · ", with: ",")
            .components(separatedBy: CharacterSet(charactersIn: ",，"))
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }
        if parts.first == name.trimmingCharacters(in: .whitespacesAndNewlines) {
            parts.removeFirst()
        }
        return parts.isEmpty ? nil : parts.joined(separator: " · ")
    }
}

enum WeatherWindUnit: String, CaseIterable {
    case kilometersPerHour, metersPerSecond, beaufort

    var title: String {
        switch self {
        case .kilometersPerHour: "km/h"
        case .metersPerSecond: "m/s"
        case .beaufort: "风力等级"
        }
    }
}

private struct SkipDecodable: Decodable {}

private struct LossyArray<Element: Decodable>: Decodable {
    let elements: [Element]

    init(from decoder: any Decoder) throws {
        var container = try decoder.unkeyedContainer()
        var items: [Element] = []
        while !container.isAtEnd {
            if let value = try? container.decode(Element.self) {
                items.append(value)
            } else {
                _ = try? container.decode(SkipDecodable.self)
            }
        }
        elements = items
    }
}

extension KeyedDecodingContainer {
    fileprivate func decodeLossyArray<T: Decodable>(forKey key: Key) -> [T] {
        (try? decodeIfPresent(LossyArray<T>.self, forKey: key))?.elements ?? []
    }

    fileprivate func decodeLossyOptionalArray<T: Decodable>(forKey key: Key) -> [T]? {
        guard contains(key) else { return nil }
        if (try? decodeNil(forKey: key)) == true { return nil }
        return (try? decode(LossyArray<T>.self, forKey: key))?.elements
    }
}

enum WeatherDetailItem: String, CaseIterable {
    case current, temperatureRange, feelsLike, alerts, precipitation, hourly, daily
    case humidity, wind, airQuality, ultraviolet, dataCenter

    static let readings: [Self] = [.humidity, .wind, .airQuality, .ultraviolet, .dataCenter]

    var title: String {
        switch self {
        case .current: "实况天气"
        case .temperatureRange: "今日最高和最低温"
        case .feelsLike: "体感温度"
        case .alerts: "天气预警"
        case .precipitation: "未来 1 小时降水"
        case .hourly: "未来 24 小时"
        case .daily: "5 日天气预报"
        case .humidity: "湿度"
        case .wind: "风速与风向"
        case .airQuality: "空气质量"
        case .ultraviolet: "紫外线"
        case .dataCenter: "气象数据入口"
        }
    }
}

struct Weather: Codable, Sendable {
    struct Hour: Codable, Sendable {
        let time: String
        let temperature: Double
        let code: Int
        let rain: Double?
        let isDay: Bool?
        var forecastTime: String? = nil
        var conditionText: String? = nil
        var feelsLike: Double? = nil
        var humidity: Double? = nil
        var pressureHpa: Double? = nil
        var windKmh: Double? = nil
        var windDirection: Double? = nil
        var windGustKmh: Double? = nil
        var visibilityKm: Double? = nil
        var dewPointC: Double? = nil
        var cloudCover: Double? = nil
        var uvIndex: Double? = nil
        var precipitationMm: Double? = nil
        var precipitationProbability: Double? = nil
        var precipitationType: String? = nil
    }

    struct Day: Codable, Sendable {
        struct Period: Codable, Sendable {
            let start: String?
            let end: String?
            let conditionCode: String?
            let text: String?
            let min: Double?
            let max: Double?
            let humidity: Double?
            let cloudCover: Double?
            let windKmh: Double?
            let windDirection: Double?
            let windScale: Int?
            let windGustMaxKmh: Double?
            let precipitationMm: Double?
            let precipitationProbability: Double?
            let precipitationType: String?
        }

        struct Astro: Codable, Sendable {
            let sunrise: String?
            let sunset: String?
            let moonrise: String?
            let moonset: String?
            let moonPhase: String?
            let moonPhaseLabel: String?
        }

        let date: String
        let min: Double
        let max: Double
        let code: Int
        let rain: Double?
        var start: String? = nil
        var end: String? = nil
        var uvIndexMax: Double? = nil
        var windGustMaxKmh: Double? = nil
        var daytime: Period? = nil
        var nighttime: Period? = nil
        var astro: Astro? = nil
    }

    struct PrimaryPollutant: Codable, Sendable, Equatable {
        let code: String?
        let name: String?
        let fullName: String?
    }

    struct Pollutant: Codable, Sendable, Identifiable, Equatable {
        let code: String
        let name: String
        let value: Double
        let unit: String
        var id: String { code }
    }

    struct AirQuality: Codable, Sendable, Equatable {
        let aqi: Double?
        let aqiDisplay: String?
        let standard: String?
        let indexCode: String?
        let category: String?
        let primaryPollutant: PrimaryPollutant?
        let pollutants: [Pollutant]?

        init(aqi: Double?, aqiDisplay: String?, standard: String?, indexCode: String?,
             category: String?, primaryPollutant: PrimaryPollutant?, pollutants: [Pollutant]?) {
            self.aqi = aqi; self.aqiDisplay = aqiDisplay; self.standard = standard; self.indexCode = indexCode
            self.category = category; self.primaryPollutant = primaryPollutant; self.pollutants = pollutants
        }

        init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            aqi = try? c.decodeIfPresent(Double.self, forKey: .aqi)
            aqiDisplay = try? c.decodeIfPresent(String.self, forKey: .aqiDisplay)
            standard = try? c.decodeIfPresent(String.self, forKey: .standard)
            indexCode = try? c.decodeIfPresent(String.self, forKey: .indexCode)
            category = try? c.decodeIfPresent(String.self, forKey: .category)
            primaryPollutant = try? c.decodeIfPresent(PrimaryPollutant.self, forKey: .primaryPollutant)
            pollutants = c.decodeLossyOptionalArray(forKey: .pollutants)
        }
    }

    struct AirQualityPoint: Codable, Sendable, Identifiable, Equatable {
        let time: String
        let aqi: Double?
        let aqiDisplay: String?
        let standard: String?
        let indexCode: String?
        let category: String?
        let primaryPollutant: PrimaryPollutant?
        let pollutants: [Pollutant]?
        var id: String { time }

        init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            time = try c.decode(String.self, forKey: .time)
            aqi = try c.decodeIfPresent(Double.self, forKey: .aqi)
            aqiDisplay = try c.decodeIfPresent(String.self, forKey: .aqiDisplay)
            standard = try c.decodeIfPresent(String.self, forKey: .standard)
            indexCode = try c.decodeIfPresent(String.self, forKey: .indexCode)
            category = try c.decodeIfPresent(String.self, forKey: .category)
            primaryPollutant = try? c.decodeIfPresent(PrimaryPollutant.self, forKey: .primaryPollutant)
            pollutants = c.decodeLossyOptionalArray(forKey: .pollutants)
        }
    }

    struct AirQualityDay: Codable, Sendable, Identifiable, Equatable {
        let start: String
        let end: String?
        let aqi: Double?
        let aqiDisplay: String?
        let standard: String?
        let indexCode: String?
        let category: String?
        let primaryPollutant: PrimaryPollutant?
        let pollutants: [Pollutant]?
        var id: String { start }

        init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            start = try c.decode(String.self, forKey: .start)
            end = try c.decodeIfPresent(String.self, forKey: .end)
            aqi = try c.decodeIfPresent(Double.self, forKey: .aqi)
            aqiDisplay = try c.decodeIfPresent(String.self, forKey: .aqiDisplay)
            standard = try c.decodeIfPresent(String.self, forKey: .standard)
            indexCode = try c.decodeIfPresent(String.self, forKey: .indexCode)
            category = try c.decodeIfPresent(String.self, forKey: .category)
            primaryPollutant = try? c.decodeIfPresent(PrimaryPollutant.self, forKey: .primaryPollutant)
            pollutants = c.decodeLossyOptionalArray(forKey: .pollutants)
        }
    }

    struct AirQualityForecast: Codable, Sendable, Equatable {
        let hourly: [AirQualityPoint]?
        let daily: [AirQualityDay]?

        init(hourly: [AirQualityPoint]?, daily: [AirQualityDay]?) {
            self.hourly = hourly
            self.daily = daily
        }

        init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            hourly = c.decodeLossyOptionalArray(forKey: .hourly)
            daily = c.decodeLossyOptionalArray(forKey: .daily)
        }
    }

    struct LifeIndex: Codable, Sendable, Identifiable, Equatable {
        let date: String
        let type: String
        let name: String
        let level: String
        let category: String
        let text: String
        var id: String { "\(date)-\(type)" }
    }

    struct Pricing: Codable, Sendable, Equatable {
        let note: String?
        let group: String?
        let freeRequestsPerMonth: Int?
        let firstOveragePricePerRequest: Double?
        let checkedAt: String?
    }

    struct Alert: Codable, Sendable, Identifiable {
        let id: String
        let event: String
        let level: String
        let headline: String
        let description: String
        let instruction: String
        let source: String
        let issuedAt: String?
        let startsAt: String?
        let endsAt: String?
        let cancelled: Bool?

        static func severityRank(_ level: String) -> Int {
            switch level {
            case "red": 4
            case "orange": 3
            case "yellow": 2
            case "blue": 1
            default: 0
            }
        }

        fileprivate var stationScopeRank: Int {
            // The proxy provides a publisher name, without an administrative level.
            for text in [source, headline] {
                guard let office = text.range(of: "气象台") ?? text.range(of: "气象局") else { continue }
                let region = text[..<office.lowerBound].trimmingCharacters(in: .whitespacesAndNewlines)
                if ["省", "自治区", "特别行政区"].contains(where: region.hasSuffix) { return 1 }
                if ["市", "州", "盟", "地区"].contains(where: region.hasSuffix) { return 2 }
                if ["区", "县", "旗"].contains(where: region.hasSuffix) { return 3 }
            }
            return 0
        }
    }

    struct AlertGroup: Identifiable {
        let event: String
        let level: String
        let notices: [Alert]
        var id: String { event }
        var severityRank: Int { Alert.severityRank(level) }
    }

    struct Rain: Codable, Sendable {
        static let forecastMinutes = 60.0

        struct Interval: Codable, Sendable {
            let start: String
            let end: String
            let amountMm: Double?
            var type: String? = nil
        }
        let updatedAt: String
        let source: String
        let precisionNote: String
        var summary: String? = nil
        let intervals: [Interval]

        init(updatedAt: String, source: String, precisionNote: String, summary: String? = nil, intervals: [Interval]) {
            self.updatedAt = updatedAt
            self.source = source
            self.precisionNote = precisionNote
            self.summary = summary
            self.intervals = intervals
        }

        init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            updatedAt = try c.decode(String.self, forKey: .updatedAt)
            source = try c.decode(String.self, forKey: .source)
            precisionNote = try c.decode(String.self, forKey: .precisionNote)
            summary = try? c.decodeIfPresent(String.self, forKey: .summary)
            intervals = c.decodeLossyArray(forKey: .intervals)
        }

        func isExpired(at now: Date = .now) -> Bool {
            guard let updated = WeatherAPI.date(updatedAt),
                  (-300...10800).contains(now.timeIntervalSince(updated)) else { return true }
            if !intervals.isEmpty {
                let latestEnd = intervals.compactMap { WeatherAPI.date($0.end) }.max()
                if let latestEnd, latestEnd <= now { return true }
            }
            return false
        }

        func stepMinutes(at now: Date = .now) -> Int? {
            let active = activeIntervals(at: now)
            let source = active.isEmpty ? intervals : active
            let durations = source.compactMap { item -> Int? in
                guard let s = WeatherAPI.date(item.start), let e = WeatherAPI.date(item.end), e > s else { return nil }
                return max(1, Int((e.timeIntervalSince(s) / 60).rounded()))
            }.sorted()
            guard !durations.isEmpty else { return nil }
            return durations[durations.count / 2]
        }

        private func activeIntervals(at now: Date) -> [Interval] {
            guard !isExpired(at: now) else { return [] }
            let deadline = now.addingTimeInterval(Self.forecastMinutes * 60)
            return intervals.filter {
                guard let start = WeatherAPI.date($0.start), let end = WeatherAPI.date($0.end) else { return false }
                return end > start && end > now && start < deadline
            }
        }

        struct Sample {
            let start: Double
            let end: Double
            let amount: Double
            let type: String?

            var subtitle: String {
                let amountText = amount.formatted(.number.precision(.fractionLength(0...2)).grouping(.never))
                return "\(Int(start.rounded()))–\(Int(end.rounded())) 分钟 · \(amountText) mm"
            }
        }

        struct Outlook {
            let segments: [[Sample]]
            let status: Status
            var samples: [Sample] { segments.flatMap { $0 } }
        }

        enum Status: Equatable {
            enum Kind: Equatable {
                case rain, snow, precipitation

                init(_ type: String?) {
                    switch type?.lowercased() {
                    case "rain", "雨": self = .rain
                    case "snow", "雪": self = .snow
                    default: self = .precipitation
                    }
                }

                var action: String {
                    switch self {
                    case .rain: "下雨"
                    case .snow: "下雪"
                    case .precipitation: "有降水"
                    }
                }
            }

            case unavailable, dry, partialDry, ongoing(Kind), upcoming(Int, Kind, followsDryPeriod: Bool)

            var title: String {
                switch self {
                case .unavailable: "暂无临近降水预报"
                case .dry: "未来一小时无降水"
                case .partialDry: "已有预报时段无降水"
                case .ongoing(.precipitation): "目前有降水"
                case .ongoing(let kind): "正在" + kind.action
                case .upcoming(let minutes, let kind, let followsDryPeriod):
                    "约 \(minutes) 分钟后" + (followsDryPeriod && kind != .precipitation ? "开始" : "") + kind.action
                }
            }
        }

        func outlook(at now: Date) -> Outlook {
            let samples = activeIntervals(at: now).compactMap { interval -> Sample? in
                guard let start = WeatherAPI.date(interval.start), let end = WeatherAPI.date(interval.end),
                      let amount = interval.amountMm, amount.isFinite, amount >= 0 else { return nil }
                return Sample(start: max(0, start.timeIntervalSince(now) / 60),
                              end: min(Self.forecastMinutes, end.timeIntervalSince(now) / 60),
                              amount: amount, type: interval.type)
            }.sorted { ($0.start, $0.end) < ($1.start, $1.end) }
            let tolerance = 1.0 / 60
            var segments: [[Sample]] = []
            var coverageEnd = -Double.infinity
            for sample in samples {
                if sample.start <= coverageEnd + tolerance, let index = segments.indices.last {
                    segments[index].append(sample)
                    coverageEnd = max(coverageEnd, sample.end)
                } else {
                    segments.append([sample])
                    coverageEnd = sample.end
                }
            }
            let status: Status
            if let wet = samples.first(where: { $0.amount > 0 }) {
                let kind = Status.Kind(wet.type)
                if wet.start == 0 {
                    status = .ongoing(kind)
                } else {
                    let first = segments.first ?? []
                    let followsDry = first.first?.start == 0 && first.contains { $0.start == wet.start && $0.amount > 0 }
                    status = .upcoming(Int(wet.start.rounded(.up)), kind, followsDryPeriod: followsDry)
                }
            } else if samples.isEmpty {
                status = .unavailable
            } else if segments.count == 1, samples.first?.start == 0, coverageEnd >= Self.forecastMinutes - tolerance {
                status = .dry
            } else {
                status = .partialDry
            }
            return Outlook(segments: segments, status: status)
        }
    }

    let temperature: Double
    let feelsLike: Double
    let code: Int
    let humidity: Double
    let wind: Double
    let windDirection: Double?
    let rain: Double?
    let hours: [Hour]
    let days: [Day]
    let updated: String
    let aqi: Double?
    let pm25: Double?
    let pm10: Double?
    let source: String
    let shortTermPrecipitation: Rain?
    let isDay: Bool?
    let pressureHpa: Double?
    let uvIndex: Double?
    let alerts: [Alert]?
    let aqiStandard: String?
    let conditionText: String?
    let attributions: [String]?
    var providerNote: [String]? = nil
    var aqiCategory: String? = nil
    var hourlyTimeZone: String? = nil
    var primaryPollutant: PrimaryPollutant? = nil
    var airQuality: AirQuality? = nil
    var airQualityForecast: AirQualityForecast? = nil
    var indices: [LifeIndex]? = nil
    var pricing: Pricing? = nil

    init(temperature: Double, feelsLike: Double, code: Int, humidity: Double, wind: Double, windDirection: Double?,
         rain: Double?, hours: [Hour], days: [Day], updated: String, aqi: Double?, pm25: Double?, pm10: Double?,
         source: String, shortTermPrecipitation: Rain?, isDay: Bool?, pressureHpa: Double?, uvIndex: Double?,
         alerts: [Alert]?, aqiStandard: String?, conditionText: String?, attributions: [String]?,
         providerNote: [String]? = nil, aqiCategory: String? = nil, hourlyTimeZone: String? = nil,
         primaryPollutant: PrimaryPollutant? = nil, airQuality: AirQuality? = nil,
         airQualityForecast: AirQualityForecast? = nil, indices: [LifeIndex]? = nil, pricing: Pricing? = nil) {
        self.temperature = temperature; self.feelsLike = feelsLike; self.code = code; self.humidity = humidity
        self.wind = wind; self.windDirection = windDirection; self.rain = rain; self.hours = hours; self.days = days
        self.updated = updated; self.aqi = aqi; self.pm25 = pm25; self.pm10 = pm10; self.source = source
        self.shortTermPrecipitation = shortTermPrecipitation; self.isDay = isDay; self.pressureHpa = pressureHpa
        self.uvIndex = uvIndex; self.alerts = alerts; self.aqiStandard = aqiStandard; self.conditionText = conditionText
        self.attributions = attributions; self.providerNote = providerNote; self.aqiCategory = aqiCategory
        self.hourlyTimeZone = hourlyTimeZone; self.primaryPollutant = primaryPollutant; self.airQuality = airQuality
        self.airQualityForecast = airQualityForecast; self.indices = indices; self.pricing = pricing
    }

    init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        temperature = try c.decode(Double.self, forKey: .temperature)
        feelsLike = try c.decode(Double.self, forKey: .feelsLike)
        code = try c.decode(Int.self, forKey: .code)
        humidity = try c.decode(Double.self, forKey: .humidity)
        wind = try c.decode(Double.self, forKey: .wind)
        windDirection = try? c.decodeIfPresent(Double.self, forKey: .windDirection)
        rain = try? c.decodeIfPresent(Double.self, forKey: .rain)
        hours = c.decodeLossyArray(forKey: .hours)
        days = c.decodeLossyArray(forKey: .days)
        updated = try c.decode(String.self, forKey: .updated)
        aqi = try? c.decodeIfPresent(Double.self, forKey: .aqi)
        pm25 = try? c.decodeIfPresent(Double.self, forKey: .pm25)
        pm10 = try? c.decodeIfPresent(Double.self, forKey: .pm10)
        source = try c.decode(String.self, forKey: .source)
        shortTermPrecipitation = try? c.decodeIfPresent(Rain.self, forKey: .shortTermPrecipitation)
        isDay = try? c.decodeIfPresent(Bool.self, forKey: .isDay)
        pressureHpa = try? c.decodeIfPresent(Double.self, forKey: .pressureHpa)
        uvIndex = try? c.decodeIfPresent(Double.self, forKey: .uvIndex)
        alerts = c.decodeLossyOptionalArray(forKey: .alerts)
        aqiStandard = try? c.decodeIfPresent(String.self, forKey: .aqiStandard)
        conditionText = try? c.decodeIfPresent(String.self, forKey: .conditionText)
        attributions = try? c.decodeIfPresent([String].self, forKey: .attributions)
        providerNote = try? c.decodeIfPresent([String].self, forKey: .providerNote)
        aqiCategory = try? c.decodeIfPresent(String.self, forKey: .aqiCategory)
        hourlyTimeZone = try? c.decodeIfPresent(String.self, forKey: .hourlyTimeZone)
        primaryPollutant = try? c.decodeIfPresent(PrimaryPollutant.self, forKey: .primaryPollutant)
        airQuality = try? c.decodeIfPresent(AirQuality.self, forKey: .airQuality)
        airQualityForecast = try? c.decodeIfPresent(AirQualityForecast.self, forKey: .airQualityForecast)
        indices = c.decodeLossyOptionalArray(forKey: .indices)
        pricing = try? c.decodeIfPresent(Pricing.self, forKey: .pricing)
    }

    var hasAirForecast: Bool {
        (airQualityForecast?.hourly?.isEmpty == false) || (airQualityForecast?.daily?.isEmpty == false)
    }

    var hasIndices: Bool {
        indices?.isEmpty == false
    }

    var hasExtendedData: Bool {
        hasAirForecast && hasIndices &&
            hours.contains { $0.dewPointC != nil || $0.visibilityKm != nil || $0.cloudCover != nil }
    }

    /// Timestamp-safe merge: never merges across different data sources and never regresses
    /// live weather to an older observation while preserving extended modules within the same source.
    // The observation timestamp can stay the same across alert revisions. In that
    // case only a fresh response may replace the live snapshot (including cancellations).
    func mergingExtended(from incoming: Weather, preferIncomingOnTie: Bool) -> Weather {
        guard source == incoming.source else { return incoming }
        let selfDate = WeatherAPI.date(updated) ?? .distantPast
        let incomingDate = WeatherAPI.date(incoming.updated) ?? .distantPast
        let useIncoming = incomingDate > selfDate || (incomingDate == selfDate && preferIncomingOnTie)
        let primary = useIncoming ? incoming : self
        let secondary = useIncoming ? self : incoming

        let mergedAirForecast: AirQualityForecast? = {
            let pHourly = primary.airQualityForecast?.hourly
            let sHourly = secondary.airQualityForecast?.hourly
            let pDaily = primary.airQualityForecast?.daily
            let sDaily = secondary.airQualityForecast?.daily
            let hourly = (pHourly?.isEmpty == false) ? pHourly : sHourly
            let daily = (pDaily?.isEmpty == false) ? pDaily : sDaily
            if hourly == nil && daily == nil { return nil }
            return AirQualityForecast(hourly: hourly, daily: daily)
        }()

        let mergedIndices = (primary.indices?.isEmpty == false) ? primary.indices : secondary.indices
        let mergedAirQuality = primary.airQuality ?? secondary.airQuality
        let mergedPrimaryPollutant = primary.primaryPollutant ?? secondary.primaryPollutant
        let mergedPricing = primary.pricing ?? secondary.pricing
        let mergedZone = primary.hourlyTimeZone ?? secondary.hourlyTimeZone

        // Backfill optional extended fields on matching hours/days when primary lacked them.
        let secHoursByKey = Dictionary(secondary.hours.map { ($0.forecastTime ?? $0.time, $0) },
                                       uniquingKeysWith: { first, _ in first })
        let mergedHours: [Hour] = primary.hours.map { h in
            guard let extra = secHoursByKey[h.forecastTime ?? h.time] else { return h }
            var copy = h
            if copy.forecastTime == nil { copy.forecastTime = extra.forecastTime }
            if copy.conditionText == nil { copy.conditionText = extra.conditionText }
            if copy.feelsLike == nil { copy.feelsLike = extra.feelsLike }
            if copy.humidity == nil { copy.humidity = extra.humidity }
            if copy.pressureHpa == nil { copy.pressureHpa = extra.pressureHpa }
            if copy.windKmh == nil { copy.windKmh = extra.windKmh }
            if copy.windDirection == nil { copy.windDirection = extra.windDirection }
            if copy.windGustKmh == nil { copy.windGustKmh = extra.windGustKmh }
            if copy.visibilityKm == nil { copy.visibilityKm = extra.visibilityKm }
            if copy.dewPointC == nil { copy.dewPointC = extra.dewPointC }
            if copy.cloudCover == nil { copy.cloudCover = extra.cloudCover }
            if copy.uvIndex == nil { copy.uvIndex = extra.uvIndex }
            if copy.precipitationMm == nil { copy.precipitationMm = extra.precipitationMm }
            if copy.precipitationProbability == nil { copy.precipitationProbability = extra.precipitationProbability }
            if copy.precipitationType == nil { copy.precipitationType = extra.precipitationType }
            return copy
        }

        let secDaysByDate = Dictionary(secondary.days.map { ($0.date, $0) }, uniquingKeysWith: { first, _ in first })
        let mergedDays: [Day] = primary.days.map { d in
            guard let extra = secDaysByDate[d.date] else { return d }
            var copy = d
            if copy.start == nil { copy.start = extra.start }
            if copy.end == nil { copy.end = extra.end }
            if copy.uvIndexMax == nil { copy.uvIndexMax = extra.uvIndexMax }
            if copy.windGustMaxKmh == nil { copy.windGustMaxKmh = extra.windGustMaxKmh }
            if copy.daytime == nil { copy.daytime = extra.daytime }
            if copy.nighttime == nil { copy.nighttime = extra.nighttime }
            if copy.astro == nil { copy.astro = extra.astro }
            return copy
        }

        return Weather(
            temperature: primary.temperature, feelsLike: primary.feelsLike, code: primary.code,
            humidity: primary.humidity, wind: primary.wind, windDirection: primary.windDirection,
            rain: primary.rain, hours: mergedHours, days: mergedDays, updated: primary.updated,
            aqi: primary.aqi ?? secondary.aqi, pm25: primary.pm25 ?? secondary.pm25,
            pm10: primary.pm10 ?? secondary.pm10, source: primary.source,
            shortTermPrecipitation: primary.shortTermPrecipitation ?? secondary.shortTermPrecipitation,
            isDay: primary.isDay, pressureHpa: primary.pressureHpa ?? secondary.pressureHpa,
            uvIndex: primary.uvIndex ?? secondary.uvIndex, alerts: primary.alerts,
            aqiStandard: primary.aqiStandard ?? secondary.aqiStandard,
            conditionText: primary.conditionText, attributions: primary.attributions,
            providerNote: primary.providerNote, aqiCategory: primary.aqiCategory ?? secondary.aqiCategory,
            hourlyTimeZone: mergedZone, primaryPollutant: mergedPrimaryPollutant,
            airQuality: mergedAirQuality, airQualityForecast: mergedAirForecast,
            indices: mergedIndices, pricing: mergedPricing
        )
    }

    func resolvedTimeZone(cityTimeZone: String?) -> TimeZone {
        if let zone = (hourlyTimeZone ?? cityTimeZone).flatMap(TimeZone.init(identifier:)) {
            return zone
        }
        if let sample = hours.first?.forecastTime ?? days.first?.start ?? days.first?.astro?.sunrise,
           let parsedOffset = Self.isoTimeZoneOffset(sample) {
            return parsedOffset
        }
        if source == "MET Norway" { return TimeZone(secondsFromGMT: 0) ?? .current }
        return .current
    }

    private static func isoTimeZoneOffset(_ text: String) -> TimeZone? {
        if text.hasSuffix("Z") { return TimeZone(secondsFromGMT: 0) }
        guard text.count >= 6 else { return nil }
        let suffix = String(text.suffix(6))
        let sign = suffix.first
        guard sign == "+" || sign == "-" else { return nil }
        let parts = suffix.dropFirst().split(separator: ":").compactMap { Int($0) }
        guard parts.count == 2 else { return nil }
        let seconds = (parts[0] * 3600 + parts[1] * 60) * (sign == "-" ? -1 : 1)
        return TimeZone(secondsFromGMT: seconds)
    }

    func parseHourDate(_ hour: Hour, cityTimeZone: String?) -> Date? {
        if let ft = hour.forecastTime, let date = WeatherAPI.date(ft) { return date }
        return WeatherAPI.date(hour.time, in: resolvedTimeZone(cityTimeZone: cityTimeZone))
    }

    func upcomingAirQualityHours(at now: Date, cityTimeZone: String?) -> [AirQualityPoint] {
        let zone = resolvedTimeZone(cityTimeZone: cityTimeZone)
        return Array((airQualityForecast?.hourly ?? []).lazy.filter {
            guard let date = WeatherAPI.date($0.time, in: zone) else { return false }
            return now.timeIntervalSince(date) < 3600
        }.prefix(24))
    }

    struct ChartHourEntry: Sendable {
        let hour: Hour
        let date: Date?
        let isObservation: Bool
    }

    /// Full 24h series for Data Center: keeps all 24 forecast hours intact and prepends a
    /// clearly labeled live observation point matching the header temperature when fresh.
    func dataCenterHours(at now: Date, cityTimeZone: String?) -> [ChartHourEntry] {
        guard !hours.isEmpty else { return [] }
        let upcoming: [ChartHourEntry] = hours.compactMap { h in
            let parsed = parseHourDate(h, cityTimeZone: cityTimeZone)
            if let parsed, now.timeIntervalSince(parsed) >= 3600 { return nil }
            return ChartHourEntry(hour: h, date: parsed, isObservation: false)
        }
        let forecastSlice = Array((upcoming.isEmpty ? hours.map { ChartHourEntry(hour: $0, date: parseHourDate($0, cityTimeZone: cityTimeZone), isObservation: false) } : upcoming).prefix(24))
        guard let observation = WeatherAPI.date(updated), (-300..<3600).contains(now.timeIntervalSince(observation)) else {
            return forecastSlice
        }
        // Live observation carries ONLY real observation fields from top-level weather;
        // forecast-only fields (dewPointC, visibilityKm, cloudCover, windGustKmh, precip) stay nil
        // so forecast data is never silently mislabeled as live observation.
        let live = Hour(
            time: now.ISO8601Format(), temperature: temperature, code: code, rain: nil, isDay: isDay,
            forecastTime: now.ISO8601Format(), conditionText: conditionText,
            feelsLike: feelsLike, humidity: humidity, pressureHpa: pressureHpa,
            windKmh: wind, windDirection: windDirection, windGustKmh: nil, visibilityKm: nil,
            dewPointC: nil, cloudCover: nil,
            uvIndex: uvIndex,
            precipitationMm: nil,
            precipitationProbability: nil,
            precipitationType: nil
        )
        // An observation and the first hourly forecast describe different data,
        // even when their chart timestamps are only a few minutes apart.
        return [ChartHourEntry(hour: live, date: now, isObservation: true)] + forecastSlice
    }

    func displayedHours(at now: Date, cityTimeZone: String?) -> (hours: [Hour], marksFirstAsCurrent: Bool) {
        guard !hours.isEmpty else { return ([], false) }
        func start(of hour: Hour) -> Date? {
            parseHourDate(hour, cityTimeZone: cityTimeZone)
        }
        let upcoming = hours.filter { hour in
            start(of: hour).map { now.timeIntervalSince($0) < 3600 } ?? true
        }
        if let first = upcoming.first, let time = start(of: first), time <= now {
            return (upcoming, true)
        }
        guard let observation = WeatherAPI.date(updated), (-300..<3600).contains(now.timeIntervalSince(observation)) else {
            return (upcoming.isEmpty ? hours : upcoming, false)
        }
        let nextHour = upcoming.first
        let current = Hour(time: now.ISO8601Format(), temperature: temperature, code: code, rain: rain, isDay: isDay,
                           forecastTime: now.ISO8601Format(), conditionText: conditionText ?? nextHour?.conditionText,
                           feelsLike: feelsLike, humidity: humidity, pressureHpa: pressureHpa ?? nextHour?.pressureHpa,
                           windKmh: wind, windDirection: windDirection, windGustKmh: nextHour?.windGustKmh, visibilityKm: nextHour?.visibilityKm,
                           dewPointC: nextHour?.dewPointC, cloudCover: nextHour?.cloudCover,
                           uvIndex: uvIndex ?? nextHour?.uvIndex,
                           precipitationMm: nextHour?.precipitationMm,
                           precipitationProbability: rain ?? nextHour?.precipitationProbability,
                           precipitationType: nextHour?.precipitationType)
        return ([current] + upcoming, true)
    }

    static func beaufortLevel(forKmh kmh: Double) -> Int? {
        guard kmh.isFinite, kmh >= 0 else { return nil }
        // Lower bounds in km/h for QWeather's standard and extended Beaufort scale.
        let bounds: [Double] = [2, 6, 12, 20, 29, 39, 50, 62, 75, 89, 103, 118, 134, 150, 167, 184, 202, 221]
        return bounds.firstIndex { kmh < $0 } ?? bounds.count
    }

    var windLevel: Int? {
        Self.beaufortLevel(forKmh: wind)
    }

    static func nonnegativeReading(_ value: Double?) -> Double? {
        guard let value, value.isFinite, value >= 0 else { return nil }
        return value
    }

    static func forecastDate(_ text: String, calendar: Calendar) -> Date? {
        let parts = text.prefix(10).split(separator: "-").compactMap { Int($0) }
        guard parts.count == 3 else { return nil }
        return calendar.date(from: DateComponents(year: parts[0], month: parts[1], day: parts[2], hour: 12))
    }

    static func forecastDayLabel(for date: Date, now: Date, calendar: Calendar,
                                 includesDayAfterTomorrow: Bool = false) -> (weekday: String, date: String) {
        let diff = calendar.dateComponents([.day], from: calendar.startOfDay(for: now), to: calendar.startOfDay(for: date)).day
        let weekdays = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"]
        let weekday: String = switch diff {
        case 0: "今天"
        case 1: "明天"
        case 2 where includesDayAfterTomorrow: "后天"
        default: weekdays[calendar.component(.weekday, from: date) - 1]
        }
        let parts = calendar.dateComponents([.month, .day], from: date)
        return (weekday, "\(parts.month ?? 0)/\(parts.day ?? 0)")
    }

    var aqiCaption: String {
        guard let aqi = Self.nonnegativeReading(aqi) else { return "暂无数据" }
        if let aqiCategory, !aqiCategory.isEmpty { return aqiCategory }
        if aqi <= 50 { return "优" }
        if aqi <= 100 { return aqiStandard == "CN AQI" ? "良" : "中等" }
        if aqi <= 150 { return aqiStandard == "CN AQI" ? "轻度污染" : "敏感人群" }
        if aqi <= 200 { return aqiStandard == "CN AQI" ? "中度污染" : "不健康" }
        return aqiStandard == "CN AQI" ? (aqi <= 300 ? "重度污染" : "严重污染") : "很不健康"
    }

    func currentAlertGroups(at now: Date = .now) -> [AlertGroup] {
        let revisions = (alerts ?? []).compactMap { alert -> (alert: Alert, issued: Date)? in
            let issued = alert.issuedAt.flatMap(WeatherAPI.date) ?? .distantPast
            return issued <= now ? (alert, issued) : nil
        }
        let current = Dictionary(grouping: revisions, by: { $0.alert.id }).values
            .compactMap { revisions in
                revisions.max {
                    if $0.issued != $1.issued { return $0.issued < $1.issued }
                    return $0.alert.cancelled != true && $1.alert.cancelled == true
                }
            }
            .filter { revision in
                let alert = revision.alert
                let begins = alert.startsAt.flatMap(WeatherAPI.date) ?? .distantPast
                let ends = alert.endsAt.flatMap(WeatherAPI.date) ?? revision.issued.addingTimeInterval(86400)
                return !alert.event.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty &&
                    alert.cancelled != true && begins <= now && ends > now
            }
            .sorted {
                let lhs = Alert.severityRank($0.alert.level), rhs = Alert.severityRank($1.alert.level)
                if lhs != rhs { return lhs > rhs }
                if $0.issued != $1.issued { return $0.issued > $1.issued }
                return $0.alert.id < $1.alert.id
            }
            .map(\.alert)
        let noticesByEvent = Dictionary(grouping: current) { $0.event.trimmingCharacters(in: .whitespacesAndNewlines) }
        var seen = Set<String>()
        return current.compactMap { alert in
            let event = alert.event.trimmingCharacters(in: .whitespacesAndNewlines)
            guard seen.insert(event).inserted, let notices = noticesByEvent[event] else { return nil }
            let localFirst = notices.sorted { lhs, rhs in
                let leftSeverity = Alert.severityRank(lhs.level)
                let rightSeverity = Alert.severityRank(rhs.level)
                if leftSeverity != rightSeverity { return leftSeverity > rightSeverity }
                // Equal scopes retain the existing newest-first order.
                return lhs.stationScopeRank > rhs.stationScopeRank
            }
            return AlertGroup(event: event, level: alert.level, notices: localFirst)
        }
    }

    // Periods from the QWeather proxy retain the provider's raw condition code.
    static func forecastPeriodCode(_ condition: String?) -> Int? {
        guard let condition, let code = Int(condition) else { return nil }
        switch code {
        case 100, 150: return 0
        case 101, 102, 151, 152: return 1
        case 103, 153: return 2
        case 104: return 3
        case 302...304: return 95
        case 300, 301: return 80
        case 309: return 51
        case 305: return 61
        case 306, 314: return 63
        case 313: return 66
        case 307...399: return 65
        case 400: return 71
        case 407: return 85
        case 402, 403, 409, 410: return 75
        case 401...499: return 73
        case 502, 511, 512, 513: return -1
        case 503, 504, 507, 508: return -2
        case 500...515: return 45
        default: return nil
        }
    }

    static func appearance(_ code: Int, day: Bool? = nil) -> (name: String, symbol: String, color: Color) {
        switch code {
        case 0 where day == false: ("晴", "moon.stars.fill", .indigo)
        case 0: ("晴", "sun.max.fill", .orange)
        case 1 where day == false, 2 where day == false: ("晴间多云", "cloud.moon.fill", .indigo)
        case 1, 2: ("晴间多云", "cloud.sun.fill", .orange)
        case 3: ("阴", "cloud.fill", .blue)
        case -2: ("沙尘暴", "sun.dust.fill", .orange)
        case -1, 45, 48: ("雾", "cloud.fog.fill", .gray)
        case 71...77, 85...86: ("雪", "cloud.snow.fill", .cyan)
        case 95...99: ("雷雨", "cloud.bolt.rain.fill", .indigo)
        case 51...67, 80...82: ("雨", "cloud.rain.fill", .blue)
        default: ("天气", "cloud.fill", .gray)
        }
    }
}

enum WeatherAPI {
    static let defaultProxy = "https://124.156.224.125/lumibar-weather/"
    static let extendedIncludes = "air-hourly,air-daily,indices"
    private struct ProxyResponse: Decodable {
        let forecast: Weather
        let pricing: Weather.Pricing?
    }
    private struct CityResponse: Decodable {
        struct Match: Decodable {
            let name: String
            let latitude: Double
            let longitude: Double
            let timezone: String?
            let admin1: String?
            let country: String?
            var city: City {
                City(name: name, latitude: latitude, longitude: longitude,
                     region: [admin1, country].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: " · "),
                     timezone: timezone)
            }
        }
        let results: [Match]?
    }

    private struct District: Decodable {
        let name: String?
        let lat: String
        let lon: String
        let display_name: String?
        let address: [String: String]?
        var city: City? {
            guard let name, !name.isEmpty, let latitude = Double(lat), let longitude = Double(lon),
                  (-90...90).contains(latitude), (-180...180).contains(longitude) else { return nil }
            return .init(name: name, latitude: latitude, longitude: longitude, region: display_name,
                         timezone: address?["country_code"] == "cn" ? "Asia/Shanghai" : nil)
        }
    }
    private static let session: URLSession = {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 12
        configuration.timeoutIntervalForResource = 18
        return URLSession(configuration: configuration)
    }()
    private static let minuteTimestampFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd'T'HH:mmXXXXX"
        return formatter
    }()

    static func date(_ text: String) -> Date? {
        (try? Date.ISO8601FormatStyle(includingFractionalSeconds: true).parse(text))
            ?? (try? Date.ISO8601FormatStyle().parse(text))
            ?? minuteTimestampFormatter.date(from: text)
    }

    static func date(_ text: String, in timeZone: TimeZone) -> Date? {
        if let date = date(text) { return date }
        let parser = Date.ISO8601FormatStyle(timeZone: timeZone).year().month().day().time(includingFractionalSeconds: false)
        return try? parser.parse(text.count == 16 ? text + ":00" : text)
    }

    static func proxyURL(_ text: String) -> URL? {
        guard var parts = URLComponents(string: text.trimmingCharacters(in: .whitespacesAndNewlines)),
              parts.scheme?.lowercased() == "https", let host = parts.host, !host.isEmpty,
              parts.user == nil, parts.password == nil, parts.query == nil, parts.fragment == nil
        else { return nil }
        parts.scheme = "https"
        return parts.url
    }

    static func search(_ term: String) async throws -> [City] {
        var parts = URLComponents(string: "https://geocoding-api.open-meteo.com/v1/search")!
        parts.queryItems = [URLQueryItem(name: "name", value: term),
                            URLQueryItem(name: "count", value: "12"),
                            URLQueryItem(name: "language", value: "zh"),
                            URLQueryItem(name: "format", value: "json")]
        if let matches = try? JSONDecoder().decode(CityResponse.self, from: await get(parts.url!)).results,
           !matches.isEmpty { return matches.map(\.city).uniqued() }
        try Task.checkCancellation()
        if let districts = try? await searchDistricts(term), !districts.isEmpty { return districts }
        try Task.checkCancellation()
        let request = MKLocalSearch.Request()
        request.naturalLanguageQuery = term
        request.resultTypes = .address
        let result = try await MKLocalSearch(request: request).start()
        return result.mapItems.prefix(12).compactMap { item in
            let coordinate = item.location.coordinate
            guard CLLocationCoordinate2DIsValid(coordinate), let name = item.name else { return nil }
            return City(name: name, latitude: coordinate.latitude, longitude: coordinate.longitude,
                        region: item.address?.shortAddress)
        }.uniqued()
    }

    private static func searchDistricts(_ term: String) async throws -> [City] {
        var endpoint = URLComponents(string: "https://nominatim.openstreetmap.org/search")!
        endpoint.queryItems = [.init(name: "q", value: term), .init(name: "format", value: "jsonv2"),
                               .init(name: "limit", value: "6"), .init(name: "addressdetails", value: "1"),
                               .init(name: "accept-language", value: "zh-CN")]
        let cities = try JSONDecoder().decode([District].self, from: await get(endpoint.url!))
        return cities.compactMap(\.city).uniqued()
    }

    static func district(for location: CLLocation) async -> City? {
        let coordinate = location.coordinate
        var endpoint = URLComponents(string: "https://nominatim.openstreetmap.org/reverse")!
        endpoint.queryItems = [
            .init(name: "lat", value: String(coordinate.latitude)), .init(name: "lon", value: String(coordinate.longitude)),
            .init(name: "format", value: "jsonv2"), .init(name: "zoom", value: "10"),
            .init(name: "addressdetails", value: "1"), .init(name: "accept-language", value: "zh-CN")
        ]
        if let data = try? await get(endpoint.url!), let place = try? JSONDecoder().decode(District.self, from: data),
           let address = place.address {
            let name = ["city_district", "town", "city", "county", "village", "suburb"]
                .compactMap { address[$0] }.first { !$0.isEmpty } ?? "当前位置"
            var seen = Set([name])
            let region = ["state", "city", "country"].compactMap { address[$0] }
                .filter { !$0.isEmpty && seen.insert($0).inserted }.joined(separator: " · ")
            return City(name: name, latitude: coordinate.latitude, longitude: coordinate.longitude,
                        region: region, timezone: address["country_code"] == "cn" ? "Asia/Shanghai" : nil)
        }
        guard !Task.isCancelled else { return nil }
        let request = MKReverseGeocodingRequest(location: location)
        let item = (try? await request?.mapItems)?.first
        let name = item?.addressRepresentations?.cityName ?? item?.name ?? "当前位置"
        return City(name: name, latitude: coordinate.latitude, longitude: coordinate.longitude, region: nil)
    }

    static func forecast(_ city: City, proxy: String) async throws -> Weather {
        if let result = try? await proxyForecast(city, proxy: proxy, include: nil) {
            return result
        }
        try Task.checkCancellation()
        do { return try await openMeteo(city) }
        catch {
            try Task.checkCancellation()
            return try await metNorway(city)
        }
    }

    static func extendedForecast(_ city: City, proxy: String) async throws -> Weather {
        try await proxyForecast(city, proxy: proxy, include: extendedIncludes)
    }

    private static func proxyForecast(_ city: City, proxy: String, include: String?) async throws -> Weather {
        guard let base = proxyURL(proxy),
              var parts = URLComponents(url: base.appending(path: "v1/forecast"), resolvingAgainstBaseURL: false) else {
            throw URLError(.badURL)
        }
        var items = coordinates(city, precision: 2)
        if let include, !include.isEmpty {
            items.append(URLQueryItem(name: "include", value: include))
        }
        parts.queryItems = items
        guard let url = parts.url else { throw URLError(.badURL) }
        let decoded = try JSONDecoder().decode(ProxyResponse.self, from: await get(url))
        var result = decoded.forecast
        if result.pricing == nil { result.pricing = decoded.pricing }
        guard (0...100).contains(result.humidity), result.wind >= 0, date(result.updated) != nil,
              result.hours.count <= 240, result.days.count <= 30 else {
            throw URLError(.cannotParseResponse)
        }
        return result
    }

    private static func openMeteo(_ city: City) async throws -> Weather {
        let currentFields = "is_day,temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,wind_speed_10m,wind_direction_10m,pressure_msl"
        let hourlyFields = "is_day,temperature_2m,weather_code,precipitation_probability,wind_direction_10m"
        let dailyFields = "weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max"
        var weather = URLComponents(string: "https://api.open-meteo.com/v1/forecast")!
        weather.queryItems = coordinates(city) + [
            .init(name: "current", value: currentFields), .init(name: "hourly", value: hourlyFields),
            .init(name: "daily", value: dailyFields), .init(name: "timezone", value: "auto"),
            .init(name: "forecast_days", value: "10"), .init(name: "minutely_15", value: "precipitation"),
            .init(name: "forecast_minutely_15", value: "12")]
        var air = URLComponents(string: "https://air-quality-api.open-meteo.com/v1/air-quality")!
        air.queryItems = coordinates(city) + [.init(name: "current", value: "us_aqi,pm2_5,pm10,uv_index")]
        async let data = get(weather.url!)
        async let airData = try? get(air.url!)
        let root = try dictionary(await data)
        guard let current = root["current"] as? [String: Any],
              let temperature = current["temperature_2m"] as? Double,
              let feels = current["apparent_temperature"] as? Double,
              let code = current["weather_code"] as? Int,
              let humidity = current["relative_humidity_2m"] as? Double,
              let wind = current["wind_speed_10m"] as? Double,
              let direction = current["wind_direction_10m"] as? Double else { throw URLError(.cannotParseResponse) }

        let hourly = root["hourly"] as? [String: Any] ?? [:]
        let currentHour = String((current["time"] as? String ?? "").prefix(13))
        let hours = (hourly["time"] as? [String] ?? []).enumerated().compactMap { index, time -> Weather.Hour? in
            guard String(time.prefix(13)) >= currentHour, let temp: Double = value(hourly, "temperature_2m", index),
                  let code: Int = value(hourly, "weather_code", index) else { return nil }
            let day: Int? = value(hourly, "is_day", index)
            return .init(time: time, temperature: temp, code: code,
                         rain: value(hourly, "precipitation_probability", index), isDay: day.map { $0 == 1 },
                         windDirection: value(hourly, "wind_direction_10m", index))
        }
        let daily = root["daily"] as? [String: Any] ?? [:]
        let days = (daily["time"] as? [String] ?? []).enumerated().compactMap { index, date -> Weather.Day? in
            guard let min: Double = value(daily, "temperature_2m_min", index),
                  let max: Double = value(daily, "temperature_2m_max", index),
                  let code: Int = value(daily, "weather_code", index) else { return nil }
            return .init(date: date, min: min, max: max, code: code,
                         rain: value(daily, "precipitation_probability_max", index))
        }

        let now = Date.now
        let airRoot = (await airData).flatMap { try? dictionary($0) }
        let quality = airRoot?["current"] as? [String: Any] ?? [:]
        let minutes = root["minutely_15"] as? [String: Any] ?? [:]
        let parser = DateFormatter()
        parser.locale = Locale(identifier: "en_US_POSIX")
        parser.dateFormat = "yyyy-MM-dd'T'HH:mm"
        parser.timeZone = (root["timezone"] as? String).flatMap(TimeZone.init(identifier:))
            ?? TimeZone(secondsFromGMT: root["utc_offset_seconds"] as? Int ?? 0)
        let intervals = (minutes["time"] as? [String] ?? []).enumerated().compactMap { index, time -> Weather.Rain.Interval? in
            guard let end = parser.date(from: time) else { return nil }
            return .init(start: end.addingTimeInterval(-900).ISO8601Format(), end: end.ISO8601Format(),
                         amountMm: value(minutes, "precipitation", index))
        }
        let trend = intervals.isEmpty ? nil : Weather.Rain(updatedAt: now.ISO8601Format(), source: "Open-Meteo",
                                                          precisionNote: "15 分钟模式预报", intervals: intervals)
        return Weather(temperature: temperature, feelsLike: feels, code: code, humidity: humidity,
                       wind: wind, windDirection: direction, rain: hours.first?.rain,
                       hours: Array(hours.prefix(24)), days: days, updated: now.ISO8601Format(),
                       aqi: quality["us_aqi"] as? Double, pm25: quality["pm2_5"] as? Double,
                       pm10: quality["pm10"] as? Double, source: "Open-Meteo", shortTermPrecipitation: trend,
                       isDay: (current["is_day"] as? Int).map { $0 == 1 },
                       pressureHpa: current["pressure_msl"] as? Double, uvIndex: quality["uv_index"] as? Double,
                       alerts: nil, aqiStandard: "US AQI", conditionText: nil, attributions: nil,
                       hourlyTimeZone: parser.timeZone.identifier)
    }

    private static func metNorway(_ city: City) async throws -> Weather {
        var parts = URLComponents(string: "https://api.met.no/weatherapi/locationforecast/2.0/compact")!
        let coordinateValues = coordinates(city).map(\.value)
        parts.queryItems = [.init(name: "lat", value: coordinateValues[0]), .init(name: "lon", value: coordinateValues[1])]
        let root = try dictionary(await get(parts.url!))
        let properties = root["properties"] as? [String: Any] ?? [:]
        let series = properties["timeseries"] as? [[String: Any]] ?? []
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd'T'HH:mm"
        formatter.timeZone = city.timezone.flatMap(TimeZone.init(identifier:)) ?? TimeZone(secondsFromGMT: 0)
        func details(_ entry: [String: Any]) -> [String: Any]? {
            let data = entry["data"] as? [String: Any]
            let instant = data?["instant"] as? [String: Any]
            return instant?["details"] as? [String: Any]
        }
        let hours = series.compactMap { entry -> Weather.Hour? in
            guard let timestamp = entry["time"] as? String, let date = Self.date(timestamp),
                  let instant = details(entry), let temperature = instant["air_temperature"] as? Double,
                  let data = entry["data"] as? [String: Any] else { return nil }
            let summaries = ["next_1_hours", "next_6_hours", "next_12_hours"].compactMap {
                (data[$0] as? [String: Any])?["summary"] as? [String: Any]
            }
            let symbol = summaries.first?["symbol_code"] as? String ?? ""
            return .init(time: formatter.string(from: date), temperature: temperature, code: metCode(symbol),
                         rain: nil, isDay: symbol.hasSuffix("_night") ? false : nil,
                         forecastTime: timestamp, windDirection: instant["wind_from_direction"] as? Double)
        }
        guard let first = hours.first, let instant = series.first.flatMap(details),
              let humidity = instant["relative_humidity"] as? Double,
              let wind = instant["wind_speed"] as? Double,
              let direction = instant["wind_from_direction"] as? Double else { throw URLError(.cannotParseResponse) }
        let group = Dictionary(grouping: hours) { String($0.time.prefix(10)) }
        let days = group.keys.sorted().compactMap { date -> Weather.Day? in
            guard let samples = group[date], let sample = samples.first,
                  let min = samples.map(\.temperature).min(), let max = samples.map(\.temperature).max() else { return nil }
            let frequencies = Dictionary(grouping: samples, by: \.code)
            let mode = frequencies.keys.sorted().max { frequencies[$0, default: []].count < frequencies[$1, default: []].count }
            return .init(date: date, min: min, max: max, code: mode ?? sample.code, rain: nil)
        }
        let temperature = first.temperature
        let feels = temperature + 0.33 * (humidity / 100 * 6.105 * exp(17.27 * temperature / (237.7 + temperature)))
            - 0.7 * wind - 4
        return .init(temperature: temperature, feelsLike: feels, code: first.code, humidity: humidity, wind: wind * 3.6,
                     windDirection: direction, rain: nil, hours: Array(hours.prefix(24)), days: Array(days.prefix(10)),
                     updated: Date.now.ISO8601Format(), aqi: nil, pm25: nil, pm10: nil, source: "MET Norway",
                     shortTermPrecipitation: nil, isDay: first.isDay, pressureHpa: instant["air_pressure_at_sea_level"] as? Double,
                     uvIndex: nil, alerts: nil, aqiStandard: nil, conditionText: nil,
                     attributions: city.timezone == nil ? ["预报使用 UTC 时间"] : nil)
    }

    private static func metCode(_ symbol: String) -> Int {
        if symbol.contains("thunder") { return 95 }
        if symbol.contains("snow") { return 73 }
        if symbol.contains("rain") { return 63 }
        if symbol.contains("fog") { return 45 }
        if symbol.hasPrefix("clearsky") { return 0 }
        if symbol.hasPrefix("fair") { return 1 }
        if symbol.hasPrefix("partlycloudy") { return 2 }
        return 3
    }

    private static func coordinates(_ city: City, precision: Int = 4) -> [URLQueryItem] {
        let names = precision == 2 ? ("lat", "lon") : ("latitude", "longitude")
        let locale = Locale(identifier: "en_US_POSIX")
        return [.init(name: names.0, value: String(format: "%.*f", locale: locale, precision, city.latitude)),
                .init(name: names.1, value: String(format: "%.*f", locale: locale, precision, city.longitude))]
    }

    private static func get(_ url: URL) async throws -> Data {
        var request = URLRequest(url: url)
        request.setValue("LumiBar", forHTTPHeaderField: "X-LumiBar-Client")
        request.setValue("LumiBar-macOS/0.1 (+https://github.com/mgqlfc/Barbarbar)", forHTTPHeaderField: "User-Agent")
        let (data, response) = try await session.data(for: request)
        guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode),
              data.count <= 2_000_000 else { throw URLError(.badServerResponse) }
        return data
    }

    private static func dictionary(_ data: Data) throws -> [String: Any] {
        guard let result = try JSONSerialization.jsonObject(with: data) as? [String: Any]
        else { throw URLError(.cannotParseResponse) }
        return result
    }

    private static func value<T>(_ values: [String: Any], _ key: String, _ index: Int) -> T? {
        guard let array = values[key] as? [Any], array.indices.contains(index) else { return nil }
        return array[index] as? T
    }
}

extension Array where Element == City {
    func uniqued() -> [City] {
        var seen = Set<String>()
        return filter { seen.insert($0.id).inserted }
    }
}
