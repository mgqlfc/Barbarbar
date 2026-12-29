import AppKit
import CryptoKit
import Foundation
import SwiftUI

struct Player: Hashable, Sendable {
    let rawValue: String
    let name: String

    static let netease = Self(rawValue: "com.netease.163music", name: "网易云音乐")
    static let music = Self(rawValue: "com.apple.Music", name: "Apple Music")
    static let spotify = Self(rawValue: "com.spotify.client", name: "Spotify")
    static let legacyReaders = [netease, music, spotify]

    // Identity only. These players continue to use their own system session and
    // don't inherit AppleScript readers or the NetEase accessibility controls.
    private static let desktopMusicNames: [String: String] = [
        "com.netease.163music": "网易云音乐", "com.netease.cloudmusic": "网易云音乐",
        "com.tencent.qqmusicmac": "QQ 音乐", "com.tencent.qqmusic": "QQ 音乐",
        "com.kugou.mac.music": "酷狗音乐", "com.kugou.kugou1002": "酷狗音乐",
        "com.wenyu.kwplayermac": "酷我音乐", "com.soda.music": "汽水音乐",
        "com.migu.migumobilemusic": "咪咕音乐", "cn.toside.music.desktop": "洛雪音乐",
        "com.apple.music": "Apple Music", "com.spotify.client": "Spotify",
        "com.kkbox.electron-app": "KKBOX", "com.amazon.music": "Amazon Music",
        "com.deezer.deezer-desktop": "Deezer", "com.tidal.desktop": "TIDAL",
        "com.qobuz.desktop": "Qobuz", "com.qobuz.qobuzdesktop": "Qobuz",
        "com.sertacozercan.kaset": "Kaset", "com.github.th-ch.youtube-music": "Pear Desktop",
        "cn.toside.anylisten.desktop": "any-listen", "dev.egoist.music": "MyGo Music",
        "com.coppertino.vox": "VOX", "org.cogx.cog": "Cog", "ru.alexfreud.reamp": "reAMP",
        "com.digipine.pineplayer": "Pine Player", "com.digipine.pineplayer.pro": "Pine Player",
        "com.digipine.pineplayer.origin": "Pine Player", "com.foobar2000.mac": "foobar2000",
        "com.swinsian.swinsian": "Swinsian", "tv.plex.plexamp": "Plexamp",
        "com.audirvana.audirvana-studio": "Audirvana", "com.audirvana.audirvana-origin": "Audirvana"
    ]

    static func systemPlayer(identifier: String, localizedName: String?) -> Self {
        Self(rawValue: identifier, name: desktopMusicNames[identifier.lowercased()] ?? localizedName ?? identifier)
    }

    var isKnownDesktopMusic: Bool { Self.desktopMusicNames[rawValue.lowercased()] != nil }

    private static let browsers: Set<String> = [
        "com.apple.safari", "com.apple.safaritechnologypreview", "com.apple.webkit.gpu",
        "org.mozilla.firefox", "org.mozilla.firefoxdeveloperedition", "org.mozilla.nightly", "app.zen-browser.zen",
        "com.google.chrome", "org.chromium.chromium", "com.microsoft.edgemac", "com.brave.browser",
        "com.operasoftware.opera", "com.operasoftware.operagx", "com.operasoftware.operaair",
        "com.operasoftware.operanext", "com.operasoftware.operadeveloper", "com.vivaldi.vivaldi",
        "company.thebrowser.browser", "company.thebrowser.dia", "com.kagi.kagimacos", "com.duckduckgo.macos.browser",
        "com.tencent.qqbrowserappmac", "com.quark.desktop", "com.naver.whale"
    ]

    var isBrowser: Bool {
        let id = rawValue.lowercased()
        return Self.browsers.contains { id == $0 || id.hasPrefix($0 + ".") }
    }

    static func == (lhs: Self, rhs: Self) -> Bool { lhs.rawValue == rhs.rawValue }
    func hash(into hasher: inout Hasher) { hasher.combine(rawValue) }
}

enum LyricMediaKind: Equatable, Sendable {
    case music, playbackOnly, uncertain

    func allowsLyrics(manualSearch: Bool) -> Bool {
        self == .music || (self == .uncertain && manualSearch)
    }
}

enum BrowserLyricOrigin: Equatable, Sendable {
    case musicSite, videoSite, unverified
}

