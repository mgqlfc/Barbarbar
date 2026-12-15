import AppKit
import QuartzCore

@MainActor
final class HDRLyricView: NSView {
    private static let linearRGB = CGColorSpace(name: CGColorSpace.extendedLinearSRGB)!
    private let inkLayer = CALayer()
    private var drawingOnScreen: (() -> Void)?

    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        setAccessibilityElement(false)
        inkLayer.preferredDynamicRange = .constrainedHigh
        layer?.addSublayer(inkLayer)
    }

    required init?(coder: NSCoder) { nil }

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    static func highlightColor(_ color: NSColor, brightness: NotchLyricsOptions.HDRBrightness,
                               compactPeakLimit: CGFloat? = nil) -> CGColor? {
        guard let linear = color.cgColor.converted(to: Self.linearRGB, intent: .relativeColorimetric, options: nil),
              let components = linear.components, components.count == 4 else {
            return nil
        }
        let maximum = components.prefix(3).max() ?? 0
        guard maximum.isFinite, maximum > 0 else { return nil }
        var headroom = brightness.expandedLuminance
        if let compactPeakLimit {
            // Match linear luminance to expanded white, not the strongest RGB channel.
            // Limit all channels together so a saturated tint keeps its hue.
            let luminance = 0.2126 * components[0] + 0.7152 * components[1] + 0.0722 * components[2]
            guard luminance.isFinite, luminance > 0, compactPeakLimit.isFinite, compactPeakLimit > 1 else { return nil }
            headroom = min(compactPeakLimit, brightness.compactLuminance * maximum / luminance)
        }
        let gain = headroom / maximum
        return CGColor(colorSpace: Self.linearRGB, components: [
            components[0] * gain, components[1] * gain, components[2] * gain, 1
        ])
    }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        NotificationCenter.default.removeObserver(self, name: NSWindow.didChangeScreenNotification, object: nil)
        guard let window else { clearPixels(); return }
        NotificationCenter.default.addObserver(self, selector: #selector(screenChanged),
                                               name: NSWindow.didChangeScreenNotification, object: window)
        drawingOnScreen?()
    }

    override func viewDidChangeBackingProperties() {
        super.viewDidChangeBackingProperties()
        drawingOnScreen?()
    }

    @objc private func screenChanged() {
        drawingOnScreen?()
    }

    func render(size: CGSize, color: NSColor, brightness: NotchLyricsOptions.HDRBrightness,
                drawing: @escaping (CGContext, CGColor) -> Void) {
        guard let ink = Self.highlightColor(color, brightness: brightness) else { clear(); return }
        drawingOnScreen = { [weak self] in
            self?.render(size: size, contentHeadroom: Float(brightness.expandedLuminance)) { drawing($0, ink) }
        }
        drawingOnScreen?()
    }

    func render(size: CGSize, contentHeadroom: Float, drawing: (CGContext) -> Void) {
        guard let window, let screen = window.screen, screen.maximumPotentialExtendedDynamicRangeColorComponentValue > 1,
              size.width > 0, size.height > 0 else { clearPixels(); return }
        let scale = window.backingScaleFactor
        let pixelWidth = ceil(size.width * scale)
        let pixelHeight = ceil(size.height * scale)
        guard pixelWidth.isFinite, pixelHeight.isFinite, pixelWidth * pixelHeight <= 2_000_000 else {
            clearPixels()
            return
        }
        let bitmap = CGBitmapInfo.floatComponents.rawValue | CGBitmapInfo.byteOrder16Little.rawValue
            | CGImageAlphaInfo.premultipliedLast.rawValue
        guard let context = CGContext(data: nil, width: Int(pixelWidth), height: Int(pixelHeight),
                                      bitsPerComponent: 16, bytesPerRow: 0, space: Self.linearRGB, bitmapInfo: bitmap)
        else { clearPixels(); return }
        context.scaleBy(x: scale, y: scale)
        drawing(context)
        guard let frame = context.makeImage(),
              let image = CGImageCreateCopyWithContentHeadroom(contentHeadroom, frame) else {
            clearPixels()
            return
        }
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        inkLayer.frame = CGRect(origin: .zero, size: size)
        inkLayer.contentsScale = scale
        inkLayer.contents = image
        CATransaction.commit()
    }

    func clear() {
        drawingOnScreen = nil
        clearPixels()
    }

    private func clearPixels() {
        guard inkLayer.contents != nil else { return }
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        inkLayer.contents = nil
        CATransaction.commit()
    }
}
