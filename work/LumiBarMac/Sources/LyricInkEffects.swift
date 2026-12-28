import AppKit
import CoreText

/// Transient light for the SDR pass. Album pigment and the user's lyric ink
/// are deliberately independent, including when cover tinting is turned off.
struct LyricDaylight: Equatable, Sendable {
    typealias RGB = SIMD3<Double>
    private static let space = CGColorSpace(name: CGColorSpace.sRGB)!
    static let sky = RGB(0.23, 0.51, 0.96)
    let caustic: RGB
    private let hasAlbumColor: Bool
    var albumInk: RGB? { hasAlbumColor ? caustic : nil }

    private static func rgb(_ color: CGColor) -> RGB? {
        guard let c = color.converted(to: space, intent: .relativeColorimetric, options: nil)?.components,
              c.count == 4, c[3] > 0 else { return nil }
        return RGB(c[0], c[1], c[2])
    }

    init(cover: CGColor? = nil, useAlbumInk: Bool = true) {
        guard let color = cover.flatMap(Self.rgb), color.max() - color.min() > 0.025 else {
            caustic = Self.sky
            hasAlbumColor = false
            return
        }
        hasAlbumColor = useAlbumInk
        // Keep the hue of a dark or pale cover, with enough chroma on glass.
        let hue = (color - color.min()) / (color.max() - color.min())
        let floor = min(0.35, max(0.13, color.min()))
        let sun = floor + hue * (max(0.86, color.max()) - floor)
        let luma = 0.2126 * sun.x + 0.7152 * sun.y + 0.0722 * sun.z
        caustic = sun * min(1, 0.78 / luma)
    }

    struct Pigment: Equatable {
        let shade: RGB
        let body: RGB
        let light: RGB
        let prismTint: RGB?
        let compactInk: RGB?
        let pearlGain: Double

        init(ink: CGColor, compact: Bool, watercolor: Bool = true, album: RGB? = nil) {
            guard let color = compact ? LyricDaylight.rgb(ink) : album, color.max() - color.min() > 0.015 else {
                shade = RGB(27, 33, 78) / 255
                body = RGB(9, 105, 143) / 255
                light = RGB(28, 157, 174) / 255
                prismTint = nil
                compactInk = nil
                pearlGain = 1
                return
            }
            // Never use the cover hue to recolor the prism or the small lettering.
            compactInk = compact ? color : nil
            func linear(_ x: Double) -> Double { x <= 0.04045 ? x / 12.92 : pow((x + 0.055) / 1.055, 2.4) }
            let r = linear(color.x), g = linear(color.y), b = linear(color.z)
            let l = cbrt(0.412221471*r + 0.536332536*g + 0.051445993*b)
            let m = cbrt(0.211903498*r + 0.680699545*g + 0.107396957*b)
            let s = cbrt(0.088302462*r + 0.281718838*g + 0.629978701*b)
            let level = 0.210454255*l + 0.793617785*m - 0.004072047*s
            // Keep a trace of the glaze even on very pale lettering.
            pearlGain = compact ? 1 - 0.9 * lyricSmoothStep(level) : 1
            guard watercolor else {
                shade = color
                body = color
                light = color
                prismTint = nil
                return
            }
            // Watercolor uses one OKLCH hue. Reduce chroma at the sRGB
            // boundary instead of clipping one channel to white.
            let a = 1.977998495*l - 2.428592205*m + 0.450593710*s
            let y = 0.025904037*l + 0.782771766*m - 0.808675766*s
            let unit = SIMD2(a, y) / max(0.0001, hypot(a, y))
            func srgb(_ x: Double) -> Double { x <= 0.0031308 ? 12.92*x : 1.055*pow(x, 1/2.4) - 0.055 }
            func tint(_ target: Double, _ chroma: Double) -> RGB {
                // Expanded black lettering needs the same ink depth even on pale covers.
                let value = compact ? max(level, target) : target
                var amount = chroma
                for _ in 0..<42 {
                    let u = unit.x * amount, v = unit.y * amount
                    let v0 = value + 0.396337777*u + 0.215803757*v
                    let v1 = value - 0.105561346*u - 0.063854173*v
                    let v2 = value - 0.089484178*u - 1.291485548*v
                    let l = v0*v0*v0, m = v1*v1*v1, s = v2*v2*v2
                    let rgb = RGB(4.076741662*l - 3.307711592*m + 0.230969929*s,
                                  -1.268438005*l + 2.609757401*m - 0.341319397*s,
                                  -0.004196086*l - 0.703418615*m + 1.707614701*s)
                    if rgb.min() >= 0, rgb.max() <= 1 { return RGB(srgb(rgb.x), srgb(rgb.y), srgb(rgb.z)) }
                    amount *= compact ? 0.93 : 0.91
                }
                return compact ? color : RGB(repeating: srgb(value))
            }
            if !compact {
                shade = tint(0.254, 0.105)
                body = tint(0.452, 0.164)
                light = tint(0.656, 0.160)
                prismTint = nil
                return
            }
            shade = tint(0.448, 0.137)
            body = tint(0.582, 0.145)
            light = tint(0.781, 0.161)
            prismTint = tint(0.75, 0.17)
        }
    }
}