struct Track: Equatable, Sendable {
    let player: Player
    let title: String
    var artist: String
    let album: String
    var duration: Double
    var position: Double
    var playing: Bool
    let artworkURL: URL?
    let pid: pid_t
    var observedAt: Date
    var catalogID: String? = nil
    var estimatedPosition = false
    var systemSession = false
    var playbackRate = 1.0
    var webDurationVerified = false
    var lyricMediaKind: LyricMediaKind = .music
    var browserLyricOrigin: BrowserLyricOrigin?
    // Only the displayed playhead has continuity. Transport, editing and
    // seek confirmation must always be able to read the player's raw time.
    struct PlaybackTransition: Equatable, Sendable {
        let toggledAt: Date
        let sampledAt: Date
        let error: Double
        let duration: TimeInterval
    }
    private(set) var playbackTransition: PlaybackTransition?
    var key: String {
        if player == .netease, let catalogID { return player.rawValue + "|" + catalogID }
        return [player.rawValue, title, artist, album, String(Int(duration))].joined(separator: "|")
    }

    func lyricKind(onlyVerifiedWebMusic: Bool) -> LyricMediaKind {
        guard let browserLyricOrigin, lyricMediaKind != .playbackOnly else { return lyricMediaKind }
        if browserLyricOrigin == .videoSite { return .playbackOnly }
        if browserLyricOrigin == .musicSite { return .music }
        return onlyVerifiedWebMusic ? .playbackOnly : lyricMediaKind
    }

    var isUnverifiedBrowserPlayback: Bool {
        guard let browserLyricOrigin else { return false }
        return browserLyricOrigin != .musicSite || lyricMediaKind == .playbackOnly
    }

    var isVerifiedMusic: Bool {
        lyricKind(onlyVerifiedWebMusic: true) == .music
    }

    func sharesPlayer(with other: Track) -> Bool {
        player == other.player && pid == other.pid
    }

    func keepsSelection(over other: Track?) -> Bool {
        guard systemSession, pid > 0, isVerifiedMusic else { return false }
        guard let other else { return true }
        guard !sharesPlayer(with: other) else { return false }
        return other.isUnverifiedBrowserPlayback
    }

    func position(at now: Date) -> Double {
        let elapsed = position + (playing ? now.timeIntervalSince(observedAt) * playbackRate : 0)
        return min(duration > 0 ? duration : .infinity, max(0, elapsed))
    }

    func presentationPosition(at now: Date) -> Double {
        let raw = position(at: now)
        guard let transition = playbackTransition, transition.error != 0 else { return raw }
        let t = playing ? max(0, now.timeIntervalSince(transition.sampledAt)) / transition.duration : 0
        guard t < 1 else { return raw }
        let remaining = (1 - t) * (1 - t) * (1 + 2 * t)
        return min(duration > 0 ? duration : .infinity, max(0, raw + transition.error * remaining))
    }

    mutating func updatePresentation(after prior: Track?, at now: Date, seeking: Bool) {
        playbackTransition = nil
        guard !seeking, let prior, sharesPlayer(with: prior), key == prior.key else { return }
        let changed = playing != prior.playing
        let raw = position(at: now)
        if !changed, playbackRate == prior.playbackRate, abs(raw - prior.position(at: now)) < 0.000_001 {
            // A duplicate notification must not restart a correction in flight.
            playbackTransition = prior.playbackTransition
            return
        }
        let toggle = changed ? now : prior.playbackTransition?.toggledAt
        guard let toggle, (0...1.25).contains(now.timeIntervalSince(toggle)) else { return }
        let error = prior.presentationPosition(at: now) - raw
        // A second pause report can arrive after the decoder drains. Keep
        // the ink still, then absorb the small difference only during play.
        guard abs(error) <= 0.32, !(playing && duration > 0 && raw >= duration) else { return }
        let rate = max(0.01, playbackRate)
        let span = playing ? max(0.24, 6 * abs(error) / rate) : 1
        playbackTransition = PlaybackTransition(toggledAt: toggle, sampledAt: now, error: error, duration: span)
    }

    func displayPosition(at now: Date = .now, calibration: Double, frozen: Bool = false) -> Double {
        let position = lyricPosition(at: now, offset: calibration, frozen: frozen)
        return min(duration > 0 ? duration : .infinity, max(0, position))
    }

    func lyricPosition(at now: Date = .now, offset: Double, frozen: Bool = false) -> Double {
        (frozen ? position : presentationPosition(at: now)) + offset
    }

    mutating func setPlaybackPosition(_ seconds: Double, at now: Date = .now) {
        position = min(duration > 0 ? duration : .infinity, max(0, seconds))
        observedAt = now
        playbackTransition = nil
    }
}

