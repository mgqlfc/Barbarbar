import SwiftUI

@MainActor @Observable
final class MusicCapsuleFlyoutLayout {
    enum Phase {
        case information, fadingInformation, shrinkingGlass, growingControls, revealingControls, controls

        var isCompact: Bool { self == .shrinkingGlass || self == .growingControls || showsControls }
        var showsControls: Bool { self == .revealingControls || self == .controls }
        var keepsOriginalWindow: Bool { self == .fadingInformation || self == .shrinkingGlass || self == .growingControls }
    }

    var phase: Phase = .information
    var returnStage: FlyoutReturnStage?
    var infoWidth: CGFloat = 0
    var anchorX: CGFloat = 0
    var transportPlaying = false
}

struct MusicCapsuleFlyout: View {
    let layout: MusicCapsuleFlyoutLayout
    let model: MusicModel
    let appearance: AppearanceModel
    let send: (SystemMedia.Command) -> Void

    var body: some View {
        GeometryReader { geometry in
            let phase = layout.phase
            let returnStage = layout.returnStage
            let followsWindow = phase == .growingControls || returnStage == .movingGlass || returnStage == .revealingHover
            let width = followsWindow ? geometry.size.width : (phase.isCompact ? MusicTransportStrip.size.width : layout.infoWidth)
            let height = followsWindow ? geometry.size.height : (phase.isCompact ? MusicTransportStrip.size.height : MusicView.hoverHeight)
            let showsHover = returnStage == .revealingHover || (returnStage == nil && phase == .information)
            let usesInfoTint = returnStage == .revealingHover || !phase.isCompact
            let shape = RoundedRectangle(cornerRadius: min(height / 2, followsWindow ? 15 : (phase.isCompact ? 17 : 15)))
            let x = followsWindow ? width / 2 : max(width / 2, min(layout.anchorX, geometry.size.width - width / 2))
            ZStack {
                MusicTransportTint(palette: model.capsulePalette, lighting: model.capsuleLighting)
                    .opacity(usesInfoTint ? 0 : 1)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
                if phase != .controls && phase != .growingControls || returnStage == .revealingHover {
                    MusicView(model: model, appearance: appearance,
                              surface: .hover(showsInformation: showsHover)) { }
                        .frame(width: layout.infoWidth)
                        .opacity(usesInfoTint ? 1 : 0)
                        .transition(returnStage == .revealingHover ? .opacity : .identity)
                }
                if phase.showsControls && (returnStage == nil || returnStage == .fadingContent) ||
                    phase == .shrinkingGlass || phase == .growingControls {
                    MusicTransportStrip(playing: model.track?.playing ?? layout.transportPlaying, send: send)
                        .opacity(phase.showsControls && returnStage == nil ? 1 : 0)
                        .allowsHitTesting(phase == .controls && returnStage == nil)
                        .accessibilityHidden(phase != .controls || returnStage != nil)
                        .transition(.identity)
                }
            }
            .frame(width: width, height: height)
            .clipShape(shape)
            .glassEffect(.regular, in: shape)
            .modifier(InactiveGlassCompensation(shape: shape))
            .position(x: x, y: height / 2)
        }
    }
}

/// Keep the wide controls tinted all the way to the ends, without driving a
/// second animation clock when the music capsule opens.
struct MusicTransportTint: View {
    let palette: CoverPalette
    let lighting: AlbumLighting
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        if lighting.tint {
            let light = colorScheme == .light
            let strength = lighting.opacity
            let pair = palette.colors.count >= 2 ? palette.colors : CoverPalette.neutral.colors
            // The frosted surface already lightens the ink. Keep the midtone
            // chroma here and tune coverage for each appearance instead.
            let colors = pair.prefix(2).map {
                softenCoverLight($0, saturation: lighting.saturation, light: false)
            }
            // Color varies across the strip. Light still enters from the
            // original top center and tapers to a soft tint at both ends.
            LinearGradient(colors: colors, startPoint: .leading, endPoint: .trailing)
                .mask {
                    RadialGradient(colors: [.black, .black.opacity(0.24)], center: .top,
                                   startRadius: 1, endRadius: 46)
                        .scaleEffect(x: 1.55, y: 1, anchor: .top)
                }
                .opacity(strength * (light ? 0.90 : 0.84))
        }
    }
}

struct MusicTransportStrip: View {
    static let size = CGSize(width: 108, height: 34)

    let playing: Bool
    let send: (SystemMedia.Command) -> Void

    var body: some View {
        HStack(spacing: 2) {
            key("上一首", symbol: "backward.end.fill", id: "previous", command: .previous)
            key(playing ? "暂停" : "播放", symbol: playing ? "pause.fill" : "play.fill",
                id: "playPause", command: .playPause, primary: true)
            key("下一首", symbol: "forward.end.fill", id: "next", command: .next)
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .accessibilityElement(children: .contain)
        .accessibilityLabel("音乐播控")
    }

    private func key(_ label: String, symbol: String, id: String, command: SystemMedia.Command,
                     primary: Bool = false) -> some View {
        Button { send(command) } label: {
            Image(systemName: symbol)
                .font(.system(size: primary ? 12 : 10, weight: .semibold))
        }
        .buttonStyle(MusicTransportKeyStyle(primary: primary))
        .help(label)
        .accessibilityLabel(label)
        .accessibilityIdentifier("LumiBar.menuBar.transport." + id)
    }
}

private struct MusicTransportKeyStyle: ButtonStyle {
    let primary: Bool
    @ViewState private var hovered = false
    @Environment(\.isEnabled) private var enabled
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    func makeBody(configuration: Configuration) -> some View {
        let opacity = enabled ? (configuration.isPressed ? 0.33 : hovered ? 0.23 : (primary ? 0.085 : 0)) : 0
        let scale = enabled && configuration.isPressed && !reduceMotion ? 0.96 : 1.0
        configuration.label
            .foregroundStyle(.primary)
            .frame(width: 32, height: 28)
            .background {
                Circle().fill(.primary.opacity(opacity)).frame(width: 28, height: 28)
            }
            .scaleEffect(scale)
            .contentShape(Rectangle())
            .opacity(enabled ? 1 : 0.46)
            .onHover { hovered = $0 }
            .animation(reduceMotion ? nil : .easeOut(duration: 0.12), value: opacity)
            .animation(reduceMotion ? nil : .easeOut(duration: 0.12), value: scale)
    }
}
