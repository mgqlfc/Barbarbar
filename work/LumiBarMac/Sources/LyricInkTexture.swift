import Accelerate
import CoreGraphics
import Foundation
import simd

/// A small alpha mask for one shaped cluster. Only the active edge needs a new
/// color ramp each frame. No whole-window capture, filtering or extra timer.
final class LyricInkTexture {
    private static let density: CGFloat = 4
    private static let rgb = CGColorSpace(name: CGColorSpace.sRGB)!
    private let rect: CGRect
    private let w: Int
    private let h: Int
    private let raw: [UInt8]
    private let size: CGFloat
    private let soft: [UInt8]
    private let centerY: CGFloat
    private let stamp: CGRect
    private let startX: Int
    private let startY: Int
    private let stampWidth: Int
    private let stampHeight: Int
    private let profile: [SIMD2<Double>]
    private let cacheLock = NSLock()
    private struct PrismKey: Equatable {
        let spread: CGFloat
        let style: LyricInkOptions.Style
        let tint: SIMD3<Double>
        let amount: Double
        let dark: Bool
        let backwards: Bool
        let front: CGFloat?
        let tilt: CGFloat
    }
    private var cached: (key: PrismKey, image: CGImage)?
    private var planes: [Plane: CGImage] = [:]
    private struct Light {
        let near, mid, far: [UInt8]
    }
    private var fullLight: Light?
    // The two focus planes have their own, device-resolution budget.
    var cost: Int { w * h * 4 + w * 16 + stampWidth * stampHeight * 4 }
    var daylightCost: Int { w * h * 5 + w * 16 }

    // Three box passes, each on a 2x mask. Reserve their complete support plus
    // one transparent pixel, including for tiny dots and for rounded kernels.
    private static func farDiameter(_ size: CGFloat) -> Int { Int((25 * size / 26).rounded()) | 1 }

    private static func blurOutset(_ size: CGFloat) -> CGFloat {
        ceil(CGFloat(3 * (farDiameter(size) / 2) + 1) / 2)
    }

    private static func streakRadius(_ strength: CGFloat) -> CGFloat { 46 + strength * 28 }

    // Include the lifted glyph's accent, growth, tilt and antialiasing.
    static func inkOutset(size: CGFloat) -> CGFloat { ceil(size * 0.15) + 1 }

    // Drawing space only. The text layout, viewport and hit targets stay the same.
    static func lightOutset(size: CGFloat, style: LyricInkOptions.Style?, ink: Bool = false,
                            daylight: Bool = false) -> CGSize {
        let motion = ink || style != nil ? inkOutset(size: size) : 0
        guard let style else { return CGSize(width: motion, height: motion) }
        let config = LyricTextEffectConfig.quietGlint
        let blur = blurOutset(size)
        if daylight && style == .antigravity {
            let reach = LightAEDTuning.recommendedHorizontalOutset(pointSize: size, compact: false)
            return CGSize(width: max(blur, reach) + motion, height: max(blur, ceil(size * 1.25)) + motion)
        }
        let streak = style == .antigravity ? 1.55 * streakRadius(config.glare.glareStrength) * size / 26 : 0
        return CGSize(width: ceil(max(blur, streak)) + motion, height: blur + motion)
    }

    // Keep the cached ink mask and the prism's phase independent of the blur.
    private static func inkPadding(_ size: CGFloat) -> CGFloat { max(4, ceil(size * 0.53)) }

