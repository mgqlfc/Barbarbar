import SwiftUI

enum WeatherTemperaturePalette {
    // sRGB samples of an OKLCH ramp through a lavender midpoint. Keep the
    // established blue and orange endpoints, and render with native gradients.
    private static let samples: [SIMD3<Double>] = [
        0x4799FF, 0x6B97FD, 0x8596F9, 0x9995F2, 0xAA96EA,
        0xD58ED6, 0xF48BB1, 0xFF9585, 0xFFA54F
    ].map { (rgb: Int) -> SIMD3<Double> in
        let red = Double((rgb >> 16) & 255)
        let green = Double((rgb >> 8) & 255)
        let blue = Double(rgb & 255)
        return SIMD3<Double>(red, green, blue) / 255.0
    }

    private static let stops = samples.enumerated().map { index, sample in
        Gradient.Stop(color: color(sample), location: CGFloat(index) / CGFloat(samples.count - 1))
    }

    static let gradient = Gradient(stops: stops)

    static func color(at fraction: Double) -> Color {
        let position = bounded(fraction) * Double(samples.count - 1)
        let lower = Int(position)
        let upper = min(lower + 1, samples.count - 1)
        return color(samples[lower] + (samples[upper] - samples[lower]) * (position - Double(lower)))
    }

    static func gradient(from low: Double, to high: Double) -> Gradient {
        let low = bounded(low)
        let high = max(low, bounded(high))
        let span = high - low
        let lowColor = color(at: low)
        guard span > 0 else { return Gradient(colors: [lowColor, lowColor]) }

        // Crop the shared palette so every forecast bar keeps the same color
        // at the same temperature, including bars that cross an interior stop.
        let interior = stops.compactMap { stop -> Gradient.Stop? in
            let location = Double(stop.location)
            guard location > low, location < high else { return nil }
            return .init(color: stop.color, location: (location - low) / span)
        }
        return Gradient(stops: [.init(color: lowColor, location: 0)] + interior
                        + [.init(color: color(at: high), location: 1)])
    }

    private static func bounded(_ fraction: Double) -> Double {
        fraction.isFinite ? min(1, max(0, fraction)) : 0
    }

    private static func color(_ components: SIMD3<Double>) -> Color {
        Color(red: components.x, green: components.y, blue: components.z)
    }
}
