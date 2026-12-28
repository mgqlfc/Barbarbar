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
    private var dayCache: (key: DayKey, layers: DayLayers)?
    private struct Light {
        let near, mid, far: [UInt8]
    }
    private var fullLight: Light?
    // Account for two 4x masks, column data, the last prism and 2x trail maps.
    var cost: Int { w * h * 4 + w * 16 + stampWidth * stampHeight * 4 }
    // Include the second daylight surface and its 3 pt refraction margins.
    var daylightCost: Int { w * h * 4 + w * 16 + (stampWidth + 24) * (stampHeight + 24) * 8 }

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
            let radius = DayGlint.radius
            return CGSize(width: ceil(max(blur, radius.width * size / 26)) + motion,
                          height: ceil(max(blur, radius.height * size / 26)) + motion)
        }
        let streak = style == .antigravity ? streakRadius(config.glare.glareStrength) * size / 26 : 0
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

    /// Feather the optical streak using the ink intersected by the moving front.
    func glare(in context: CGContext, color: CGColor, x: CGFloat, compact: Bool, energy: CGFloat) {
        guard energy > 0 else { return }
        let edge = (x - rect.minX) * Self.density
        let density = 0.25 * (coverage(at: edge - 1).y + 2 * coverage(at: edge).y + coverage(at: edge + 1).y)
        let strength = LyricTextEffectConfig.quietGlint.glare.effectiveGlare(compact: compact)
        let ink = components(color)
        let dim = max(ink.x, ink.y, ink.z) < 0.5
        let intensity = strength * energy * lyricSmoothStep(density / 0.31) * (dim ? 0.60 : 0.95)
        guard intensity > 0.004 else { return }
        let scale = size / 26
        context.setBlendMode(dim ? .normal : .screen)
        func bloom(_ dx: CGFloat, _ rx: CGFloat, _ ry: CGFloat, _ rgb: SIMD3<Double>, _ amount: CGFloat) {
            let a = CGFloat(intensity) * amount
            let alphas: [CGFloat] = [a, 0.50 * a, 0.13 * a, 0]
            let colors = alphas.map {
                CGColor(red: rgb.x, green: rgb.y, blue: rgb.z, alpha: $0)
            }
            guard let gradient = CGGradient(colorsSpace: Self.rgb, colors: colors as CFArray,
                                           locations: [0, 0.32, 0.66, 1]) else { return }
            context.saveGState()
            context.translateBy(x: x + dx * scale, y: centerY)
            context.scaleBy(x: rx * scale, y: ry * scale)
            context.drawRadialGradient(gradient, startCenter: .zero, startRadius: 0,
                                       endCenter: .zero, endRadius: 1, options: [])
            context.restoreGState()
        }
        let core = dim ? SIMD3<Double>(0.27, 0.39, 0.57) : SIMD3<Double>(1, 0.99, 0.96)
        // Let only the two outer lobes pick up the compact line's tint.
        let tint = compact ? 0.15 * lyricSmoothStep((ink.max() - ink.min() - 0.015) / 0.16) : 0
        let rose = SIMD3<Double>(0.98, 0.57, 0.63), sky = SIMD3<Double>(0.49, 0.83, 0.99)
        bloom(-7, 22, 13, rose + (ink - rose) * tint, 0.14)
        bloom(8, 22, 13, sky + (ink - sky) * tint, 0.16)
        bloom(0, Self.streakRadius(strength), 6 + strength * 4, core, 0.24)
        bloom(0, 12, 9, core, 0.34)
        bloom(0, 25, 1.3, core, 0.12)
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
        // Give the image resampler half a point of edge samples. The native
        // progress clip in paint() owns the final fractional display pixel.
        let apron = density * 0.5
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

// MARK: - Light glass

extension LyricInkTexture {
    private typealias RGB = LyricDaylight.RGB
    private typealias Style = LyricInkOptions.Style

    // The compact daylight study changed layer opacity only, not the optical
    // strength used for refraction distances, sweep width or motion.
    private static let compactDayGain = 1.40

    private struct DayKey: Equatable {
        let light: LyricDaylight
        let pigment: LyricDaylight.Pigment
        let compact: Bool
        let whole: Bool
        let width: Double
        let glow, dispersion: Style?
        let edge, tangent, direction: Double
        let trail, flash, edgeAlpha: Double
        var glazeGain: Double { compact && glow == .antigravity ? LyricInkTexture.compactDayGain : 1 }
    }

    struct DayLayers {
        let bounds: CGRect
        let haloBounds: CGRect
        var halo, jewel, face: CGImage?
        var glint: DayGlint?

        func under(in context: CGContext) {
            if let halo { context.draw(halo, in: haloBounds) }
            if let jewel { context.draw(jewel, in: bounds) }
            glint?.draw(in: context)
        }
    }

    // Only the expanded surface gets the two refracted spots. Their support
    // also sets the drawing margin, independently of the line's layout box.
    struct DayGlint {
        private static let strength = LyricTextEffectConfig.quietGlint.glare.glareStrength
        private static let coolX = (34 + strength * 18) * 1.55
        private static let coolY = (8 + strength * 4) * 1.55
        static let radius = CGSize(width: max(coolX, 8 + 30), height: max(coolY, 30))
        let position: CGPoint
        let flash, scale, angle, direction: Double

        func draw(in context: CGContext) {
            context.saveGState()
            defer { context.restoreGState() }
            context.translateBy(x: position.x, y: position.y)
            context.rotate(by: -angle)
            context.scaleBy(x: scale * direction, y: scale)
            func spot(_ point: CGPoint, _ rx: Double, _ ry: Double, _ tint: SIMD3<Double>, _ gain: Double) {
                let stops = [1.0, 0.79, 0.38, 0.10, 0.014, 0].map {
                    CGColor(red: tint.x, green: tint.y, blue: tint.z, alpha: gain * flash * $0)
                }
                guard let gradient = CGGradient(colorsSpace: LyricInkTexture.rgb, colors: stops as CFArray,
                                               locations: [0, 0.20, 0.40, 0.62, 0.84, 1]) else { return }
                context.saveGState()
                context.translateBy(x: point.x, y: point.y)
                context.scaleBy(x: rx, y: ry)
                context.drawRadialGradient(gradient, startCenter: .zero, startRadius: 0,
                                           endCenter: .zero, endRadius: 1, options: [])
                context.restoreGState()
            }
            spot(.zero, Self.coolX, Self.coolY, [0.22, 0.74, 0.97], 0.14)
            spot(CGPoint(x: -8, y: 0), 30, 30, [0.96, 0.45, 0.71], 0.10)
        }
    }

    /// A two-times coverage field for illumination only. The actual foreground
    /// is still the original Core Text run. No foreground RGB enters the blur.
    private struct DayField {
        let near, far: [UInt8]
        let width: Int

        func sample(_ values: [UInt8], _ x: Double, _ y: Double) -> Double {
            let u = max(0, min(x, Double(width - 1)))
            let v = max(0, min(y, Double(values.count / width - 1)))
            let i = Int(u), j = Int(v), k = j * width + i
            let f = u - Double(i), g = v - Double(j)
            let right = i + 1 < width ? 1 : 0
            let bottom = k + width < values.count ? width : 0
            let a = Double(values[k]) * (1 - f) + Double(values[k + right]) * f
            let b = Double(values[k + bottom]) * (1 - f) + Double(values[k + bottom + right]) * f
            return (a + (b - a) * g) / 255
        }
    }

    private func dayField(_ key: DayKey) -> DayField {
        let width = w / 2, height = h / 2
        var mask = [UInt8](repeating: 0, count: width * height)
        for y in (startY / 2)..<((startY + stampHeight) / 2) {
            let edge = dayEdge(key, y: Double(y * 2) + 1) / 2
            for x in (startX / 2)..<((startX + stampWidth) / 2) {
                let fill = Self.unit((edge - Double(x) - 0.5) * key.direction + 0.5)
                if fill <= 0 { continue }
                let i = 2 * (y * w + x)
                let sum = Int(raw[i]) + Int(raw[i+1]) + Int(raw[i+w]) + Int(raw[i+w+1])
                mask[y * width + x] = UInt8((Double(sum) * 0.25 * fill).rounded())
            }
        }
        return DayField(near: Self.blur(mask, width, height, diameter: max(3, Int(size * 0.13))),
                        far: Self.blur(mask, width, height, diameter: max(3, Int(size * 0.58))),
                        width: width)
    }

    private func dayEdge(_ key: DayKey, y: Double) -> Double {
        key.edge + ((rect.maxY - centerY) * Self.density - y) * key.tangent
    }

    private static func unit(_ t: Double) -> Double { min(1, max(0, t)) }

    private func dayHalo(_ key: DayKey, field: DayField, strength: Double) -> CGImage? {
        let compact = key.compact
        let width = w / 2, height = h / 2
        let lacquer = key.glow == .antigravity
        let radius = (compact ? 2.4 : 4.2) * min(1.25, max(0.7, size / (compact ? 12.5 : 26)))
        let r = Int((radius * 2).rounded()), diagonal = Int((radius * 1.44).rounded())
        let color = lacquer ? (key.pigment.compactInk ?? key.light.caustic) : key.pigment.light
        let gain = (compact ? 0.24 : 0.30) * (0.35 + 0.85 * strength) * key.glazeGain
        var pixels = [UInt8](repeating: 0, count: width * height * 4)
        for y in 0..<height {
            let edge = dayEdge(key, y: Double(y * 2) + 1) / 2
            for x in 0..<width {
                let i = y * width + x
                let d = (edge - Double(x) - 0.5) * key.direction * 0.5
                let alpha: Double
                if lacquer {
                    // Eight light samples, not eight offset copies of the text.
                    let a = field.near
                    func tap(_ dx: Int, _ dy: Int) -> Int {
                        guard x + dx >= 0, x + dx < width, y + dy >= 0, y + dy < height else { return 0 }
                        return Int(a[i + dx + dy * width])
                    }
                    let axes = tap(r, 0) + tap(-r, 0) + tap(0, r) + tap(0, -r)
                    let upper = tap(diagonal, -diagonal) + tap(-diagonal, -diagonal)
                    let lower = tap(diagonal, diagonal) + tap(-diagonal, diagonal)
                    let halo = Double(axes + upper + lower) / (8 * 255)
                    alpha = gain * (halo * 0.75 + Double(field.far[i]) / 255 * 0.25) * Self.unit((4 + d) / 10)
                } else {
                    let x = d / size - 0.092
                    let zone = 0.32 + 0.68 * exp(-8 * x * x)
                    alpha = (0.07 * Double(field.near[i]) + 0.027 * Double(field.far[i])) * zone / 255
                }
                if alpha > 0 { Self.put(&pixels, 4*i, color, key.trail * alpha, rounding: 0.5) }
            }
        }
        return Self.image(pixels, w: width, h: height)
    }

    func dayLayers(light: LyricDaylight, pigment: LyricDaylight.Pigment, pose: LyricInkFrame.Pose,
                   compact: Bool, glow: LyricInkOptions.Style?, dispersion: LyricInkOptions.Style?,
                   width: CGFloat, whole: Bool, opacity: CGFloat) -> DayLayers {
        let end = pose.backwards ? pose.group.rect.minX : pose.group.rect.maxX
        let x = pose.front ?? end
        let edge = (x - rect.minX) * Self.density
        let density = (coverage(at: edge - 1).y + 2 * coverage(at: edge).y + coverage(at: edge + 1).y) / 4
        let flash = pose.energy * pose.edgeExposure * lyricSmoothStep(density / 0.31)
        // Attenuate only the jewel layer's alpha, preserving its refraction distances.
        let edgeGain = compact && dispersion == .antigravity
            ? Self.compactDayGain * (pigment.compactInk == nil ? 1 : 0.75) : 1
        let key = DayKey(light: light, pigment: pigment, compact: compact, whole: whole, width: width,
                         glow: glow, dispersion: dispersion, edge: edge, tangent: tan(pose.angle),
                         direction: pose.backwards ? -1 : 1, trail: pose.glow, flash: flash,
                         edgeAlpha: opacity * pose.edgeExposure * edgeGain)
        if let cached = cacheLock.withLock({ dayCache.flatMap { $0.key == key ? $0.layers : nil } }) { return cached }

        // The under-ink prism needs room for the furthest shifted wavelength.
        // The crop stays fixed when the head moves between subpixels.
        let margin = dispersion == .antigravity ? 3 : 0
        let bounds = stamp.insetBy(dx: -CGFloat(margin), dy: -CGFloat(margin)).intersection(rect)
        var layers = DayLayers(bounds: bounds, haloBounds: rect)
        let field = glow == nil ? nil : dayField(key)
        let strength = LyricTextEffectConfig.quietGlint.glare.effectiveGlare(compact: compact)
        if let field {
            layers.halo = dayHalo(key, field: field, strength: strength)
            if glow == .antigravity, !compact, flash > 0 {
                layers.glint = DayGlint(position: CGPoint(x: x, y: centerY), flash: strength * flash * key.trail,
                                        scale: size / 26, angle: pose.angle, direction: key.direction)
            }
        }
        dayInk(&layers, key: key, field: field, strength: strength)
        cacheLock.withLock { dayCache = (key, layers) }
        return layers
    }

    // Horizontal taps are evaluated at the fractional head coordinate. They
    // never jump an entire mask pixel as playback crosses a cache boundary.
    private func dayTap(_ x: Double, row: Int) -> Double {
        let u = max(0, min(x, Double(w - 1)))
        let i = Int(u), a = Double(soft[row + i])
        guard i + 1 < w else { return a / 255 }
        return (a + (Double(soft[row + i + 1]) - a) * (u - Double(i))) / 255
    }

    private struct Jewel {
        let split, band, amount: Double

        init(_ key: DayKey, size: Double) {
            let compact = key.compact
            amount = LyricTextEffectConfig.quietGlint.dispersion.effectiveStrength(compact: compact)
            let scale = min(1.25, max(0.70, size / (compact ? 12.5 : 26)))
            let radius = (compact ? 0.72 : 1.05) + amount * (compact ? 0.65 : 1.15)
            let offset = key.whole ? (compact ? 0.65 : 0.85) * amount : radius * scale
            split = offset * LyricInkTexture.density * key.direction
            band = (compact ? 14 : 22) + amount * (compact ? 8 : 14)
        }
    }

    // Antigravity: refracted light sits below a sharp run. Normalize color
    // separately from coverage, so the output is always premultiplied.
    private func jewel(_ optics: Jewel, key: DayKey, x: Int, row: Int, a: Double,
                       distance: Double, contact: Double) -> (RGB, Double)? {
        let split = optics.split
        let palette = Self.darkInk
        if key.whole {
            let left = dayTap(Double(x) - split, row: row)
            let right = dayTap(Double(x) + split, row: row)
            let edge = max(left, right) - 0.65 * a
            guard edge > 0 else { return nil }
            let rgb = (palette[0] * left + palette[3] * right) / (left + right)
            return (rgb, edge * 0.22 * optics.amount * key.edgeAlpha)
        }
        let behind = distance * Self.density + 0.5
        let fill = Self.unit(behind)
        guard fill > 0, contact > 0 else { return nil }
        // Test the source as well as the destination. Otherwise the red
        // wavelength can preview an unlit stroke on the far side of a gap.
        let red = dayTap(Double(x) + split, row: row) * Self.unit(behind - abs(split))
        let gold = dayTap(Double(x) + split * 0.28, row: row) * Self.unit(behind - abs(split) * 0.28)
        let mint = dayTap(Double(x) - split * 0.24, row: row)
        let cyan = dayTap(Double(x) - split * 0.85, row: row)
        let violet = dayTap(Double(x) - split * 1.35, row: row)
        let silhouette = max(red, gold, mint, cyan, violet)
        guard silhouette > 0 else { return nil }
        let warm = palette[0] * (red * 0.60) + palette[1] * (gold * 0.40)
        let cool = palette[2] * (mint * 0.34) + palette[3] * (cyan * 0.58) + palette[4] * (violet * 0.44)
        let total = red * 0.60 + gold * 0.40 + mint * 0.34 + cyan * 0.58 + violet * 0.44
        let d = distance / optics.band
        let gain = 0.46 * optics.amount * exp(-0.5 * d * d) * contact * key.edgeAlpha
        return ((warm + cool) / total, silhouette * gain * fill)
    }

    private static let daylightPrism: [RGB] = [
        [254, 114, 175], [255, 134, 119], [255, 197, 91], [130, 228, 180],
        [58, 209, 234], [88, 147, 254], [164, 122, 254]
    ].map { $0 / 255 }

    private static func prismColor(_ phase: Double, tint: RGB?) -> RGB {
        let u = unit(phase) * Double(daylightPrism.count - 1)
        let i = min(Int(u), daylightPrism.count - 2)
        let c = daylightPrism[i] + (daylightPrism[i+1] - daylightPrism[i]) * (u - Double(i))
        return tint.map { c * 0.80 + $0 * 0.20 } ?? c
    }

    // Codex: the rainbow bends with the stroke normal. A row with a counter or
    // a space has no uniform colored line across it. Independent of the wash.
    private func prismStrike(head: Double, row: Int, step: Double) -> (contact: Double, touch: Double) {
        let a = dayTap(head, row: row), b = dayTap(head - step, row: row)
        let c = dayTap(head + step, row: row), d = dayTap(head - 2 * step, row: row)
        let strike = 1.30 * (0.34 * a + 0.29 * b + 0.18 * c + 0.19 * d)
        let contact = (a + 2 * b + d) * 0.25
        return (contact, Self.unit(0.53 * strike + 0.78 * contact))
    }

    private func prismFace(_ key: DayKey, index: Int, r: Int, t: Double, alpha: Double,
                           phase: Double, contact: Double, touch: Double) -> (RGB, Double) {
        let gx = (Double(soft[index - r]) - Double(soft[index + r])) * key.direction / 255
        let gy = (Double(soft[index - r * w]) - Double(soft[index + r * w])) / 255
        let length = sqrt(gx * gx + gy * gy)
        let nx = gx / (length + 0.15), ny = gy / (length + 0.15)
        let back = max(0, -nx)
        let normal = Self.unit(1.32 * length) * (key.whole ? 1 : 1 - 0.86 * back * back)
        let gain: Double
        if key.whole {
            gain = 1.24 * normal * (key.compact ? 0.288 : 0.267)
        } else {
            let hit = (0.30 + 0.70 * lyricSmoothStep(contact * 2.16)) * (0.73 + 0.27 * Self.unit(touch * 1.27))
            let pulse = exp(-t * t * 20.75) * touch
            let band = (0.82 + 0.07 * (nx * 0.42 - ny * 0.91)) * normal
            let tint = band + 0.71 * pulse + 0.21 * exp(-t * t * 10.4)
            gain = Self.unit((1 - lyricSmoothStep(t)) * hit * tint * (key.compact ? 1.12 : 1))
        }
        let hue = phase + 0.069 * nx + 0.259 * ny + 0.266 * t
        let color = Self.prismColor(hue, tint: key.pigment.prismTint)
        return (color, gain * alpha * key.edgeAlpha)
    }

    private func wash(_ key: DayKey, field: DayField, x: Double, y: Double, v: Double,
                      phase: Double, wave: Double, d: Double, alpha: Double) -> (RGB, Double) {
        let near = field.sample(field.near, x, y) * key.trail
        let far = field.sample(field.far, x, y) * key.trail
        let side = field.sample(field.near, x + size * 0.024 * key.direction, y - size * 0.042) * key.trail
        let drift = d + v * 0.095 - 0.092
        let corridor = exp(-8 * drift * drift)
        let zone = 0.32 + 0.68 * corridor
        let crest = v + 0.20 * sin(3.4 * d + phase * 0.65) + 0.075
        let star = exp(-27 * crest * crest) * Self.unit(0.8 * near + 0.85 * far) * (0.72 + 0.28 * corridor)
        let trace = Self.unit((near - 0.84 * side) * 2.6)
        let lake = Self.unit(0.58 - 0.84 * v + 0.11 * wave)
        let p = key.pigment
        let ink = p.shade + (p.body - p.shade) * lake + (p.light - p.body) * (0.42 * star + 0.19 * trace)
        let coverage = (0.38 * key.trail * alpha + 0.86 * near + 0.52 * far) * zone
        return (simd_clamp(ink, RGB.zero, RGB(repeating: 1)), Self.unit(coverage * (key.compact ? 1.12 : 1)) * alpha)
    }

    private func dayInk(_ layers: inout DayLayers, key: DayKey, field: DayField?, strength: Double) {
        let scale = Self.density
        let ox = Int((layers.bounds.minX - rect.minX) * scale)
        let oy = Int((rect.maxY - layers.bounds.maxY) * scale)
        let ww = Int(layers.bounds.width * scale), hh = Int(layers.bounds.height * scale)
        let optics = key.dispersion == .antigravity ? Jewel(key, size: size) : nil
        let prism = key.dispersion == .codex
        let face = prism || field != nil
        var under = [UInt8](repeating: 0, count: optics == nil ? 0 : ww * hh * 4)
        var over = [UInt8](repeating: 0, count: face ? ww * hh * 4 : 0)
        let r = max(1, Int((0.019 * size * scale).rounded()))
        let contact = lyricSmoothStep(coverage(at: key.edge).x * 2)
        let phase = key.whole ? 0 : (rect.minX + key.edge / scale) / size
        let sweep = (key.compact ? 14 : 24) + strength * (key.compact ? 7 : 14)
        let pearl = min(0.82, 0.16 + 0.55 * strength) * Self.unit(0.55 + 0.45 * key.flash)
            * key.trail * key.pigment.pearlGain * key.glazeGain
        for y in oy..<(oy + hh) {
            let row = y * w
            let head = dayEdge(key, y: Double(y) + 0.5) - 0.5
            let dy = (Double(y) + 0.5) / scale - (rect.maxY - centerY)
            let v = dy / size + 0.065
            let wave = sin(v * 9.25 + phase * 1.5)
            let hue = 0.99 * Self.unit(0.48 + 0.80 * v + 0.083 * wave) + 0.071 * wave
            let strike = prism && !key.whole ? prismStrike(head: head, row: row, step: Double(r) * key.direction) : (0.0, 0.0)
            for x in ox..<(ox + ww) {
                let i = row + x, k = ((y - oy) * ww + x - ox) * 4
                let a = Double(raw[i]) / 255
                let d = (head - Double(x)) * key.direction / scale
                if let optics, let (color, gain) = jewel(optics, key: key, x: x, row: row, a: a, distance: d, contact: contact) {
                    Self.put(&under, k, color, gain, rounding: 0.5)
                }
                guard face, a > 0 else { continue }
                var color = RGB.zero, gain = 0.0
                if key.glow == .antigravity {
                    let diag = (-d + dy * 0.42) / sweep
                    color = [0.91, 0.95, 1.0]
                    gain = a * pearl * exp(-3.8 * diag * diag)
                } else if let field {
                    (color, gain) = wash(key, field: field, x: Double(x) * 0.5 - 0.25, y: Double(y) * 0.5 - 0.25,
                                         v: v, phase: phase, wave: wave, d: d / size, alpha: a)
                }
                let t = key.whole ? 0 : Self.unit(d / key.width)
                if prism, t < 1, x >= r, x + r < w, y >= r, y + r < h {
                    let (tint, split) = prismFace(key, index: i, r: r, t: t, alpha: a,
                                                  phase: hue, contact: strike.0, touch: strike.1)
                    let retained = gain * (1 - split)
                    gain = retained + split
                    if gain > 0 { color = (tint * split + color * retained) / gain }
                }
                if gain > 0 { Self.put(&over, k, color, gain, rounding: 0.5) }
            }
        }
        if optics != nil { layers.jewel = Self.image(under, w: ww, h: hh) }
        if face { layers.face = Self.image(over, w: ww, h: hh) }
    }
}
