import CoreGraphics
import Foundation

// Horizontal coverage in baseline coordinates. The light keeps its full height.
private func ramp(_ context: CGContext, _ rect: CGRect, _ weight: (CGFloat) -> Double) {
    guard !rect.isEmpty else { context.clip(to: .zero); return }
    let count = min(1024, max(64, Int(ceil(rect.width * 3))))
    let bytes: [UInt8] = (0..<count).map {
        let t = (CGFloat($0) + 0.5) / CGFloat(count)
        let x = rect.minX + t * rect.width
        return UInt8((min(1, max(0, weight(x))) * 255).rounded())
    }
    if let mask = LyricInkTexture.coverageMask(bytes, width: count, height: 1) {
        context.clip(to: rect, mask: mask)
    }
}

// Three shared ramps slide with the singer. They cover the entire pending
// line at the normal panel widths. Longer custom lines fall back to sampling.
private enum FocusCoverage {
    static let reach: CGFloat = 48
    static func weight(_ plane: LyricFocusTexture.Plane?, ahead: CGFloat, entry: Double?) -> Double {
        let soft = entry.map { 1 - lyricSmoothStep(($0 - 0.42) / 0.58) } ?? lyricSmoothStep(ahead / 0.33)
        let far = entry.map { 1 - lyricSmoothStep($0 / 0.58) } ?? lyricSmoothStep((ahead - 0.19) / 0.46)
        if plane == nil { return 1 - soft }
        return soft * (plane == .full ? far : 1 - far)
    }
    static let planes: [LyricFocusTexture.Plane?] = [nil, .half, .full]
    static let masks: [CGImage?] = planes.map { plane in
        let count = 2048
        let bytes: [UInt8] = (0..<count).map { i in
            let ahead = (CGFloat(i) + 0.5) * (reach + 1) / CGFloat(count) - 1
            return UInt8((255 * weight(plane, ahead: ahead, entry: nil)).rounded())
        }
        return LyricInkTexture.coverageMask(bytes, width: count, height: 1)
    }
}

extension LyricInkFrame {
    private var direction: CGFloat {
        guard let first = slices.first(where: { $0.width > 0 }) else { return 1 }
        return first.right < first.left ? -1 : 1
    }

    private func xRange(_ a: CGFloat, _ b: CGFloat) -> CGRect {
        let size = line.pointSize
        return CGRect(x: min(a,b), y: -size * 1.5, width: abs(a-b), height: size * 4)
    }

    // The native foreground and its shadow own every sung pixel. Soft masks
    // are combined separately, on the pending side only, with no duplicate shadow.
    func drawFocus(in context: CGContext, color: CGColor, clips: [CGRect]?, applyShadow: () -> Void) -> Bool {
        guard compact, let level = options.focusLevel, line.line != nil, opacity > 0, let span, !span.isEmpty else { return false }
        let em = line.pointSize, sign = direction
        let head: CGFloat
        let entry: Double
        if let position, let first = slices.first, let last = slices.last {
            guard position < last.time + last.duration else { return false }
            if position < first.time {
                head = first.left - sign * em
            } else {
                let word = slices.last { $0.time <= position } ?? first
                head = word.left + (word.right - word.left) * word.fraction(at: position)
            }
            entry = 0
        } else if whole, options.motion, let cue = options.cue, !cue.timed, cue.elapsed < 0.66 {
            head = 0
            entry = (cue.elapsed - 0.05) / 0.61
        } else { return false }

        let bounds = xRange(span.lowerBound - em, span.upperBound + em)
        context.saveGState()
        defer { context.restoreGState() }
        context.clip(to: bounds)
        if let clips, !clips.isEmpty {
            // Use the actual advances, including RTL and discontinuous slices.
            let path = CGMutablePath()
            path.addRect(bounds)
            var joined: [CGRect] = []
            for rect in clips.sorted(by: { $0.minX < $1.minX }) where rect.width > 0 {
                if let last = joined.last, rect.minX <= last.maxX {
                    joined[joined.count - 1] = last.union(rect)
                } else { joined.append(rect) }
            }
            path.addRects(joined)
            context.addPath(path)
            context.clip(using: .evenOdd)
        }
        context.beginTransparencyLayer(auxiliaryInfo: nil)
        defer { context.endTransparencyLayer() }
        context.setBlendMode(.plusLighter)
        for (index, plane) in FocusCoverage.planes.enumerated() {
            context.saveGState()
            defer { context.restoreGState() }
            if whole {
                let gain = FocusCoverage.weight(plane, ahead: 0, entry: entry)
                guard gain > 0 else { continue }
                context.setAlpha(gain)
            } else if sign > 0, bounds.maxX - head <= FocusCoverage.reach * em,
                      let mask = FocusCoverage.masks[index] {
                context.clip(to: xRange(head - em, head + FocusCoverage.reach * em), mask: mask)
            } else {
                ramp(context, bounds) { x in
                    FocusCoverage.weight(plane, ahead: (x - head) * sign / em, entry: nil)
                }
            }
            if let plane {
                for pose in poses {
                    let box = pose.group.rect
                    if !whole {
                        let ahead = (box.midX - head) * sign
                        let margin = box.width / 2 + 0.25 * em
                        if ahead < -margin || (plane == .half && ahead > margin + 0.65 * em) { continue }
                    }
                    context.saveGState()
                    pose.transform(context)
                    pose.group.drawFocused(plane, in: context, size: em, color: color, level: level)
                    context.restoreGState()
                }
            } else {
                if whole { applyShadow() }
                context.setFillColor(color)
                text(in: context)
            }
        }
        return true
    }
}

