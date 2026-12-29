import Foundation
import CoreGraphics

/// Relate a prepared lyric row to the same player clock used to select its
/// cue. Only the moving ink needs to be evaluated between model updates.
struct LyricFrameClock {
    private let track: Track
    private let sampledPosition: Double

    init?(track: Track, at date: Date, active: Bool = true) {
        guard active, track.playing, track.playbackRate > 0, track.playbackRate.isFinite else { return nil }
        let position = track.position(at: date)
        guard track.duration <= 0 || position < track.duration else { return nil }
        self.track = track
        sampledPosition = position
    }

    func elapsed(at date: Date) -> Double {
        max(0, track.position(at: date) - sampledPosition)
    }
}

struct LyricCountdown: Equatable {
    let nextIndex: Int
    let progress: Double
    let isIntro: Bool
    let start: Double
    let duration: Double

    var caption: String { isIntro ? "开场倒计时" : "间奏倒计时" }

    static func current(in lyrics: [Lyric], track: Track, position: Double, offset: Double,
                        acceptsManualText: Bool) -> Self? {
        guard let first = Lyric.firstVocal(in: lyrics, for: track, acceptsManualText: acceptsManualText) else { return nil }
        return current(in: lyrics, track: track, position: position, offset: offset, firstVocal: first)
    }

    static func current(in lyrics: [Lyric], track: Track, position: Double, offset: Double,
                        firstVocal first: (index: Int, time: Double)) -> Self? {
        guard position.isFinite, offset.isFinite else { return nil }
        let isIntro = position < first.time
        let nextIndex: Int
        let start: Double
        let end: Double
        if isIntro {
            nextIndex = first.index
            // On the shifted lyric clock, playback starts at the offset.
            start = offset
            end = first.time
        } else {
            let upcoming = lyrics.indices.dropFirst(first.index + 1).lazy.compactMap { index -> (index: Int, time: Double)? in
                let line = lyrics[index]
                let time = line.vocalStartTime
                guard time > position, line.isVocalLine else { return nil }
                return (index, time)
            }.first
            guard let upcoming, let previous = lyrics[first.index..<upcoming.index].last(where: \.isVocalLine) else { return nil }
            nextIndex = upcoming.index
            end = upcoming.time
            guard let transition = interludeStart(after: previous, before: end, offset: offset,
                                                   trackDuration: track.duration) else { return nil }
            start = transition
        }

        let length = end - start
        guard start <= position, position < end, length.isFinite,
              track.duration <= 0 || end - offset < track.duration else { return nil }
        return Self(nextIndex: nextIndex, progress: (position - start) / length, isIntro: isIntro, start: start, duration: length)
    }

    // The countdown and the outgoing row must agree on the exact instant the
    // last word ends. A line timestamp alone does not establish this.
    static func interludeStart(after previous: Lyric, before end: Double, offset: Double,
                               trackDuration: Double) -> Double? {
        guard end.isFinite, offset.isFinite, trackDuration <= 0 || end - offset < trackDuration else { return nil }
        let vocalEnd = previous.words.lazy.compactMap { word -> Double? in
            guard word.time.isFinite, word.duration.isFinite, word.duration > 0,
                  word.time >= max(0, previous.time - 0.3),
                  !word.text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return nil }
            let ending = word.time + word.duration
            return ending.isFinite ? ending : nil
        }.max()
        guard let vocalEnd, end - vocalEnd >= 4, offset < end else { return nil }
        return max(offset, vocalEnd)
    }
}

enum LyricCountdownDots {
    static let size = CGSize(width: 20, height: 4)

    static func draw(in context: CGContext, origin: CGPoint = .zero, scale: CGFloat = 1,
                     progress: Double, ink: CGColor, highlightOnly: Bool = false,
                     duration: Double = 3, layout: LyricInkLine? = nil, options: LyricInkOptions? = nil,
                     compact: Bool = false, lightCeiling: CGFloat? = nil) {
        guard scale > 0, progress.isFinite, duration > 0, duration.isFinite else { return }
        let time = min(1, max(0, progress)) * duration
        let part = duration / 3
        let slices = (0..<3).map { i in
            let left = CGFloat(i) * 8
            return LyricWordSlice(range: NSRange(location: i, length: 1), time: Double(i) * part,
                                  duration: part, left: left, right: left + size.height)
        }
        let layer = options.flatMap {
            layout?.frame(slices: slices, position: time, options: $0, compact: compact, opacity: ink.alpha)
        }
        let dotRects = slices.map { CGRect(x: $0.left, y: 0, width: $0.width, height: size.height) }
        let clips = slices.compactMap { $0.clip(at: time, y: -3, height: size.height + 6) }
        context.saveGState()
        context.translateBy(x: origin.x, y: origin.y)
        context.scaleBy(x: scale, y: scale)
        let base = highlightOnly ? nil : ink.copy(alpha: ink.alpha * 0.22) ?? ink
        LyricInkFrame.paint(in: context, line: nil, frame: layer, base: base, ink: ink, clips: clips,
                            compact: compact, dots: dotRects, lightCeiling: lightCeiling.map { ($0 - origin.y) / scale })
        context.restoreGState()
    }
}