    init?(group: LyricInkLine.Group, pointSize: CGFloat) {
        let pad = Self.inkPadding(pointSize)
        let box = group.rect.insetBy(dx: -pad, dy: -pad).integral
        guard box.width > 0, box.height > 0, box.width <= 240, box.height <= 160 else { return nil }
        let width = Int(box.width * Self.density)
        let height = Int(box.height * Self.density)
        guard let mask = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                   bytesPerRow: width, space: CGColorSpaceCreateDeviceGray(),
                                   bitmapInfo: CGImageAlphaInfo.none.rawValue) else { return nil }
        mask.setFillColor(gray: 0, alpha: 1)
        mask.fill(CGRect(x: 0, y: 0, width: width, height: height))
        mask.scaleBy(x: Self.density, y: Self.density)
        mask.translateBy(x: -box.minX, y: -box.minY)
        mask.setShouldSmoothFonts(false)
        mask.textMatrix = .identity
        mask.setFillColor(gray: 1, alpha: 1)
        group.draw(in: mask)
        guard let data = mask.data else { return nil }
        rect = box
        w = width
        h = height
        size = pointSize
        raw = Array(UnsafeBufferPointer(start: data.assumingMemoryBound(to: UInt8.self), count: w * h))
        centerY = group.rect.midY
        let softened = Self.blur(raw, w, h, diameter: 3)
        soft = softened
        // A continuous silhouette for the prism, and the ink density for the
        // flare. Sample pixel centers, never toggle an entire glyph on one hit.
        var columns = [SIMD2<Double>](repeating: .zero, count: width)
        var minX = width, maxX = -1, minY = height, maxY = -1
        for y in 0..<height {
            for x in 0..<width {
                let alpha = softened[y * width + x]
                if alpha == 0 { continue }
                minX = min(minX, x)
                maxX = max(maxX, x)
                minY = min(minY, y)
                maxY = max(maxY, y)
                let a = Double(alpha) / 255
                columns[x].x = max(columns[x].x, a)
                columns[x].y += a
            }
        }
        let normalizer = 1 / (Self.density * pointSize)
        for x in 0..<width { columns[x].y *= normalizer }
        guard maxX >= minX else { return nil }
        // The ink bounds are constant across frames. Include the contour taps
        // and round outwards to the same point grid as the full stencil.
        startX = max(0, (minX - 3) & ~3)
        startY = max(0, (minY - 3) & ~3)
        stampWidth = min(width, (maxX + 7) & ~3) - startX
        stampHeight = min(height, (maxY + 7) & ~3) - startY
        stamp = CGRect(x: box.minX + CGFloat(startX) / Self.density,
                       y: box.maxY - CGFloat(startY + stampHeight) / Self.density,
                       width: CGFloat(stampWidth) / Self.density, height: CGFloat(stampHeight) / Self.density)
        // A symmetric spatial filter softens the transition into small counters
        // without adding a frame of lag on playback, scrubbing or direction changes.
        var filtered = columns
        for i in 2..<(width - 2) {
            let sides = columns[i - 2] + columns[i + 2]
            let neighbors = (columns[i - 1] + columns[i + 1]) * 4
            filtered[i] = (sides + neighbors + columns[i] * 6) / 16
        }
        profile = filtered
    }

    private func coverage(at edge: Double) -> SIMD2<Double> {
        let u = min(Double(w - 2), max(1, edge - 0.5))
        let i = Int(u), t = u - Double(i)
        return profile[i] + (profile[i + 1] - profile[i]) * t
    }

    // Three separable box passes approximate a Gaussian with sigma ~ diameter / 2.
    private static func blur(_ source: [UInt8], _ w: Int, _ h: Int, diameter: Int) -> [UInt8] {
        let d = UInt32(max(1, diameter | 1))
        guard d > 1, d < min(w, h) else { return source }
        var a = source
        var b = [UInt8](repeating: 0, count: source.count)
        let flags = vImage_Flags(kvImageEdgeExtend)
        a.withUnsafeMutableBytes { ap in
            b.withUnsafeMutableBytes { bp in
                var first = vImage_Buffer(data: ap.baseAddress, height: vImagePixelCount(h), width: vImagePixelCount(w), rowBytes: w)
                var second = vImage_Buffer(data: bp.baseAddress, height: vImagePixelCount(h), width: vImagePixelCount(w), rowBytes: w)
                vImageBoxConvolve_Planar8(&first, &second, nil, 0, 0, d, d, 0, flags)
                vImageBoxConvolve_Planar8(&second, &first, nil, 0, 0, d, d, 0, flags)
                vImageBoxConvolve_Planar8(&first, &second, nil, 0, 0, d, d, 0, flags)
            }
        }
        return b
    }

    private func components(_ color: CGColor) -> SIMD3<Double> {
        guard let c = color.converted(to: Self.rgb, intent: .relativeColorimetric, options: nil)?.components,
              c.count == 4 else { return SIMD3(repeating: 1) }
        return SIMD3(Double(c[0]), Double(c[1]), Double(c[2]))
    }

    private static func image(_ pixels: [UInt8], w: Int, h: Int) -> CGImage? {
        guard let data = CGDataProvider(data: Data(pixels) as CFData) else { return nil }
        return CGImage(width: w, height: h, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: w * 4,
                       space: rgb, bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue),
                       provider: data, decode: nil, shouldInterpolate: true, intent: .defaultIntent)
    }

    private static func put(_ pixels: inout [UInt8], _ index: Int, _ color: SIMD3<Double>, _ alpha: Double, rounding: Double = 0) {
        let a = min(255, max(0, alpha * 255))
        pixels[index] = UInt8(clamping: Int(color.x * a + rounding))
        pixels[index + 1] = UInt8(clamping: Int(color.y * a + rounding))
        pixels[index + 2] = UInt8(clamping: Int(color.z * a + rounding))
        pixels[index + 3] = UInt8(a + rounding)
    }

    func glow(in context: CGContext, color: CGColor, amount: CGFloat, front: CGFloat?, backwards: Bool) {
        let extra = max(0, Self.blurOutset(size) - Self.inkPadding(size))
        let inset = Int(extra * 2)
        let width = w / 2 + 2 * inset, height = h / 2 + 2 * inset
        // Once a glyph has been sung the shape of the three light fields is
        // fixed. Only their exposure changes during the release.
        let light: Light
        if front == nil, let saved = cacheLock.withLock({ fullLight }) {
            light = saved
        } else {
            var mask = [UInt8](repeating: 0, count: width * height)
            let leading = front.map { ($0 - rect.minX) * 2 }
            var left = startX / 2, right = (startX + stampWidth) / 2
            var partial = -1, fraction = 1.0
            if let leading {
                partial = Int(floor(leading))
                fraction = leading - Double(partial)
                if backwards { left = max(left, partial); fraction = 1 - fraction }
                else { right = min(right, partial + 1) }
            }
            guard left < right else { return }
            for y in (startY / 2)..<((startY + stampHeight) / 2) {
                let row = (y + inset) * width + inset
                for x in left..<right {
                    let i = 2 * (x + y * w)
                    let a = Int(raw[i]) + Int(raw[i + 1]) + Int(raw[i + w]) + Int(raw[i + w + 1])
                    mask[row + x] = x == partial ? UInt8(Double(a / 4) * fraction) : UInt8(a / 4)
                }
            }
            let scale = size / 26
            light = Light(near: Self.blur(mask, width, height, diameter: Int((5 * scale).rounded())),
                          mid: Self.blur(mask, width, height, diameter: Int((12 * scale).rounded())),
                          far: Self.blur(mask, width, height, diameter: Self.farDiameter(size)))
            if front == nil { cacheLock.withLock { fullLight = light } }
        }
        let ink = components(color)
        let dim = max(ink.x, ink.y, ink.z) < 0.5
        let mist = ink * 0.82 + SIMD3<Double>(0.62, 0.86, 1) * 0.18
        let strength = Double(amount) * (dim ? 0.30 : 0.55)
        var pixels = [UInt8](repeating: 0, count: width * height * 4)
        for i in light.near.indices {
            if light.near[i] | light.mid[i] | light.far[i] == 0 { continue }
            let a = Double(light.near[i]) / 255, b = Double(light.mid[i]) / 255, c = Double(light.far[i]) / 255
            let energy = (0.90 * a + 1.64 * b + 1.68 * c) / (1 + max(0, b - 0.21) * 1.75)
            let emission = 1 - exp(-strength * energy)
            let core = min(0.58, 0.94 * a + 0.3 * b)
            let tint = dim ? ink : mist + (SIMD3<Double>(repeating: 1) - mist) * core
            Self.put(&pixels, i * 4, tint, emission)
        }
        if let image = Self.image(pixels, w: width, h: height) {
            if !dim { context.setBlendMode(.screen) }
            context.draw(image, in: rect.insetBy(dx: -extra, dy: -extra))
        }
    }

    private static let lightInk: [SIMD3<Double>] = [
        [1, 0.36, 0.54], [0.98, 0.75, 0.14], [0.2, 0.83, 0.6], [0.22, 0.74, 0.97], [0.65, 0.55, 0.98]
    ]
    private static let darkInk: [SIMD3<Double>] = [
        [0.88, 0.11, 0.28], [0.85, 0.47, 0.02], [0.02, 0.59, 0.41], [0.01, 0.52, 0.78], [0.49, 0.23, 0.93]
    ]

    /// The caller supplies final optical energy. Applying the legacy 0.42
    /// gain again would dim both the word envelope and every tiled emitter.
    func glare(in context: CGContext, color: CGColor, x: CGFloat, compact: Bool, energy: CGFloat,
               stretch: CGFloat = 1) {
        guard energy > 0.004 else { return }
        let strength = LyricTextEffectConfig.quietGlint.glare.effectiveGlare(compact: compact)
        let ink = components(color)
        let scale = size / 26
        context.setBlendMode(.screen)
        func bloom(_ dx: CGFloat, _ rx: CGFloat, _ ry: CGFloat, _ rgb: SIMD3<Double>, _ amount: CGFloat) {
            let a = energy * amount
            let alphas: [CGFloat] = [a, 0.50 * a, 0.13 * a, 0]
            let colors = alphas.map {
                CGColor(red: rgb.x, green: rgb.y, blue: rgb.z, alpha: $0)
            }
            guard let gradient = CGGradient(colorsSpace: Self.rgb, colors: colors as CFArray,
                                           locations: [0, 0.32, 0.66, 1]) else { return }
            context.saveGState()
            context.translateBy(x: x + dx * scale * stretch, y: centerY)
            context.scaleBy(x: rx * scale * stretch, y: ry * scale)
            context.drawRadialGradient(gradient, startCenter: .zero, startRadius: 0,
                                       endCenter: .zero, endRadius: 1, options: [])
            context.restoreGState()
        }
        let core = SIMD3<Double>(1, 0.99, 0.96)
        // Let only the two outer lobes pick up the compact line's tint.
        let tint = compact ? 0.15 * lyricSmoothStep((ink.max() - ink.min() - 0.015) / 0.16) : 0
        let rose = SIMD3<Double>(0.98, 0.57, 0.63), sky = SIMD3<Double>(0.49, 0.83, 0.99)
        bloom(-7, 22, compact ? 10 : 13, rose + (ink - rose) * tint, 0.14)
        bloom(8, 22, compact ? 10 : 13, sky + (ink - sky) * tint, 0.16)
        if compact {
            bloom(0, 54, 5.2, core, 0.28)
            bloom(0, 10, 5.4, core, 0.30)
            bloom(0, 42, 1.05, core, 0.24)
        } else {
            bloom(0, Self.streakRadius(strength), 6 + strength * 4, core, 0.24)
            bloom(0, 12, 9, core, 0.34)
            bloom(0, 25, 1.3, core, 0.12)
        }
    }

    private static let spectrum: [SIMD3<Double>] = {
        let stops = [0xff4184,0xff442c,0xff8a14,0xffdc29,0xcdff68,0x30f6b0,0x06e6fc,0x168fff,0x4831ff,0x9b44ff,0xf042dc,0xff4184]
        let rgb = stops.map { SIMD3<Double>(Double($0 >> 16), Double(($0 >> 8) & 255), Double($0 & 255)) / 255 }
        return (0..<256).map { i in
            let u = Double(i) * 11 / 256
            let j = Int(u)
            return rgb[j] + (rgb[j + 1] - rgb[j]) * (u - Double(j))
        }
    }()

    private static func wavelength(_ u: Double) -> SIMD3<Double> {
        let f = 256 * u
        let i = floor(f)
        let a = spectrum[Int(i) & 255], b = spectrum[(Int(i) + 1) & 255]
        return a + (b - a) * (f - i)
    }

    func prism(in context: CGContext, color: CGColor, width: CGFloat, compact: Bool,
               opacity: CGFloat, front: CGFloat?, backwards: Bool, style: LyricInkOptions.Style,
               tilt: CGFloat = 0) {
        let density = Self.density
        let ink = components(color)
        let low = min(ink.x, ink.y, ink.z), high = max(ink.x, ink.y, ink.z)
        let target = (ink - SIMD3(repeating: low)) / max(0.001, high - low)
        let tint = compact && high - low > 0.0001 ? 0.21 * min(1, (high - low) / 0.25) : 0
        // Both passes can share a stamp at the same frontier when their
        // effective tint is equal, even with different reference white gains.
        let key = PrismKey(spread: width, style: style, tint: target * tint, amount: tint,
                           dark: style == .antigravity && high < 0.5, backwards: backwards, front: front, tilt: tilt)
        if let layer = cacheLock.withLock({ cached.flatMap { $0.key == key ? $0 : nil } }) {
            if opacity < 1 { context.setAlpha(opacity) }
            context.draw(layer.image, in: stamp)
            return
        }
        let litEdge = front.map { Double(($0 - rect.minX) * density) }
        let direction = backwards ? -1.0 : 1.0
        let spread = Double(width * density)
        let config = LyricTextEffectConfig.quietGlint.dispersion
        let quiet = style == .antigravity
        let strength = config.effectiveStrength(compact: compact)
        let zoom = min(1.25, max(0.58, Double(size) / 26))
        let split = config.baseSplitPoints * zoom * density * (compact ? 0.91 : 1)
        let reach = quiet ? config.bandHalfWidth * zoom * density
            : Double(size * density) * 0.249 + 5 * max(0, Double(width) - 0.26)
        let scale = (compact ? 0.78 : 1) * Double(width) / 4
        let gate = litEdge.map { lyricSmoothStep(coverage(at: $0).x) } ?? 1
        guard gate > 0 else { return }
        // Lock the image origin to the glyph, not to the moving head. Changing
        // a crop by a quarter point changes the resampling phase at both 1x and 2x.
        var pixels = [UInt8](repeating: 0, count: stampWidth * stampHeight * 4)
        let tangent = tan(tilt)
        // The inset style still uses the native foreground clip. Codex's
        // outer contour owns its fractional pixel, including on RTL runs.
        let apron = quiet ? density * 0.5 : 0
        // Antigravity's five wavelength taps run on the same glyph coverage used
        // by AppKit and both HDR layers. Only a small active cluster is sampled.
        let colors = high < 0.5 ? Self.darkInk : Self.lightInk
        let offsets = [1.0, 0.28, -0.24, -0.85, -1.35].map { Int(($0 * split * direction).rounded()) }
        for y in max(1, startY)..<min(h - 1, startY + stampHeight) {
            let v = Double(y - h / 2) / Double(size * density)
            // Inverse of the glyph's transform. Its vertical progress boundary
            // stays vertical in screen space, including during the slight tilt.
            let edge = (litEdge ?? 0) + ((rect.maxY - centerY) * density - Double(y) - 0.5) * tangent
            let center = min(Double(w - 2), max(0, edge - 0.5))
            let column = Int(center)
            let a = Double(raw[y * w + column]), b = Double(raw[y * w + column + 1])
            let hit = (a + (b - a) * (center - Double(column))) / 255
            let extent = quiet ? reach * 1.22 : reach
            var first = max(1, startX), last = min(w - 1, startX + stampWidth)
            if litEdge != nil {
                first = max(first, Int(floor(edge - (backwards ? apron : extent))))
                last = min(last, Int(ceil(edge + (backwards ? extent : apron))))
            }
            guard first < last else { continue }
            for x in first..<last {
                let i = y * w + x
                let offset = (edge - Double(x) - 0.5) * direction
                let distance = litEdge == nil ? 0 : max(0, offset)
                let fraction = litEdge == nil ? 1 : min(1, max(0, offset + apron + 0.5))
                guard fraction > 0 else { continue }
                let dx = Double(soft[i - 1]) - Double(soft[i + 1])
                let dy = Double(soft[i - w]) - Double(soft[i + w])
                let slope = hypot(dx, dy)
                let alpha = Double(raw[i]) / 255
                var color = SIMD3<Double>(repeating: 0)
                var coverage = 0.0
                if quiet {
                    guard alpha > 0 else { continue }
                    if litEdge == nil {
                        guard slope > 1 else { continue }
                        color = dx * direction > 0 ? colors[0] : colors[3]
                        coverage = min(1, slope / 96) * strength * config.lineFallbackStrength * alpha
                    } else {
                        let window = exp(-0.5 * distance * distance / (reach * reach))
                            * (1 - lyricSmoothStep((distance / reach - 0.78) / 0.44))
                        func sample(_ tap: Int) -> Double {
                            let px = x + offsets[tap]
                            return px < 0 || px >= w ? 0 : Double(soft[y * w + px]) / 255
                        }
                        let red = sample(0), gold = sample(1), mint = sample(2), cyan = sample(3), violet = sample(4)
                        let warm = colors[0] * (0.68 * red) + colors[1] * (0.42 * gold)
                        let cool = colors[2] * (0.34 * mint) + colors[3] * (0.64 * cyan) + colors[4] * (0.48 * violet)
                        let weight = max(0.001, 0.68 * red + 0.42 * gold + 0.34 * mint + 0.64 * cyan + 0.48 * violet)
                        let phase = min(1, max(0, (0.72 - distance / reach) / 1.08))
                        let left = colors[0] + (colors[1] - colors[0]) * min(1, phase * 2)
                        let right = colors[2] + (colors[3] - colors[2]) * max(0, phase * 2 - 1)
                        let iris = left + (right - left) * lyricSmoothStep((phase - 0.32) / 0.36)
                        color = ((warm + cool) / weight) * 0.56 + iris * 0.44
                        let edgeMix = max(min(1, slope / 90), exp(-max(0, distance) / max(1, split)))
                        coverage = alpha * window * strength * (0.16 + 0.67 * edgeMix) * (high < 0.5 ? 0.85 : 1)
                    }
                } else if slope > 1 {
                    let nx = dx / slope, ny = dy / slope
                    let dot = 0.48 * nx - 0.877 * ny
                    let angle = atan2(0.877 * nx + 0.48 * ny, dot) / (2 * Double.pi)
                    let phase = 0.157 * sin(4.28 * Double(x) / Double(size * density) + 6.28 * v)
                    let hue = 0.166 + angle + phase + 0.045 * dot + 0.15 * (alpha - 0.5)
                    color = Self.spectrum[Int(floor(256 * hue)) & 255]
                    let contour = min(1, slope / 104) * (0.87 + 0.13 * abs(dot))
                    let sizeGain = min(1, sqrt(spread / 24))
                    if litEdge == nil {
                        coverage = contour * sizeGain * (compact ? 0.46 : 0.41)
                    } else {
                        let falloff = (1 - lyricSmoothStep(distance / reach)) * lyricSmoothStep(distance / 1.4)
                        coverage = contour * sizeGain * falloff * (compact ? 0.92 : 0.83)
                    }
                }
                if !quiet, let litEdge, hit > 0, alpha > 0, distance < 8 * scale {
                    let d = (distance / scale - 0.78) / 1.86
                    let power = 0.98 * exp(-0.5 * d * d) * lyricSmoothStep(hit) * sqrt(alpha)
                    let u = 0.59 - 0.84 * v + 0.055 * sin(2.35 * litEdge / Double(size * density))
                        + 0.052 * sin(10 * v + 0.9) + 0.047 * (distance / scale - 0.8)
                    let combined = power + coverage * (1 - power)
                    if combined > 0 {
                        color = (Self.wavelength(u) * power + color * (combined - power)) / combined
                    }
                    coverage = combined
                }
                if coverage > 0 {
                    let toned = color + (target - color) * tint
                    let index = (y - startY) * stampWidth + x - startX
                    let alpha = coverage * Double(opacity) * fraction * gate
                    // Stagger rounding across one-point cells. A fixed spatial
                    // threshold prevents entire columns of a faint tint from
                    // changing by one byte together as they move.
                    let cell = (x / 4) * 103 + (y / 4) * 157
                    let threshold = quiet && litEdge != nil ? Double(cell & 255) / 256 : 0
                    Self.put(&pixels, 4 * index, toned, alpha, rounding: threshold)
                }
            }
        }
        guard let image = Self.image(pixels, w: stampWidth, h: stampHeight) else { return }
        if opacity >= 1 {
            cacheLock.withLock { cached = (key, image) }
        }
        context.draw(image, in: stamp)
    }
}

