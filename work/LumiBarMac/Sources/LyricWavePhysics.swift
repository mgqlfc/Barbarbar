import Foundation
import CoreGraphics

// Antigravity, 2026-12-27. Fixed quiet-glint preset. Only the existing switches are persisted.
struct LyricTextEffectConfig: Sendable {
    /// Setting 1: Coupled spring-damper wave lift (merges lift height + neighbor elasticity).
    struct WordLiftConfig: Sendable {
        let enabled: Bool
        /// Maximum vertical lift at the 26 pt expanded reference size (in points).
        let peakLiftAt26pt: Double
        /// Additional glyph scale at peak lift (e.g. 0.036 => 103.6%).
        let scaleBoost: Double
        /// Neighbor coupling width factor (1.4 = tight silk ripple across ~1-2 adjacent glyphs).
        let couplingFactor: Double
        /// Maximum wave-slope tilt in radians (~0.9 deg).
        let maxTiltRadians: Double
        /// Critically damped spring stiffness (zero cartoon bounce).
        let springStiffness: Double
        /// Damping coefficient matched to ~0.98 damping ratio.
        let damping: Double

        func scaledLift(forFontSize fontSize: CGFloat) -> Double {
            peakLiftAt26pt * Double(max(10, fontSize)) / 26.0
        }

        var neighborCouplingStiffness: Double {
            32.0 + couplingFactor * 28.0
        }

        static let quietGlint = Self(
            enabled: true,
            peakLiftAt26pt: 1.8,
            scaleBoost: 0.036,
            couplingFactor: 1.4,
            maxTiltRadians: .pi / 200,
            springStiffness: 155.0,
            damping: 24.5
        )
    }

    /// Setting 2: Stroke-locked chromatic dispersion at the sung/unsung boundary.
    struct EdgeDispersionConfig: Sendable {
        let enabled: Bool
        /// Peak in-stroke colour strength before compact and line attenuation.
        let strength: Double
        /// Base chromatic RGB split distance in points at 26 pt expanded size.
        let baseSplitPoints: Double
        /// Window half-width around `headX` in points.
        let bandHalfWidth: Double
        /// Subtle whole-line fallback shift for line-timed lyrics (no horizontal sweep).
        let lineFallbackStrength: Double

        func effectiveStrength(compact: Bool) -> Double {
            enabled ? strength * (compact ? 0.75 : 1.0) : 0
        }

        static let quietGlint = Self(
            enabled: true,
            strength: 0.88,
            baseSplitPoints: 1.6,
            bandHalfWidth: 28.7,
            lineFallbackStrength: 0.35
        )
    }

    /// Setting 3: Smooth trailing word-glow handoff + delicate anamorphic frontier glare.
    struct OpticalGlareConfig: Sendable {
        let enabled: Bool
        /// Normalized optical frontier glare strength (0.42 = quiet glint).
        let glareStrength: Double
        /// Existing smooth trailing glow decay range (seconds), aligned with MACOS_BEHAVIOR.md.
        let minTrailDecay: Double
        let maxTrailDecay: Double
        let lineEndFade: Double

        func effectiveGlare(compact: Bool) -> Double {
            enabled ? glareStrength * (compact ? 0.65 : 1.0) : 0
        }

        static let quietGlint = Self(
            enabled: true,
            glareStrength: 0.42,
            minTrailDecay: 0.205,
            maxTrailDecay: 0.560,
            lineEndFade: 0.225
        )
    }

    let wordLift: WordLiftConfig
    let dispersion: EdgeDispersionConfig
    let glare: OpticalGlareConfig

    /// Default preset matching the user-approved「A · 静谧微光」look.
    static let quietGlint = Self(
        wordLift: .quietGlint,
        dispersion: .quietGlint,
        glare: .quietGlint
    )
}

/// Per-glyph metric extracted from CoreText `CTLine -> CTRun` while preserving native kerning & ligatures.
struct LyricGlyphMetric: Equatable, Sendable {
    let x0: Double
    let x1: Double
    let t0: Double
    let t1: Double
    let isSpace: Bool
    let isHold: Bool

    var advance: Double { max(0.001, x1 - x0) }
    var centerX: Double { (x0 + x1) * 0.5 }

    init(x0: Double, x1: Double, t0: Double, t1: Double, isSpace: Bool = false, isHold: Bool = false) {
        self.x0 = x0
        self.x1 = x1
        self.t0 = t0
        self.t1 = t1
        self.isSpace = isSpace
        self.isHold = isHold
    }
}