// A musical rest splits the travelling light only. Time boundaries within a
// continuous phrase share one frontier, even at a space or inside a long note.
struct LyricLightSpan {
    let words: ArraySlice<LyricWordSlice>
    let start, end: Double
    let origin, limit: CGFloat
    let final: Bool

    // Space can have width without a singing duration. Give that advance
    // a short bridge so the light does not teleport between adjacent words.
    private struct Anchor {
        let time: Double
        let x: CGFloat
    }
    private let anchors: [Anchor]

    init(words: ArraySlice<LyricWordSlice>, start: Double, end: Double, origin: CGFloat, limit: CGFloat, final: Bool) {
        self.words = words
        self.start = start
        self.end = end
        self.origin = origin
        self.limit = limit
        self.final = final
        var track = [Anchor(time: start, x: origin)]
        for word in words where word.duration > 0 {
            let previous = track[track.count-1]
            if abs(word.left-previous.x) > 0.01 {
                let bridge = previous.time + 0.5 * max(0.01, word.time-previous.time)
                track.append(Anchor(time: bridge, x: word.left))
            }
            let time = max(track[track.count-1].time + 0.001, word.time + word.duration)
            track.append(Anchor(time: time, x: word.right))
        }
        anchors = track
    }

    static func split(_ slices: [LyricWordSlice]) -> [Self] {
        var result: [Self] = []
        var first = 0
        for i in slices.indices {
            let a = slices[first], b = slices[i]
            let final = i + 1 == slices.count
            let end = b.time + b.duration
            guard final || slices[i+1].time - end > 0.050001 else { continue }
            result.append(Self(words: slices[first...i], start: a.time, end: end,
                               origin: a.left, limit: b.right, final: final))
            first = i + 1
        }
        return result
    }

    func front(_ time: Double) -> CGFloat {
        for w in words where time < w.time + w.duration {
            return w.left + (w.right - w.left) * w.fraction(at: time)
        }
        return limit
    }

    // This curve drives only the light. The Core Text foreground keeps its
    // original syllable marks and timestamps.
    func ribbonFront(_ now: Double) -> CGFloat {
        guard now > start else { return origin }
        for i in 1..<anchors.count where now <= anchors[i].time {
            let a = anchors[i-1], b = anchors[i]
            let u = (now-a.time)/(b.time-a.time)
            return a.x + (b.x-a.x) * (0.72*u + 0.28*lyricSmoothStep(u))
        }
        return limit
    }

