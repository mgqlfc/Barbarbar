import AppKit

/// Two radial lights in the compact lyric panel. X coordinates are fractions of
/// the panel width and Y coordinates are points above its bottom edge.
struct LyricHalo {
    typealias Centers = SIMD4<Double>
    static let stationary = Centers(0.23, 5, 0.79, 12)

    enum Motion: Int {
        case converge, parallel, orbit, float

        var frequency: Double {
            switch self {
            case .converge: 0.82
            case .parallel: 0.77
            case .orbit: 0.64
            case .float: 0.85
            }
        }

        func centers(_ t: Double, height: Double) -> Centers {
            let v = min(1, height / 78)
            switch self {
            case .converge:
                let a = 0.82 * t + 0.14 * sin(0.34 * t)
                let b = a - 0.64 + 0.11 * sin(0.49 * t)
                return Centers(0.224 - 0.195 * cos(a), 5 + 19 * v * sin(a - 0.26),
                               0.77 + 0.186 * cos(b), 11 - 17 * v * sin(b + 0.26))
            case .parallel:
                let a = 0.77 * t + 0.17 * sin(0.43 * t)
                let b = a - 0.71 + 0.17 * sin(0.38 * t)
                return Centers(0.252 + 0.226 * sin(a), 6 + 12 * v * cos(a),
                               0.751 + 0.216 * sin(b), 10 - 13 * v * cos(b))
            case .orbit:
                let p = 0.64 * t - 0.8
                let a = p + 0.078 * sin(2 * p)
                let drift = 0.039 * sin(0.36 * t), r = 0.68 + 0.32 * v
                return Centers(0.49 + drift + 0.352 * cos(a), 8 + 25 * r * sin(a),
                               0.51 + drift - 0.36 * cos(a), 10 - 24 * r * sin(a))
            case .float:
                let a = 0.85 * t + 0.16 * sin(0.31 * t)
                let b = a + .pi - 0.5 + 0.22 * sin(0.42 * t + 1.65)
                return Centers(0.20 + 0.04 * sin(0.37 * t) + 0.068 * cos(a), 7 + 24 * v * sin(a),
                               0.79 + 0.037 * cos(0.31 * t) - 0.069 * cos(b), 10 + 22 * v * sin(b))
            }
        }
    }

    struct Profile: Equatable {
        let motion: Motion
        let offset: Double
        let rate: Double

        static let fallback = Profile(motion: .converge, offset: 0, rate: 1)

        // Match the approved 48 x 48 sRGB study before any palette processing.
        @MainActor static func analyze(_ image: NSImage) -> Profile {
            let side = 48
            var rect = CGRect(origin: .zero, size: image.size)
            guard let source = image.cgImage(forProposedRect: &rect, context: nil, hints: nil),
                  let space = CGColorSpace(name: CGColorSpace.sRGB),
                  let ctx = CGContext(data: nil, width: side, height: side, bitsPerComponent: 8, bytesPerRow: side * 4,
                                      space: space, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
                  let pixels = ctx.data?.assumingMemoryBound(to: UInt8.self) else { return .fallback }
            ctx.interpolationQuality = .high
            ctx.draw(source, in: CGRect(x: 0, y: 0, width: side, height: side))

            var count = 0.0, luminance = 0.0, value = 0.0, chroma = 0.0
            var u = 0.0, v = 0.0
            var hues = [Double](repeating: 0, count: 24)
            for i in stride(from: 0, to: side * side * 4, by: 4) {
                let alpha = Double(pixels[i + 3])
                guard alpha >= 180 else { continue }
                let r = Double(pixels[i]) / alpha
                let g = Double(pixels[i + 1]) / alpha
                let b = Double(pixels[i + 2]) / alpha
                let high = max(r, g, b), delta = high - min(r, g, b)
                count += 1
                luminance += 0.2126 * r + 0.7152 * g + 0.0722 * b
                value += high
                chroma += delta
                guard delta >= 0.12, high >= 0.15 else { continue }
                let hue: Double
                if high == r { hue = (g - b) / delta }
                else if high == g { hue = 2 + (b - r) / delta }
                else { hue = 4 + (r - g) / delta }
                let angle = (hue + 6) * .pi / 3
                hues[Int(((hue + 6) * 4).rounded()) % 24] += 1
                u += delta * cos(angle)
                v += delta * sin(angle)
            }
            guard count > 0 else { return .fallback }
            let level = value / count
            let spread = 1 - hypot(u, v) / max(0.001, chroma)
            let peaks = hues.indices.filter { i in
                hues[i] > count * 0.055 && hues[i] >= hues[(i + 23) % 24] && hues[i] > hues[(i + 1) % 24]
            }.count
            let motion: Motion
            if level < 0.44 { motion = .orbit }
            else if spread < 0.12 { motion = .float }
            else if peaks >= 3 || luminance / count > 0.55 { motion = .parallel }
            else { motion = .converge }
            return Profile(motion: motion, offset: (1 + atan2(v, u)) * 0.87 + level,
                           rate: 0.87 + 0.21 * level + 0.08 * spread)
        }
    }

