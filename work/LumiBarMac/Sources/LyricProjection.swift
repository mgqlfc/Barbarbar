import CoreGraphics
import CoreText
import Foundation

/// The floating shadow lives on its own plane below the original baseline.
/// The shadow and the finer scattering profile are both independent of
/// the clock, colour, lift and the order in which the user seeks.
struct LyricProjection {
    let compact: Bool
    private let em: CGFloat
    private let resolution: CGFloat
    private let inkEnd: CGFloat
    private let spread: Int
    private let mass, transmission: [Double]

    init(line: LyricInkLine, compact: Bool) {
        self.compact = compact
        em = line.pointSize
        let density = (compact ? 30.0 : 44.0) / line.pointSize
        resolution = density
        inkEnd = ceil(max(0, -line.inkBottom) * density) / density
        // Leave room around the source for the soft footprint of both ends.
        spread = Int(ceil(0.26 * density * line.pointSize))
        guard let original = line.line else { mass = []; transmission = []; return }
        let width = Int(ceil(CTLineGetTypographicBounds(original, nil, nil, nil) * density)) + 2*spread
        let height = Int(ceil(2 * line.pointSize * density))
        guard width > 0, width <= 8192,
              let c = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width,
                                space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue),
              let bytes = c.data?.assumingMemoryBound(to: UInt8.self) else { mass = []; transmission = []; return }
        c.setShouldSmoothFonts(false)
        c.setShouldSubpixelPositionFonts(true)
        c.setShouldSubpixelQuantizeFonts(false)
        c.scaleBy(x: density, y: density)
        c.textMatrix = .identity
        c.textPosition = CGPoint(x: CGFloat(spread)/density, y: line.pointSize * 0.5)
        c.setFillColor(gray: 1, alpha: 1)
        CTLineDraw(original, c)
        var columns = [Double](repeating: 0, count: width)
        for y in 0..<height {
            for x in 0..<width { columns[x] += Double(bytes[y * width + x]) }
        }
        // A narrower sample of the same glyphs supplies the shafts between
        // the letters and the cast. Keep counters and spaces open.
        let sigma = 0.066 * line.pointSize * density
        let reach = Int(ceil(2.5 * sigma))
        let weights = (-reach...reach).map { exp(-0.5 * pow(Double($0) / sigma, 2)) }
        let factor = 1 / (weights.reduce(0,+) * 255 * density * line.pointSize)
        transmission = columns.indices.map { x in
            var total = 0.0
            for k in max(-reach,-x)...min(reach,width-1-x) {
                total += columns[x+k] * weights[k+reach]
            }
            return lyricSmoothStep((total * factor - 0.087) / 0.50)
        }
        let radius = Int(ceil(0.24 * line.pointSize * density))
        let kernel = (-radius...radius).map { k -> Double in
            let u = Double(k) / (0.65 * Double(radius))
            return exp(-u*u)
        }
        let norm = 2.9 / (kernel.reduce(0,+) * 255 * density * line.pointSize)
        mass = columns.indices.map { x in
            var total = 0.0
            for k in max(-radius,-x)...min(radius,width-1-x) {
                total += columns[x+k] * kernel[k+radius]
            }
            return min(1, total * norm)
        }
    }


    // Send parallel rays through four travelling surface waves. The offsets
    // follow the gradient of each wave. Count where rays land, including
    // crossings, instead of drawing a moving stripe under each letter.
    private static func caustics(first: Int, top: Int, width w: Int, height h: Int,
                                 scale: Double, time: Double) -> [Float] {
        typealias Wave = SIMD4<Float>
        let depth: Float = 0.46
        let unit = Float(scale)
        let kx = Wave(4.6, -2.9, 6.8, 11.7)
        let ky = Wave(1.1, 4.6, 7.7, -5.4)
        let a = Wave(0.040, 0.027, 0.0081, 0.0041) * unit
        let dx = kx * a, dy = ky * a * depth
        let phase = Wave(0.0, 1.8, 3.0, 0.4) - Wave(1.12, 1.28, 1.54, 1.91) * Float(time)
        let padX = Int(ceil(abs(dx.x)+abs(dx.y)+abs(dx.z)+abs(dx.w))) + 2
        let padY = Int(ceil(abs(dy.x)+abs(dy.y)+abs(dy.z)+abs(dy.w))) + 2
        let columns = (-padX..<(w+padX)).map { i -> (Wave,Wave) in
            let angle = phase + kx * (Float(i + first) / unit)
            return (Wave(sin(angle.x),sin(angle.y),sin(angle.z),sin(angle.w)),
                    Wave(cos(angle.x),cos(angle.y),cos(angle.z),cos(angle.w)))
        }
        var rays = [Float](repeating: 0, count: w*h)
        for j in -padY..<(h+padY) {
            let angle = ky * (Float(j + top) / (unit * depth))
            let s = Wave(sin(angle.x),sin(angle.y),sin(angle.z),sin(angle.w))
            let c = Wave(cos(angle.x),cos(angle.y),cos(angle.z),cos(angle.w))
            for i in -padX..<(w+padX) {
                let col = columns[i+padX]
                let slope = col.0 * c + col.1 * s
                let x = Float(i) + (slope * dx).sum()
                let y = Float(j) + (slope * dy).sum()
                guard x >= 0, y >= 0, x < Float(w-1), y < Float(h-1) else { continue }
                let ix = Int(x), iy = Int(y)
                let u = x - Float(ix), v = y - Float(iy)
                let k = iy*w+ix
                rays[k] += (1-u)*(1-v)
                rays[k+1] += u*(1-v)
                rays[k+w] += (1-u)*v
                rays[k+w+1] += u*v
            }
        }
        // A small source has finite angular width. Filter the deposits across
        // the ground before projecting them through the translucent material.
        var soft = [Float](repeating: 0, count: rays.count)
        for j in 0..<h {
            for i in 2..<(w-2) {
                let k = j*w+i
                soft[k] = (rays[k-2]+rays[k+2]+4*(rays[k-1]+rays[k+1])+6*rays[k])/16
            }
        }
        for k in w..<(w*(h-1)) {
            rays[k] = (soft[k-w] + 2*soft[k] + soft[k+w])*0.25
        }
        return rays
    }

    func draw(in context: CGContext, from start: CGFloat, to head: CGFloat, sign: CGFloat,
              tint: SIMD3<Double>, palette: LightCrystalPrismPalette, time: Double, opacity: Double) {
        let length = (head-start)*sign
        guard length > 0, opacity > 0, time.isFinite else { return }
        let d = resolution, scale = resolution * em
        let first = floorPixel(min(start,head) - 0.86*em)
        let end = Int(ceil((max(start,head) + 0.86*em)*d))
        let level = 0.345 + min(0.125, 0.51 * inkEnd/em)
        let origin = Int(floor(-0.33 * scale)), bottom = Int(ceil((level+0.79)*scale))
        let w = end-first, height = bottom-origin
        guard w > 4, w <= 16384, height > 2 else { return }
        let field = Self.caustics(first: first, top: origin, width: w, height: height,
                                  scale: scale, time: time)
        let primary = palette.isNeutral ? SIMD3(repeating: 0.77) : palette.causticA
        let secondary = palette.isNeutral ? SIMD3(repeating: 0.94) : palette.causticB
        // Only the effect grows into the first stroke. The lyric progress
        // and the foreground still use their original timing and advances.
        let exposure = opacity * 255 * lyricSmoothStep(length / (0.46 * em))
        // Attenuate only the bright patches on the pool floor. Keep the
        // separate gains for shafts in the water and the cast.
        let floorGain = 2.76 * (compact ? 0.72 : 0.90)
        var pixels = [UInt8](repeating: 0, count: w*height*4)
        for i in 0..<w {
            let x = (Double(first+i)+0.5)/scale
            let a = (x-start/em)*sign, b = (head/em-x)*sign
            let edge = lyricSmoothStep((a+0.66)/1.06) * lyricSmoothStep((b+0.53)/0.96)
            guard edge > 0 else { continue }
            let drift = sin(2.41*x - time*0.87)
            let tide = 0.5 + 0.5 * sin(4.6*x - time*1.12 + 1.1*drift)
            let near = cos(7.3*x + time*1.24 + 0.64*drift)
            let bed = level + 0.05*drift + 0.022*near
            let hue = primary + (secondary - primary)*tide
            let cast = tint + (hue - tint) * (0.30 + 0.33*tide)
            let white = 1 - (1 - hue)*0.045
            let power = exposure * edge
            let penumbra = (compact ? 0.175 : 0.193) + 0.031*near
            let shear = scale * (0.16*drift + 0.06*near)
            let rays = lyricSmoothStep(a/0.22) * lyricSmoothStep(b/0.24)
            for j in 0..<height {
                let y = (Double(origin+j)+0.5)/scale
                let v = (y-bed)/penumbra
                let r = v*v
                let plane = 1 / (1 + 0.63*r + 0.27*r*r + 0.05*r*r*r*r)
                let beam = lyricSmoothStep((y+0.31)/0.49) * lyricSmoothStep((bed-y+0.15)/0.42)
                let loc = Double(spread + first+i) - (y+0.25)*shear
                let k = Int(floor(loc))
                var ink = 0.0, shaft = 0.0
                if k >= 0, k+1 < transmission.count {
                    let u = loc-Double(k)
                    ink = mass[k] + (mass[k+1] - mass[k])*u
                    shaft = transmission[k] + (transmission[k+1] - transmission[k])*u
                }
                let n = j*w+i
                let light = Double(field[n])
                let focus = lyricSmoothStep((light-0.64)/2.76)
                let floorGlow = plane * focus * (0.85 + 0.33*ink)
                let transmitted = beam * shaft * rays * (0.22 + 0.91*tide)
                let bright = power * (floorGain*floorGlow + transmitted)
                let shade = plane * (0.51 + 1.29*ink) * (1.14 - 0.38 * min(1,light))
                let shadow = power * shade * (1-bright/255)
                let amount = bright + shadow
                guard amount >= 0.5 else { continue }
                let rgb = (cast + (white-cast)*(bright/amount))*255
                let offset = 4*n
                pixels[offset] = UInt8(clamping: Int(rgb.x.rounded()))
                pixels[offset+1] = UInt8(clamping: Int(rgb.y.rounded()))
                pixels[offset+2] = UInt8(clamping: Int(rgb.z.rounded()))
                pixels[offset+3] = UInt8(clamping: Int(amount.rounded()))
            }
        }
        guard let provider = CGDataProvider(data: Data(pixels) as CFData),
              let space = CGColorSpace(name: CGColorSpace.sRGB),
              let image = CGImage(width: w, height: height, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: w*4,
                                  space: space, bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.last.rawValue),
                                  provider: provider, decode: nil, shouldInterpolate: true, intent: .defaultIntent)
        else { return }
        // Raise the entire optical plane together, including the ripples.
        // At the two reference sizes it meets the strokes 2 or 4 pt higher.
        let rise = em * (2.0 / 13.0)
        let rect = CGRect(x: CGFloat(first)/d, y: rise - CGFloat(bottom)/d,
                          width: CGFloat(w)/d, height: CGFloat(height)/d)
        context.draw(image, in: rect)
    }

    private func floorPixel(_ value: CGFloat) -> Int { Int((value * resolution).rounded(.down)) }
}