enum PlayerBridge {
    static func read(_ player: Player, pid: pid_t) async -> Result<Track?, ScriptError> {
        let artwork = player == .spotify ? "artwork url" : "\"\""
        let duration = player == .spotify ? "(duration / 1000)" : "duration"
        let script = """
        with timeout of 4 seconds
            tell application id "\(player.rawValue)"
                if not running then return ""
                set stateText to player state as text
                if stateText is "stopped" then return ""
                set positionText to player position as text
                tell current track
                    set coverURL to ""
                    try
                        set coverURL to \(artwork)
                    end try
                    set fields to {stateText, name as text, artist as text, album as text, \(duration) as text, positionText, coverURL}
                end tell
                set AppleScript's text item delimiters to ASCII character 31
                return fields as text
            end tell
        end timeout
        """
        switch await run(script) {
        case .failure(let error): return .failure(error)
        case .success(let text):
            let parts = text.split(separator: "\u{001F}", omittingEmptySubsequences: false).map(String.init)
            guard parts.count == 7, !parts[1].isEmpty else { return .success(nil) }
            let duration = min(86400, max(0, number(parts[4])))
            let artworkURL = URL(string: parts[6]).flatMap { $0.scheme == "https" ? $0 : nil }
            return .success(Track(player: player, title: parts[1], artist: parts[2], album: parts[3],
                                  duration: duration, position: number(parts[5]), playing: parts[0] == "playing",
                                  artworkURL: artworkURL, pid: pid, observedAt: .now))
        }
    }

    static func downloadArtwork(at url: URL, timeout: TimeInterval, neteaseOnly: Bool = false) async -> Data? {
        guard let (data, response) = try? await URLSession.shared.data(for: URLRequest(url: url, timeoutInterval: timeout)),
              let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode),
              data.count <= 8_000_000 else { return nil }
        if neteaseOnly {
            guard let source = http.url, source.scheme == "https",
                  NeteaseBridge.isArtworkHost(source.host) else { return nil }
        }
        return data
    }

    static func artwork(for track: Track) async -> Data? {
        if let url = track.artworkURL {
            return await downloadArtwork(at: url, timeout: 8)
        }
        guard track.player == .music,
              let folder = try? FileManager.default.url(for: .itemReplacementDirectory, in: .userDomainMask,
                    appropriateFor: FileManager.default.temporaryDirectory, create: true) else { return nil }
        defer { try? FileManager.default.removeItem(at: folder) }
        let file = folder.appending(path: "artwork")
        let path = file.path.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"")
        let result = await run("""
        with timeout of 4 seconds
            tell application id "\(track.player.rawValue)"
                if not running then return ""
                set imageData to raw data of artwork 1 of current track
            end tell
            set outputFile to open for access POSIX file "\(path)" with write permission
            try
                write imageData to outputFile
            on error messageText number errorNumber
                close access outputFile
                error messageText number errorNumber
            end try
            close access outputFile
        end timeout
        """)
        guard case .success = result else { return nil }
        return try? Data(contentsOf: file)
    }

    struct ScriptError: Error {
        let output: String
        var denied: Bool { output.contains("-1743") }
    }

    private static func number(_ text: String) -> Double {
        let value = Double(text.replacingOccurrences(of: ",", with: ".")) ?? 0
        return value.isFinite ? value : 0
    }

    private static func run(_ script: String) async -> Result<String, ScriptError> {
        let result = await MediaSubprocess.capture(URL(fileURLWithPath: "/usr/bin/osascript"),
                                                   arguments: ["-e", script], timeout: 8, mergeError: true)
        switch result {
        case .exited(let status, let data):
            var text = String(decoding: data, as: UTF8.self)
            if text.last?.isNewline == true { text.removeLast() }
            return status == 0 ? .success(text) : .failure(.init(output: text))
        case .failed(let failure):
            return .failure(.init(output: failure.message))
        }
    }
}

struct Lyric: Identifiable, Sendable, Codable, Equatable {
    struct Word: Sendable, Codable, Equatable {
        let time: Double
        let duration: Double
        let text: String
    }

    let time: Double
    let text: String
    var translation: String? = nil
    var words: [Word] = []
    var id: Double { time }

    var firstWordTime: Double? {
        words.first { $0.time.isFinite && $0.time >= 0 &&
            !$0.text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        }?.time
    }

    var vocalStartTime: Double { firstWordTime ?? time }

    var isVocalLine: Bool {
        let spokenText = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return time.isFinite && time >= 0 && !spokenText.isEmpty && !Self.isNonVocalText(spokenText)
    }

