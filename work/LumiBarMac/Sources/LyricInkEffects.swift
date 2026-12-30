import AppKit
import CoreText

/// Transient light for the SDR pass. Album pigment and the user's lyric ink
/// are deliberately independent, including when cover tinting is turned off.
struct LyricDaylight: Equatable, Sendable {
    typealias RGB = SIMD3<Double>
    private static let space = CGColorSpace(name: CGColorSpace.sRGB)!
    let primary: RGB
    let secondary: RGB
    var mist: LyricMist?

    static func rgb(_ color: CGColor) -> RGB? {
        guard let c = color.converted(to: space, intent: .relativeColorimetric, options: nil)?.components,
              c.count == 4, c[3] > 0 else { return nil }
        return RGB(c[0], c[1], c[2])
    }

    init(cover: CGColor? = nil, secondary: CGColor? = nil) {
        primary = cover.flatMap(Self.rgb) ?? RGB(repeating: 0.65)
        self.secondary = secondary.flatMap(Self.rgb) ?? primary
    }

    // Same hue and saturation boost as CoverPalette.vividColor.
    private var vivid: RGB {
        let hi = primary.max(), delta = hi - primary.min()
        return hi - (hi - primary) * min(1.33, hi / max(delta, 0.0001))
    }

    var pigment: RGB {
        let color = vivid
        let gray = color.x * 0.2126 + color.y * 0.7152 + color.z * 0.0722
        return gray + (color - gray) * (mist?.saturation ?? 1)
    }

    func projection(ink: RGB, compact: Bool, neutral: Bool) -> RGB {
        if neutral { return RGB(repeating: 82.0 / 255) }
        let base = compact ? ink : RGB(repeating: 98.0 / 255)
        return base + (vivid - base) * (compact ? 0.48 : 0.255)
    }
}

/// Unit coordinates of the two existing mist layers in the expanded window.
/// The lyric playhead advances a snapshot of their clock, also on pause/seek.
struct LyricMist: Equatable, Sendable {
    let phaseAtZero, rate, saturation: Double

    static func centers(at time: Double) -> SIMD4<Double> {
        let broad = time * 2 * .pi / 12
        let slow = time * 2 * .pi / 17
        return SIMD4(0.22 + sin(broad) * 0.29, 0.73 + cos(slow) * 0.06,
                     0.74 + sin(slow) * 0.23, 0.88 + sin(broad) * 0.05)
    }
}

/// Timing and layout are shared by the small panel, the expanded Canvas and both EDR passes.
struct LyricInkOptions: Equatable {
    typealias Style = NotchLyricsOptions.InkStyle
    let dispersion: Style?
    let glow: Style?
    let lift: Style?
    let focusLevel: NotchLyricsOptions.BlurLevel?
    var focusPull: Bool { focusLevel != nil }
    let playing: Bool
    let motion: Bool
    var cue: LyricLightCue?
    var suppressGlare = false
    private static let lineGlowRise = 0.36
    var hasTrailingLight: Bool {
        glow == .antigravity || (daylight != nil && dispersion == .antigravity)
    }
    var summerShadow: Bool { daylight != nil && dispersion == .codex }

    var needsLineClock: Bool {
        motion && (glow != nil || hasTrailingLight || focusPull || (daylight != nil && dispersion != nil))
    }

    func animatesLine(at elapsed: Double) -> Bool {
        let rise = summerShadow ? SummerNoon.entryEnd : Self.lineGlowRise
        return needsLineClock && (hasTrailingLight || elapsed < (focusPull ? 0.66 : rise))
    }

    // The host already fades the retiring row. Hold the entrance at the
    // handoff so even a very short line cannot grow brighter while leaving.
    var lineGlow: CGFloat {
        guard daylight == nil, glow == .codex else { return 0 }
        let level = 0.26
        guard motion, let cue else { return level }
        let age = min(cue.time, cue.release ?? cue.time) - cue.start
        return level * lyricSmoothStep(age / Self.lineGlowRise)
    }
    // Appearance is explicit. A custom dark lyric on dark glass is still night ink.
    let daylight: LyricDaylight?

