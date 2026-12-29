import CoreGraphics
import CoreText
import Foundation

/// The floating shadow lives on its own plane below the original baseline.
/// Only the sung length changes every frame. The ink mass is independent of
/// the clock, colour, lift and the order in which the user seeks.
struct LyricProjection {
    let compact: Bool
    private let em: CGFloat
    private let resolution: CGFloat
    private let inkEnd, bottom: CGFloat
    private let mass: [Double]

    init(line: LyricInkLine, compact: Bool) {
        self.compact = compact
        em = line.pointSize
        let density = (compact ? 3 * 13 : 2 * 26) / line.pointSize
        resolution = density
        inkEnd = ceil(max(0, -line.inkBottom) * density) / density
        // Calibrate once from the source glyphs. The two study sizes
        // place the far side 6–7 and 14–15.5 pt below the baseline.
        // No translation geometry or window padding enters this projection.
        let unit = line.pointSize / (compact ? 13 : 26)
        let cap = ceil(max(0, line.inkBounds.maxY) * density) / density
        let depth = cap - (compact ? 11.0 / 3.0 : 5.0) * unit
        let cast = min((compact ? 7 : 15.5) * unit, max((compact ? 6 : 14) * unit, depth))
        bottom = max(cast, inkEnd + (compact ? 11.0 / 3.0 : 9.5) * unit)
        guard let original = line.line else { mass = []; return }
        let width = Int(ceil(CTLineGetTypographicBounds(original, nil, nil, nil) * density))
        let height = Int(ceil(2 * line.pointSize * density))
        guard width > 0, width <= 8192,
              let c = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width,
                                space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue),
              let bytes = c.data?.assumingMemoryBound(to: UInt8.self) else { mass = []; return }
        c.setShouldSmoothFonts(false)
        c.setShouldSubpixelPositionFonts(true)
        c.setShouldSubpixelQuantizeFonts(false)
        c.scaleBy(x: density, y: density)
        c.textMatrix = .identity
        c.textPosition = CGPoint(x: 0, y: line.pointSize * 0.5)
        c.setFillColor(gray: 1, alpha: 1)
        CTLineDraw(original, c)
        var columns = [Double](repeating: 0, count: width)
        for y in 0..<height {
            for x in 0..<width { columns[x] += Double(bytes[y * width + x]) }
        }
        let radius = Int(ceil(0.26 * line.pointSize * density))
        let kernel = (-radius...radius).map { k -> Double in
            let u = Double(k) / (0.65 * Double(radius))
            return exp(-u*u)
        }
        let norm = 3.5 / (kernel.reduce(0,+) * 255 * density * line.pointSize)
        mass = columns.indices.map { x in
            var total = 0.0
            for k in max(-radius,-x)...min(radius,width-1-x) {
                total += columns[x+k] * kernel[k+radius]
            }
            return 0.81 + 0.19 * min(1, total * norm)
        }
    }

    private static func thin(_ v: Double) -> Double {
        let q = (v - 0.375) / (v < 0.375 ? 0.225 : 0.34)
        return exp(-0.5 * q * q) * lyricSmoothStep(v / 0.245) * lyricSmoothStep((1-v) / 0.48)
    }

    // Keep the compact cast and soften it around the original centre. The
    // expanded version uses the two profiles of the wide study verbatim.
    private static func soft(_ v: Double) -> Double {
        (thin(v-0.19) + 4*thin(v-0.095) + 6*thin(v) + 4*thin(v+0.095) + thin(v+0.19)) / 16
    }
    private static let softPeak = soft(0.375)

    func draw(in context: CGContext, from start: CGFloat, to head: CGFloat, sign: CGFloat,
              tint: SIMD3<Double>, opacity: Double) {
        let length = (head-start)*sign
        guard length > 0, opacity > 0 else { return }
        let room = bottom - inkEnd
        guard room > 0 else { return }
        let top = inkEnd + min(em * 0.082, room * 0.22)
        let d = resolution
        let extra = em * 0.17 * lyricSmoothStep(length / em)
        let soft = em * 0.56
        let first = floorPixel(min(start, head) - extra - soft)
        let end = Int(ceil((max(start, head) + extra + soft) * d))
        let y0 = Int(ceil(top*d-0.5)), y1 = Int((bottom*d).rounded())
        let w = end - first, h = y1 - y0
        guard h > 0, w > 0, w <= 16384 else { return }
        var profiles = [SIMD2<Double>](repeating: .zero, count: h)
        var peak = 0.0, firstWeight = 0.0
        var maxima = SIMD2<Double>(repeating: 1e-9)
        for j in 0..<h {
            let y = (Double(j+y0)+0.5)/d
            let v = (y-top)/(bottom-top)
            if compact {
                let a = Self.soft(0.375 + (v-0.375)*1.06) / Self.softPeak
                let value = a * lyricSmoothStep(v/0.12) * lyricSmoothStep((1-v)/0.19)
                profiles[j] = SIMD2(repeating: value)
            } else {
                let r = abs(v-0.375)/(v < 0.375 ? 0.375 : 0.625)
                let middle = exp(-0.5 * r*r/(0.81*0.81)) * lyricSmoothStep(v/0.20) * lyricSmoothStep((1-v)/0.26)
                let tip = exp(-0.5 * r*r/(0.28*0.28)) * lyricSmoothStep(v/0.18) * lyricSmoothStep((1-v)/0.24)
                let original = Self.thin(v)
                if j == 0 { firstWeight = original }
                peak = max(peak,original)
                maxima = SIMD2(max(maxima.x,tip), max(maxima.y,middle))
                profiles[j] = SIMD2(tip,middle)
            }
        }
        if !compact {
            profiles[0] = SIMD2(min(profiles[0].x,firstWeight),min(profiles[0].y,firstWeight))
            for j in 1..<h { profiles[j] *= peak / maxima }
        }
        // Emit one translucent image of the cast, with its own continuous
        // falloff. There is no second clip against a lyric or text viewport.
        var pixels = [UInt8](repeating: 0, count: w*h*4)
        let rgb = (tint * 255.0).rounded(.toNearestOrAwayFromZero)
        let red = UInt8(clamping: Int(rgb.x)), green = UInt8(clamping: Int(rgb.y)), blue = UInt8(clamping: Int(rgb.z))
        for i in 0..<w {
            let x = (Double(first+i)+0.5)/d
            let a = (x-start)*sign + extra, b = (head-x)*sign + extra
            let edge = lyricSmoothStep(0.5+a/(2*soft)) - lyricSmoothStep(0.5-b/(2*soft))
            let body = lyricSmoothStep((min(a,b)/em+0.28)/1.23)
            let density = mass.indices.contains(first+i) ? mass[first+i] : 0.81
            let strength = 255 * edge * density * opacity
            for j in 0..<h {
                let pair = profiles[j]
                let amount = strength * (pair.x + (pair.y-pair.x)*body)
                let offset = 4 * (j*w+i)
                pixels[offset] = red
                pixels[offset+1] = green
                pixels[offset+2] = blue
                pixels[offset+3] = UInt8(clamping: Int(amount.rounded()))
            }
        }
        guard let provider = CGDataProvider(data: Data(pixels) as CFData),
              let space = CGColorSpace(name: CGColorSpace.sRGB),
              let image = CGImage(width: w, height: h, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: w*4,
                                  space: space, bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.last.rawValue),
                                  provider: provider, decode: nil, shouldInterpolate: true, intent: .defaultIntent)
        else { return }
        let rect = CGRect(x: CGFloat(first)/d, y: -CGFloat(y1)/d, width: CGFloat(w)/d, height: CGFloat(h)/d)
        context.draw(image, in: rect)
    }

    private func floorPixel(_ value: CGFloat) -> Int { Int((value * resolution).rounded(.down)) }
}