/// Timing and layout are shared by the small panel, the expanded Canvas and both EDR passes.
struct LyricInkOptions: Equatable {
    typealias Style = NotchLyricsOptions.InkStyle
    let dispersion: Style?
    let glow: Style?
    let lift: Style?
    let playing: Bool
    // Appearance is explicit. A custom dark lyric on dark glass is still night ink.
    let daylight: LyricDaylight?

    init(_ options: NotchLyricsOptions, motion: Bool, playing: Bool, daylight: LyricDaylight? = nil) {
        dispersion = options.usesLyricDispersion ? options.dispersionStyle : nil
        glow = options.usesWordGlow ? options.wordGlowStyle : nil
        lift = options.usesWordLift && motion ? options.wordLiftStyle : nil
        self.playing = playing
        self.daylight = daylight
    }
}

struct LyricWordSlice: Equatable {
    let range: NSRange
    let time: Double
    let duration: Double
    let left: CGFloat
    let right: CGFloat
    var width: CGFloat { abs(right - left) }

    static func make(_ words: [Lyric.Word], line: CTLine, range: NSRange, width: CGFloat) -> [Self] {
        var cursor = 0
        return words.compactMap { word in
            let length = word.text.utf16.count
            defer { cursor += length }
            let part = NSIntersectionRange(range, NSRange(location: cursor, length: length))
            guard part.length > 0, word.time.isFinite, word.duration.isFinite else { return nil }
            let perUnit = max(0, word.duration) / Double(length)
            func x(_ index: Int) -> CGFloat {
                min(width, max(0, CTLineGetOffsetForStringIndex(line, index, nil)))
            }
            return Self(range: part, time: word.time + perUnit * Double(part.location - cursor),
                        duration: perUnit * Double(part.length), left: x(part.location), right: x(NSMaxRange(part)))
        }
    }

    func fraction(at position: Double) -> Double {
        guard position >= time else { return 0 }
        return duration > 0 ? min(1, (position - time) / duration) : 1
    }

    func mark(at position: Double) -> ClosedRange<CGFloat> {
        let front = left + (right - left) * fraction(at: position)
        return min(left, front)...max(left, front)
    }

    func clip(at position: Double, y: CGFloat, height: CGFloat) -> CGRect? {
        let mark = mark(at: position)
        guard mark.upperBound > mark.lowerBound else { return nil }
        return CGRect(x: mark.lowerBound, y: y, width: mark.upperBound - mark.lowerBound, height: height)
    }
}

func lyricSmoothStep(_ t: Double) -> Double {
    let t = min(1, max(0, t))
    return t * t * (3 - 2 * t)
}

struct LyricGlyphTiming {
    let start: Double
    let end: Double
    var duration: Double { end - start }
    private var rise = 0.0, crest = 0.0, release = 0.0, land = 0.0
    private var dim = 0.0, extinction = 0.0

    init(start: Double, end: Double) {
        self.start = start
        self.end = end
    }