    func smoothFront(_ now: Double) -> (x: CGFloat, speed: CGFloat) {
        let weights = [0.055, 0.115, 0.195, 0.270, 0.195, 0.115, 0.055]
        var value = 0.0
        for (i, weight) in weights.enumerated() {
            value += weight * ribbonFront(now + Double(i - 3) * 0.07)
        }
        let speed = abs(ribbonFront(now+0.06) - ribbonFront(now-0.06)) / 0.12
        let average = abs(limit-origin) / max(0.001,end-start)
        return (value, min(1, 0.68*speed/max(1,average)))
    }
}

extension LyricInkFrame {
    typealias Pigment = SIMD3<Double>

    private func paint(_ rgb: Pigment, _ alpha: Double) -> CGColor {
        CGColor(srgbRed: rgb.x, green: rgb.y, blue: rgb.z, alpha: alpha)
    }

    private var referenceScale: CGFloat { line.pointSize / (compact ? 13 : 26) }

    private func silhouettes(in context: CGContext, plane: LyricInkTexture.Plane, offset: CGSize,
                             color: CGColor, sources: ClosedRange<Double>? = nil) {
        // SwiftUI can record only part of a Canvas in the current clip.
        // Do not use that transient clip to discard letters from later tiles.
        for pose in poses {
            if let sources, let start = pose.group.timing?.start ?? pose.group.slice?.time,
               !sources.contains(start) { continue }
            guard let mask = pose.group.stencil(size: line.pointSize, daylight: true) else { continue }
            context.saveGState()
            context.translateBy(x: offset.width, y: offset.height)
            pose.transform(context)
            mask.draw(plane, in: context, compact: compact, color: color)
            context.restoreGState()
        }
    }

    // Use the same 13 pt water grid as the compact view. Backing coordinates
    // stay fixed for the life of a fragment, even as the head changes width.
    private func water(in context: CGContext, light: LyricDaylight, span: ClosedRange<CGFloat>,
                       center: CGPoint, radius: CGFloat, intensity: Double, time: Double,
                       start: Double, ribbon: (CGContext) -> Void) -> Bool {
        let unit = line.pointSize / 13
        guard unit > 0 else { return false }
        let margin = LightAEDTuning.recommendedHorizontalOutset(pointSize: line.pointSize, compact: false)
        let left = floor((span.lowerBound - margin) / unit)
        let width = ceil((span.upperBound + margin) / unit) - left
        let size = CGSize(width: width, height: 44)
        guard width > 0, width <= 2048 else { return false }
        return line.withExpandedPigment(size: size, phrase: start) { layer in
            // Project the two album motions onto this row without painting
            // a second copy of the background, which lives behind the Canvas.
            let speed = options.motion ? (light.mist?.rate ?? 1) : 0
            let phase = (light.mist?.phaseAtZero ?? 0) + time * speed
            let content = max(1, (span.upperBound - span.lowerBound) / unit)
            let x0 = span.lowerBound / unit - left
            func centers(_ t: Double) -> LyricHalo.Centers {
                let v = LyricMist.centers(at: t)
                return SIMD4((x0 + v.x * content) / width, (1 - v.y) * size.height,
                             (x0 + v.z * content) / width, (1 - v.w) * size.height)
            }
            let now = centers(phase)
            layer.begin(halo: now, dye: light.pigment, velocity: (centers(phase + speed / 120) - now) * 120)
            let paper = layer.paper
            paper.saveGState()
            paper.translateBy(x: -left, y: 18)
            paper.scaleBy(x: 1 / unit, y: 1 / unit)
            layer.deposit(in: paper, center: center, radius: radius, intensity: intensity,
                          time: time, cue: options.cue?.start, start: start, line: line,
                          visibility: 1, ribbon: ribbon, protectInk: nil)
            paper.restoreGState()
            context.saveGState()
            defer { context.restoreGState() }
            context.scaleBy(x: unit, y: unit)
            context.translateBy(x: left, y: -18)
            return layer.present(in: context)
        }
    }

