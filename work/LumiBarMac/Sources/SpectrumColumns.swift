import AppKit
import SwiftUI

enum SpectrumLevels {
    static let capsuleCount = 6
    static let expandedColumnCount = 40

    static func groupedPeaks(_ levels: [Double], count: Int) -> [Double] {
        guard !levels.isEmpty else { return [] }
        return (0..<count).map { index in
            let start = index * levels.count / count
            let end = max(start + 1, (index + 1) * levels.count / count)
            return levels[start..<end].max() ?? 0
        }
    }

    static func interpolated(_ levels: [Double], count: Int) -> [Double] {
        guard !levels.isEmpty else { return [] }
        if levels.count == count { return levels }
        return (0..<count).map { index in
            let position = Double(index * (levels.count - 1)) / Double(max(1, count - 1))
            let lower = Int(position)
            let upper = min(lower + 1, levels.count - 1)
            let fraction = position - Double(lower)
            return levels[lower] + (levels[upper] - levels[lower]) * fraction
        }
    }
}

struct SpectrumMotion {
    private struct Bar {
        var height: Double
        var velocity = 0.0
        var releaseHold = 0.0
        var bounced = false

        mutating func move(toward target: Double, elapsed: Double, hold: Double) {
            if target > height + 0.001 {
                // Follow new peaks promptly and arm the next fall.
                height += (target - height) * (1 - exp(-elapsed / 0.020))
                velocity = 0
                releaseHold = hold
                if target > 0.20 { bounced = false }
                return
            }
            if releaseHold > 0 {
                releaseHold -= elapsed
                return
            }
            if velocity == 0, height - target <= 0.001 {
                height = target
                return
            }
            velocity = max(-5.4, velocity - 22 * elapsed)
            let nextHeight = height + velocity * elapsed
            if nextHeight <= target {
                height = target
                if !bounced, target < 0.025, velocity < -1.25 {
                    velocity = min(1.65, -velocity * 0.35)
                    bounced = true
                } else {
                    velocity = 0
                }
            } else {
                height = nextHeight
            }
        }
    }

    private var bars: [Bar] = []
    private var lastTime: TimeInterval?

    // A bar can be at zero for one frame while it still has upward bounce velocity.
    var isAtRest: Bool { bars.allSatisfy { $0.height == 0 && $0.velocity == 0 } }

    mutating func restartClock(at time: TimeInterval, count: Int) {
        if bars.count != count { bars = Array(repeating: Bar(height: 0), count: count) }
        lastTime = time
    }

    mutating func levels(_ input: [Double], at time: TimeInterval, staggerFall: Bool) -> [Double] {
        let targets = input.map { value in
            pow(max(0, (min(1, value.isFinite ? value : 0) - 0.07) / 0.93), 1.28)
        }
        defer { lastTime = time }
        guard bars.count == targets.count, let lastTime, time - lastTime <= 0.20 else {
            bars = targets.map { Bar(height: $0) }
            return targets
        }
        let elapsed = max(0, time - lastTime)
        guard elapsed > 0 else { return bars.map(\.height) }
        let steps = max(1, Int(ceil(elapsed * 120)))
        let step = elapsed / Double(steps)
        for index in bars.indices {
            let hold = staggerFall ? Double(index % 4) * 0.012 : 0
            for _ in 0..<steps {
                bars[index].move(toward: targets[index], elapsed: step, hold: hold)
            }
        }
        return bars.map(\.height)
    }
}

struct ExpandedSpectrumColumns: View {
    let color: Color
    let opacity: Double
    let showsAudio: Bool
    let usesInertia: Bool
    let expandedResponse: Double?
    let audioLevels: () -> [Double]

    private final class State {
        static let silence = Array(repeating: 0.0, count: SpectrumLevels.expandedColumnCount)
        var motion = SpectrumMotion()
        var playing = false

        func step(_ target: [Double], playing: Bool, at time: TimeInterval) -> [Double] {
            if self.playing != playing {
                // Rebase the clock, retaining the current height and velocity on a rapid restart.
                motion.restartClock(at: time, count: Self.silence.count)
                self.playing = playing
            }
            return motion.levels(target.isEmpty ? Self.silence : target, at: time, staggerFall: true)
        }
    }

    @ViewState private var state = State()
    @ViewState private var settling = false

    var body: some View {
        TimelineView(.animation(minimumInterval: usesInertia ? 1 / 60 : 1 / 25,
                                paused: !showsAudio && !settling)) { _ in
            let target = SpectrumLevels.interpolated(audioLevels(), count: SpectrumLevels.expandedColumnCount)
            let levels = usesInertia
                ? state.step(target, playing: showsAudio, at: ProcessInfo.processInfo.systemUptime)
                : target
            // Expand the visible range after motion so the beat and stagger keep their timing.
            let displayed = expandedResponse.map { response in
                levels.map { level in pow(level + 0.65 * level * (1 - level), 1 / response) }
            } ?? levels
            SpectrumColumns(levels: displayed, color: color, opacity: opacity,
                            floorOpacityRatio: 0.40, hidesZeroLevels: true)
                .onChange(of: usesInertia && !showsAudio && !state.motion.isAtRest) { _, pending in
                    settling = pending
                }
        }
        .onChange(of: usesInertia) { state = State() }
    }
}