    // Heights overlap across a short word space. Only the original clock controls ink.
    mutating func connect(previous: Self?, next: Self?) {
        let previous = previous.flatMap { start - $0.end < 0.13 && $0.start < start ? $0 : nil }
        let next = next.flatMap { $0.start - end < 0.13 && end < $0.end ? $0 : nil }
        if let previous {
            let lead = min(0.240, 0.097 + 0.33 * previous.duration, 0.111 + 0.42 * duration)
            let join = (start + previous.end) / 2
            rise = join - lead
            crest = max(start, join + min(0.159, 0.44 * duration, 0.72 * lead))
        } else {
            rise = start
            crest = start + min(0.173, max(0.105, 0.49 * duration))
        }
        if let next {
            let tail = min(0.395, 0.185 + 0.39 * next.duration, max(0.18, 1.3 * next.duration))
            let join = (end + next.start) / 2
            release = max(crest, join - min(0.172, 0.39 * duration, 0.58 * tail))
            land = join + tail
            dim = max(end, next.start)
            let trail = LyricTextEffectConfig.quietGlint.glare
            extinction = dim + min(trail.maxTrailDecay, max(trail.minTrailDecay, 0.125 + 0.58 * next.duration))
        } else {
            release = max(crest, end - min(0.13, 0.28 * duration))
            land = end + 0.229
            dim = end
            extinction = end + LyricTextEffectConfig.quietGlint.glare.lineEndFade
        }
    }

    func elevation(_ t: Double) -> CGFloat {
        guard t > rise, t < land else { return 0 }
        return lyricSmoothStep((t - rise) / max(0.001, crest - rise))
            * (1 - lyricSmoothStep((t - release) / max(0.001, land - release)))
    }

    func growth(_ t: Double) -> CGFloat {
        lyricSmoothStep((t - start) / max(0.001, min(0.105, 0.36 * duration)))
    }

    func light(_ t: Double) -> CGFloat {
        guard t > start, t < extinction else { return 0 }
        return lyricSmoothStep((t - start) / min(0.055, duration * 0.35))
            * (1 - lyricSmoothStep((t - dim) / (extinction - dim)))
    }
}

final class LyricInkLine {
    let line: CTLine?
    let pointSize: CGFloat
    private let text: String
    private let lock = NSLock()
    private var cached: (slices: [LyricWordSlice], groups: [Group])?

    init(_ line: CTLine, text: String, size: CGFloat) {
        self.line = line
        pointSize = size
        self.text = text
    }

    init(compactDots: Bool) {
        line = nil
        text = ""
        pointSize = compactDots ? 12.5 : 10
    }

    /// Keep original runs, advances and substitutions. Never reshape each letter in isolation.
    final class Group {
        let run: CTRun?
        let range: CFRange
        let index: Int
        let rect: CGRect
        let slice: LyricWordSlice?
        var timing: LyricGlyphTiming?
        // A song can have thousands of shaped clusters. Keep only a short working set.
        private final class Textures: @unchecked Sendable {
            let cache = NSCache<NSObject, LyricInkTexture>()
            init() {
                cache.countLimit = 128
                cache.totalCostLimit = 18 * 1024 * 1024
            }
        }
        private static let textures = Textures()
        private let key = NSObject()

        init(run: CTRun?, range: CFRange, index: Int, rect: CGRect, slice: LyricWordSlice?) {
            self.run = run
            self.range = range
            self.index = index
            self.rect = rect
            self.slice = slice
            guard let slice, slice.duration > 0, slice.width > 0, rect.width > 0 else { return }
            func time(_ x: CGFloat) -> Double {
                let u = (x - slice.left) / (slice.right - slice.left)
                return slice.time + min(1, max(0, u)) * slice.duration
            }
            let a = time(rect.minX), b = time(rect.maxX)
            if abs(b - a) > 0.0001 { timing = LyricGlyphTiming(start: min(a, b), end: max(a, b)) }
        }

        deinit {
            // A discarded shaping cannot reuse its private key. Do not keep
            // its light maps until an unrelated stroke evicts them.
            Self.textures.cache.removeObject(forKey: key)
        }

        func stencil(size: CGFloat, daylight: Bool = false) -> LyricInkTexture? {
            let cache = Self.textures.cache
            if let value = cache.object(forKey: key) { return value }
            guard let value = LyricInkTexture(group: self, pointSize: size) else { return nil }
            cache.setObject(value, forKey: key, cost: daylight ? value.daylightCost : value.cost)
            return value
        }

        func draw(in context: CGContext) {
            guard let run else { context.fillEllipse(in: rect); return }
            context.textPosition = .zero
            CTRunDraw(run, context, range)
        }
    }

    private var physics: LyricWavePhysics?
    private var previousTime: Double?
    private var wasPlaying = false
    private var backwards = false

