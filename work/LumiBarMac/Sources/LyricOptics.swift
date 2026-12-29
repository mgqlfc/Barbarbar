import CoreGraphics
import Foundation

// Antigravity 2.0, 2026-12-29. All times are on the playback timeline.
enum LyricEffectsV2Tuning {
    // MARK: 深色「夜航白光 2.0」
    /// 逐字模式：字尾独立余辉滞留时长（秒），解耦于唱速。
    static let wordAfterglowDuration: Double = 0.34
    /// 逐字模式：极短音节保底可见时长（秒），避免 80-150ms 快字闪现秒没。
    static let wordFastFlashFloor: Double = 0.26
    /// 逐字模式：起光柔和爬升时长（秒）。
    static let wordRiseDuration: Double = 0.050
    /// 逐字模式：整句切走时末尾字尾退场缓收时长（秒）。
    static let wordLineEndRelease: Double = max(0.40, wordAfterglowDuration * 1.25)

    /// 逐句模式：沿整句无缝铺展原版 `mask.glare` 的推荐档强度。
    static let lineNightGlareLevel: Double = 0.74
    /// 逐句模式：随原有活跃句进入/滚入渐进浮现时长（秒）。
    static let lineEnterFadeDuration: Double = 0.50
    /// 逐句模式：随原有活跃句退场/滚离渐消失时长（秒）。
    static let lineExitFadeDuration: Double = 0.50
}

/// 逐字「夜航白光 2.0」独立余辉包络与字尾锚点计算。
struct WordGlareEnvelope: Sendable {
    let intensity: Double
    let anchorX: CGFloat

    static func evaluate(
        time: Double,
        start: Double,
        end: Double,
        left: CGFloat,
        right: CGFloat,
        afterglow: Double = LyricEffectsV2Tuning.wordAfterglowDuration,
        fastFloor: Double = LyricEffectsV2Tuning.wordFastFlashFloor
    ) -> WordGlareEnvelope? {
        guard time >= start else { return nil }
        let duration = max(0.001, end - start)
        let tailStart = max(end, start + min(fastFloor * 0.34, duration))
        let endAt = max(end + afterglow, start + fastFloor)
        guard time <= endAt else { return nil }

        let rise = lyricSmoothStep((time - start) / LyricEffectsV2Tuning.wordRiseDuration)
        let decay: Double
        if time > tailStart {
            let p = min(1.0, max(0.0, (time - tailStart) / max(0.06, endAt - tailStart)))
            // 丝绒回落曲线：峰值后略作停驻再柔和化开。
            decay = (1.0 - lyricSmoothStep(p)) * 0.62 + pow(1.0 - p, 2.0) * 0.38
        } else {
            decay = 1.0
        }

        let u = min(1.0, max(0.0, (time - start) / duration))
        let energy = (0.60 + 0.40 * sin(u * .pi)) * (duration < 0.14 ? 1.08 : 1.0)

        let width = abs(right - left)
        let direction: CGFloat = right >= left ? 1.0 : -1.0
        // Approach the resting point continuously, including RTL words.
        let inset = min(width * 0.15, 2.5)
        let anchorX = left + (right - left) * u - direction * inset * lyricSmoothStep((u - 0.8) / 0.2)
        return WordGlareEnvelope(intensity: rise * decay * energy * 0.90, anchorX: anchorX)
    }
}

/// 逐句「夜航白光 2.0」：沿整句平铺交叠复用原版 `mask.glare`（严禁新造 1px 白线拉丝）。
struct LineNightGlareEmitter: Sendable {
    let centerX: CGFloat
    let horizontalStretch: CGFloat
    let weight: Double
}

enum LineNightGlareLayout {
    /// 生成无缝交叠的发射点列表。端点微增 1.18× 保证整句均匀发光并自然延出左右两端。
    static func emitters(
        centerX: CGFloat,
        totalWidth: CGFloat,
        scale: CGFloat,
        compact: Bool,
        level: Double = LyricEffectsV2Tuning.lineNightGlareLevel,
        expandProgress: Double = 1.0
    ) -> [LineNightGlareEmitter] {
        guard level > 0.004, totalWidth > 0 else { return [] }
        let step = max(CGFloat(18.0), 42.0 * scale)
        let halfSpan = (totalWidth * 0.48) * CGFloat(0.62 + 0.38 * min(1.0, max(0.0, expandProgress)))
        // Keep the emitter count constant during the entrance so there are no jumps.
        let count = max(3, Int((totalWidth * 0.96 / step).rounded()) + 1)
        let baseWeight = level * (compact ? 0.36 : 0.40)

        return (0..<count).map { index in
            let t = CGFloat(index) / CGFloat(count - 1)
            let x = centerX - halfSpan + halfSpan * 2.0 * t
            let isEdge = (index == 0 || index == count - 1)
            return LineNightGlareEmitter(
                centerX: x,
                horizontalStretch: 1.55,
                weight: baseWeight * (isEdge ? 1.18 : 0.92)
            )
        }
    }

}

// Separate from the text crossfade. Compact rows know their end upfront.
// Expanded rows keep their light attached as they scroll out of focus.
struct LyricLightCue: Equatable {
    var time: Double
    let start: Double
    var release: Double?
    var timed = false
    var elapsed: Double { time - start }

    func releaseGain(duration: Double) -> Double {
        guard let release else { return 1 }
        return 1 - lyricSmoothStep((time - release) / duration)
    }

    var lineEnvelope: (light: Double, expand: Double) {
        let rise = lyricSmoothStep((min(time, release ?? time) - start) / LyricEffectsV2Tuning.lineEnterFadeDuration)
        return (rise * releaseGain(duration: LyricEffectsV2Tuning.lineExitFadeDuration), rise)
    }
}
