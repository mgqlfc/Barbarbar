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