    // Layout, the integrator and its clock are protected by the same lock.
    private func layout(_ slices: [LyricWordSlice]) -> [Group] {
        if let cached, cached.slices == slices { return cached.groups }
        let string = text as NSString
        var groups = [Group]()
        let runs = line.map { CTLineGetGlyphRuns($0) as! [CTRun] } ?? []
        if line == nil {
            groups = slices.map { slice in
                let rect = CGRect(x: slice.left, y: 0, width: slice.width, height: slice.width)
                return Group(run: nil, range: CFRange(), index: slice.range.location, rect: rect, slice: slice)
            }
        }
        for run in runs {
            let count = CTRunGetGlyphCount(run)
            guard count > 0 else { continue }
            let all = CFRange(location: 0, length: count)
            var indices = [CFIndex](repeating: 0, count: count)
            var positions = [CGPoint](repeating: .zero, count: count)
            var advances = [CGSize](repeating: .zero, count: count)
            CTRunGetStringIndices(run, all, &indices)
            CTRunGetPositions(run, all, &positions)
            CTRunGetAdvances(run, all, &advances)
            var i = 0
            while i < count {
                let index = indices[i]
                guard index >= 0, index < string.length else { i += 1; continue }
                let character = string.rangeOfComposedCharacterSequence(at: index)
                var j = i + 1
                while j < count && NSLocationInRange(indices[j], character) { j += 1 }
                let range = CFRange(location: i, length: j - i)
                let left = positions[i].x
                let right = positions[j - 1].x + advances[j - 1].width
                var ascent: CGFloat = 0, descent: CGFloat = 0
                _ = CTRunGetTypographicBounds(run, range, &ascent, &descent, nil)
                let rect = CGRect(x: min(left, right), y: -descent,
                                  width: abs(right - left), height: ascent + descent)
                let blank = string.substring(with: character).trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                if !blank {
                    let slice = slices.first { NSLocationInRange(index, $0.range) }
                    groups.append(Group(run: run, range: range, index: index, rect: rect, slice: slice))
                }
                i = j
            }
        }
        let timed = groups.filter { $0.timing != nil }.sorted { $0.index < $1.index }
        for (i, group) in timed.enumerated() {
            group.timing?.connect(previous: i > 0 ? timed[i - 1].timing : nil,
                                  next: i + 1 < timed.count ? timed[i + 1].timing : nil)
        }
        groups.sort { $0.index < $1.index }
        backwards = slices.first.map { $0.right < $0.left } ?? false
        let metrics = groups.compactMap { group -> LyricGlyphMetric? in
            guard let t = group.timing else { return nil }
            return LyricGlyphMetric(x0: backwards ? -group.rect.maxX : group.rect.minX,
                                    x1: backwards ? -group.rect.minX : group.rect.maxX,
                                    t0: t.start, t1: t.end, isHold: t.duration >= 0.42)
        }
        physics = metrics.isEmpty ? nil : LyricWavePhysics(metrics: metrics)
        previousTime = nil
        cached = (slices, groups)
        return groups
    }

    func frame(slices: [LyricWordSlice], position: Double?, options: LyricInkOptions,
               compact: Bool, opacity: CGFloat = 1) -> LyricInkFrame? {
        guard opacity > 0, options.dispersion != nil || (position != nil && (options.lift != nil || options.glow != nil)) else { return nil }
        if let position, slices.isEmpty || !position.isFinite { return nil }
        return lock.withLock {
            let groups = layout(position == nil ? [] : slices)
            var wave: [LyricGlyphPose] = []
            if let position, options.lift == .antigravity {
                let config = LyricTextEffectConfig.quietGlint.wordLift
                let delta = position - (previousTime ?? position)
                // Equal timestamps share the same pose, including the last
                // playing frame, pause, resume and the other brightness pass.
                if previousTime != position {
                    if (options.playing || wasPlaying) && delta > 0 && delta <= 0.12 {
                        physics?.step(time: position, deltaTime: delta, fontSize: pointSize, config: config)
                    } else {
                        physics?.snapToEquilibrium(time: position, fontSize: pointSize, config: config)
                    }
                }
                previousTime = position
                wasPlaying = options.playing
                wave = physics?.poses(fontSize: pointSize, config: config) ?? []
            } else {
                previousTime = nil
            }
            var index = 0
            let poses = groups.map { group -> LyricInkFrame.Pose in
                let pose = group.timing != nil && index < wave.count ? wave[index] : nil
                if group.timing != nil { index += 1 }
                return LyricInkFrame.Pose(group: group, time: position, size: pointSize, options: options,
                                          opacity: opacity, wave: pose, mirrored: backwards)
            }
            return LyricInkFrame(line: self, poses: poses, compact: compact, opacity: opacity,
                                 options: options, whole: position == nil)
        }
    }
}

