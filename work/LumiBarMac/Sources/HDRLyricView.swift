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
        var headroom = brightness.targetLuminance
        if let compactPeakLimit {
            // Match linear luminance to expanded white, not the strongest RGB channel.
            // Limit all channels together so a saturated tint keeps its hue.
            let luminance = 0.2126 * components[0] + 0.7152 * components[1] + 0.0722 * components[2]
            guard luminance.isFinite, luminance > 0, compactPeakLimit.isFinite, compactPeakLimit > 1 else { return nil }
            headroom = min(compactPeakLimit, brightness.targetLuminance * maximum / luminance)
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
            self?.render(size: size, contentHeadroom: Float(brightness.targetLuminance)) { drawing($0, ink) }
        }
        drawingOnScreen?()
    }

    func render(size: CGSize, contentHeadroom: Float, alignToBacking: Bool = false,
                drawing: (CGContext) -> Void) {
        guard let window, let screen = window.screen, screen.maximumPotentialExtendedDynamicRangeColorComponentValue > 1,
              size.width > 0, size.height > 0 else { clearPixels(); return }
        let scale = window.backingScaleFactor
        // The compact panel can start partway through a backing pixel. Match
        // its native ink grid without stretching a rounded bitmap over the
        // fractional view or rounding any glyph advances or animation poses.
        let rect = CGRect(origin: .zero, size: size)
        let canvas = alignToBacking ? backingAlignedRect(rect, options: .alignAllEdgesOutward) : rect
        let pixelWidth = alignToBacking ? (canvas.width * scale).rounded() : ceil(size.width * scale)
        let pixelHeight = alignToBacking ? (canvas.height * scale).rounded() : ceil(size.height * scale)
        guard pixelWidth > 0, pixelHeight > 0, pixelWidth * pixelHeight <= 2_000_000 else {
            clearPixels()
            return
        }
        let bitmap = CGBitmapInfo.floatComponents.rawValue | CGBitmapInfo.byteOrder16Little.rawValue
            | CGImageAlphaInfo.premultipliedLast.rawValue
        guard let context = CGContext(data: nil, width: Int(pixelWidth), height: Int(pixelHeight),
                                      bitsPerComponent: 16, bytesPerRow: 0, space: Self.linearRGB, bitmapInfo: bitmap)
        else { clearPixels(); return }
        context.scaleBy(x: scale, y: scale)
        context.translateBy(x: -canvas.minX, y: -canvas.minY)
        drawing(context)
        guard let frame = context.makeImage(),
              let image = CGImageCreateCopyWithContentHeadroom(contentHeadroom, frame) else {
            clearPixels()
            return
        }
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        inkLayer.frame = canvas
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
