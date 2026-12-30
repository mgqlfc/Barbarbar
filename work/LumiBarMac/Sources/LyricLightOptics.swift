import CoreGraphics
import Foundation
import simd

// Antigravity’s A/E/D reference, in baseline-local points. Motion follows the real word slices.
enum LightAEDTuning {
    static let compactCausticStrength: Double = 0.50
    static let expandedCausticStrength: Double = 0.36
    static let defaultPrismStrength: Double = 0.60
    static let sungPrismFraction: Double = 0.68
    static let defaultFocusPullStrength: Double = 0.50

    // Geometry at 26 pt expanded and 13 pt compact.
    static let expandedBaseRadiusX: CGFloat = 88.0
    static let expandedBaseRadiusY: CGFloat = 23.0
    static let compactBaseRadiusX: CGFloat = 42.0
    static let compactBaseRadiusY: CGFloat = 11.5
    static let postPhraseDriftDuration: Double = 0.74
    static let lineModeRadiusScale: CGFloat = 1.32

    // Backlit prism geometry (pt at reference sizes)
    static let expandedPrismShift = CGSize(width: 1.62, height: 0.58)
    static let compactPrismShift = CGSize(width: 1.12, height: 0.36)
    static let expandedPrismBlur: CGFloat = 2.95
    static let compactPrismBlur: CGFloat = 1.60
    static let expandedFocusMaxBlur: CGFloat = 1.60
    static let compactFocusMaxBlur: CGFloat = 0.90
    static let midBlurRatio: CGFloat = 0.52
    // Horizontal outset needed inside LyricInkTexture.lightOutset so A never clips flat
    static func recommendedHorizontalOutset(pointSize: CGFloat, compact: Bool) -> CGFloat {
        let scale = compact ? (pointSize / 13.0) : (pointSize / 26.0)
        // The most extended lobe is the line sweep during the release:
        // 1.16 radius plus 0.18 left offset, including velocity and drift.
        let radius = compact ? compactBaseRadiusX : expandedBaseRadiusX
        let wing = radius * lineModeRadiusScale * 1.12 * 1.32 * 1.34
        return ceil((wing + (compact ? 8 : 16)) * scale)
    }
}

// Antigravity S4 fixed at build 294's maximum. WebKit's canvas shadowOffsetY
// is measured in backing pixels on the 2x reference display. fillText's rim
// offset, on the other hand, is already in logical points.
enum SummerNoon {
    static let strength = 1.0
    static let entryEnd = 0.56
    // The app downsamples cached 4x coverage. Calibrate the mask centres,
    // never the text baselines, against the two native WebKit foot profiles.
    static func drop(compact: Bool) -> CGFloat {
        let offset = (compact ? 1.55 : 2.95) * (0.62 + 0.38 * strength) / 2
        return offset + (compact ? -0.125 : 0.25)
    }
    static func lift(compact: Bool) -> CGFloat {
        (compact ? 0.62 : 1.18) + 0.125
    }
    static func shadowAlpha(compact: Bool, existing: Double) -> Double {
        let target = (compact ? 0.34 : 0.32) * strength
        // More of the ordinary shadow falls inside the shorter compact
        // footprint. Preserve an independent projection at high slider values.
        let overlap = min(target * 0.70, existing * (compact ? 1.10 : 0.35))
        return (target - overlap) / (1 - overlap)
    }
    static func rimAlpha(compact: Bool) -> Double {
        (compact ? 0.68 : 0.74) * strength
    }
    static func tail(compact: Bool) -> CGFloat { compact ? 56 : 118 }

    // Signed distance behind the sung edge at the reference font size.
    static func rimWeight(behind d: CGFloat, compact: Bool) -> Double {
        let peak: CGFloat = compact ? 6 : 12
        let length = tail(compact: compact), mid = 0.42 * length
        guard d > -1.5, d < length else { return 0 }
        if d < peak { return (d + 1.5) / (peak + 1.5) }
        if d < mid { return 1 - 0.48 * (d - peak) / (mid - peak) }
        return 0.52 * (length - d) / (length - mid)
    }
}