// MARK: - Cached coverage for focus and backlighting

extension LyricInkTexture {
    enum Plane: Hashable { case zenithShadow, sunRim, prism }

    // A rounded box kernel can collapse the two stages to the same mask at 12 pt.
    // Convolve once per glyph and plane. No image filtering in the moving window.
    fileprivate static func gaussian(_ raw: [UInt8], _ w: Int, _ h: Int, sigma: CGFloat) -> [UInt8] {
        let radius = Int(ceil(3 * sigma))
        guard radius > 0, 2 * radius + 1 < min(w, h) else { return raw }
        let kernel = (-radius...radius).map { i in
            Int16((1024 * exp(-Double(i * i) / (2 * sigma * sigma))).rounded())
        }
        let divisor = kernel.reduce(Int32(0)) { $0 + Int32($1) }
        let d = UInt32(kernel.count), flags = vImage_Flags(kvImageEdgeExtend)
        var a = raw, b = [UInt8](repeating: 0, count: raw.count)
        let ok = a.withUnsafeMutableBytes { p in
            b.withUnsafeMutableBytes { q in
                var src = vImage_Buffer(data: p.baseAddress, height: UInt(h), width: UInt(w), rowBytes: w)
                var dst = vImage_Buffer(data: q.baseAddress, height: UInt(h), width: UInt(w), rowBytes: w)
                return vImageConvolve_Planar8(&src, &dst, nil, 0, 0, kernel, 1, d, divisor, 0, flags) == kvImageNoError &&
                       vImageConvolve_Planar8(&dst, &src, nil, 0, 0, kernel, d, 1, divisor, 0, flags) == kvImageNoError
            }
        }
        return ok ? a : raw
    }

