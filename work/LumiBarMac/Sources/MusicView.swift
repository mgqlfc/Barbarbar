import AppKit
import SwiftUI

struct MusicView: View {
    static let entryWidth: CGFloat = 50
    static let hoverHeight: CGFloat = 47
    nonisolated static let detailsSize = CGSize(width: 452, height: 682)
    private static let entryControlSize: CGFloat = 20
    private static let entrySpacing: CGFloat = 2
    private static let hoverCoverSize: CGFloat = 34
    private static let hoverPadding: CGFloat = 8
    private static let hoverSpacing: CGFloat = 8
    private static let hoverTitleSize: CGFloat = 12
    private static let hoverTitleWeight: Font.Weight = .medium
    private static let hoverArtistSize: CGFloat = 11
    private static let hoverAlbumSize: CGFloat = 10

    static func hoverWidth(for track: Track, appearance: AppearanceModel) -> CGFloat {
        let titleWidth = appearance.textWidth(track.title, size: hoverTitleSize, weight: hoverTitleWeight)
        let artistWidth = appearance.textWidth(track.artist, size: hoverArtistSize)
        let albumWidth = appearance.textWidth(track.album, size: hoverAlbumSize)
        let textWidth = ceil(max(titleWidth, artistWidth, albumWidth))
        let chromeWidth = 2 * hoverPadding + hoverCoverSize + hoverSpacing
        return min(320, chromeWidth + max(64, textWidth + 4))
    }

    struct EntryPlayback: Equatable {
        let playing: Bool
        let highlighted: Bool
        let enabled: Bool
    }

    static func entryControlFrame(in frame: CGRect) -> CGRect {
        let size = entryControlSize
        let coverWidth = min(21, frame.height - 4)
        let x = frame.midX + (coverWidth + entrySpacing - size) / 2
        return CGRect(x: x, y: frame.midY - size / 2, width: size, height: size)
    }

    static func entryCoverFrame(in frame: CGRect) -> CGRect {
        let side = min(21, frame.height - 4)
        return CGRect(x: entryControlFrame(in: frame).minX - entrySpacing - side,
                      y: frame.midY - side / 2, width: side, height: side)
    }

    // Each view has its own fall timing. Both read the same audio samples.
    @MainActor final class EntryMeter {
        private var motion = SpectrumMotion()
        private var lastTrack: String?

        func bands(music: MusicModel, trackKey: String?, visible: Bool, animated: Bool,
                   at time: TimeInterval = ProcessInfo.processInfo.systemUptime) -> [Int] {
            let input = visible ? (music.previewSpectrum ?? music.spectrum.levels) : []
            let target = SpectrumLevels.groupedPeaks(input, count: SpectrumLevels.capsuleCount)
            let moves = visible && animated
            if !moves || lastTrack != trackKey {
                motion = SpectrumMotion()
                lastTrack = trackKey
            }
            let levels = moves ? motion.levels(target, at: time, staggerFall: false) : target
            return MusicView.entryBands(from: levels, response: music.capsuleSpectrumResponse)
        }
    }

    static func entryBands(from levels: [Double], response: Double) -> [Int] {
        let count = SpectrumLevels.capsuleCount
        let grouped = SpectrumLevels.groupedPeaks(levels, count: count)
        guard !grouped.isEmpty else { return Array(repeating: 0, count: count) }
        // Put the two bass bands at the center, with mids and treble on either side.
        let bandOrder = [4, 2, 0, 1, 3, 5]
        return bandOrder.map { band in
            Int((pow(min(1, max(0, grouped[band])), 1 / response) * 22).rounded())
        }
    }