struct LightCrystalPrismPalette: Sendable {
    typealias RGB = SIMD3<Double>

    let causticA: RGB
    let causticB: RGB
    let prism1: RGB
    let prism2: RGB
    let isNeutral: Bool

    private struct Anchor: Sendable {
        let hue: Double
        let c1: RGB
        let c2: RGB
    }

    private static let anchors: [Anchor] = [
        Anchor(hue: 0,   c1: rgb(0xEA739B), c2: rgb(0x56BBE8)), // Red / Wine   -> rose + sky-cyan
        Anchor(hue: 30,  c1: rgb(0xEA739B), c2: rgb(0x56BBE8)), // Orange / Sun -> rose + sky-cyan
        Anchor(hue: 65,  c1: rgb(0xE6739F), c2: rgb(0x46C2DF)), // Yellow/Lemon -> berry-rose + aqua (NO neon green!)
        Anchor(hue: 155, c1: rgb(0x5BA6F2), c2: rgb(0xA682ED)), // Forest/Mint  -> azure + wisteria
        Anchor(hue: 215, c1: rgb(0x9B7CF2), c2: rgb(0x3EC9B8)), // Tide / Blue  -> lavender + sea-aqua
        Anchor(hue: 325, c1: rgb(0x7A8CF5), c2: rgb(0x4CCBB8)), // Sakura/Pink  -> indigo + glacier-mint
    ]

    init(primary: RGB, secondary: RGB, compact: Bool) {
        let (h1, s1, _) = Self.rgbToHSL(primary)
        let (h2, s2, _) = Self.rgbToHSL(secondary)

        // Neutral-cover guard: prevents steel-blue streaks on pale/paper covers.
        let neutral1 = s1 < 0.22
        let neutral2 = s2 < 0.22
        isNeutral = neutral1

        let satA = neutral1 ? (s1 * 0.45) : min(0.88, s1 * 1.05)
        let satB = neutral2 ? (s2 * 0.45) : min(0.88, s2 * 1.05)
        let lumA = neutral1 ? (compact ? 0.78 : 0.76) : (compact ? 0.68 : 0.635)
        let lumB = neutral2 ? (compact ? 0.80 : 0.78) : (compact ? 0.70 : 0.655)

        causticA = Self.hslToRGB(h: h1, s: satA, l: lumA)
        causticB = Self.hslToRGB(h: h2, s: satB, l: lumB)
        (prism1, prism2) = Self.crystalPair(hue: h1, saturation: s1)
    }

    static func crystalPair(hue: Double, saturation: Double) -> (RGB, RGB) {
        if saturation < 0.14 {
            return (rgb(0x72A8EB), rgb(0xC98AE8)) // Neutral paper -> diamond-blue + soft orchid
        }
        let h = hue.truncatingRemainder(dividingBy: 360.0)
        let wrapped = h < 0 ? h + 360.0 : h
        for i in 0..<anchors.count {
            let a = anchors[i]
            let b = anchors[(i + 1) % anchors.count]
            let span = b.hue > a.hue ? (b.hue - a.hue) : (b.hue + 360.0 - a.hue)
            let dist = wrapped >= a.hue ? (wrapped - a.hue) : (wrapped + 360.0 - a.hue)
            if dist <= span {
                let t = span > 0 ? dist / span : 0
                return (mix(a.c1, b.c1, t), mix(a.c2, b.c2, t))
            }
        }
        return (anchors[0].c1, anchors[0].c2)
    }

    private static func rgb(_ hex: UInt32) -> RGB {
        RGB(Double((hex >> 16) & 255) / 255.0,
            Double((hex >> 8) & 255) / 255.0,
            Double(hex & 255) / 255.0)
    }

    private static func mix(_ a: RGB, _ b: RGB, _ t: Double) -> RGB {
        a + (b - a) * t
    }