struct LyricWavefrontSample: Equatable, Sendable {
    /// Horizontal optical frontier in line-local points.
    let headX: Double
    /// Smooth 0...1 line start/end envelope.
    let envelope: Double
    /// 0...1.22 stroke presence multiplier (drops to ~0 over spaces/gaps).
    let strokeEnergy: Double
    let activeHold: Bool
}

struct LyricGlyphPose: Equatable, Sendable {
    /// Positive value moves the glyph UP in CoreText Y-up coords (negate for SwiftUI Y-down Canvas).
    let offsetY: CGFloat
    let scale: CGFloat
    let rotationRadians: CGFloat
    let normalizedLift: CGFloat

    static let identity = Self(offsetY: 0, scale: 1, rotationRadians: 0, normalizedLift: 0)
}

/// Critically damped neighbor-coupled spring-damper physics for Barbarbar's「逐字轻抬」.
struct LyricWavePhysics: Sendable {
    private struct SpringState: Sendable {
        var lift: Double = 0
        var vel: Double = 0
        var displayed: Double = 0
    }

    let metrics: [LyricGlyphMetric]
    let totalWidth: Double
    private var states: [SpringState]
    private var accumulator: Double = 0

    init(metrics: [LyricGlyphMetric]) {
        self.metrics = metrics
        self.totalWidth = metrics.last?.x1 ?? 0
        self.states = Array(repeating: SpringState(), count: metrics.count)
    }

    mutating func reset() {
        for index in states.indices {
            states[index] = SpringState()
        }
        accumulator = 0
    }

    func sampleWavefront(at time: Double) -> LyricWavefrontSample {
        guard let first = metrics.first, let last = metrics.last else {
            return LyricWavefrontSample(headX: 0, envelope: 0, strokeEnergy: 0, activeHold: false)
        }

        let leadIn = Self.smoothstep(first.t0 - 0.18, first.t0 + 0.08, time)
        let fadeOut = 1.0 - Self.smoothstep(last.t1 + 0.02, last.t1 + 0.42, time)
        var envelope = max(0.0, min(1.0, leadIn * fadeOut))

        if time <= first.t0 {
            return LyricWavefrontSample(headX: first.x0, envelope: envelope, strokeEnergy: 0, activeHold: false)
        }
        if time >= last.t1 {
            return LyricWavefrontSample(headX: totalWidth, envelope: envelope, strokeEnergy: 0.25 * fadeOut, activeHold: false)
        }

        var headX = first.x0
        var activeHold = false
        var strokeEnergy = 0.0

        for glyph in metrics {
            if time >= glyph.t0 && time <= glyph.t1 {
                let u = max(0.0, min(1.0, (time - glyph.t0) / max(0.001, glyph.t1 - glyph.t0)))
                let eased = glyph.isHold ? (0.72 * u + 0.28 * Self.smoothstep(0, 1, u)) : u
                headX = glyph.x0 + glyph.advance * eased
                activeHold = glyph.isHold
                strokeEnergy = glyph.isSpace ? 0.0 : (sin(u * .pi) * 0.55 + 0.45)
                break
            }
            if time > glyph.t1 {
                headX = glyph.x1
            }
        }

        // Let the wave settle over rests instead of holding the last letter up.
        if strokeEnergy == 0, let prior = metrics.last(where: { $0.t1 < time }),
           let next = metrics.first(where: { $0.t0 > time }), next.t0 - prior.t1 > 0.30 {
            let out = 1 - Self.smoothstep(prior.t1, prior.t1 + 0.225, time)
            let incoming = Self.smoothstep(next.t0 - 0.18, next.t0, time)
            envelope *= max(out, incoming)
            headX += (next.x0 - headX) * Self.smoothstep(prior.t1, next.t0, time)
        }

        // A nonzero stroke already put the head inside its active glyph.
        if activeHold { strokeEnergy = min(1.22, strokeEnergy * 1.18) }

        return LyricWavefrontSample(headX: headX, envelope: envelope, strokeEnergy: strokeEnergy, activeHold: activeHold)
    }