    private func summer(in context: CGContext, start: CGFloat, head: CGFloat, sign: CGFloat,
                        neutral: Bool, existingShadow: Double, age: Double, over: Double) {
        let scale = referenceScale
        // The rim moves only at the reading edge. Across a real rest hold the
        // edge in place. A line-timed lyric lights up together, with no sweep.
        let entry = whole ? lyricSmoothStep((age - 0.06) / (SummerNoon.entryEnd - 0.06)) : 1
        let duration = whole ? 0.58 : LightAEDTuning.postPhraseDriftDuration
        let fade = pow(1 - min(1, max(0, over) / duration), 1.75)
        let rim = SummerNoon.rimAlpha(compact: compact) * opacity * entry * fade
        if rim > 0.004 {
            context.saveGState()
            if !whole {
                let tail = SummerNoon.tail(compact: compact) * scale
                ramp(context, xRange(head - sign * tail, head + sign * 1.5 * scale)) { x in
                    SummerNoon.rimWeight(behind: (head - x) * sign / scale, compact: compact)
                }
            }
            let sun = neutral ? Pigment(242, 206, 114) : Pigment(255, 206, 82)
            let lift = SummerNoon.lift(compact: compact) * scale
            silhouettes(in: context, plane: .sunRim, offset: CGSize(width: 0, height: lift),
                        color: paint(sun / 255, rim))
            context.restoreGState()
        }

        // The short, vertical shadow belongs to all the sung ink, including
        // the last word while its warm rim disperses. Leave descenders free.
        let alpha = SummerNoon.shadowAlpha(compact: compact, existing: existingShadow)
        let drop = SummerNoon.drop(compact: compact) * scale
        context.saveGState()
        if !whole {
            let em = line.pointSize
            ramp(context, xRange(start - sign * em, head)) { x in
                lyricSmoothStep((head - x) * sign / (0.105 * em))
            }
        }
        silhouettes(in: context, plane: .zenithShadow, offset: CGSize(width: 0, height: -drop),
                    color: paint(Pigment(18, 36, 68) / 255, alpha * opacity))
        context.restoreGState()
    }

