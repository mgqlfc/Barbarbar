import CoreGraphics
import Foundation
import simd

/// Water for both daylight layouts. The compact view supplies its own album
/// material. Expanded lyrics deposit on clear glass over the separate backdrop.
final class CompactPigment {
    enum Pass {
        case standard
        case background(CompactPigment, CGFloat)
        case foreground

        var collecting: Bool {
            if case .background = self { return true }
            return false
        }
        var drawsRibbon: Bool {
            if case .foreground = self { return false }
            return true
        }
        func faded(by fraction: CGFloat) -> Self {
            if case let .background(layer, opacity) = self { return .background(layer, opacity * fraction) }
            return self
        }
    }

    // The native ribbon's strength is the input to the flow, not its final coverage.
    private let expanded: Bool
    private var concentration: Double { expanded ? 0.60 : 0.70 }
    private static let space = CGColorSpace(name: CGColorSpace.sRGB)!
    let size: CGSize
    let paper: CGContext
    private let source: CGContext
    private let output: CGContext
    private let rect: CGRect
    private var halo = LyricHalo.stationary
    private var velocity: SIMD4<Double>?
    private var dye = SIMD3<Double>.zero
    private var seed: [Double]
    private var fields: [Key: Flow] = [:]
    private var deposits = 0

    private struct Key: Hashable {
        let line: ObjectIdentifier
        let cue: Double?
        let phrase: Double
    }