    /// Real-time 120 Hz fixed-step integration for silky, critically damped neighbor coupling.
    mutating func step(time: Double, deltaTime: Double, fontSize: CGFloat,
                              config: LyricTextEffectConfig.WordLiftConfig) {
        guard config.enabled, !metrics.isEmpty else {
            reset()
            return
        }

        let peakLift = config.scaledLift(forFontSize: fontSize)
        let n = metrics.count
        accumulator = min(0.125, accumulator + max(0, deltaTime))

        let fixedStep = 1.0 / 120.0
        let kSpring = config.springStiffness
        let damping = config.damping
        let kCouple = config.neighborCouplingStiffness
        // Keep the integration on its fixed grid. Interpolate the fractional
        // final tick only for presentation, never feed it back to the spring.
        // An 8.333... ms display interval otherwise alternates 0 and 2 steps.
        while accumulator > 1e-9 {
            let commit = accumulator + 1e-9 >= fixedStep
            let duration = commit ? fixedStep : accumulator
            let wf = sampleWavefront(at: time - accumulator + fixedStep)
            for i in 0..<n {
                let target = excitation(for: metrics[i], headX: wf.headX, envelope: wf.envelope,
                                        fontSize: fontSize, peakLift: peakLift, couplingFactor: config.couplingFactor)
                var f = kSpring * (target - states[i].lift) - damping * states[i].vel
                if i > 0 { f += kCouple * (states[i - 1].lift - states[i].lift) }
                if i < n - 1 { f += kCouple * (states[i + 1].lift - states[i].lift) }
                let velocity = states[i].vel + f * fixedStep
                let next = max(0, states[i].lift + velocity * fixedStep)
                states[i].displayed = states[i].lift + (next - states[i].lift) * (duration / fixedStep)
                if commit { states[i].vel = next == 0 ? 0 : velocity }
            }
            if !commit { break }
            for i in 0..<n { states[i].lift = states[i].displayed }
            accumulator = max(0, accumulator - fixedStep)
        }
    }

    /// Deterministic coupled equilibrium for paused states, scrubbing, and offline snapshots.
    mutating func snapToEquilibrium(time: Double, fontSize: CGFloat,
                                           config: LyricTextEffectConfig.WordLiftConfig) {
        guard config.enabled, !metrics.isEmpty else {
            reset()
            return
        }

        let wf = sampleWavefront(at: time)
        let peakLift = config.scaledLift(forFontSize: fontSize)
        let n = metrics.count
        let target = metrics.map {
            excitation(for: $0, headX: wf.headX, envelope: wf.envelope,
                       fontSize: fontSize, peakLift: peakLift, couplingFactor: config.couplingFactor)
        }
        var current = target
        let alpha = min(0.42, max(0.05, (config.couplingFactor - 0.6) * 0.16))

        for _ in 0..<3 {
            var next = current
            for i in 0..<n {
                let left = i > 0 ? current[i - 1] : current[i]
                let right = i < n - 1 ? current[i + 1] : current[i]
                next[i] = max(target[i] * 0.82, current[i] * (1.0 - alpha) + (left + right) * 0.5 * alpha)
            }
            current = next
        }

        for i in 0..<n {
            states[i] = SpringState(lift: current[i], vel: 0, displayed: current[i])
        }
        accumulator = 0
    }

    func poses(fontSize: CGFloat, config: LyricTextEffectConfig.WordLiftConfig) -> [LyricGlyphPose] {
        guard config.enabled else {
            return Array(repeating: .identity, count: metrics.count)
        }
        let peakLift = max(0.001, config.scaledLift(forFontSize: fontSize))
        let maxTilt = config.maxTiltRadians
        let n = metrics.count

        return (0..<n).map { i in
            let lift = min(peakLift, states[i].displayed)
            guard lift > 0.001 else { return .identity }
            let norm = min(1, lift / peakLift)
            let leftLift = i > 0 ? states[i - 1].displayed : lift
            let rightLift = i < n - 1 ? states[i + 1].displayed : lift
            let tilt = max(-maxTilt, min(maxTilt, (leftLift - rightLift) * 0.005))
            return LyricGlyphPose(
                offsetY: CGFloat(lift),
                scale: CGFloat(1.0 + norm * config.scaleBoost),
                rotationRadians: CGFloat(tilt),
                normalizedLift: CGFloat(norm)
            )
        }
    }

    private func excitation(for glyph: LyricGlyphMetric, headX: Double, envelope: Double,
                            fontSize: CGFloat, peakLift: Double, couplingFactor: Double) -> Double {
        guard envelope > 0.001 else { return 0 }
        let dx = glyph.centerX - headX
        let baseSigma = couplingFactor * Double(fontSize) * 0.62
        // Slightly quicker leading anticipatory lift, slightly slower velvety trailing release.
        let sigma = dx >= 0 ? baseSigma * 0.88 : baseSigma * 1.24
        let bell = exp(-(dx * dx) / (2.0 * sigma * sigma))
        return peakLift * envelope * bell
    }

    private static func smoothstep(_ edge0: Double, _ edge1: Double, _ x: Double) -> Double {
        let denom = max(0.0001, edge1 - edge0)
        let t = max(0.0, min(1.0, (x - edge0) / denom))
        return t * t * (3.0 - 2.0 * t)
    }
}