    private static func rgbToHSL(_ c: RGB) -> (Double, Double, Double) {
        let hi = max(c.x, max(c.y, c.z))
        let lo = min(c.x, min(c.y, c.z))
        let l = (hi + lo) * 0.5
        let d = hi - lo
        guard d > 1e-6 else { return (0, 0, l) }
        let s = l > 0.5 ? d / (2.0 - hi - lo) : d / (hi + lo)
        var h: Double
        if hi == c.x {
            h = (c.y - c.z) / d + (c.y < c.z ? 6.0 : 0.0)
        } else if hi == c.y {
            h = (c.z - c.x) / d + 2.0
        } else {
            h = (c.x - c.y) / d + 4.0
        }
        return (h * 60.0, s, l)
    }

    private static func hslToRGB(h: Double, s: Double, l: Double) -> RGB {
        guard s > 1e-6 else { return RGB(repeating: l) }
        var hn = (h / 360.0).truncatingRemainder(dividingBy: 1.0)
        if hn < 0 { hn += 1.0 }
        let q = l < 0.5 ? l * (1.0 + s) : (l + s - l * s)
        let p = 2.0 * l - q
        func ch(_ raw: Double) -> Double {
            var t = raw
            if t < 0 { t += 1 }
            if t > 1 { t -= 1 }
            if t < 1.0 / 6.0 { return p + (q - p) * 6.0 * t }
            if t < 0.5 { return q }
            if t < 2.0 / 3.0 { return p + (q - p) * (2.0 / 3.0 - t) * 6.0 }
            return p
        }
        return RGB(ch(hn + 1.0 / 3.0), ch(hn), ch(hn - 1.0 / 3.0))
    }
}

enum CausticRibbonDrawer {
    private static let colorSpace = CGColorSpace(name: CGColorSpace.sRGB)!