    // Each shaping belongs to one display size. Store coverage alone so cover,
    // text colour, playback and the four independent switches never stale it.
    func draw(_ plane: Plane, in context: CGContext, compact: Bool, color: CGColor) {
        let image = cacheLock.withLock { () -> CGImage? in
            if let cached = planes[plane] { return cached }
            let scale = Self.density * size / (compact ? 13 : 26)
            let sigma: CGFloat
            switch plane {
            case .prism:
                sigma = (compact ? LightAEDTuning.compactPrismBlur : LightAEDTuning.expandedPrismBlur) * 0.52
            case .zenithShadow: sigma = compact ? 0.25 : 0.56
            case .sunRim: sigma = compact ? 0.55 : 0.98
            }
            var bytes = Self.gaussian(raw, w, h, sigma: scale * sigma)
            if plane == .prism {
                for i in bytes.indices {
                    let value = Double(raw[i]) * 0.88 + Double(bytes[i]) * 0.39
                    bytes[i] = UInt8(min(255, value.rounded()))
                }
            } else if plane == .sunRim {
                // Canvas shadows inherit the alpha of the source text. Cache
                // its source-over halo once, independently of colour and time.
                let alpha = SummerNoon.rimAlpha(compact: compact)
                for i in bytes.indices {
                    let core = Double(raw[i]) * 0.82
                    let value = core + Double(bytes[i]) * (alpha * 0.82) * (1 - core * alpha / 255)
                    bytes[i] = UInt8(min(255, value.rounded()))
                }
            }
            let result = Self.stencil(bytes, width: w, height: h)
            planes[plane] = result
            return result
        }
        guard let image else { return }
        context.saveGState()
        context.setFillColor(color)
        context.draw(image, in: rect)
        context.restoreGState()
    }