    func drawDaylight(in context: CGContext, light: LyricDaylight, ink: CGColor,
                      retiring: Bool = false, caustic: CompactPigment.Pass = .standard,
                      existingShadow: Double = 0) {
        guard options.glow != nil || options.dispersion != nil, let span else { return }
        let em = line.pointSize, sign = direction
        let palette = LightCrystalPrismPalette(primary: light.primary, secondary: light.secondary, compact: compact)
        let rgb = LyricDaylight.rgb(ink) ?? .zero
        let cue = options.motion ? options.cue : nil
        let clock = cue?.time ?? position ?? 0
        let release = cue?.release ?? .infinity
        let reading = min(position ?? clock, release)
        let first = sign > 0 ? span.lowerBound : span.upperBound
        let last = sign > 0 ? span.upperBound : span.lowerBound
        let parts = whole ? [LyricLightSpan(words: [], start: cue?.start ?? -1, end: release, origin: first, limit: last, final: true)]
                          : phrases
        let current = parts.last { $0.start <= reading }
        let cast = light.projection(ink: rgb, compact: compact, neutral: palette.isNeutral)
        let drift = LightAEDTuning.postPhraseDriftDuration
        let inkPass = !caustic.collecting
        // A whole-line cue can use translucent ink. Punch out its native
        // silhouette so no backlight shows through the face of the letters.
        if whole && inkPass {
            context.saveGState()
            context.beginTransparencyLayer(auxiliaryInfo: nil)
        }
        defer {
            if whole && inkPass {
                context.setBlendMode(.destinationOut)
                context.setFillColor(gray: 0, alpha: 1)
                text(in: context)
                context.endTransparencyLayer()
                context.restoreGState()
            }
        }

        // Both projections accumulate in one continuous, stable footprint.
        // A rest holds the existing shadow and never opens a seam inside it.
        if inkPass, !retiring, opacity > 0, let part = current {
            let head = whole ? last : part.front(reading)
            let start = parts.first?.origin ?? first
            let enter = whole ? lyricSmoothStep((reading - part.start)/0.36) : 1
            let after = part.final ? lyricSmoothStep((clock-min(part.end,release))/drift) : 0
            let gain = opacity * enter * (1-after)
            if (head - start) * sign > 0 {
                if options.glow == .codex, gain > 0 {
                    let projected = line.projectedInk(compact: compact)
                    projected.draw(in: context, from: start, to: head, sign: sign, tint: cast,
                                   palette: palette, time: options.motion ? clock : 0, opacity: (compact ? 0.195 : 0.177) * gain)
                }
                if options.dispersion == .codex {
                    summer(in: context, start: start, head: head, sign: sign,
                           neutral: palette.isNeutral, existingShadow: existingShadow,
                           age: reading - part.start, over: part.final ? clock - min(part.end, release) : 0)
                }
            }
        }
        guard !options.suppressGlare, options.hasTrailingLight else { return }
        // Countdown dots have no CTLine. A compact intro title has no lyric cue.
        // An expanded lyric can still be timed with its animation clock disabled.
        let sustain = !whole && options.dispersion == .antigravity && line.line != nil &&
            (!compact || options.cue != nil)
        let scale = referenceScale
        for part in parts {
            let age = reading - part.start
            let lead = !whole && part.words.startIndex == 0 ? 0.05 : 0
            guard age >= -lead else { continue }
            let over = max(0, clock - min(part.end, release))
            let duration = whole ? 0.58 : (part.final ? drift : 0.16)
            let holdsInk = sustain && current?.words.startIndex == part.words.startIndex
            guard over < duration || holdsInk else { continue }
            let tail = min(1, over / duration)
            let fade = pow(1-tail, 1.75) * (clock >= release ? 1 : opacity)
            let entry = whole ? lyricSmoothStep((age-0.06)/0.50) : easeOut((age+lead)/0.42)
            let elapsed = whole && release.isFinite ? release-part.start : 3.28
            let sweep = cue == nil ? 0.5 : lyricSmoothStep((age-0.06)/max(0.01,elapsed-0.08))
            let ribbon = whole ? first + (last-first)*sweep : part.ribbonFront(reading)
            let motion = whole ? (x: ribbon, speed: 0.0) : part.smoothFront(reading)
            if options.glow == .antigravity, caustic.drawsRibbon, entry * fade > 0.008 {
                let travel = part.final ? easeOut(tail) : 0
                let shift = ((compact ? 17.0 : 34.0) * travel) * scale
                let center: CGFloat
                if whole {
                    center = first + (last-first) * (0.08 + 0.84*sweep) + sign * shift * 0.45
                } else {
                    let glide = (compact ? 6.0 : 12.0) * (1-entry)
                    center = motion.x + sign * (shift - ((compact ? 8 : 16) + glide) * scale)
                }
                let rx = compact ? LightAEDTuning.compactBaseRadiusX : LightAEDTuning.expandedBaseRadiusX
                let ry = compact ? LightAEDTuning.compactBaseRadiusY : LightAEDTuning.expandedBaseRadiusY
                let stretch = whole ? LightAEDTuning.lineModeRadiusScale * 1.12 : 1 + 0.14 * motion.speed
                let radiusX = rx * scale * (0.54 + 0.46 * entry) * stretch * (1 + 0.32 * travel)
                let radiusY = ry * scale * (0.82 + 0.18 * entry) * (1 - 0.22 * travel)

                // No horizontal clip. The lab's vertical fade is applied to
                // the complete ribbon after compositing all five lobes.
                // The lab's vein phase is measured in the full scene rather
                // than from the beginning of the first text run.
                let phaseX = compact ? 101 + (center - (first + last)/2)/scale : 28 + center/scale
                let strength = compact ? LightAEDTuning.compactCausticStrength : LightAEDTuning.expandedCausticStrength
                let point = CGPoint(x: center, y: em * 0.34)
                let intensity = strength * entry * fade
                func ribbon(in target: CGContext) {
                    CausticRibbonDrawer.draw(in: target, center: point, radiusX: radiusX, radiusY: radiusY,
                                             palette: palette, intensity: intensity, compact: compact, scale: scale,
                                             clockSeconds: cue?.time ?? reading, phaseX: phaseX, lineMode: whole)
                }
                if case let .background(pigment, visibility) = caustic {
                    pigment.deposit(in: context, center: point, radius: radiusX, intensity: intensity,
                                    time: clock, cue: options.cue?.start, start: part.start,
                                    line: line, visibility: visibility, ribbon: ribbon,
                                    protectInk: whole ? { text(in: $0) } : nil)
                } else if compact || !water(in: context, light: light, span: span, center: point,
                                             radius: radiusX, intensity: intensity, time: clock,
                                             start: part.start, ribbon: ribbon) {
                    ribbon(in: context)
                }
            }
            let drawsPrism = sustain ? holdsInk : entry * fade > 0.008
            if inkPass, options.dispersion == .antigravity, drawsPrism {
                // Only a change of focus releases ink already reached. A rest
                // within this line just settles the moving crest into the field.
                let exposure: Double
                if holdsInk {
                    exposure = clock >= release ? pow(max(0, 1 - (clock-release)/drift), 1.75) : opacity
                } else {
                    exposure = fade
                }
                guard exposure > 0 else { continue }
                context.saveGState()
                defer { context.restoreGState() }
                if whole {
                    let reach = max(1, abs(last-first)*0.56)
                    ramp(context, xRange(first - sign*em, last + sign*em)) { x in
                        let distance = abs(x-ribbon) / reach
                        return distance < 1 ? 1 - 0.78*distance : max(0.14, 0.22 - 0.06*(distance-1))
                    }
                } else {
                    let head = holdsInk ? part.front(reading) : ribbon
                    if holdsInk && (head - first) * sign <= 0 { continue }
                    let anchor = motion.x * 0.45 + head * 0.55
                    let tailWidth = (compact ? 62.0 : 132.0) * scale * (1 + 0.35 * tail)
                    let peak = (compact ? 8.0 : 16.0) * scale
                    let tip = (compact ? 1.5 : 2.0) * scale
                    let back = (head-anchor) * sign
                    let end = max(peak + 0.02, back + tailWidth)
                    let mid = min(end-0.01, max(peak+0.01, back + 0.44*tailWidth))
                    let origin = holdsInk ? first - sign*em : head - sign*end
                    let crest = 1 - lyricSmoothStep(over / 0.16)
                    ramp(context, xRange(origin, head + sign*tip)) { x in
                        let distance = (head-x)*sign
                        let weight: Double
                        if distance > mid { weight = 0.50 * (end-distance) / (end-mid) }
                        else if distance > peak { weight = 0.5 + 0.5 * (mid-distance) / (mid-peak) }
                        else if distance > 0.5*scale { weight = 1 - 0.16*(peak-distance)/(peak-0.5*scale) }
                        else { weight = 0.84 * (distance+tip)/(tip+0.5*scale) }
                        guard holdsInk else { return weight }
                        let front = min(1, (distance+tip)/(tip+0.5*scale))
                        // Keep the established 60% peak and colour pair. An old
                        // phrase never lights a second time when the next begins.
                        let onset = part.words.startIndex == 0 ? 1 : lyricSmoothStep((x-part.origin)*sign/peak)
                        let held = LightAEDTuning.sungPrismFraction
                        return held * front + (1-held) * max(0, weight) * crest * onset
                    }
                }
                let shift = compact ? LightAEDTuning.compactPrismShift : LightAEDTuning.expandedPrismShift
                let strength = LightAEDTuning.defaultPrismStrength * (compact ? 0.74 : 0.78)
                let level = strength * exposure * (whole ? entry : 1)
                let sources = whole ? nil : (holdsInk ? -.infinity : part.start)...max(part.start, min(reading, part.end))
                for side: CGFloat in [-1, 1] {
                    let offset = CGSize(width: side * shift.width * scale, height: -side * shift.height * scale)
                    silhouettes(in: context, plane: .prism, offset: offset,
                                color: paint(side < 0 ? palette.prism1 : palette.prism2, level), sources: sources)
                }
            }
        }
    }

    private func easeOut(_ value: Double) -> Double {
        let t = 1 - min(1,max(0,value))
        return 1 - t*t*t
    }
}