    // Keep the study's half-point simulation grid even on an external screen.
    // The text itself never goes through these buffers.
    init?(size: CGSize, expanded: Bool = false) {
        self.expanded = expanded
        let w = Int(ceil(size.width * 2)), h = Int(ceil(size.height * 2))
        guard w > 1, h > 1 else { return nil }
        func makeBuffer() -> CGContext? {
            let target = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4,
                                   space: Self.space, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)
            target?.scaleBy(x: 2, y: 2)
            return target
        }
        guard let paper = makeBuffer(), let source = makeBuffer(), let output = makeBuffer() else { return nil }
        self.size = size
        self.paper = paper
        self.source = source
        self.output = output
        rect = CGRect(x: 0, y: 0, width: CGFloat(w) / 2, height: CGFloat(h) / 2)
        seed = Array(repeating: 0, count: w * h)
    }

    func begin(halo: LyricHalo.Centers, dye: SIMD3<Double>, velocity: LyricHalo.Centers? = nil) {
        self.velocity = velocity.map { $0 * SIMD4(size.width, -1, size.width, -1) }
        self.halo = halo
        self.dye = dye
        deposits = 0
        paper.clear(rect)
        for field in fields.values { field.active = false }
    }

    func present(in target: CGContext) -> Bool {
        fields = fields.filter { $0.value.active }
        guard deposits > 0, let image = paper.makeImage() else { return false }
        target.saveGState()
        target.interpolationQuality = expanded ? .high : .none
        target.draw(image, in: rect)
        target.restoreGState()
        return true
    }

    func deposit(in context: CGContext, center: CGPoint, radius: CGFloat, intensity: Double,
                 time: Double, cue: Double?, start: Double, line: LyricInkLine, visibility: CGFloat,
                 ribbon: (CGContext) -> Void, protectInk: ((CGContext) -> Void)?) {
        let transform = context.ctm.concatenating(source.ctm.inverted())
        let pos = center.applying(transform)
        let width = radius * transform.a
        guard width > 0, visibility > 0, time.isFinite else { return }
        let key = Key(line: ObjectIdentifier(line), cue: cue, phrase: start)
        let field = fields[key] ?? Flow(count: seed.count)
        fields[key] = field
        field.active = true
        func rasterize(_ draw: (CGContext) -> Void) {
            source.clear(rect)
            source.saveGState()
            source.concatenate(transform)
            source.setFillColor(gray: 1, alpha: 1)
            source.textMatrix = .identity
            draw(source)
            source.restoreGState()
            source.flush()
        }
        rasterize(ribbon)
        guard let pixels = source.data?.assumingMemoryBound(to: UInt8.self) else { return }
        var footprint = Extent()
        let columns = paper.width
        for y in 0..<paper.height {
            let offset = y * columns
            for x in 0..<columns {
                let k = offset + x, byte = pixels[k * 4 + 3]
                seed[k] = Double(byte) / 255
                if byte != 0 { footprint.include(x, y) }
            }
        }
        // Preserve drawDaylight's existing whole-line knockout for translucent ink.
        if let protectInk { rasterize(protectInk) }
        context.flush()
        guard let base = context.data?.assumingMemoryBound(to: UInt8.self),
              let result = output.data?.assumingMemoryBound(to: UInt8.self) else { return }
        let sample = Sample(time: time, front: SIMD2(pos.x, rect.height - pos.y),
                            a: SIMD2(halo.x * size.width, rect.height - halo.y),
                            b: SIMD2(halo.z * size.width, rect.height - halo.w))
        if expanded { result.update(repeating: 0, count: seed.count * 4) }
        else { result.update(from: base, count: seed.count * 4) }
        field.paint(sample, velocity: velocity, width: width, intensity: intensity, dye: dye, seed: seed, footprint: footprint,
                    columns: paper.width, rows: paper.height, paper: base, result: result,
                    visibility: visibility, ink: protectInk == nil ? nil : pixels,
                    concentration: concentration, clearGlass: expanded)
        guard let image = output.makeImage() else { return }
        // Replace only our own translucent material, through the existing
        // ceiling clip. No app/window bitmap or text needs to be read back.
        context.saveGState()
        context.concatenate(transform.inverted())
        context.setAlpha(1)
        context.setBlendMode(.copy)
        context.interpolationQuality = .none
        context.draw(image, in: rect)
        context.restoreGState()
        deposits += 1
    }

    private struct Extent {
        var left = Int.max, right = Int.min, top = Int.max, bottom = Int.min
        mutating func include(_ x: Int, _ y: Int) {
            left = min(left, x)
            right = max(right, x)
            top = min(top, y)
            bottom = max(bottom, y)
        }
    }

    private struct Sample {
        let time: Double
        let front, a, b: SIMD2<Double>
    }

    // One history for each live phrase, including a retiring one during a
    // crossfade. Repaints at the same playhead always read the same input.
    private final class Flow {
        var active = true
        private var previous: Sample?
        private var current: Sample?
        private var speed = 0.0
        private var previousSpeed = 0.0
        private var retained = Extent()
        private var pending = Extent()
        private var history: [SIMD2<Double>]
        private var next: [SIMD2<Double>]

        init(count: Int) {
            history = Array(repeating: .zero, count: count)
            next = Array(repeating: .zero, count: count)
        }

        func paint(_ sample: Sample, velocity: SIMD4<Double>?, width: Double, intensity: Double,
                   dye: SIMD3<Double>, seed: [Double], footprint: Extent,
                   columns: Int, rows: Int, paper: UnsafePointer<UInt8>, result: UnsafeMutablePointer<UInt8>,
                   visibility: Double, ink: UnsafePointer<UInt8>?, concentration: Double, clearGlass: Bool) {
            if let current, sample.time != current.time {
                if sample.time < current.time || sample.time - current.time > 0.25 {
                    previous = nil
                    previousSpeed = 0
                    retained = Extent()
                    history.withUnsafeMutableBufferPointer { $0.update(repeating: .zero) }
                } else {
                    previous = current
                    previousSpeed = speed
                    retained = pending
                    swap(&history, &next)
                }
            }
            current = sample
            // Keep the time step in Double through both scalar and SIMD math.
            let elapsed: Double = previous.map { sample.time - $0.time } ?? (1.0 / 60)
            let dt: Double = max(1.0 / 120, min(1.0 / 30, elapsed))
            let front = sample.front, coverA = sample.a, coverB = sample.b
            let old = previous ?? sample
            // A slow model refresh can span several display frames. Never treat
            // all of that travel as a single frame's impulse on the pigment.
            let va: SIMD2<Double> = velocity?.lowHalf ?? (coverA - old.a) / dt
            let vb: SIMD2<Double> = velocity?.highHalf ?? (coverB - old.b) / dt
            let frontSpeed: Double = min(94, max(0, (front.x - old.front.x) / dt))
            let response: Double = 1 - exp(-dt * 12)
            speed = previousSpeed + (frontSpeed - previousSpeed) * response
            let power = min(1, intensity * 2), tide = (0.34 + speed * 0.012) * power
            let d = (front - coverB) / SIMD2(75, 40)
            let meeting = exp(-simd_dot(d, d))
            let phase = (front.x - coverB.x) * 0.068 + (coverA.y - front.y) * 0.05
            let mixing = sin(phase), tilt = cos(phase * 0.72)
            let decay: Double = exp(-dt * 2.74)
            let fresh: Double = 1 - exp(-dt * 4.65)
            let damping: Double = exp(-3.95 * dt)
            let limitX = Double(columns - 1), limitY = Double(rows - 1)
            let tint = SIMD4(dye.x, dye.y, dye.z, 1) * 255

            @inline(__always) func fall(_ delta: Double, _ radius: Double) -> Double {
                let unit = delta / radius
                return exp(-unit * unit)
            }

            // All nine functions below separate into a column and a row
            // term. Evaluate trig and Gaussian factors O(w + h) times.
            struct Stripe {
                let a, b, nose, back, impact: Double
                let s, c: SIMD4<Double>
            }
            let horizontal = (0..<columns).map { i -> Stripe in
                let x = Double(i) * 0.5 + 0.25
                let dx = x - front.x
                let angles = SIMD4((x - coverB.x) * 0.24 + phase * 0.78,
                                   (x - coverA.x) * 0.15 - phase * 0.52,
                                   (x - coverB.x) * 0.13 - phase * 0.35,
                                   (x - coverA.x) * 0.22 - phase * 0.93)
                return Stripe(a: fall(x - coverA.x, 65), b: fall(x - coverB.x, 62),
                              nose: fall(dx - 6, width * 0.52), back: fall(dx + 13, width * 0.56),
                              impact: fall(dx - (5 + 5 * mixing), 23),
                              s: SIMD4(sin(angles.x), cos(angles.y), sin(angles.z), cos(angles.w)),
                              c: SIMD4(cos(angles.x), sin(angles.y), cos(angles.z), sin(angles.w)))
            }

            // A zero exterior for pigment, but extend the edge pixels of
            // the backing material when refraction reaches the panel edge.
            @inline(__always) func at(_ x: Double, _ y: Double) -> SIMD2<Double> {
                guard x >= 0, y >= 0, x < limitX, y < limitY else { return .zero }
                let ix = Int(x), iy = Int(y), u = x - Double(ix), v = y - Double(iy)
                let i = iy * columns + ix, j = i + columns
                let lo = history[i] + (history[i+1] - history[i]) * u
                let hi = history[j] + (history[j+1] - history[j]) * u
                return lo + (hi - lo) * v
            }
            @inline(__always) func source(_ x: Double, _ y: Double) -> Double {
                guard x >= 0, y >= 0, x < limitX, y < limitY else { return 0 }
                let ix = Int(x), iy = Int(y), u = x - Double(ix), v = y - Double(iy)
                let i = iy * columns + ix, j = i + columns
                let lo = seed[i] + (seed[i+1] - seed[i]) * u
                let hi = seed[j] + (seed[j+1] - seed[j]) * u
                return lo + (hi - lo) * v
            }
            @inline(__always) func pixel(_ i: Int) -> SIMD4<Double> {
                SIMD4(Double(paper[i]), Double(paper[i+1]), Double(paper[i+2]), Double(paper[i+3]))
            }
            @inline(__always) func glass(_ x: Double, _ y: Double) -> SIMD4<Double> {
                let x = min(limitX - 0.0001, max(0, x)), y = min(limitY - 0.0001, max(0, y))
                let ix = Int(x), iy = Int(y), u = x - Double(ix), v = y - Double(iy)
                let i = (iy * columns + ix) * 4, j = i + columns * 4
                let a = pixel(i), b = pixel(j)
                let lo = a + (pixel(i+4) - a) * u, hi = b + (pixel(j+4) - b) * u
                return lo + (hi - lo) * v
            }

            // Skip empty glass. Start with every nonzero lobe pixel and
            // retain the full moving wake, even beyond the original ribbon.
            // Pad for bilinear diffusion and the actual inter-frame motion.
            // Include the velocity field around the front before it gets wet.
            var work = footprint
            if retained.left <= retained.right {
                work.include(retained.left, retained.top)
                work.include(retained.right, retained.bottom)
            }
            let rx = max(56, 1.55 * width)
            work.include(Int(2 * (front.x - rx)), Int(2 * (front.y - 19)))
            work.include(Int(2 * (front.x + rx)), Int(2 * (front.y + 19)))
            let marginX = 5 + Int(ceil(2 * dt * max(abs(va.x), abs(vb.x))))
            let marginY = 5 + Int(ceil(2 * dt * max(abs(va.y), abs(vb.y))))
            let left = max(0, work.left - marginX), right = min(columns, work.right + marginX + 1)
            let top = max(0, work.top - marginY), bottom = min(rows, work.bottom + marginY + 1)
            next.withUnsafeMutableBufferPointer { $0.update(repeating: .zero) }
            pending = Extent()
            guard left < right, top < bottom else { return }
            var wake = Extent()
            for j in top..<bottom {
                let y0 = Double(j), y = y0 * 0.5 + 0.25, uy = y - front.y
                let depth = uy / (uy < 0 ? 5.6 : 7.6)
                let turn = 1 / (1 + depth * depth * depth * depth)
                let aY = fall(y - coverA.y, 50), bY = fall(y - coverB.y, 48)
                let noseY = fall(uy, 9.8), backY = fall(uy, 13)
                let impactY = fall(uy - 1.7 * tilt, 8.5) * (0.53 + 0.6 * meeting)
                let c = SIMD4(cos(y * 0.13), cos(y * 0.31), cos(uy * 0.345), cos(uy * 0.19))
                let s = SIMD4(sin(y * 0.13), sin(y * 0.31), sin(uy * 0.345), sin(uy * 0.19))
                for i in left..<right {
                    let k = j * columns + i, x0 = Double(i)
                    let col = horizontal[i]
                    let aa = col.a * aY, ab = col.b * bY
                    let advection: SIMD2<Double> = (va * aa + vb * ab) / (0.78 + aa + ab)
                    let kick = tide * col.nose * noseY, back = col.back * backY
                    let waves = col.s * c + col.c * s
                    let swirl = waves.x, curl = waves.y, wave = waves.z, roll = waves.w
                    let transfer = col.impact * impactY * power * (0.75 + 0.3 * ab)
                    let jet = (4.95 * uy + mixing * 6) * kick + back * (swirl * 21.5 - uy * 1.4)
                    let driftX: Double = advection.x + (19 - 0.15 * uy * uy) * kick + (9 * curl - 5.3) * back
                    let vx: Double = driftX + abs(jet) * (1 - turn) * 0.92 - transfer * wave * 12 + uy * roll * back * 2
                    let vy: Double = (advection.y + jet + transfer * (9 * roll - 4 * wave)) * turn
                    let sx = x0 - 2 * dt * vx, sy = y0 - 2 * dt * vy
                    let carried = at(sx, sy)
                    let diffusion = at(sx + 1.3, sy).x + at(sx - 1.3, sy).x
                        + at(sx, sy + 1.3).x + at(sx, sy - 1.3).x
                    let residue = (0.74 * carried.x + 0.065 * diffusion) * decay
                    let lift = carried.y * damping + dt * jet * turn * 0.87
                    let eddy = back * (0.82 + meeting * 0.5)
                    let crossflow: Double = eddy * (2.32 * swirl + 0.87 * tilt) * power
                    let dy: Double = turn * (0.5 * lift + crossflow + 1.6 * transfer * wave)
                    let dx = 3 * kick - back * uy * curl * 0.72 + (1 - turn) * abs(jet) * 0.29
                    let warped = dx + transfer * (uy * 1.42 * roll - 6 * wave) + 1.65 * back * swirl * uy
                    let shaped = source(x0 - 2 * warped, y0 - 2 * dy)
                    let swash = 0.16 * seed[k] + 0.84 * shaped
                    let ripple: Double = transfer * (0.32 * wave - 0.51 * roll)
                    let pigment: Double = swash * (1 + ripple + 0.21 * eddy * swirl)
                    let cloud = residue + fresh * pigment * (1 - residue)
                    next[k] = SIMD2(cloud, lift)
                    if cloud > 1e-8 { wake.include(i, j) }
                    let wet = 0.51 * pigment + 0.94 * cloud * power
                    // Below this amount even the larger contact term is
                    // strictly below the original 0.002 cutoff.
                    if wet < 0.00039 { continue }
                    let alpha = 1 - exp(-1.12 * wet), contact = 1 - exp(-5.1 * wet)
                    if alpha < 0.0008 && contact < 0.002 { continue }
                    if clearGlass {
                        // SwiftUI owns the expanded album surface in another
                        // window. Advect the same dye, then composite only its
                        // premultiplied contribution over that live surface.
                        let rgba = (tint * (alpha * concentration * visibility)).rounded(.toNearestOrAwayFromZero)
                        for m in 0..<4 { result[4*k+m] = UInt8(clamping: Int(rgba[m])) }
                        continue
                    }
                    let refractedX: Double = transfer * (10 * roll + 9 * wave + 14 * (ab - aa))
                    let bendX: Double = 14.5 * kick + 5 * lift * eddy + 1.85 * back * advection.x * power + refractedX
                    let raisedY: Double = (1.5 * uy + tilt * 2) * kick + 1.65 * lift
                    let bendY: Double = raisedY - swirl * eddy * 7 * power - 8 * transfer * wave
                    // Interpolate premultiplied RGBA, including the glass opacity.
                    let dst = 4 * k, base = pixel(dst)
                    let displaced = glass(x0 - 2 * bendX, y0 - 2 * bendY)
                    let mixed = base + contact * (displaced - base)
                    let painted = mixed + (tint - mixed) * (alpha * concentration)
                    let amount = visibility * (1 - Double(ink?[dst + 3] ?? 0) / 255)
                    let blended: SIMD4<Double> = base + (painted - base) * amount
                    let rgba = blended.rounded(.toNearestOrAwayFromZero)
                    for m in 0..<4 { result[dst + m] = UInt8(min(255, max(0, rgba[m]))) }
                }
            }
            pending = wake
        }
    }
}