    // Draw a tinted stencil directly through the shared light gradient. Pushing
    // another image clip and filling it made Quartz resample the parent gradient
    // for every glyph. A Quartz image mask has inverse alpha semantics, so
    // reverse its decode range once and keep the original coverage bytes.
    fileprivate static func stencil(_ bytes: [UInt8], width: Int, height: Int) -> CGImage? {
        guard let data = CGDataProvider(data: Data(bytes) as CFData) else { return nil }
        return CGImage(maskWidth: width, height: height, bitsPerComponent: 8, bitsPerPixel: 8,
                       bytesPerRow: width, provider: data, decode: [1, 0], shouldInterpolate: true)
    }

    static func coverageMask(_ bytes: [UInt8], width: Int, height: Int) -> CGImage? {
        guard let data = CGDataProvider(data: Data(bytes) as CFData) else { return nil }
        return CGImage(width: width, height: height, bitsPerComponent: 8, bitsPerPixel: 8, bytesPerRow: width,
                       space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGBitmapInfo(rawValue: 0),
                       provider: data, decode: nil, shouldInterpolate: true, intent: .defaultIntent)
    }
}

/// Focus belongs to the foreground ink. Core Text rounds a glyph differently
/// at a fixed 4x texture scale than it does at the window's actual baseline.
/// Rasterize the original shaped run on that same pixel grid before softening.
final class LyricFocusTexture {
    enum Plane { case half, full }