struct LyricInkFrame {
    struct Pose {
        let group: LyricInkLine.Group
        let lift: CGFloat
        let zoom: CGFloat
        let angle: CGFloat
        let energy: CGFloat
        let edgeExposure: CGFloat
        let glow: CGFloat
        let front: CGFloat?
        let backwards: Bool

        init(group: LyricInkLine.Group, time: Double?, size: CGFloat, options: LyricInkOptions, opacity: CGFloat,
             wave: LyricGlyphPose?, mirrored: Bool) {
            self.group = group
            guard let time, let slice = group.slice, let timing = group.timing else {
                lift = 0; zoom = 1; angle = 0; energy = 0; edgeExposure = 1; glow = 0; front = nil; backwards = false
                return
            }
            let level = options.lift == .codex ? timing.elevation(time) * opacity : 0
            lift = wave.map { $0.offsetY * opacity } ?? size * (1.60 / 26) * level
            zoom = 1 + (wave.map { ($0.scale - 1) * opacity } ?? 0.042 * level * timing.growth(time))
            angle = (wave?.rotationRadians ?? 0) * opacity * (mirrored ? -1 : 1)
            glow = options.glow != nil ? timing.light(time) * opacity : 0
            backwards = slice.right < slice.left
            let x = slice.left + (slice.right - slice.left) * slice.fraction(at: time)
            // Compensate for the scale so the effect tracks the original ink clip.
            front = time >= timing.start && time < timing.end ? group.rect.midX + (x - group.rect.midX) / (zoom * cos(angle)) : nil
            let u = max(0, min(1, (time - timing.start) / timing.duration))
            // Dots and some glyphs have no side bearing. Feather the frontier
            // as it leaves the advance, while the broader light keeps its tail.
            let falloff = min(size / 40, group.rect.width * 0.12)
            edgeExposure = lyricSmoothStep((1 - u) * group.rect.width / max(0.001, falloff))
            energy = front == nil ? 0 : (0.45 + sin(u * .pi) * 0.55) * (timing.duration >= 0.42 ? 1.18 : 1)
        }

        func transform(_ context: CGContext) {
            guard lift > 0 else { return }
            let x = group.rect.midX, y = group.rect.midY
            context.translateBy(x: x, y: y + lift)
            if angle != 0 { context.rotate(by: angle) }
            context.scaleBy(x: zoom, y: zoom)
            context.translateBy(x: -x, y: -y)
        }
    }

    let line: LyricInkLine
    let poses: [Pose]
    let compact: Bool
    let opacity: CGFloat
    let options: LyricInkOptions
    let whole: Bool

    var width: CGFloat { compact ? (whole ? 3 : 4.5) : 6 }

    // The caller supplies a baseline-local, Y-up context for both SDR and EDR.
    func text(in context: CGContext) {
        if let ctLine = line.line, !poses.contains(where: { $0.lift > 0 }) {
            context.textPosition = .zero
            CTLineDraw(ctLine, context)
            return
        }
        var i = 0
        while i < poses.count {
            let pose = poses[i]
            // Keep untouched glyphs in their original Core Text run. Avoid
            // constructing a separate drawing state per stationary letter.
            if pose.lift == 0, let run = pose.group.run {
                var range = pose.group.range
                i += 1
                while i < poses.count, poses[i].lift == 0, poses[i].group.run === run {
                    let next = poses[i].group.range
                    if next.location == range.location + range.length {
                        range.length += next.length
                    } else if next.location + next.length == range.location {
                        range.location = next.location
                        range.length += next.length
                    } else { break }
                    i += 1
                }
                context.textPosition = .zero
                CTRunDraw(run, context, range)
            } else {
                context.saveGState()
                pose.transform(context)
                context.setShouldSubpixelPositionFonts(true)
                context.setShouldSubpixelQuantizeFonts(false)
                pose.group.draw(in: context)
                context.restoreGState()
                i += 1
            }
        }
    }