    init(_ options: NotchLyricsOptions, motion: Bool, playing: Bool, daylight: LyricDaylight? = nil,
         compact: Bool = false) {
        dispersion = options.usesLyricDispersion ? options.dispersionStyle : nil
        glow = options.usesWordGlow ? options.wordGlowStyle : nil
        lift = options.usesWordLift && motion ? options.wordLiftStyle : nil
        // A legacy flat key can still supply compact defaults. Never use it
        // for the expanded canvas, even when distance blur is disabled.
        focusLevel = compact && options.usesFocusPull ? options.focusPullLevel : nil
        self.playing = playing
        self.motion = motion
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
    let inkBounds: CGRect
    var inkBottom: CGFloat { inkBounds.minY }
    let pointSize: CGFloat
    private let text: String
    private let lock = NSLock()
    private var cached: (slices: [LyricWordSlice], groups: [Group])?
    private var phrases: [LyricLightSpan] = []
    private var projection: LyricProjection?

    // A long song may keep hundreds of shaped lines alive. Bound the fluid
    // storage independently. Each live phrase owns its own history, including
    // a previous phrase still fading under the new one.
    private final class Pigments: @unchecked Sendable {
        let layers = NSCache<NSObject, CompactPigment>()
        init() {
            layers.countLimit = 4
            layers.totalCostLimit = 16 * 1024 * 1024
        }
    }
    private static let pigments = Pigments()
    private var pigmentKeys: [Double: NSObject] = [:]

    func withExpandedPigment(size: CGSize, phrase: Double, draw: (CompactPigment) -> Bool) -> Bool {
        lock.withLock {
            let key = pigmentKeys[phrase] ?? NSObject()
            pigmentKeys[phrase] = key
            let cache = Self.pigments.layers
            if let layer = cache.object(forKey: key), layer.size == size { return draw(layer) }
            guard let layer = CompactPigment(size: size, expanded: true) else { return false }
            cache.setObject(layer, forKey: key, cost: layer.paper.width * layer.paper.height * 52)
            return draw(layer)
        }
    }

    func projectedInk(compact: Bool) -> LyricProjection {
        lock.withLock {
            if let projection, projection.compact == compact { return projection }
            let value = LyricProjection(line: self, compact: compact)
            projection = value
            return value
        }
    }

    init(_ line: CTLine, text: String, size: CGFloat) {
        self.line = line
        inkBounds = CTLineGetBoundsWithOptions(line, .useGlyphPathBounds)
        pointSize = size
        self.text = text
    }

    init(compactDots: Bool) {
        line = nil
        inkBounds = .zero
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
            let focus = NSCache<NSObject, LyricFocusTexture>()
            init() {
                cache.countLimit = 128
                cache.totalCostLimit = 18 * 1024 * 1024
                focus.countLimit = 128
                focus.totalCostLimit = 2 * 1024 * 1024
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
            Self.textures.focus.removeObject(forKey: key)
        }

        func drawFocused(_ plane: LyricFocusTexture.Plane, in context: CGContext, size: CGFloat, color: CGColor,
                         level: NotchLyricsOptions.BlurLevel) {
            let cache = Self.textures.focus
            // A deferred AppKit context's CTM can be in points. Its full
            // device transform includes Retina scale and the clip's subpixel origin.
            let device = context.userSpaceToDeviceSpaceTransform
            guard let grid = LyricFocusTexture.Grid(rect: rect, size: size, transform: device) else {
                context.setFillColor(color)
                draw(in: context)
                return
            }
            let texture: LyricFocusTexture
            if let saved = cache.object(forKey: key), saved.grid == grid, saved.level == level, saved.color == color {
                texture = saved
            } else if let fresh = LyricFocusTexture(grid: grid, color: color, level: level, draw: draw(in:)) {
                cache.setObject(fresh, forKey: key, cost: fresh.cost)
                texture = fresh
            } else {
                context.setFillColor(color)
                draw(in: context)
                return
            }
            texture.draw(plane, in: context)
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
        pigmentKeys.removeAll(keepingCapacity: true)
        phrases = LyricLightSpan.split(slices)
        cached = (slices, groups)
        return groups
    }

    func frame(slices: [LyricWordSlice], position: Double?, options: LyricInkOptions,
               compact: Bool, opacity: CGFloat = 1) -> LyricInkFrame? {
        guard opacity > 0 || (options.hasTrailingLight && options.cue != nil),
              options.dispersion != nil || options.glow != nil ||
                (compact && options.focusPull && line != nil && (position != nil || options.cue != nil)) ||
                (position != nil && options.lift != nil) else { return nil }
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
            return LyricInkFrame(line: self, poses: poses, slices: slices, phrases: phrases,
                                 compact: compact, opacity: opacity,
                                 options: options, whole: position == nil, position: position)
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
                lift = 0; zoom = 1; angle = 0; energy = 0; edgeExposure = 1
                glow = time == nil ? opacity * options.lineGlow : 0
                front = nil; backwards = false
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
    let slices: [LyricWordSlice]
    let phrases: [LyricLightSpan]
    let compact: Bool
    let opacity: CGFloat
    let options: LyricInkOptions
    let whole: Bool
    let position: Double?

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
            context.restoreGState()
        }
        if options.glow == .antigravity && !options.suppressGlare { nightGlare(in: context, color: color) }
    }

    var span: ClosedRange<CGFloat>? {
        guard let first = poses.first else { return nil }
        var left = first.group.rect.minX, right = first.group.rect.maxX
        for pose in poses.dropFirst() {
            left = min(left, pose.group.rect.minX)
            right = max(right, pose.group.rect.maxX)
        }
        return left...right
    }

    func nightGlare(in context: CGContext, color: CGColor) {
        context.saveGState()
        defer { context.restoreGState() }
        let cue = options.motion ? options.cue : nil
        guard let position else {
            guard let span, let mask = poses.first?.group.stencil(size: line.pointSize) else { return }
            let envelope = cue?.lineEnvelope ?? (light: Double(opacity), expand: 1.0)
            let emitters = LineNightGlareLayout.emitters(
                centerX: (span.lowerBound + span.upperBound) / 2, totalWidth: span.upperBound - span.lowerBound,
                scale: line.pointSize / 26, compact: compact,
                level: LyricEffectsV2Tuning.lineNightGlareLevel * envelope.light, expandProgress: envelope.expand)
            for emitter in emitters {
                // Continuous across spaces. The glyph supplies the baseline and lens, not a density gate.
                mask.glare(in: context, color: color, x: emitter.centerX, compact: compact,
                           energy: emitter.weight, stretch: emitter.horizontalStretch)
            }
            return
        }

        // One lens per timed syllable, even for a many-letter word or a ligature.
        let release = LyricEffectsV2Tuning.wordLineEndRelease
        var previous: NSRange?
        for pose in poses {
            guard let slice = pose.group.slice, slice.range != previous, slice.width > 0,
                  slice.duration > 0 else { continue }
            previous = slice.range
            let end = slice.time + slice.duration
            let final = cue?.release.map { end >= $0 - 0.10 } ?? false
            guard let light = WordGlareEnvelope.evaluate(
                time: cue?.time ?? position, start: slice.time, end: end, left: slice.left, right: slice.right,
                afterglow: final ? release : LyricEffectsV2Tuning.wordAfterglowDuration),
                light.intensity > 0, position >= slice.time else { continue }
            let x = light.anchorX
            // Anchor spaces at the closest ink-bearing cluster. No extra flare
            // fires as the front crosses a letter boundary within the token.
            func distance(_ p: Pose) -> CGFloat {
                max(0, max(p.group.rect.minX - x, x - p.group.rect.maxX))
            }
            let anchor = poses.lazy.filter { $0.group.slice?.range == slice.range }
                .min { distance($0) < distance($1) } ?? pose
            guard let mask = anchor.group.stencil(size: line.pointSize) else { continue }
            let rect = anchor.group.rect
            let resting = min(rect.maxX, max(rect.minX, x))
            let strength = cue?.releaseGain(duration: release) ?? Double(opacity)
            context.saveGState()
            context.translateBy(x: 0, y: anchor.lift)
            mask.glare(in: context, color: color, x: resting, compact: compact,
                       energy: light.intensity * strength)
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

}

extension LyricInkFrame {
    // Never use the horizontal text viewport to crop the wings of a lens.
    static func clipLight(in context: CGContext, ceiling: CGFloat) {
        var rect = context.boundingBoxOfClipPath
        rect.size.height = max(0, min(rect.maxY, ceiling) - rect.minY)
        context.clip(to: rect)
    }

    /// All passes draw in the original, Y-up baseline coordinates. A nil base
    /// is the HDR highlight pass. A nil clip list denotes a whole-line cue.
    static func paint(in context: CGContext, line: CTLine?, frame: Self?, base: CGColor?, ink: CGColor,
                      clips: [CGRect]?, shadow: CGFloat = 0, compact: Bool = false, dots: [CGRect] = [],
                      textViewport: CGRect? = nil, lightCeiling: CGFloat? = nil,
                      focusAllowed: Bool = true, caustic: CompactPigment.Pass = .standard) {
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
        // Keep the entire daylight pass under the original Core Text ink.
        if let frame, let base {
            context.saveGState()
            if let lightCeiling { clipLight(in: context, ceiling: lightCeiling) }
            if let light = frame.options.daylight {
                // The canvas lab replaces its default shadow under sung ink.
                // Keep the user's independent text shadow and account for that
                // coverage in the short projection, without splitting the ink.
                let existing = (compact ? 0.48 : 0.42) * shadow * base.alpha
                frame.drawDaylight(in: context, light: light, ink: ink, caustic: caustic,
                                   existingShadow: existing)
            } else {
                frame.glow(in: context, color: ink)
            }
            context.restoreGState()
        }
        if caustic.collecting { return }
        if let textViewport { context.clip(to: textViewport) }
        if let base {
            context.saveGState()
            func applyShadow() {
                guard shadow > 0 else { return }
                context.setShadow(offset: CGSize(width: 0, height: -1), blur: (compact ? 4 : 5) * shadow,
                                  color: CGColor(gray: 0, alpha: (compact ? 0.48 : 0.42) * shadow))
            }
            let focused = focusAllowed && frame?.drawFocus(in: context, color: base, clips: clips, applyShadow: applyShadow) == true
            if !focused || clips?.isEmpty == false {
                if focused, let clips { context.clip(to: clips) }
                applyShadow()
                draw(base)
            }
            context.restoreGState()
        }
        // A progress rectangle has two vertical ends. Only the moving end
        // belongs to the prism. Let the native alpha outline define the other
        // end (especially the curved left edge of the countdown dots).
        let freePrism = frame?.options.daylight == nil && frame?.options.dispersion == .codex && clips != nil
        if clips?.isEmpty != true {
            context.saveGState()
            if let clips { context.clip(to: clips) }
            if base == nil || clips != nil { draw(ink) }
            if frame?.options.daylight == nil && !freePrism { frame?.prism(in: context, color: ink) }
            context.restoreGState()
            if freePrism { frame?.prism(in: context, color: ink) }
        }
    }
}