struct SpectrumInk {
    let color: Color
    let opacity: Double

    @MainActor
    init(cover: Color, primaryGlow: Color, secondaryGlow: Color, strength: Double, light: Bool) {
        let strength = min(1, max(0, strength))
        let opacity = 0.56 + strength * 0.24
        let surface = light ? RGB(red: 0.91, green: 0.93, blue: 0.96) : RGB(red: 0.14, green: 0.15, blue: 0.18)
        let lightInk = RGB(red: 1, green: 1, blue: 1)
        let darkInk = RGB(red: 0.03, green: 0.03, blue: 0.03)
        let source = RGB(cover) ?? (light ? darkInk : lightInk)
        let primary = RGB(primaryGlow) ?? source
        let secondary = RGB(secondaryGlow) ?? primary
        let nearPrimary = surface.mixed(with: primary, amount: strength * 0.80)
        let nearSecondary = surface.mixed(with: secondary, amount: strength * 0.65)
        // The bars sit across the lower glow. Check both nearby peaks, their overlap and a quiet part of the glass.
        let samples = [surface.mixed(with: primary, amount: strength * 0.28), nearPrimary, nearSecondary,
                       nearPrimary.mixed(with: secondary, amount: strength * 0.20)]
        let backgrounds = samples.map { ($0, $0.luminance) }
        let directions = light ? [darkInk, lightInk] : [lightInk, darkInk]

        var best = source
        var bestContrast = 0.0
        for step in 0...12 {
            for direction in directions {
                let candidate = source.mixed(with: direction, amount: Double(step) / 12)
                let contrast = backgrounds.map { background, luminance in
                    let composite = background.mixed(with: candidate, amount: opacity).luminance
                    return (max(composite, luminance) + 0.05) / (min(composite, luminance) + 0.05)
                }.min() ?? 0
                if contrast >= 2.25 {
                    self.color = candidate.color
                    self.opacity = opacity
                    return
                }
                if contrast > bestContrast {
                    best = candidate
                    bestContrast = contrast
                }
            }
        }
        self.color = best.color
        self.opacity = opacity
    }

    private struct RGB {
        let red: Double
        let green: Double
        let blue: Double

        init(red: Double, green: Double, blue: Double) {
            self.red = red
            self.green = green
            self.blue = blue
        }

        @MainActor
        init?(_ color: Color) {
            guard let resolved = NSColor(color).usingColorSpace(.sRGB) else { return nil }
            red = min(1, max(0, resolved.redComponent))
            green = min(1, max(0, resolved.greenComponent))
            blue = min(1, max(0, resolved.blueComponent))
        }

        var color: Color { Color(red: red, green: green, blue: blue) }

        var luminance: Double {
            func linear(_ channel: Double) -> Double {
                channel <= 0.04045 ? channel / 12.92 : pow((channel + 0.055) / 1.055, 2.4)
            }
            return 0.2126 * linear(red) + 0.7152 * linear(green) + 0.0722 * linear(blue)
        }

        func mixed(with other: Self, amount: Double) -> Self {
            RGB(red: red + (other.red - red) * amount,
                green: green + (other.green - green) * amount,
                blue: blue + (other.blue - blue) * amount)
        }
    }
}

struct SpectrumColumns: View {
    let levels: [Double]
    let color: Color
    let opacity: Double
    var columnCount = SpectrumLevels.expandedColumnCount
    var solid = false
    var floorOpacityRatio = 0.0
    var hidesZeroLevels = false

    var body: some View {
        Canvas { context, size in
            guard !levels.isEmpty else { return }
            let count = columnCount
            let step = size.width / Double(count)
            let barWidth = max(0.8, step * 0.46)
            let gradient = Gradient(colors: [color.opacity(opacity), color.opacity(opacity * floorOpacityRatio)])
            for (index, level) in SpectrumLevels.interpolated(levels, count: count).enumerated() {
                if hidesZeroLevels && level <= 0 { continue }
                let height = min(size.height, max(1, level * size.height))
                let rect = CGRect(x: step * Double(index) + (step - barWidth) / 2,
                                  y: size.height - height, width: barWidth, height: height)
                let path = Path(roundedRect: rect, cornerRadius: barWidth / 2)
                if solid {
                    context.fill(path, with: .color(color.opacity(opacity)))
                } else {
                    context.fill(path, with: .linearGradient(gradient, startPoint: CGPoint(x: 0, y: rect.minY),
                                                             endPoint: CGPoint(x: 0, y: size.height)))
                }
            }
        }
        .allowsHitTesting(false)
    }
}