    func glow(in context: CGContext, color: CGColor) {
        for pose in poses where pose.glow > 0 {
            guard let mask = pose.group.stencil(size: line.pointSize) else { continue }
            context.saveGState()
            pose.transform(context)
            mask.glow(in: context, color: color, amount: pose.glow, front: pose.front, backwards: pose.backwards)
            if options.glow == .antigravity, let front = pose.front {
                // The emitter follows the lifted stroke, with its lens streak
                // remaining horizontal while the letter tilts underneath it.
                if pose.angle != 0 {
                    let y = pose.group.rect.midY
                    context.translateBy(x: front, y: y)
                    context.rotate(by: -pose.angle)
                    context.translateBy(x: -front, y: -y)
                }
                mask.glare(in: context, color: color, x: front, compact: compact,
                           energy: pose.energy * pose.glow * pose.edgeExposure)
            }
            context.restoreGState()
        }
    }

    func prism(in context: CGContext, color: CGColor) {
        guard let style = options.dispersion else { return }
        for pose in poses where whole || pose.front != nil {
            guard let mask = pose.group.stencil(size: line.pointSize) else { continue }
            context.saveGState()
            pose.transform(context)
            mask.prism(in: context, color: color, width: width, compact: compact,
                       opacity: opacity * pose.edgeExposure, front: pose.front, backwards: pose.backwards,
                       style: style, tilt: pose.angle)
            context.restoreGState()
        }
    }

    private func daylightLayers(_ light: LyricDaylight, ink: CGColor) -> [(Pose, LyricInkTexture.DayLayers)] {
        guard options.glow != nil || options.dispersion != nil else { return [] }
        let watercolor = options.glow == .codex || options.dispersion == .codex
        let palette = LyricDaylight.Pigment(ink: ink, compact: compact, watercolor: watercolor,
                                            album: options.glow == .codex && !whole ? light.albumInk : nil)
        return poses.compactMap { pose in
            let dispersion = whole || pose.front != nil ? options.dispersion : nil
            let glow = !whole && pose.glow > 0 ? options.glow : nil
            guard dispersion != nil || glow != nil,
                  let texture = pose.group.stencil(size: line.pointSize, daylight: true) else { return nil }
            let layers = texture.dayLayers(light: light, pigment: palette, pose: pose, compact: compact,
                                           glow: glow, dispersion: dispersion, width: width,
                                           whole: whole, opacity: opacity)
            return (pose, layers)
        }
    }
}

extension LyricInkFrame {
    /// All passes draw in the original, Y-up baseline coordinates. A nil base
    /// is the HDR highlight pass. A nil clip list denotes a whole-line cue.
    static func paint(in context: CGContext, line: CTLine?, frame: Self?, base: CGColor?, ink: CGColor,
                      clips: [CGRect]?, shadow: CGFloat = 0, compact: Bool = false, dots: [CGRect] = [],
                      textViewport: CGRect? = nil) {
        context.saveGState()
        defer { context.restoreGState() }
        context.textMatrix = .identity
        func draw(_ color: CGColor) {
            context.setFillColor(color)
            context.textPosition = .zero
            if let frame { frame.text(in: context) }
            else if let line { CTLineDraw(line, context) }
            else { for dot in dots { context.fillEllipse(in: dot) } }
        }
        // Only the ink scrolls inside a text viewport. Its light can travel
        // beyond the first and last visible letters, including next to notes.
        // All daylight surfaces use the same lifted masks as the native run.
        // Paint the colored light underneath, then shade only the sung face.
        let light = base == nil ? nil : frame?.options.daylight
        let passes = light.flatMap { frame?.daylightLayers($0, ink: ink) } ?? []
        if light != nil {
            for (pose, layers) in passes {
                context.saveGState()
                pose.transform(context)
                layers.under(in: context)
                context.restoreGState()
            }
        } else if base != nil {
            frame?.glow(in: context, color: ink)
        }
        if let textViewport { context.clip(to: textViewport) }
        if let base {
            context.saveGState()
            if shadow > 0 {
                context.setShadow(offset: CGSize(width: 0, height: -1), blur: (compact ? 4 : 5) * shadow,
                                  color: CGColor(gray: 0, alpha: (compact ? 0.48 : 0.42) * shadow))
            }
            draw(base)
            context.restoreGState()
        }
        if let clips {
            guard !clips.isEmpty else { return }
            // Apply the timing boundary once to both pigment layers. The
            // separately drawn glow remains free to fall off beyond the text.
            context.clip(to: clips)
        }
        if base == nil || clips != nil { draw(ink) }
        if light != nil {
            for (pose, layers) in passes {
                guard let face = layers.face else { continue }
                context.saveGState()
                pose.transform(context)
                context.draw(face, in: layers.bounds)
                context.restoreGState()
            }
        } else {
            frame?.prism(in: context, color: ink)
        }
    }
}
