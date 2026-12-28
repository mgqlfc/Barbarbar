import Foundation

/// Background lighting is independent of text, border and HDR preferences.
struct AlbumLighting: Equatable, Codable {
    enum Surface: String, CaseIterable {
        case capsule, lyrics

        var key: String { "music.lighting." + rawValue }
    }

    var mode: CoverColorMode
    var tint: Bool
    var strength: Double
    var saturation: Double
    var glow: Bool
    var speed: Double

    // Only lyrics write this optional part of their existing lighting record.
    // A 271 installation continues to read the original six fields.
    struct Night: Equatable, Codable {
        let mode: CoverColorMode
        let tint: Bool
        let strength, saturation: Double
        let glow: Bool
        let speed: Double
    }
    private(set) var night: Night?

    private var values: Night {
        Night(mode: mode, tint: tint, strength: strength, saturation: saturation, glow: glow, speed: speed)
    }

    func styled(dark: Bool) -> Self {
        guard let night else { return self }
        if dark {
            return Self(mode: night.mode, tint: night.tint, strength: night.strength,
                        saturation: night.saturation, glow: night.glow, speed: night.speed)
        }
        var day = self
        day.night = nil
        return day
    }

    mutating func setStyle(_ value: Self, dark: Bool) {
        guard value.values != styled(dark: dark).values else { return }
        let previousNight = night ?? values
        if !dark { self = value }
        night = dark ? value.values : previousNight
    }

    var animates: Bool { tint && glow }
    var opacity: Double { tint ? strength / 0.55 : 0 }

    static func load(_ surface: Surface, defaults: UserDefaults, lyrics: NotchLyricsOptions) -> Self {
        func clamp(_ value: Double?, to range: ClosedRange<Double>, fallback: Double) -> Double {
            guard let value, value.isFinite else { return fallback }
            return min(range.upperBound, max(range.lowerBound, value))
        }
        // 254 only wrote a profile after an edit. Prefer the compact profile if
        // both were edited, and keep the old keys untouched for rollback.
        let keys = surface == .lyrics
            ? [surface.key, "music.lighting.compact", "music.lighting.expanded"]
            : [surface.key]
        for key in keys {
            guard let data = defaults.data(forKey: key),
                  var stored = try? JSONDecoder().decode(Self.self, from: data) else { continue }
            stored.strength = clamp(stored.strength, to: 0.08...0.55, fallback: 0.42)
            stored.saturation = clamp(stored.saturation, to: 0...1, fallback: 0.69)
            stored.speed = clamp(stored.speed, to: NotchLyricsOptions.glowSpeedRange, fallback: 1)
            if surface == .lyrics, let night = stored.night {
                stored.night = Night(mode: night.mode, tint: night.tint,
                                     strength: clamp(night.strength, to: 0.08...0.55, fallback: stored.strength),
                                     saturation: clamp(night.saturation, to: 0...1, fallback: stored.saturation),
                                     glow: night.glow,
                                     speed: clamp(night.speed, to: NotchLyricsOptions.glowSpeedRange, fallback: 1))
            } else { stored.night = nil }
            return stored
        }
        // Read the pre-254 values without overwriting them. An earlier build can still use them.
        let mode = defaults.string(forKey: "music.coverColorMode").flatMap(CoverColorMode.init(rawValue:)) ?? .spotlight
        if surface == .lyrics {
            // The old compact renderer used its full colors, independent of the music sliders.
            return Self(mode: mode, tint: lyrics.glow, strength: 0.55, saturation: 1,
                        glow: lyrics.glow, speed: lyrics.compactGlowSpeed)
        }
        let tint = defaults.object(forKey: "appearance.coverTint") as? Bool ?? true
        let capsuleGlow = defaults.object(forKey: "music.capsuleGlow") as? Bool ?? true
        return Self(mode: mode, tint: tint,
                    strength: clamp(defaults.object(forKey: "appearance.coverBlend") as? Double, to: 0.08...0.55, fallback: 0.42),
                    saturation: clamp(defaults.object(forKey: "appearance.coverSaturation") as? Double, to: 0...1, fallback: 0.69),
                    glow: capsuleGlow, speed: 1)
    }

    func save(_ surface: Surface, to defaults: UserDefaults) {
        if let data = try? JSONEncoder().encode(self) { defaults.set(data, forKey: surface.key) }
    }
}