    private static let creditPattern = try! NSRegularExpression(
        pattern: #"""
        ^\s*(?:
            (?:作[词詞曲](?:人|者)? | [编編]曲(?:人|者)? | 填[词詞](?:人|者)? | [词詞]曲
              | [制製]作(?:人)? | 演唱(?:者)? | 歌手 | [艺藝]人 | 音[乐樂]人
              | 混音(?:[师師])? | [录錄]音(?:[师師])? | 和[声聲] | [监監][制製]
              | Lyrics\s+by | Composed\s+by | Composer | Arranger | Producer)
            \s*[,，]?\s*(?:[:：]|[-‐‑‒–—―−－]+)
          | [词詞曲]\s*[:：]
        )
        """#,
        options: [.caseInsensitive, .allowCommentsAndWhitespace])

    static func isCreditText(_ text: String) -> Bool {
        creditPattern.firstMatch(in: text, range: NSRange(text.startIndex..<text.endIndex, in: text)) != nil
    }

    static func isNonVocalText(_ text: String) -> Bool {
        let instrumental = /^(?:(?:此歌曲为)?(?:没有填词的)?纯音乐(?:[，,]\s*请(?:您)?欣赏)?|\[?instrumental(?:\s+version)?\]?|no lyrics(?: available)?)[。！!.]?$/
            .ignoresCase()
        return isCreditText(text) || text.firstMatch(of: instrumental) != nil
    }

    static func firstVocal(in lyrics: [Lyric], for track: Track, acceptsManualText: Bool = false,
                           skipsOpeningTrackInfo: Bool = false) -> (index: Int, time: Double)? {
        let title = track.title.trimmingCharacters(in: .whitespacesAndNewlines)
        let artist = track.artist.trimmingCharacters(in: .whitespacesAndNewlines)
        let trackInfo = skipsOpeningTrackInfo ? OpeningTrackInfo(track: track) : nil
        var lastCreditTime: Double?
        var manualFallback: (index: Int, time: Double)?
        for (index, lyric) in lyrics.enumerated() {
            let text = lyric.text.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !text.isEmpty, lyric.time.isFinite, lyric.time >= 0 else { continue }
            let isMetadata = isNonVocalText(text)
            if isMetadata, trackInfo != nil {
                lastCreditTime = lyric.time
                continue
            }
            if isMetadata && !acceptsManualText { continue }
            let wordTime = lyric.firstWordTime
            if let trackInfo {
                switch trackInfo.field(in: text) {
                case .labeled:
                    lastCreditTime = lyric.time
                    continue
                case let .standalone(key) where wordTime == nil:
                    // Unlabeled names can also be the first lyric. Require a nearby
                    // credit or a different piece of track information.
                    let followsCredit = lastCreditTime.map { (0...3).contains(lyric.time - $0) } ?? false
                    if followsCredit || lyrics.dropFirst(index + 1).prefix(2).contains(where: {
                        guard (0...3).contains($0.time - lyric.time) else { return false }
                        let next = $0.text.trimmingCharacters(in: .whitespacesAndNewlines)
                        if isNonVocalText(next) { return true }
                        switch trackInfo.field(in: next) {
                        case .labeled: return true
                        case let .standalone(other): return other != key && $0.firstWordTime == nil
                        case nil: return false
                        }
                    }) {
                        lastCreditTime = lyric.time
                        continue
                    }
                default: break
                }
            }
            let vocal = (index: index, time: wordTime ?? lyric.time)
            if acceptsManualText {
                if track.duration.isFinite, track.duration > 0, vocal.time >= track.duration { continue }
                // Keep recognized headers out of the intro when a vocal line follows.
                if manualFallback == nil { manualFallback = vocal }
            }
            if isMetadata { continue }
            if wordTime != nil { return vocal }
            if trackInfo == nil, lyric.time <= 2,
               text.compare(title, options: .caseInsensitive) == .orderedSame ||
               text.compare(artist, options: .caseInsensitive) == .orderedSame { continue }
            return vocal
        }
        return manualFallback
    }

    private struct OpeningTrackInfo {
        enum Field {
            case labeled, standalone(String)
        }

        private let title: String
        private let credits: Set<String>

        init(track: Track) {
            let title = Self.key(track.title)
            self.title = title
            let performers = track.artist.split(whereSeparator: { "/／、;；".contains($0) }).map(String.init)
            credits = Set(([track.artist, track.album] + performers).map(Self.key)
                .filter { $0.count >= 2 && $0 != title })
        }

        func field(in text: String) -> Field? {
            let label = /^(?:\[(?:ti|ar|al)\s*[:：][^\]]+\]|(?:歌曲|曲名|歌名|艺人|专辑|制作人|发行|Title|Artist|Album|Produced by|Written by)\s*[:：]\s*\S)/.ignoresCase()
            if text.firstMatch(of: label) != nil { return .labeled }
            let key = Self.key(text)
            guard !key.isEmpty else { return nil }
            if key == title || credits.contains(key) { return .standalone(key) }
            if !title.isEmpty, credits.contains(where: { key == title + $0 || key == $0 + title }) { return .labeled }
            return nil
        }

        private static func key(_ value: String) -> String {
            value.folding(options: [.caseInsensitive, .widthInsensitive], locale: nil)
                .filter { $0.isLetter || $0.isNumber }
        }
    }

    static func hasSyncedVocals(in lyrics: [Lyric], for track: Track, acceptsManualText: Bool = false) -> Bool {
        guard let first = firstVocal(in: lyrics, for: track, acceptsManualText: acceptsManualText) else { return false }
        return !track.duration.isFinite || track.duration <= 0 || first.time < track.duration
    }

    static func parse(_ input: String) -> [Lyric] {
        guard input.utf8.count <= 1_048_576 else { return [] }
        let offsetMatch = input.firstMatch(of: /\[offset:([+-]?\d+)\]/.ignoresCase())
        let offset = max(-3600, min(3600, (offsetMatch.flatMap { Double($0.1) } ?? 0) / 1000))
        let tag = /\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]/
        var lines: [Double: [String]] = [:]
        for line in input.split(whereSeparator: \.isNewline) {
            let text = line.replacing(tag, with: "").trimmingCharacters(in: .whitespaces)
            guard !text.isEmpty else { continue }
            for match in line.matches(of: tag) {
                guard let minutes = Double(match.1), let seconds = Double(match.2), seconds < 60 else { continue }
                let fraction = match.3.flatMap { Double("0." + $0) } ?? 0
                let at = (max(0, minutes * 60 + seconds + fraction - offset) * 1000).rounded() / 1000
                if !(lines[at]?.contains(text) ?? false) { lines[at, default: []].append(text) }
            }
        }
        return lines.sorted(by: { $0.key < $1.key }).map { .init(time: $0.key, text: $0.value.joined(separator: "\n")) }
    }

    static func parse(_ original: String?, translation: String?, wordTiming: String? = nil,
                      wordTranslation: String? = nil) -> [Lyric] {
        let timedLines = wordTiming.map(parseWordTiming) ?? []
        var lines = timedLines.isEmpty ? (original.map(parse) ?? []) : timedLines
        if !timedLines.isEmpty, let wordTranslation {
            addTranslations(parse(wordTranslation), to: &lines)
        }
        if let translation { addTranslations(parse(translation), to: &lines) }
        return lines
    }

    private static func parseWordTiming(_ input: String) -> [Lyric] {
        guard input.utf8.count <= 1_048_576 else { return [] }
        let lineTag = /^\[(\d{1,9}),(\d{1,9})\]/
        let wordTag = /\((\d{1,9}),(\d{1,9}),\d+\)/
        var lines: [Double: Lyric] = [:]
        for line in input.split(whereSeparator: \.isNewline) {
            guard let header = line.firstMatch(of: lineTag), let start = Double(header.1),
                  let duration = Double(header.2), duration > 0 else { continue }
            let payload = line[header.range.upperBound...]
            let tags = payload.matches(of: wordTag)
            guard tags.first?.range.lowerBound == payload.startIndex else { continue }
            var words: [Word] = []
            for index in tags.indices {
                let tag = tags[index]
                let next = index + 1
                let end = tags.indices.contains(next) ? tags[next].range.lowerBound : payload.endIndex
                let text = payload[tag.range.upperBound..<end]
                guard let wordStart = Double(tag.1), let wordDuration = Double(tag.2), !text.isEmpty else { continue }
                words.append(.init(time: wordStart / 1000, duration: wordDuration / 1000, text: String(text)))
            }
            let text = words.map(\.text).joined()
            guard !text.trimmingCharacters(in: .whitespaces).isEmpty else { continue }
            let time = start / 1000
            if lines[time] == nil { lines[time] = Lyric(time: time, text: text, words: words) }
        }
        return lines.values.sorted { $0.time < $1.time }
    }

    static func addTranslations(_ translated: [Lyric], to lines: inout [Lyric]) {
        var index = 0
        for line in lines.indices {
            let time = lines[line].time
            while translated.indices.contains(index + 1),
                  abs(translated[index + 1].time - time) < abs(translated[index].time - time) {
                index += 1
            }
            guard translated.indices.contains(index), abs(translated[index].time - time) <= 0.2 else { continue }
            let nextLine = line + 1
            let translatedTime = translated[index].time
            if lines.indices.contains(nextLine), abs(lines[nextLine].time - translatedTime) < abs(time - translatedTime) {
                continue
            }
            let candidate = translated[index].text
            index += 1
            if lines[line].translation == nil, candidate != lines[line].text.trimmingCharacters(in: .whitespaces) {
                lines[line].translation = candidate
            }
        }
    }
}

let neutralCoverColors = [Color(red: 0.54, green: 0.60, blue: 0.85),
                          Color(red: 0.65, green: 0.58, blue: 0.87)]

private struct CoverRGB {
    let r: Double, g: Double, b: Double

    var value: Double { max(r, g, b) }
    var chroma: Double { value - min(r, g, b) }
    var hue: Double {
        guard chroma > 0 else { return 0 }
        let segment: Double
        if value == r { segment = ((g - b) / chroma + 6).truncatingRemainder(dividingBy: 6) }
        else if value == g { segment = (b - r) / chroma + 2 }
        else { segment = (r - g) / chroma + 4 }
        return segment * 60
    }
    var color: Color { Color(red: r / 255, green: g / 255, blue: b / 255) }
    var lifted: CoverRGB {
        guard value > 0, value < 176 else { return self }
        let gain = 176 / value
        return .init(r: r * gain, g: g * gain, b: b * gain)
    }

    func distance(from other: CoverRGB) -> Double {
        let red = r - other.r, green = g - other.g, blue = b - other.b
        return sqrt(red * red + green * green + blue * blue)
    }

    func hueDistance(from other: CoverRGB) -> Double {
        let distance = abs(hue - other.hue)
        return min(distance, 360 - distance)
    }
}

private struct CoverBin {
    static let hueSeparation = 30.0
    var r = 0, g = 0, b = 0, count = 0

    var color: CoverRGB {
        let n = Double(count)
        return CoverRGB(r: Double(r) / n, g: Double(g) / n, b: Double(b) / n)
    }

    mutating func add(_ other: Self) {
        r += other.r
        g += other.g
        b += other.b
        count += other.count
    }
}

enum CoverColorMode: String, CaseIterable, Codable {
    case spotlight, area, harmony

    var title: String {
        switch self {
        case .spotlight: "拾光"
        case .area: "原彩"
        case .harmony: "和声"
        }
    }

    var help: String {
        switch self {
        case .spotlight: "优先选醒目的颜色，搭配相近色。"
        case .area: "保留封面上面积最大的两个色系。"
        case .harmony: "兼顾面积和醒目程度，反差大时柔化副色。"
        }
    }
}

struct CoverPalette: Equatable {
    let colors: [Color]
    var translationAccent: Color?

    static let neutral = CoverPalette(colors: neutralCoverColors)

    static func vividColor(_ color: Color) -> NSColor? {
        guard let rgb = NSColor(color).usingColorSpace(.sRGB) else { return nil }
        return NSColor(hue: rgb.hueComponent, saturation: min(1, rgb.saturationComponent * 1.33),
                       brightness: rgb.brightnessComponent, alpha: 1).usingColorSpace(.sRGB) ?? rgb
    }

    // Same companion ink for the default singer/translation pair and a cover accent.
    static func companionInk(_ tint: NSColor, dark: Bool) -> NSColor {
        let ink: NSColor = dark ? .white : NSColor(srgbRed: 0.07, green: 0.11, blue: 0.16, alpha: 1)
        return tint.blended(withFraction: dark ? 0.52 : 0.68, of: ink) ?? ink
    }
}

private extension CoverRGB {
    var tonalPair: [Color] {
        let primary = lifted
        let lift = (primary.r + primary.g + primary.b) / 3 < 155 ? 255.0 * 0.24 : 0
        let next = CoverRGB(r: primary.r * 0.76 + lift, g: primary.g * 0.76 + lift, b: primary.b * 0.76 + lift)
        return [primary.color, next.color]
    }

    func softened(by weight: Double) -> CoverRGB {
        let gray = 181 + (value - 176) * 0.25
        func soften(_ x: Double) -> Double { x + (gray - x) * weight }
        return CoverRGB(r: soften(r), g: soften(g), b: soften(b))
    }
}

private struct CoverHues {
    var dominant: [CoverRGB] = []
    var translationAccent: CoverRGB?

    func harmonized(focus: CoverRGB) -> [Color] {
        let a = dominant[0].lifted, b = dominant[1].lifted
        let promote = focus.hueDistance(from: b) < min(CoverBin.hueSeparation, focus.hueDistance(from: a))
        let main = promote ? b : a, companion = promote ? a : b
        // Preserve analogous pairs. Pull the secondary color toward gray only
        // when the two large regions compete in both saturation and hue.
        let distance = main.hueDistance(from: companion)
        let t = min(1, max(0, (distance - 80) / 72))
        let saturation = min(main.chroma / main.value, companion.chroma / companion.value)
        let weight = 0.72 * (t * t * (3 - 2 * t)) * min(1, max(0, (saturation - 0.22) / 0.45))
        let useFocus = weight > 0 && focus.hueDistance(from: main) < 18 && focus.value > main.value
        return [(useFocus ? focus : main).color, companion.softened(by: weight).color]
    }
}

private func dominantCoverHues(_ bins: [CoverBin], visiblePixels: Int) -> CoverHues {
    // Group shades before lifting dark colors. Ten-degree buckets bound the work
    // even when a photograph fills hundreds of RGB bins.
    guard bins.count > 1 else { return CoverHues() }
    var buckets = [CoverBin](repeating: CoverBin(), count: 36)
    for bin in bins {
        let index = Int(bin.color.hue / 10) % buckets.count
        buckets[index].add(bin)
    }
    var groups = buckets.filter { $0.count > 0 }
    let coloredPixels = groups.reduce(0) { $0 + $1.count }

    // Merge the nearest neighbors around the hue circle, including reds at 359°/0°.
    while groups.count > 1 {
        groups.sort { $0.color.hue < $1.color.hue }
        var nearest: (Int, Int)?
        var gap = CoverBin.hueSeparation
        for i in groups.indices {
            let j = (i + 1) % groups.count
            let distance = groups[i].color.hueDistance(from: groups[j].color)
            if distance < gap {
                gap = distance
                nearest = (i, j)
            }
        }
        guard let (i, j) = nearest else { break }
        let neighbor = groups[j]
        groups[i].add(neighbor)
        groups.remove(at: j)
    }
    // A single hue already has a tonal pairing. Leave its original samples intact.
    guard groups.count > 1 else { return CoverHues() }
    // Require 4% of visible area and 8% of chromatic area to exclude small logos.
    let minimumArea = max(Double(visiblePixels) * 0.04, Double(coloredPixels) * 0.08)
    let ranked = groups.sorted { $0.count > $1.count }
    let large = ranked.prefix { Double($0.count) >= minimumArea }
    let dominant = large.prefix(2).map(\.color)
    guard !dominant.isEmpty else { return CoverHues() }

    // A small, vivid, contrasting patch can tint the translation alone. Reject single
    // pixels, dull edges and near-duplicates of either background family.
    let accent = ranked.dropFirst(large.count).filter { bin in
        let c = bin.color
        return bin.count >= 5 && c.value >= 165 && c.chroma >= 100 &&
            c.chroma / c.value >= 0.56 && dominant.allSatisfy { c.hueDistance(from: $0) >= 60 }
    }.max { $0.color.chroma * sqrt(Double($0.count)) < $1.color.chroma * sqrt(Double($1.count)) }
    // Prefer the vivid core over edge pixels mixed with the background.
    let ink = accent.map { group in
        let core = bins.filter { $0.count >= 3 && $0.color.hueDistance(from: group.color) < 18 }
            .max { $0.color.chroma < $1.color.chroma }
        return core?.color ?? group.color
    }
    return CoverHues(dominant: dominant, translationAccent: ink)
}

private func prominentPair(_ bins: [CoverBin]) -> (primary: CoverRGB, colors: [Color]) {
    let samples = bins.map { (color: $0.color, count: Double($0.count)) }
    let bright = samples.filter { $0.color.value >= 160 }
    let candidates = bright.isEmpty ? samples : bright
    func prominence(_ color: CoverRGB, count: Double) -> Double {
        sqrt(count) * (0.25 + color.chroma / color.value) * (0.35 + 0.65 * color.value / 255)
    }
    let best = candidates.max(by: { prominence($0.color, count: $0.count) < prominence($1.color, count: $1.count) }) ?? samples[0]
    let primary = best.color.lifted
    let matches = samples.compactMap { choice -> (color: CoverRGB, score: Double)? in
        let color = choice.color.lifted
        let distance = color.distance(from: primary), hueDistance = color.hueDistance(from: primary)
        guard distance >= 18, hueDistance <= 60 else { return nil }
        return (color, sqrt(choice.count) * min(90, distance) * (1 - hueDistance / 120))
    }
    if let next = matches.max(by: { $0.score < $1.score }) { return (primary, [primary.color, next.color.color]) }
    return (primary, primary.tonalPair)
}

@MainActor
func extractCoverPalette(_ image: NSImage, mode: CoverColorMode) -> CoverPalette {
    var rect = CGRect(origin: .zero, size: image.size)
    let side = 32
    guard let source = image.cgImage(forProposedRect: &rect, context: nil, hints: nil),
          let space = CGColorSpace(name: CGColorSpace.sRGB),
          let context = CGContext(data: nil, width: side, height: side, bitsPerComponent: 8, bytesPerRow: side * 4,
                                  space: space, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)
    else { return .neutral }
    context.draw(source, in: CGRect(x: 0, y: 0, width: side, height: side))
    guard let pixels = context.data?.assumingMemoryBound(to: UInt8.self) else { return .neutral }

    var bins: [Int: CoverBin] = [:]
    var visiblePixels = 0, dimChroma = 0
    var dim = CoverBin()
    for index in stride(from: 0, to: side * side * 4, by: 4) {
        let alpha = Double(pixels[index + 3]) / 255
        guard alpha >= 180.0 / 255 else { continue }
        visiblePixels += 1
        let r = min(255, Int((Double(pixels[index]) / alpha).rounded()))
        let g = min(255, Int((Double(pixels[index + 1]) / alpha).rounded()))
        let b = min(255, Int((Double(pixels[index + 2]) / alpha).rounded()))
        let high = max(r, g, b), low = min(r, g, b)
        guard high >= 22, high - low >= 8, Double(high - low) / Double(high) >= 0.18 else { continue }
        if high < 40 || high - low < 24 {
            if high <= 112 {
                dim.add(CoverBin(r: r, g: g, b: b, count: 1))
                dimChroma += high - low
            }
            continue
        }
        let key = ((r >> 5) << 6) | ((g >> 5) << 3) | (b >> 5)
        bins[key, default: CoverBin()].add(CoverBin(r: r, g: g, b: b, count: 1))
    }

    if bins.isEmpty {
        // Before falling back to blue/lilac, require a broad, consistent dark
        // hue. Opposing colors and near-black JPEG noise should stay neutral.
        guard dim.count >= 12, dim.count * 5 >= visiblePixels,
              dim.color.chroma >= 0.75 * Double(dimChroma) / Double(dim.count) else { return .neutral }
        return CoverPalette(colors: dim.color.tonalPair)
    }

    let ordered = bins.keys.sorted().compactMap { bins[$0] }
    if mode == .spotlight { return CoverPalette(colors: prominentPair(ordered).colors) }

    let hues = dominantCoverHues(ordered, visiblePixels: visiblePixels)
    let colors: [Color]
    if hues.dominant.count == 2 {
        colors = mode == .area ? hues.dominant.map { $0.lifted.color }
            : hues.harmonized(focus: prominentPair(ordered).primary)
    } else if let main = hues.dominant.first {
        let tonal = ordered.filter { $0.color.hueDistance(from: main) < CoverBin.hueSeparation }
        colors = tonal.isEmpty ? main.tonalPair : prominentPair(tonal).colors
    } else {
        colors = prominentPair(ordered).colors
    }
    return CoverPalette(colors: colors, translationAccent: mode == .harmony ? hues.translationAccent?.color : nil)
}

@MainActor
func softenCoverLight(_ color: Color, saturation: Double, light: Bool) -> Color {
    guard let rgb = NSColor(color).usingColorSpace(.sRGB) else { return color }
    let r = rgb.redComponent, g = rgb.greenComponent, b = rgb.blueComponent
    let high = max(r, g, b), low = min(r, g, b)
    let delta = high - low
    guard delta > 0.00001 else { return color }
    let originalLightness = (high + low) / 2
    let chroma = delta / (1 - abs(2 * originalLightness - 1))
    let luminosity = light ? 0.78 + originalLightness * 0.10 : min(0.68, max(0.54, originalLightness))
    let h = CoverRGB(r: r, g: g, b: b).hue / 60
    let c = (1 - abs(2 * luminosity - 1)) * chroma * saturation
    let x = c * (1 - abs(h.truncatingRemainder(dividingBy: 2) - 1))
    let m = luminosity - c / 2
    let channels: (Double, Double, Double) = switch h {
    case ..<1: (c, x, 0)
    case ..<2: (x, c, 0)
    case ..<3: (0, c, x)
    case ..<4: (0, x, c)
    case ..<5: (x, 0, c)
    default: (c, 0, x)
    }
    return Color(red: channels.0 + m, green: channels.1 + m, blue: channels.2 + m)
}

func lyricCacheKey(_ text: String) -> String {
    SHA256.hash(data: Data(text.utf8)).map { String(format: "%02x", $0) }.joined()
}