    enum Surface {
        case entry(height: CGFloat, bands: [Int], playback: EntryPlayback?, lightTime: TimeInterval?)
        case hover(showsInformation: Bool), referenceLyrics, attachedLyrics(AttachedLyricsHeader), attachedBackdrop
    }
    let model: MusicModel
    let appearance: AppearanceModel
    let surface: Surface
    var openCurrentLyricLibrary: ((Track) -> Void)? = nil
    let toggle: () -> Void
    @Environment(\.menuBarCapsuleLayer) private var capsuleLayer
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.colorScheme) private var colorScheme
    @ViewState private var isSendingPlayback = false
    @ViewState private var playbackMessage: String?

    private var capsuleSurface: Bool {
        switch surface {
        case .entry, .hover: true
        case .referenceLyrics, .attachedLyrics, .attachedBackdrop: false
        }
    }

    private var lighting: AlbumLighting {
        capsuleSurface ? model.capsuleLighting : model.lyricLighting.styled(dark: colorScheme == .dark)
    }

    private var palette: CoverPalette {
        capsuleSurface ? model.capsulePalette : model.lyricPalette(dark: colorScheme == .dark)
    }

    var body: some View {
        switch surface {
        case .entry(let height, let bands, let playback, let lightTime):
            HStack(spacing: Self.entrySpacing) {
                cover(size: min(21, height - 4), compact: true)
                entryIndicator(bands: bands, playback: playback)
                    .frame(width: Self.entryControlSize, height: Self.entryControlSize)
            }
            .frame(width: Self.entryWidth, height: height)
            .opacity(capsuleLayer == .surface ? 0 : 1)
            .background {
                if capsuleLayer != .content { capsuleCoverLight(at: lightTime) }
            }
            .modifier(MenuBarCapsuleChrome(height: height))
        case .hover(let showsInformation):
            if let track = model.track { hoverPanel(track, showsInformation: showsInformation) }
        case .referenceLyrics:
            if let track = model.track { lyricsPanel(track, attached: false) }
        case .attachedLyrics:
            if let track = model.track {
                lyricsPanel(track, attached: true)
            } else {
                Text("等待播放")
                    .font(.title3.weight(.medium))
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        case .attachedBackdrop:
            attachedBackdrop
        }
    }

    @ViewBuilder
    private func entryIndicator(bands: [Int], playback: EntryPlayback?) -> some View {
        if let playback {
            let restingOpacity = playback.playing ? 0.075 : 0
            let backgroundOpacity = playback.highlighted && playback.enabled ? 0.18 : restingOpacity
            Image(systemName: playback.playing ? "pause.fill" : "play.fill")
                .font(.system(size: 9, weight: .semibold))
                .foregroundStyle(.primary.opacity(playback.enabled ? 0.92 : 0.45))
                .frame(width: Self.entryControlSize, height: Self.entryControlSize)
                .background(.primary.opacity(backgroundOpacity), in: Circle())
        } else {
            Self.entrySpectrum(bands)
        }
    }

    static func entrySpectrum(_ bands: [Int], ink: Color = .primary) -> some View {
        Canvas { context, size in
            let barWidth: CGFloat = 1.6
            let step: CGFloat = 2.75
            let span = barWidth + CGFloat(max(0, bands.count - 1)) * step
            let inset = (size.width - span) / 2
            for (index, band) in bands.enumerated() {
                let height = 2 + CGFloat(band) / 2
                let rect = CGRect(x: inset + CGFloat(index) * step, y: (size.height - height) / 2,
                                  width: barWidth, height: height)
                context.fill(Path(roundedRect: rect, cornerRadius: barWidth / 2),
                             with: .color(ink.opacity(band == 0 ? 0.32 : 0.78)))
            }
        }.frame(width: 17, height: 15)
    }

    private func hoverPanel(_ track: Track, showsInformation: Bool) -> some View {
        let shape = RoundedRectangle(cornerRadius: 15)
        let scrolls = appearance.animation && !reduceMotion
        return HStack(spacing: Self.hoverSpacing) {
            cover(size: Self.hoverCoverSize)
            VStack(alignment: .leading, spacing: 0) {
                ScrollingTrackText(text: track.title, appearance: appearance, scroll: scrolls, size: Self.hoverTitleSize,
                                   weight: Self.hoverTitleWeight, linePadding: 2)
                if !track.artist.isEmpty {
                    ScrollingTrackText(text: track.artist, appearance: appearance, scroll: scrolls, size: Self.hoverArtistSize,
                                       weight: .regular, linePadding: 2)
                        .foregroundStyle(.secondary)
                }
                if !track.album.isEmpty {
                    ScrollingTrackText(text: track.album, appearance: appearance, scroll: scrolls,
                                       size: Self.hoverAlbumSize, weight: .regular, linePadding: 2)
                        .foregroundStyle(.secondary)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .padding(.horizontal, Self.hoverPadding)
        .frame(height: Self.hoverHeight)
        .opacity(showsInformation ? 1 : 0)
        .accessibilityHidden(!showsInformation)
        .background {
            shape.fill(appearance.tint(colorScheme))
            albumLight(shape, opacity: 0.68, mist: true)
        }
    }

    @ViewBuilder
    private func lyricsPanel(_ track: Track, attached: Bool) -> some View {
        let shape = RoundedRectangle(cornerRadius: 12)
        let spectrumInk = detailSpectrumInk(attached: attached)
        let showsTrackSummary = attached && model.lyrics.isEmpty
        let content = VStack(alignment: .leading, spacing: 0) {
            ZStack(alignment: .topLeading) {
                GeometryReader { geometry in
                    let spectrumHeight = attached ? min(184, max(42, geometry.size.height * 0.40)) : 142
                    let opacity = spectrumInk.opacity * min(1, spectrumHeight / 142)
                    let lyricTop: CGFloat = attached ? 4 : 30
                    let lyricHeight = max(44, min(lyricViewport, geometry.size.height - lyricTop))
                    let fadeExtension = attached && !showsTrackSummary ? min(12, appearance.lyricsSize * 0.65) : 0
                    ZStack(alignment: .topLeading) {
                        spectrumBars(height: spectrumHeight, opacity: opacity, color: spectrumInk.color, emphasizesPeaks: attached)
                            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottom)
                            .zIndex(attached ? 0 : 1)
                        lyricView(track, attached: attached, fadeExtension: fadeExtension)
                            .frame(height: lyricHeight + fadeExtension, alignment: .top)
                            .padding(.leading, 12).padding(.top, lyricTop - fadeExtension)
                    }
                }
                if !attached {
                    HStack(spacing: 9) {
                        let source = model.previewSpectrum == nil ? model.lyricsCaption : "歌词"
                        appearance.styledText("\(track.player.name) · \(source)", size: 11)
                            .foregroundStyle(Color.primary.opacity(0.72)).lineLimit(1)
                        Spacer(minLength: 0)
                        timingButton("minus", label: "歌词延后 0.5 秒", delta: -0.5)
                        timingButton("plus", label: "歌词提前 0.5 秒", delta: 0.5)
                        Menu {
                            Button("导入本地歌词…") { model.importLyrics() }
                            Button("恢复原始时间") { model.adjustOffset(-model.offset) }.disabled(model.offset == 0)
                        } label: {
                            Image(systemName: "ellipsis").frame(width: 25, height: 25)
                        }
                        .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize().accessibilityLabel("歌词选项")
                        Button(action: toggle) {
                            Image(systemName: "xmark").font(.system(size: 15, weight: .medium))
                                .frame(width: 25, height: 25).contentShape(Rectangle())
                        }
                        .buttonStyle(.plain).help("关闭歌词").accessibilityLabel("关闭歌词")
                    }
                    .padding(.leading, 12).frame(height: 28).padding(.top, 4)
                }
            }
            .frame(maxHeight: .infinity)

            VStack(alignment: .leading, spacing: 10) {
                if attached, let playbackMessage {
                    Text(playbackMessage).font(.caption).foregroundStyle(.secondary)
                        .accessibilityAddTraits(.updatesFrequently)
                }
                footerSummary(track, showsTrackSummary: showsTrackSummary, attached: attached)
                if attached {
                    AttachedPlaybackProgress(track: track, music: model, appearance: appearance)
                        .id(track.key)
                } else {
                    PlaybackProgress(track: track, appearance: appearance, colors: palette.colors,
                                     calibration: model.playbackCalibration,
                                     frozen: model.previewSpectrum != nil)
                }
            }.padding(.bottom, 8)
        }
        .padding(.horizontal, 22).padding(.top, attached ? 8 : 14).padding(.bottom, 16)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        .overlay(alignment: .bottom) {
            if showsTrackSummary && model.lyricsLoading {
                appearance.styledText("正在查找同步歌词…", size: 11)
                    .foregroundStyle(.secondary)
                    .padding(.bottom, 5)
                    .allowsHitTesting(false)
                    .accessibilityAddTraits(.updatesFrequently)
            }
        }
        .onChange(of: track.key) { _, _ in playbackMessage = nil }
        if attached {
            content
        } else {
            content.background {
                albumLight(shape, opacity: detailGlowOpacity(attached: false), mist: true)
            }
            .modifier(FlyoutChrome(appearance: appearance))
        }
    }

    private func footerSummary(_ track: Track, showsTrackSummary: Bool, attached: Bool) -> some View {
        HStack(spacing: 12) {
            cover(size: 58)
            if showsTrackSummary {
                Spacer(minLength: 0).frame(minHeight: track.album.isEmpty ? 58 : 66)
            } else {
                trackNames(track, attached: attached)
            }
            if attached {
                playbackControls(track)
                    .fixedSize(horizontal: true, vertical: false)
                    .zIndex(1)
            }
        }
    }

    private var attachedBackdrop: some View {
        ZStack {
            appearance.tint(colorScheme).opacity(0.72)
            albumLight(Rectangle(), opacity: detailGlowOpacity(attached: true), mist: true)
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    private func playbackControls(_ track: Track) -> some View {
        HStack(spacing: 3) {
            playbackButton("backward.end.fill", label: "前一首", command: .previous, track: track)
            playbackButton(track.playing ? "pause.fill" : "play.fill", label: track.playing ? "暂停" : "播放",
                           command: .playPause, track: track)
            playbackButton("forward.end.fill", label: "下一首", command: .next, track: track)
        }
        .disabled(!track.systemSession || SystemMedia.executable == nil || isSendingPlayback)
    }

    private func playbackButton(_ symbol: String, label: String, command: SystemMedia.Command,
                                track: Track) -> some View {
        let primary = command == .playPause
        return Button {
            guard !isSendingPlayback else { return }
            playbackMessage = nil
            isSendingPlayback = true
            Task { @MainActor in
                let accepted = await model.control(command, trackKey: track.key)
                isSendingPlayback = false
                if !accepted, model.track?.key == track.key { playbackMessage = "播放器未接受操作" }
            }
        } label: {
            Image(systemName: symbol)
                .font(.system(size: primary ? 17 : 15, weight: .medium))
        }
        .buttonStyle(AttachedTransportStyle(primary: primary, tint: palette.colors.first ?? Color.accentColor,
                                            animates: appearance.animation))
        .accessibilityLabel(label)
        .accessibilityIdentifier(primary ? "LumiBar.attached.playPause"
                                 : command == .previous ? "LumiBar.attached.previous" : "LumiBar.attached.next")
        .help(label)
    }

    private var lyricViewport: CGFloat {
        let size = appearance.lyricsSize
        let step = size * 1.3 + min(18, max(9, size * 0.5))
        let rows: Double = size <= 21 ? 6 : size <= 29 ? 5 : 4
        return min(392, max(312, step * rows + 120)) + step * 2
    }

    @ViewBuilder
    private func capsuleCoverLight(at time: TimeInterval?) -> some View {
        if lighting.tint {
            let strength = lighting.opacity
            let light = colorScheme == .light
            let colors = palette.colors.map { softenCoverLight($0, saturation: lighting.saturation, light: light) }
            let phase = (time ?? 0) * 2 * .pi / 6.5
            let sweep = sin(phase)
            let drift = time == nil ? 0 : cos(phase)
            ZStack {
                colors[0].opacity(strength * (light ? 0.26 : 0.32))
                RadialGradient(colors: [colors[0].opacity(strength * 0.76), colors[0].opacity(0)],
                               center: UnitPoint(x: 0.37 + sweep * 0.28, y: 0.67 + drift * 0.16),
                               startRadius: 2, endRadius: 32)
                RadialGradient(colors: [colors[1].opacity(strength * 0.70), colors[1].opacity(0)],
                               center: UnitPoint(x: 0.72 - sweep * 0.30, y: 0.33 - drift * 0.14),
                               startRadius: 0, endRadius: 28)
            }
        }
    }

    private func albumLight<S: Shape>(_ shape: S, opacity: Double, mist: Bool = false) -> some View {
        let moving = lighting.animates && appearance.animation && !reduceMotion && model.track?.playing == true
        let strength = opacity * lighting.opacity
        let colors = palette.colors.map { softenCoverLight($0, saturation: lighting.saturation, light: colorScheme == .light) }
        return GeometryReader { geometry in
            if lighting.tint {
                TimelineView(.animation(minimumInterval: 1 / 18, paused: !moving)) { _ in
                    let time = moving ? (capsuleSurface ? model.capsuleGlowTime() : model.expandedLyricGlowTime(dark: colorScheme == .dark)) : 0
                    let dx = moving ? sin(time * 2 * .pi / 17) * 0.022 : 0
                    let dy = moving ? sin(time * 2 * .pi / 21) * 0.015 : 0
                    let width = geometry.size.width
                    let height = geometry.size.height
                    let capsule = height < 100
                    let primary = RadialGradient(colors: [colors[0].opacity(strength), colors[0].opacity(strength * 0.48), .clear],
                                                 center: UnitPoint(x: 0.28 + dx, y: 0.83 + dy),
                                                 startRadius: 3, endRadius: max(width * 0.68, height * 0.45))
                    let secondary = RadialGradient(colors: [colors[1].opacity(strength * 0.73), .clear],
                                                   center: UnitPoint(x: 0.91 - dx, y: (capsule ? 0.63 : 0.87) - dy),
                                                   startRadius: 0, endRadius: max(width * 0.65, height * 0.38))
                    shape.fill(primary)
                        .overlay { shape.fill(secondary) }
                        .overlay {
                            if mist {
                                lyricMist(size: geometry.size, colors: colors, strength: strength, time: moving ? time : 0)
                                    .clipShape(shape)
                            }
                        }
                }
            }
        }.allowsHitTesting(false)
    }

    private func lyricMist(size: CGSize, colors: [Color], strength: Double, time: TimeInterval) -> some View {
        let centers = LyricMist.centers(at: time)
        return ZStack {
            mistLayer(colors[0], opacity: strength * 0.37, size: size,
                      center: UnitPoint(x: centers.x, y: centers.y), angle: -12)
            mistLayer(colors[1], opacity: strength * 0.31, size: size,
                      center: UnitPoint(x: centers.z, y: centers.w), angle: 9)
        }
    }

    private func mistLayer(_ color: Color, opacity: Double, size: CGSize, center: UnitPoint, angle: Double) -> some View {
        let radius = size.width / 2
        return RadialGradient(colors: [color.opacity(opacity), color.opacity(opacity * 0.43), color.opacity(0)],
                              center: .center, startRadius: 0, endRadius: radius)
            .frame(width: radius * 2, height: radius * 2)
            .scaleEffect(x: 1.46, y: 0.39)
            .rotationEffect(.degrees(angle))
            .position(x: size.width * center.x, y: size.height * center.y)
    }

    private func trackNames(_ track: Track, attached: Bool) -> some View {
        let scroll = appearance.animation && !reduceMotion
        let artist = track.artist.isEmpty ? track.player.name : track.artist
        let footerHeight: CGFloat? = attached && !track.album.isEmpty ? 66 : nil
        return VStack(alignment: .leading, spacing: attached ? 0 : 4) {
            ScrollingTrackText(text: track.title, appearance: appearance, scroll: scroll, size: 19, weight: .semibold)
            ScrollingTrackText(text: artist, appearance: appearance, scroll: scroll, size: 13, weight: .regular)
                .opacity(0.8)
            if !track.album.isEmpty {
                ScrollingTrackText(text: track.album, appearance: appearance, scroll: scroll, size: 11, weight: .regular)
                    .opacity(0.65)
            }
        }.frame(maxWidth: .infinity, minHeight: footerHeight, alignment: .leading)
    }

    private func timingButton(_ symbol: String, label: String, delta: Double) -> some View {
        Button { model.adjustOffset(delta) } label: {
            Image(systemName: symbol).font(.system(size: 15, weight: .medium))
                .frame(width: 24, height: 25).contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(label)
        .help(label + String(format: " · 本曲偏移 %+.1f 秒", model.offset))
        .disabled(model.lyrics.isEmpty)
    }

    private func cover(size: CGFloat, compact: Bool = false) -> some View {
        Group {
            if let artwork = model.artwork {
                Image(nsImage: artwork).resizable().scaledToFill()
            } else {
                RoundedRectangle(cornerRadius: 6)
                    .fill(.linearGradient(colors: palette.colors.map { $0.opacity(0.62) },
                                         startPoint: .topLeading, endPoint: .bottomTrailing))
                    .overlay {
                        Image(systemName: "music.note").font(.system(size: size * 0.46, weight: .semibold))
                    }
            }
        }.frame(width: size, height: size).clipShape(RoundedRectangle(cornerRadius: compact ? 8 : size * 0.19))
            .accessibilityHidden(true)
    }


    private func spectrumBars(height: CGFloat, opacity: Double, color: Color, emphasizesPeaks: Bool) -> some View {
        let enabled = model.spectrumEnabled && !reduceMotion
        let playing = model.track?.playing == true
        return ExpandedSpectrumColumns(
            color: color, opacity: opacity, showsAudio: enabled && playing, usesInertia: enabled && appearance.animation,
            expandedResponse: emphasizesPeaks ? model.expandedSpectrumResponse : nil
        ) {
            guard playing && !reduceMotion else { return [] }
            return model.previewSpectrum ?? (enabled ? model.spectrum.levels : [])
        }
        .id(model.track?.key)
        .frame(height: height)
        .accessibilityHidden(true)
        .allowsHitTesting(false)
    }

    private func detailSpectrumInk(attached: Bool) -> SpectrumInk {
        let light = colorScheme == .light
        let strength = detailGlowOpacity(attached: attached) * lighting.opacity
        let coverColor = palette.colors.first ?? Color.accentColor
        let secondary = palette.colors.dropFirst().first ?? coverColor
        let softened = [coverColor, secondary].map {
            softenCoverLight($0, saturation: lighting.saturation, light: light)
        }
        return SpectrumInk(cover: coverColor, primaryGlow: softened[0], secondaryGlow: softened[1],
                           strength: strength, light: light)
    }

    private func detailGlowOpacity(attached: Bool) -> Double {
        if colorScheme == .dark { return attached ? 0.78 : 0.75 }
        return attached ? 0.62 : 0.58
    }

    private func lyricView(_ track: Track, attached: Bool, fadeExtension: CGFloat) -> some View {
        Group {
            if model.lyrics.isEmpty {
                let instrumental = model.currentTrackIsInstrumental
                if attached {
                    let canAct = !model.lyricsLoading && !model.libraryEntryIsRemoved(track)
                    let showsInstrumentalAction = canAct && !instrumental && model.currentLyricKind == .music
                        && openCurrentLyricLibrary != nil
                    let summarySpacing: CGFloat = 6
                    let instrumentalActionHeight: CGFloat = 20
                    VStack(alignment: .leading, spacing: summarySpacing) {
                        appearance.styledText(track.title, size: max(25, appearance.lyricsSize), weight: .semibold)
                            .lineLimit(3)
                            .overlay(alignment: .topLeading) {
                                if instrumental {
                                    LibraryBadge(kind: .instrumental)
                                        .fixedSize()
                                        .offset(y: -26)
                                }
                            }
                        if !track.artist.isEmpty {
                            appearance.styledText(track.artist, size: 16).foregroundStyle(.primary.opacity(0.78))
                                .lineLimit(2)
                        }
                        if !track.album.isEmpty {
                            appearance.styledText(track.album, size: 13).foregroundStyle(.secondary)
                                .lineLimit(2)
                        }
                        if canAct {
                            if model.currentLyricKind == .uncertain && !instrumental {
                                Button("查找歌词", systemImage: "magnifyingglass") {
                                    model.findLyrics(for: track)
                                }
                                .buttonStyle(.glass)
                                .controlSize(.small)
                                .padding(.top, 4)
                                .accessibilityIdentifier("LumiBar.attached.findCurrentLyrics")
                                if let message = model.lyricSourceMessage {
                                    Text(message).font(.caption).foregroundStyle(.secondary)
                                }
                            } else if instrumental || model.currentLyricKind == .music, let openCurrentLyricLibrary {
                                Button("管理本曲歌词", systemImage: "music.note.list") {
                                    openCurrentLyricLibrary(track)
                                }
                                .buttonStyle(.glass)
                                .controlSize(.small)
                                .padding(.top, 4)
                                .accessibilityIdentifier("LumiBar.attached.manageCurrentLyrics")
                                if showsInstrumentalAction {
                                    Button("标记为纯音乐", systemImage: "music.note") {
                                        model.markCurrentTrackInstrumental(track)
                                    }
                                    .buttonStyle(.glass)
                                    .controlSize(.small)
                                    .frame(height: instrumentalActionHeight)
                                    .accessibilityIdentifier("LumiBar.attached.markCurrentInstrumental")
                                }
                            }
                        }
                    }
                    // Keep the vertically centered summary anchored when the extra action is removed.
                    .padding(.top, showsInstrumentalAction ? summarySpacing + instrumentalActionHeight : 0)
                    .padding(.trailing, 12)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
                } else {
                    let caption = if instrumental { "纯音乐" }
                        else if model.lyricsLoading { "正在查找同步歌词…" }
                        else { "暂无同步歌词" }
                    appearance.styledText(caption, size: 18, weight: .medium)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
                }
            } else {
                let flatHeader = if case let .attachedLyrics(header) = surface { header.notchless } else { false }
                LyricsPane(track: track, lines: model.lyrics, offset: model.offset, calibration: model.playbackCalibration,
                           appearance: appearance, fadeExtension: fadeExtension,
                           flatHeader: flatHeader,
                           frozen: !attached && model.previewSpectrum != nil,
                           showsCountdown: attached && model.notchLyrics.showCountdown,
                           acceptsManualText: model.lyricsAreLocal,
                           attachedStyle: attached ? AttachedLyricsStyle(music: model, appearance: appearance,
                                                                         dark: colorScheme == .dark) : nil)
                    .id(track.key)
            }
        }
    }
}

private struct AttachedTransportStyle: ButtonStyle {
    let primary: Bool
    let tint: Color
    let animates: Bool

    func makeBody(configuration: Configuration) -> some View {
        Face(label: configuration.label, pressed: configuration.isPressed,
             primary: primary, tint: tint, animates: animates)
    }

    private struct Face<Label: View>: View {
        let label: Label
        let pressed: Bool
        let primary: Bool
        let tint: Color
        let animates: Bool
        @Environment(\.colorScheme) private var scheme
        @Environment(\.accessibilityReduceMotion) private var reduceMotion
        @Environment(\.isEnabled) private var enabled
        @ViewState private var hovered = false

        var body: some View {
            let motion = animates && !reduceMotion
            let pressing = enabled && pressed
            let highlighting = enabled && (hovered || pressed)
            let whiteMix = scheme == .dark ? (pressing ? 0.26 : 0.43) : (pressing ? 0.08 : 0.27)
            let feedbackTint = tint.mix(with: .white, by: whiteMix)
            let width: CGFloat = primary ? 43 : 34

            ZStack {
                if primary { Circle().fill(tint.opacity(0.26)).frame(width: width, height: width) }
                Circle().fill(feedbackTint.opacity(pressing ? 0.74 : 0.50))
                    .overlay { Circle().strokeBorder(.primary.opacity(pressing ? 0.39 : 0.23), lineWidth: 1) }
                    .frame(width: width, height: width)
                    .opacity(highlighting ? 1 : 0)
                label.foregroundStyle(.primary.opacity(enabled ? 1 : 0.55))
            }
            .scaleEffect(motion && pressing ? 0.87 : 1)
            .offset(y: motion && pressing ? 1 : 0)
            .frame(width: width, height: 43)
            .contentShape(Rectangle())
            .onHover { hovered = $0 }
            .animation(motion ? .spring(response: 0.21, dampingFraction: 0.67) : nil, value: pressing)
            .animation(motion ? .easeOut(duration: 0.14) : nil, value: hovered)
        }
    }
}

private struct LyricsPane: View {
    let track: Track
    let lines: [Lyric]
    let offset: Double
    let calibration: Double
    let appearance: AppearanceModel
    let fadeExtension: CGFloat
    let flatHeader: Bool
    let frozen: Bool
    let showsCountdown: Bool
    let acceptsManualText: Bool
    let attachedStyle: AttachedLyricsStyle?
    @ViewState private var focusedFrame: CGRect?
    @ViewState private var attachedFocusY: CGFloat?
    @ViewState private var reading = Reading.follow

    private enum Reading {
        case follow, scrolling, resting
    }
    @ViewState private var followScroll = FollowScroll()
    @ViewState private var cueCache = LyricCueIndex.Cache()
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private enum RowID: Hashable {
        case lyric(Int), countdown(Int)
    }

    private struct ScrollFocus: Equatable {
        let index: Int?
        let isCountdown: Bool
        let cueTime: Double?
        let text: String?
        let translation: String?
        let viewport: CGSize
        let step: CGFloat
    }

    private struct FollowLayout: Equatable {
        let focus: ScrollFocus
        let frame: CGRect
    }

    private nonisolated static let contentSpace = ExpandedLyricFocus.contentSpace
    private var gap: CGFloat { min(18, max(9, appearance.lyricsSize * 0.5)) }
    private var step: CGFloat { appearance.lyricsSize * 1.3 + gap }
    private var focusTop: CGFloat {
        let original = min(128, max(80, step + 48)) + step * 0.5
        return attachedStyle == nil ? original : max(34, original - 50)
    }
    private var scrollFocusTop: CGFloat { attachedStyle == nil ? focusTop : focusTop + step }
    private var motion: Bool { appearance.animation && !reduceMotion && !frozen }

    var body: some View {
        GeometryReader { geometry in
            let name = ExpandedLyricFocus.viewportSpace
            let lightMargin = attachedStyle.map { style in
                LyricInkTexture.lightOutset(size: style.font.pointSize,
                                            style: style.options.usesWordGlow ? style.options.wordGlowStyle : nil,
                                            ink: style.options.usesWordLift || style.options.usesLyricDispersion,
                                            daylight: style.daylight != nil).width
            } ?? 0
            let height = max(1, geometry.size.height)
            let originalHeight = max(1, height - fadeExtension)
            let attachedFocusTop = min(max(1, originalHeight - appearance.lyricsSize * 1.3) * 0.67,
                                       scrollFocusTop) + fadeExtension
            ScrollViewReader { reader in
                TimelineView(.animation(minimumInterval: attachedStyle == nil ? 0.12 : 0.06,
                                        paused: frozen || !track.playing)) { tick in
                    let shift = calibration + offset
                    let position = track.lyricPosition(at: tick.date, offset: shift, frozen: frozen)
                    let cues = showsCountdown ? cueCache.index(for: lines, track: track, manual: acceptsManualText,
                                                               compact: false) : nil
                    let vocal = cues.flatMap { !acceptsManualText || lines.indices.contains(where: $0.isVocal) ? $0 : nil }
                    let active = lines.indices.last { index in
                        if let vocal { return vocal.starts[index] <= position && vocal.isVocal(index) }
                        return lines[index].time <= position
                    }
                    let countdown = cues?.countdown(track: track, position: position, offset: shift)
                    let anchor = countdown?.nextIndex ?? active
                    let handoff = attachedStyle != nil && motion
                        ? rowHandoff(active: active, at: position, countdown: countdown, vocal: vocal)
                        : RowHandoff()
                    let line = (anchor ?? lines.indices.first).map { lines[$0] }
                    let focus = ScrollFocus(index: anchor, isCountdown: countdown != nil, cueTime: line?.time, text: line?.text,
                                            translation: line?.translation, viewport: geometry.size, step: step)
                    let attachedFocusIndex = attachedStyle == nil ? nil : anchor ?? lines.indices.first
                    ScrollView {
                        lyricStack {
                            ForEach(lines.indices, id: \.self) { index in
                                if let countdown, countdown.nextIndex == index {
                                    ExpandedCountdownDots(start: countdown.start, duration: countdown.duration,
                                                          caption: countdown.caption, track: track, offset: shift,
                                                          frozen: frozen, style: attachedStyle,
                                                          scale: appearance.lyricsSize / 10, motion: motion)
                                        .frame(height: appearance.lyricsSize * 1.3)
                                        .frame(maxWidth: .infinity, alignment: .leading)
                                        .accessibilityAddTraits(.isSelected)
                                        .onGeometryChange(for: FollowLayout?.self, of: { proxy in
                                            attachedFocusIndex == index
                                                ? FollowLayout(focus: focus, frame: proxy.frame(in: .named(Self.contentSpace)))
                                                : nil
                                        }) { layout in
                                            follow(layout, top: attachedFocusTop)
                                        }
                                        .id(RowID.countdown(index))
                                }
                                let line = lines[index]
                                let singing = countdown == nil && active == index
                                let intensity = singing ? 1 : (anchor.map {
                                    abs($0 - index) <= 2 ? AttachedLyricsStyle.adjacentOpacity : 0.40
                                } ?? 0.78)
                                let opacity = attachedStyle != nil ? intensity : active.map {
                                    $0 == index ? 1 : abs($0 - index) <= 2 ? 0.62 : 0.30
                                } ?? 0.78
                                lyricRow(line, active: singing, releaseStart: handoff.start(for: index, singing: singing),
                                         lightStart: vocal?.starts[index] ?? line.time,
                                         lightRelease: handoff.lightEnd(for: index, singing: singing),
                                         width: geometry.size.width)
                                    .animation(motion ? .easeInOut(duration: 0.52) : nil) { row in
                                        row.opacity(opacity)
                                    }
                                    .fixedSize(horizontal: false, vertical: true)
                                    .frame(maxWidth: .infinity, alignment: .leading)
                                    .accessibilityAddTraits(singing ? .isSelected : [])
                                    .onGeometryChange(for: CGRect?.self, of: { proxy in
                                        attachedFocusIndex == nil && singing ? proxy.frame(in: .named(name)) : nil
                                    }) { rect in
                                        if let rect { focusedFrame = rect }
                                    }
                                    .onGeometryChange(for: FollowLayout?.self, of: { proxy in
                                        attachedFocusIndex == index && countdown == nil
                                            ? FollowLayout(focus: focus, frame: proxy.frame(in: .named(Self.contentSpace)))
                                            : nil
                                    }) { layout in
                                        follow(layout, top: attachedFocusTop)
                                    }
                                    .id(RowID.lyric(index))
                            }
                        }
                        .coordinateSpace(name: ExpandedLyricFocus.rowsSpace)
                        // Use the natural scroll limit at the start of the song.
                        // Once there are earlier lines, follow the usual singing position.
                        .padding(.top, (flatHeader ? min(12, gap) : min(scrollFocusTop, originalHeight * 0.54)) + fadeExtension)
                        .padding(.bottom, max(step * 1.5, originalHeight - focusTop))
                        .coordinateSpace(name: Self.contentSpace)
                        .background {
                            if attachedStyle != nil { FollowMarker(scroll: followScroll) }
                        }
                    }
                    .coordinateSpace(name: name)
                    .scrollClipDisabled(lightMargin > 0)
                    .onScrollGeometryChange(for: CGFloat.self) { $0.contentOffset.y } action: { _, _ in
                        // Discrete mouse wheels and some scroll bars can move
                        // the AppKit clip without an interacting SwiftUI phase.
                        if attachedStyle != nil, reading == .follow, followScroll.isDisplaced {
                            reading = .resting
                        }
                    }
                    .onScrollPhaseChange { _, phase in
                        guard attachedStyle != nil else { return }
                        switch phase {
                        case .interacting, .decelerating:
                            followScroll.interrupt()
                            reading = .scrolling
                        case .idle where reading == .scrolling:
                            // Preserve the reading position after the gesture.
                            // The next automatic follow restores the normal lens.
                            reading = .resting
                        default: break
                        }
                    }
                    .scrollIndicators(.never, axes: .vertical)
                    .onChange(of: focus, initial: true) { old, new in
                        guard attachedStyle == nil else { return }
                        guard let index = new.index ?? lines.indices.first else { return }
                        if new.index == nil { focusedFrame = nil }
                        let lineHeight = max(appearance.lyricsSize * 1.3, focusedFrame?.height ?? 0)
                        let scrollHeight = max(1, originalHeight - lineHeight)
                        let focusY = min(scrollHeight * 0.67, scrollFocusTop) + fadeExtension
                        let target = UnitPoint(x: 0, y: focusY / (scrollHeight + fadeExtension))
                        let id = new.isCountdown ? RowID.countdown(index) : .lyric(index)
                        let animated = motion && (old.index != new.index || old.isCountdown != new.isCountdown)
                            && old.viewport == new.viewport
                            && old.step == new.step && old.index.map { abs($0 - index) <= 2 } == true
                        Task { @MainActor in
                            if animated {
                                withAnimation(.timingCurve(1.0 / 3, 0, 2.0 / 3, 1, duration: 0.68)) {
                                    reader.scrollTo(id, anchor: target)
                                }
                            } else { reader.scrollTo(id, anchor: target) }
                        }
                    }
                }
            }
            .onDisappear {
                reading = .follow
                followScroll.reset()
            }
            // The top and bottom fade belongs to the viewport. Do not turn its
            // horizontal sides into hard stops at the lyric or countdown origin.
            .padding(.horizontal, lightMargin)
            .mask {
                let top = focusedFrame?.minY ?? focusTop
                let lineHeight = focusedFrame?.height ?? appearance.lyricsSize * 1.3
                let originalUpper = min(attachedStyle == nil ? 0.26 : 0.10, max(0.02, (top - 8) / originalHeight))
                let originalLower = attachedStyle == nil
                    ? min(0.995, max(0.59, (top + lineHeight + 8) / originalHeight)) : 0.76
                let upper = (fadeExtension + originalUpper * originalHeight) / height
                let lower = (fadeExtension + originalLower * originalHeight) / height
                LinearGradient(stops: [.init(color: .clear, location: 0),
                                       .init(color: .black.opacity(0.40), location: upper * 0.40),
                                       .init(color: .black, location: upper),
                                       .init(color: .black, location: lower),
                                       .init(color: .black.opacity(0.42), location: lower + (1 - lower) * 0.53),
                                       .init(color: .clear, location: 1)], startPoint: .top, endPoint: .bottom)
            }
            .padding(.horizontal, -lightMargin)
        }
    }

    private func follow(_ layout: FollowLayout?, top: CGFloat) {
        guard let layout else { return }
        attachedFocusY = layout.frame.midY
        guard reading != .scrolling else { return }
        reading = .follow
        followScroll.request(layout, top: top, motion: motion)
    }

    // Move the actual clip bounds. SwiftUI's animated scrollTo can briefly
    // restore a stale position even after the rows have completed layout.
    @MainActor private final class FollowScroll: NSObject {
        private var layout: FollowLayout?
        private weak var content: NSView?
        private var pending: Task<Void, Never>?
        private var link: CADisplayLink?
        private var advanceStep: ((CADisplayLink) -> Void)?
        private var followedY: CGFloat?

        var isDisplaced: Bool {
            guard pending == nil, let followedY,
                  let clip = content?.enclosingScrollView?.contentView else { return false }
            return abs(clip.bounds.minY - followedY) > 1
        }

        func connect(_ view: NSView) {
            content = view
        }

        func request(_ next: FollowLayout, top: CGFloat, motion: Bool) {
            let old = layout
            guard old != next else { return }
            layout = next
            pending?.cancel()
            pending = Task { @MainActor [weak self] in
                guard !Task.isCancelled, let self else { return }
                self.pending = nil
                guard let content = self.content, let scroll = content.enclosingScrollView else { return }
                let previous = old?.focus
                let focus = next.focus
                let animate = motion && previous?.viewport == focus.viewport && previous?.step == focus.step
                    && (previous?.index != focus.index || previous?.isCountdown != focus.isCountdown)
                    && previous?.index.map { abs($0 - (focus.index ?? 0)) <= 2 } == true
                self.move(scroll, content: content, offset: next.frame.minY - top, animate: animate)
            }
        }

        private func move(_ scroll: NSScrollView, content: NSView, offset: CGFloat, animate: Bool) {
            stop()
            scroll.layoutSubtreeIfNeeded()
            let clip = scroll.contentView
            let from = clip.bounds.origin
            followedY = from.y
            let bounds = clip.convert(content.bounds, from: content)
            let rawY = clip.isFlipped ? bounds.minY + offset : bounds.maxY - offset - clip.bounds.height
            let target = clip.constrainBoundsRect(NSRect(origin: NSPoint(x: from.x, y: rawY),
                                                         size: clip.bounds.size)).origin
            guard abs(target.y - from.y) > 0.5 else { return }
            guard animate, let screen = scroll.window?.screen else {
                followedY = target.y
                clip.scroll(to: target)
                scroll.reflectScrolledClipView(clip)
                followedY = clip.bounds.minY
                return
            }
            let start = CACurrentMediaTime()
            var lastY = from.y
            advanceStep = { [weak self, weak scroll] link in
                guard let self, let scroll, scroll.window?.isVisible == true,
                      abs(scroll.contentView.bounds.minY - lastY) < 2 else {
                    self?.stop()
                    return
                }
                let time = min(1, max(0, (link.targetTimestamp - start) / 0.68))
                let fraction = time * time * (3 - 2 * time)
                let clip = scroll.contentView
                let y = from.y + (target.y - from.y) * fraction
                self.followedY = y
                clip.scroll(to: NSPoint(x: from.x, y: y))
                scroll.reflectScrolledClipView(clip)
                lastY = clip.bounds.minY
                self.followedY = lastY
                if time == 1 { self.stop() }
            }
            let link = screen.displayLink(target: self, selector: #selector(advance(_:)))
            link.preferredFrameRateRange = CAFrameRateRange(minimum: 60, maximum: 120, preferred: 120)
            self.link = link
            link.add(to: .main, forMode: .common)
        }

        func interrupt() {
            pending?.cancel()
            pending = nil
            stop()
        }

        func reset() {
            interrupt()
            layout = nil
            followedY = nil
        }

        private func stop() {
            link?.invalidate()
            link = nil
            advanceStep = nil
        }

        @objc private func advance(_ link: CADisplayLink) {
            if self.link === link { advanceStep?(link) }
        }
    }

    private struct FollowMarker: NSViewRepresentable {
        let scroll: FollowScroll

        func makeNSView(context: Context) -> Marker { Marker() }

        func updateNSView(_ view: Marker, context: Context) {
            scroll.connect(view)
        }

        final class Marker: NSView {
            override func hitTest(_ point: NSPoint) -> NSView? { nil }
        }
    }

    @ViewBuilder
    private func lyricStack<Rows: View>(@ViewBuilder rows: () -> Rows) -> some View {
        if attachedStyle == nil {
            LazyVStack(alignment: .leading, spacing: gap, content: rows)
        } else {
            // Fix the row positions before follow-play scrolls so removing an
            // offscreen row cannot revise the estimated scroll offset mid-move.
            VStack(alignment: .leading, spacing: gap, content: rows)
        }
    }

    private struct RowHandoff {
        var activeEnd: Double?
        var leaving: (index: Int, start: Double)?

        var retiringLight: (index: Int, start: Double)?

        func lightEnd(for index: Int, singing: Bool) -> Double? {
            if singing { return activeEnd }
            return retiringLight?.index == index ? retiringLight?.start : nil
        }

        func start(for index: Int, singing: Bool) -> Double? {
            if singing { return activeEnd }
            return leaving?.index == index ? leaving?.start : nil
        }
    }

    // The row timeline can cross the next cue between two scroll updates.
    // Give it the same boundary before and after the row loses focus.
    private func rowHandoff(active: Int?, at position: Double, countdown: LyricCountdown?,
                            vocal: LyricCueIndex?) -> RowHandoff {
        guard let active else { return RowHandoff() }
        var handoff = RowHandoff()
        let fadeDuration = attachedStyle?.daylight == nil ? LyricEffectsV2Tuning.lineExitFadeDuration
            : LightAEDTuning.postPhraseDriftDuration
        if let countdown {
            if !countdown.isIntro && position - countdown.start < fadeDuration {
                handoff.retiringLight = (active, countdown.start)
            }
            if !countdown.isIntro && position - countdown.start < AttachedLyricRow.releaseDuration {
                handoff.leaving = (active, countdown.start)
            }
            return handoff
        }
        func boundary(from index: Int, to next: Int) -> Double {
            guard let vocal else { return lines[next].time }
            let end = vocal.starts[next]
            return LyricCountdown.interludeStart(after: lines[index], before: end, offset: calibration + offset,
                                                  trackDuration: track.duration) ?? end
        }
        if let next = lines.indices.dropFirst(active + 1).first(where: { vocal?.isVocal($0) ?? true }) {
            handoff.activeEnd = boundary(from: active, to: next)
        }
        let start = vocal?.starts[active] ?? lines[active].time
        if position - start < max(AttachedLyricRow.releaseDuration, fadeDuration),
           let previous = (0..<active).last(where: { vocal?.isVocal($0) ?? true }),
           boundary(from: previous, to: active) == start {
            // An interlude has already retired the preceding line.
            handoff.retiringLight = (previous, start)
            if position - start < AttachedLyricRow.releaseDuration { handoff.leaving = (previous, start) }
        }
        return handoff
    }

    @ViewBuilder
    private func lyricRow(_ line: Lyric, active: Bool, releaseStart: Double?, lightStart: Double,
                          lightRelease: Double?, width: CGFloat) -> some View {
        if let attachedStyle {
            AttachedLyricRow(line: line, track: track, offset: offset, calibration: calibration,
                             width: max(1, width), style: attachedStyle,
                             lyricFocus: ExpandedLyricFocus(centerY: attachedFocusY, animated: motion,
                                                            browsing: reading != .follow, gap: gap),
                             active: active, releaseStart: releaseStart, frozen: frozen,
                             lightStart: lightStart, lightRelease: lightRelease)
        } else {
            appearance.styledText(LyricDisplayText(line.text).string, size: appearance.lyricsSize, weight: .semibold)
        }
    }
}

private struct PlaybackProgress: View {
    let track: Track
    let appearance: AppearanceModel
    let colors: [Color]
    let calibration: Double
    let frozen: Bool
    var body: some View {
        TimelineView(.animation(minimumInterval: 0.06, paused: frozen || !track.playing)) { _ in
            let position = track.displayPosition(calibration: calibration, frozen: frozen)
            let rail = MusicProgressRail(position: position, duration: track.duration, estimated: track.estimatedPosition,
                                         appearance: appearance, colors: colors) { EmptyView() }
            rail.accessibilityElement(children: .ignore)
                .accessibilityLabel("播放进度")
                .accessibilityValue(rail.timeLabel)
        }
    }
}

struct MusicProgressRail<Overlay: View>: View {
    let position: Double
    let duration: Double
    let estimated: Bool
    let appearance: AppearanceModel
    let colors: [Color]
    var showsThumb = false
    var thumbHoverX: CGFloat?
    var thumbPressed = false
    @ViewBuilder let overlay: () -> Overlay
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var timeLabel: String { formattedTime(at: position) }

    var body: some View {
        let fraction = duration.isFinite && duration > 0 && position.isFinite ? max(0, min(1, position / duration)) : 0
        return HStack(spacing: 9) {
            GeometryReader { geometry in
                let thumbX = max(5.5, min(geometry.size.width - 5.5, geometry.size.width * fraction))
                let hovered = thumbHoverX.map { abs($0 - thumbX) < 10 } ?? false
                let feedback = thumbPressed ? 2 : hovered ? 1 : 0
                ZStack(alignment: .leading) {
                    ZStack(alignment: .leading) {
                        Capsule().fill(.secondary.opacity(0.48)).frame(height: 4)
                        Capsule().fill(.linearGradient(colors: colors, startPoint: .leading, endPoint: .trailing))
                            .frame(width: geometry.size.width * fraction, height: 4)
                        if showsThumb {
                            let ink = colors.last ?? Color.accentColor
                            Circle().fill(ink.mix(with: .white, by: feedback == 2 ? 0.14 : feedback == 1 ? 0.08 : 0))
                                .frame(width: 11, height: 11)
                                .scaleEffect(feedback == 2 ? 1.19 : feedback == 1 ? 1.10 : 1)
                                .shadow(color: .black.opacity(feedback == 0 ? 0.23 : 0.32),
                                        radius: feedback == 0 ? 1.8 : 2.5, y: 1)
                                .animation(appearance.animation && !reduceMotion ? .easeOut(duration: 0.14) : nil,
                                           value: feedback)
                                .offset(x: thumbX - 5.5)
                        }
                    }
                    .frame(maxHeight: .infinity)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
                    overlay()
                }
            }.frame(height: 17)
            timeDisplay.foregroundStyle(.secondary)
        }
    }

    @ViewBuilder
    private var timeDisplay: some View {
        let value = appearance.styledText(timeLabel, size: 11)
        if showsThumb {
            // Reserve the space for the longest minutes field before the user starts dragging.
            appearance.styledText(formattedTime(at: duration), size: 11).monospacedDigit().fixedSize().hidden()
                .overlay(alignment: .trailing) { value.monospacedDigit().fixedSize() }
        } else {
            value.fixedSize()
        }
    }

    private func formattedTime(at position: Double) -> String {
        (estimated ? "≈ " : "") + "\(clock(position)) / \(clock(duration))"
    }

    private func clock(_ seconds: Double) -> String {
        let value = max(0, Int(exactly: seconds.rounded(.towardZero)) ?? 0)
        return String(format: "%d:%02d", value / 60, value % 60)
    }
}

private struct ScrollingTrackText: View {
    let text: String
    let appearance: AppearanceModel
    let scroll: Bool
    let size: CGFloat
    let weight: Font.Weight
    var linePadding: CGFloat = 5

    var body: some View {
        ScrollingLine(text: text, label: appearance.styledText(text, size: size, weight: weight),
                      textWidth: appearance.textWidth(text, size: size, weight: weight),
                      height: size + linePadding, scroll: scroll)
    }
}

struct ScrollingLine: View {
    let text: String
    let label: Text
    let textWidth: CGFloat
    let height: CGFloat
    let scroll: Bool
    @ViewState private var began = Date.now

    var body: some View {
        GeometryReader { geometry in
            let width = ceil(textWidth)
            let label = label.lineLimit(1)
            let viewport = geometry.size
            ZStack(alignment: .leading) {
                Group {
                    if scroll && width > viewport.width + 2 {
                        TimelineView(.animation(minimumInterval: 1 / 30)) { context in
                            let gap: CGFloat = 24
                            let distance = width + gap
                            let elapsed = max(0, context.date.timeIntervalSince(began) - 1.25)
                            let offset = (elapsed * 27).truncatingRemainder(dividingBy: distance)
                            HStack(spacing: gap) {
                                label.fixedSize().frame(width: width, alignment: .leading)
                                label.fixedSize().frame(width: width, alignment: .leading)
                            }
                            .fixedSize()
                            .offset(x: -offset)
                        }
                        .frame(width: viewport.width, height: viewport.height, alignment: .leading)
                        .mask {
                            LinearGradient(stops: [.init(color: .clear, location: 0), .init(color: .black, location: 0.05),
                                                   .init(color: .black, location: 0.95), .init(color: .clear, location: 1)],
                                           startPoint: .leading, endPoint: .trailing)
                        }
                    } else {
                        label
                    }
                }
                .frame(width: viewport.width, height: viewport.height, alignment: .leading)
                .clipped()
                .accessibilityHidden(true)
                .allowsHitTesting(false)

                // The scroll copies can extend to the right of the artwork. Present one stationary reading frame.
                Color.clear
                    .frame(width: viewport.width, height: viewport.height)
                    .accessibilityElement(children: .ignore)
                    .accessibilityLabel(text)
                    .accessibilityAddTraits(.isStaticText)
            }
        }
        .frame(height: height)
        .onChange(of: text) { _, _ in began = .now }
    }
}