    struct Grid: Equatable {
        let width, height: Int
        let local: CGAffineTransform
        let sigma: CGFloat

        init?(rect: CGRect, size: CGFloat, transform: CGAffineTransform) {
            // AppKit's recording context measures device Y upward. A bitmap
            // may count scanlines down from the top. Keep the same pixel
            // boundaries in both and rasterize Core Text in Y-up space.
            var t = transform
            if t.a * t.d < t.b * t.c {
                t.b = -t.b
                t.d = -t.d
                t.ty = -t.ty
            }
            let scale = hypot(t.c, t.d)
            guard scale.isFinite, scale > 0, t.a * t.d != t.b * t.c else { return nil }
            let pad = max(4, ceil(size * 0.53))
            let device = rect.insetBy(dx: -pad, dy: -pad).applying(t).integral
            guard device.width > 0, device.height > 0, device.width <= 1024, device.height <= 768 else { return nil }
            width = Int(device.width)
            height = Int(device.height)
            // Ignore whole-pixel translations. Fractional alignment, scale and
            // any intentional lift/rotation are part of the cached glyph.
            var local = t
            local.tx -= device.minX
            local.ty -= device.minY
            self.local = local
            sigma = scale * size / 13 * LightAEDTuning.compactFocusMaxBlur * LightAEDTuning.defaultFocusPullStrength
        }
    }