    static func draw(
        in context: CGContext,
        center: CGPoint,
        radiusX rx: CGFloat,
        radiusY ry: CGFloat,
        palette: LightCrystalPrismPalette,
        intensity: Double,
        compact: Bool,
        scale: CGFloat,
        clockSeconds: Double,
        phaseX: CGFloat,
        lineMode: Bool
    ) {
        guard intensity > 0, rx > 1, ry > 1 else { return }
        // Like the HTML Canvas, composite first and then soften only the
        // lower edge. This gradient has no left or right boundary. SwiftUI
        // may redraw the same line in several disjoint display tiles.
        context.saveGState()
        context.beginTransparencyLayer(auxiliaryInfo: nil)
        defer {
            if let fade = CGGradient(colorsSpace: colorSpace,
                                     colors: [CGColor(gray: 1, alpha: 1), CGColor(gray: 1, alpha: 0)] as CFArray,
                                     locations: [0, 1]) {
                context.setBlendMode(.destinationIn)
                context.drawLinearGradient(fade, start: CGPoint(x: 0, y: -(compact ? 2.5 : 5) * scale),
                                           end: CGPoint(x: 0, y: -(compact ? 8.5 : 12) * scale),
                                           options: [.drawsBeforeStartLocation, .drawsAfterEndLocation])
            }
            context.endTransparencyLayer()
            context.restoreGState()
        }
        let neutralFactor = palette.isNeutral ? 0.65 : 1.0
        let chromaGain = (compact ? 1.15 : 1.24) * neutralFactor
        let whiteGain = compact ? 0.58 : 0.26

        func cg(_ rgb: LightCrystalPrismPalette.RGB, _ alpha: Double) -> CGColor {
            let value = palette.isNeutral ? SIMD3(repeating: dot(rgb, SIMD3(0.2126, 0.7152, 0.0722))) : rgb
            let color = (value * 255.0).rounded(.toNearestOrAwayFromZero) / 255.0
            let opacity = (max(0, min(1, alpha)) * 1000).rounded() / 1000
            return CGColor(srgbRed: color.x, green: color.y, blue: color.z, alpha: (opacity * 255).rounded() / 255)
        }

        func drawSoftLobe(dx: CGFloat, dy: CGFloat, lrx: CGFloat, lry: CGFloat, angle: CGFloat,
                          colors: [CGColor], locations: [CGFloat]) {
            guard let gradient = CGGradient(colorsSpace: colorSpace, colors: colors as CFArray,
                                            locations: locations) else { return }
            context.saveGState()
            context.translateBy(x: center.x + dx, y: center.y + dy)
            context.rotate(by: angle)
            context.scaleBy(x: 1.0, y: lry / max(1.0, lrx))
            context.drawRadialGradient(gradient, startCenter: .zero, startRadius: 0,
                                       endCenter: .zero, endRadius: lrx, options: [])
            context.restoreGState()
        }

        let white = LightCrystalPrismPalette.RGB(1, 1, 1)

        // 1. Asymmetric trailing wake (~1.8–2 words smooth spread)
        drawSoftLobe(
            dx: -rx * 0.18, dy: 0,
            lrx: rx * (lineMode ? 1.16 : 1.26), lry: ry * 0.96, angle: 0,
            colors: [
                cg(palette.causticA, min(0.75, 0.33 * chromaGain * intensity)),
                cg(palette.causticB, min(0.55, 0.17 * chromaGain * intensity)),
                cg(palette.causticB, 0),
            ],
            locations: [0.0, 0.48, 1.0]
        )
        drawSoftLobe(
            dx: rx * 0.10, dy: 0,
            lrx: rx * 0.82, lry: ry * 0.86, angle: 0,
            colors: [
                cg(white, whiteGain * intensity),
                cg(palette.causticA, min(0.70, 0.28 * chromaGain * intensity)),
                cg(palette.causticA, 0),
            ],
            locations: [0.0, 0.38, 1.0]
        )

        // 2. Three phased organic water-caustic veins coupled to horizontal position
        let sp = Double(phaseX) * 0.018
        let d1 = CGFloat(sin(clockSeconds * 1.55 + sp)) * (compact ? 2.6 : 5.2) * scale
        let d2 = CGFloat(cos(clockSeconds * 1.18 - sp * 0.7 + 0.8)) * (compact ? 2.9 : 5.8) * scale
        let d3 = CGFloat(sin(clockSeconds * 0.92 + sp * 1.1 + 2.1)) * (compact ? 2.3 : 4.6) * scale

        drawSoftLobe(
            dx: d1 - rx * 0.08, dy: (compact ? 3.1 : 6.0) * scale,
            lrx: rx * 0.64, lry: ry * 0.31, angle: 0.025,
            colors: [
                cg(compact ? white : palette.causticA, min(0.68, (compact ? 0.48 : 0.28 * chromaGain) * intensity)),
                cg(palette.causticA, min(0.42, 0.14 * chromaGain * intensity)),
                cg(palette.causticA, 0),
            ],
            locations: [0.0, 0.50, 1.0]
        )
        drawSoftLobe(
            dx: d2 + rx * 0.05, dy: -(compact ? 2.8 : 5.2) * scale,
            lrx: rx * 0.58, lry: ry * 0.33, angle: -0.021,
            colors: [
                cg(palette.causticA, min(0.75, 0.36 * chromaGain * intensity)),
                cg(palette.causticB, min(0.48, 0.16 * chromaGain * intensity)),
                cg(palette.causticB, 0),
            ],
            locations: [0.0, 0.53, 1.0]
        )
        drawSoftLobe(
            dx: d3 - rx * 0.20, dy: -(compact ? 1.6 : 3.1) * scale,
            lrx: rx * 0.50, lry: ry * 0.27, angle: 0.017,
            colors: [
                cg(palette.causticB, min(0.58, 0.25 * chromaGain * intensity)),
                cg(palette.causticB, min(0.28, 0.10 * chromaGain * intensity)),
                cg(palette.causticB, 0),
            ],
            locations: [0.0, 0.56, 1.0]
        )
    }
}