    private struct Path {
        let profile: Profile
        let start: Double
        var phase: Double
        var mirrored = false

        func phase(at time: Double) -> Double { phase + (time - start) * profile.rate }

        func sample(at time: Double, height: Double) -> Centers {
            var points = profile.motion.centers(phase(at: time), height: height)
            if mirrored {
                points.x = 1 - points.x
                points.z = 1 - points.z
            }
            return points
        }
    }

    // Cubic Hermite interpolation matches both lights' positions and velocities,
    // including when another cover arrives before a handoff has finished.
    private struct Handoff {
        let duration: Double
        let entry, velocity, exit, endVelocity: Centers
        let height: Double

        func sample(_ q: Double) -> Centers {
            let a = 1 - q
            let w = q * q * (3 - 2 * q)
            let tangent = velocity * a - endVelocity * q
            return entry + (exit - entry) * w + tangent * (duration * q * a)
        }
    }

    private var path: Path?
    private var handoff: Handoff?

    /// The caller passes its eased playback clock. Nil artwork means to keep
    /// moving along the last path until the in-flight request has resolved.
    mutating func centers(for profile: Profile?, at time: Double, height: Double) -> Centers {
        let target = profile ?? path?.profile ?? .fallback
        if let previous = path {
            if let handoff, time - previous.start >= handoff.duration { self.handoff = nil }
            if previous.profile != target {
                change(from: previous, to: target, at: time, height: height)
            }
        } else {
            path = Path(profile: target, start: time, phase: target.rate * time + target.offset)
        }
        guard let path else { return Self.stationary }
        return sample(path, at: time, height: height)
    }

    // Sample the existing path without advancing a handoff or re-reading artwork.
    // Velocity is per second, independent of model refreshes and lyric timestamps.
    struct Flow {
        let centers, velocity: Centers
    }

    func flow(at phase: Double, speed: Double, height: Double) -> Flow {
        guard let path else { return Flow(centers: Self.stationary, velocity: .zero) }
        let centers = sample(path, at: phase, height: height)
        let ahead = sample(path, at: phase + speed / 120, height: height)
        return Flow(centers: centers, velocity: (ahead - centers) * 120)
    }

    private func sample(_ path: Path, at time: Double, height: Double) -> Centers {
        guard let handoff, time - path.start < handoff.duration else { return path.sample(at: time, height: height) }
        let q = min(1, max(0, (time - path.start) / handoff.duration))
        let points = handoff.sample(q)
        guard height != handoff.height else { return points }
        // A display or text size change should still land on the resized path.
        let delta = path.sample(at: time, height: height) - path.sample(at: time, height: handoff.height)
        return points + delta * (q * q * (3 - 2 * q))
    }

    private mutating func change(from previous: Path, to profile: Profile, at time: Double, height: Double) {
        let step = 0.0001
        let entry = sample(previous, at: time, height: height)
        let velocity = (entry - sample(previous, at: time - step, height: height)) / step
        let keep = previous.profile.motion == profile.motion && handoff == nil
        let reversed = entry.x + 0.38 * velocity.x > entry.z + 0.38 * velocity.z
        let mirror = keep ? previous.mirrored : (profile.motion != .orbit && reversed)
        let origin = keep ? previous.phase(at: time) : profile.rate * time + profile.offset
        let cycle = 2 * Double.pi / profile.motion.frequency
        // Match the preview's 204 pt reference width even when resizing the panel.
        let scale = Centers(204, 1, 204, 1)
        let initial = velocity * scale
        var best = Double.infinity
        for duration in (keep ? [0.36] : [0.8, 1.35, 1.9]) {
            for index in (keep ? 0..<1 : -32..<32) {
                let phase = origin + cycle * Double(index) / 64
                let candidate = Path(profile: profile, start: time, phase: phase, mirrored: mirror)
                let exit = candidate.sample(at: time + duration, height: height)
                let before = candidate.sample(at: time + duration - step, height: height)
                let endVelocity = (exit - before) / step
                let final = endVelocity * scale
                let speed = (exit - entry) * scale / duration
                let deviation = speed - (initial + final) * 0.5
                let acceleration = initial - final
                var cost = duration * 480 + (deviation * deviation).sum()
                cost += 0.1 * (acceleration * acceleration).sum() + 0.13 * (speed * speed).sum()
                guard cost < best else { continue }
                let trial = Handoff(duration: duration, entry: entry, velocity: velocity,
                                    exit: exit, endVelocity: endVelocity, height: height)
                for q in [0.25, 0.5, 0.75] {
                    let p = trial.sample(q)
                    let overlap = max(0, 36 - hypot(204 * (p.x - p.z), p.y - p.w))
                    cost += 8 * overlap * overlap
                }
                if cost < best {
                    best = cost
                    path = candidate
                    handoff = trial
                }
            }
        }
    }
}