    let grid: Grid
    let color: CGColor
    let level: NotchLyricsOptions.BlurLevel
    private let half, full: CGImage
    var cost: Int { grid.width * grid.height * 2 }

    init?(grid: Grid, color: CGColor, level: NotchLyricsOptions.BlurLevel, draw: (CGContext) -> Void) {
        self.grid = grid
        self.color = color
        self.level = level
        let w = grid.width, h = grid.height
        guard let rgb = CGColorSpace(name: CGColorSpace.sRGB),
              let bitmap = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4,
                                     space: rgb, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let data = bitmap.data else { return nil }
        bitmap.concatenate(grid.local)
        bitmap.textMatrix = .identity
        // Core Text's antialiasing depends on the ink, even in the alpha
        // channel. Match its RGB and apply opacity once at composition.
        guard let ink = color.copy(alpha: 1) else { return nil }
        bitmap.setFillColor(ink)
        draw(bitmap)
        let pixels = data.assumingMemoryBound(to: UInt8.self)
        let raw = (0..<(w * h)).map { pixels[4 * $0 + 3] }
        // Halve the soft contribution, not the kernel radius. A smaller
        // kernel would round down to a sharp glyph on a 1x display.
        let mix = level == .low ? 0.37 : 0.74
        func plane(_ sigma: CGFloat) -> CGImage? {
            var bytes = LyricInkTexture.gaussian(raw, w, h, sigma: sigma)
            for i in bytes.indices {
                let value = (1 - mix) * Double(raw[i]) + mix * Double(bytes[i])
                bytes[i] = UInt8(value.rounded())
            }
            return LyricInkTexture.stencil(bytes, width: w, height: h)
        }
        guard let half = plane(grid.sigma * LightAEDTuning.midBlurRatio),
              let full = plane(grid.sigma) else { return nil }
        self.half = half
        self.full = full
    }

    func draw(_ plane: Plane, in context: CGContext) {
        let rect = CGRect(x: 0, y: 0, width: grid.width, height: grid.height)
        context.saveGState()
        context.concatenate(grid.local.inverted())
        context.setFillColor(color)
        context.draw(plane == .half ? half : full, in: rect)
        context.restoreGState()
    }
}
