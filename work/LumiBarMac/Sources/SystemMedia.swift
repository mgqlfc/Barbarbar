import AppKit
import Foundation
import Synchronization

enum SystemMedia {
    struct Snapshot: Decodable, Sendable {
        private struct MetadataField: Decodable, Sendable {
            let text: String?
            let flag: Bool?

            init(from decoder: Decoder) throws {
                let value = try decoder.singleValueContainer()
                text = try? value.decode(String.self)
                flag = (try? value.decode(Bool.self))
                    ?? (try? value.decode(Int.self)).flatMap { (0...1).contains($0) ? $0 == 1 : nil }
            }
        }

        let bundleIdentifier: String?
        let processIdentifier: Int32?
        let title: String?
        let artist: String?
        let album: String?
        let durationMicros: Double?
        let elapsedTimeMicros: Double?
        let timestampEpochMicros: Double?
        let playing: Bool?
        let playbackRate: Double?
        let artworkData: String?
        private let mediaType: MetadataField?
        private let isMusicApp: MetadataField?
        private let isAdvertisement: MetadataField?
        private let contentItemIdentifier: MetadataField?

        private var durationSeconds: Double { min(86_400, max(0, (durationMicros ?? 0) / 1_000_000)) }

        private func browserLyricOrigin(for player: Player) -> BrowserLyricOrigin? {
            guard player.isBrowser else { return nil }
            guard let content = contentItemIdentifier?.text else { return .unverified }
            if content.hasPrefix("spotify:track:") { return .musicSite }
            if content.hasPrefix("spotify:episode:") { return .videoSite }
            guard let url = URLComponents(string: content), url.scheme?.lowercased() == "https",
                  url.user == nil, url.password == nil, (url.port == nil || url.port == 443),
                  let host = url.host?.lowercased() else { return .unverified }
            let path = url.path.lowercased().split(separator: "/").map(String.init)
            switch host {
            case "music.apple.com" where path.contains("music-video"): return .videoSite
            case "music.apple.com", "music.youtube.com": return .musicSite
            case "open.spotify.com" where path.contains("episode") || path.contains("show"): return .videoSite
            case "open.spotify.com" where path.contains("track"): return .musicSite
            case "y.qq.com" where path.contains("songdetail") || path.contains("song") || path.contains("player"):
                return .musicSite
            case "music.163.com" where path.first == "song" || url.fragment?.hasPrefix("/song?") == true:
                return .musicSite
            case "www.kugou.com", "kugou.com": return path.first == "song" ? .musicSite : .unverified
            case "www.kuwo.cn", "kuwo.cn": return path.first == "play_detail" ? .musicSite : .unverified
            case "music.migu.cn" where path.contains("song"): return .musicSite
            case "www.deezer.com", "deezer.com":
                return path.contains("episode") ? .videoSite : path.contains("track") ? .musicSite : .unverified
            case "listen.tidal.com", "tidal.com": return path.contains("track") ? .musicSite : .unverified
            case "play.qobuz.com", "www.qobuz.com": return path.contains("track") ? .musicSite : .unverified
            case "music.amazon.com", "music.amazon.co.uk", "music.amazon.co.jp", "music.amazon.de",
                 "music.amazon.fr", "music.amazon.ca", "music.amazon.it", "music.amazon.es",
                 "music.amazon.com.au", "music.amazon.com.br", "music.amazon.com.mx":
                return path.first == "tracks" ? .musicSite : path.first == "podcasts" ? .videoSite : .unverified
            case "youtu.be", "b23.tv", "bilibili.com", "youtube.com": return .videoSite
            default:
                return host.hasSuffix(".bilibili.com") || host.hasSuffix(".youtube.com") ? .videoSite : .unverified
            }
        }

        private func lyricMediaKind(for player: Player, origin: BrowserLyricOrigin?) -> LyricMediaKind {
            if isAdvertisement?.flag == true { return .playbackOnly }
            if origin == .videoSite { return .playbackOnly }
            switch mediaType?.text?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() {
            case "video", "movie", "podcast", "mrmediaremotemediatypevideo", "mrmediaremotemediatypepodcast",
                 "kmrmediaremotenowplayinginfotypevideo":
                return .playbackOnly
            case "music", "mrmediaremotemediatypemusic", "kmrmediaremotenowplayinginfotypemusic":
                return .music
            default:
                break
            }
            if contentItemIdentifier?.text?.hasPrefix("spotify:episode:") == true { return .playbackOnly }
            return origin == .musicSite || player.isKnownDesktopMusic || isMusicApp?.flag == true ? .music : .uncertain
        }

        func matches(_ track: Track) -> Bool {
            matchesSession(track) && title == track.title
        }

        func matchesRecording(_ track: Track) -> Bool {
            return matches(track)
                && (artist?.isEmpty != false || track.artist.isEmpty || artist == track.artist)
                && (album?.isEmpty != false || track.album.isEmpty || album == track.album)
                && (durationSeconds == 0 || track.duration <= 0 || abs(durationSeconds - track.duration) < 1
                    || track.webDurationVerified)
        }

        private func matchesSession(_ track: Track) -> Bool {
            bundleIdentifier == track.player.rawValue
                && (processIdentifier == nil || processIdentifier == track.pid)
        }

        func matches(_ track: Track, allowingTrackChanges: Bool) -> Bool {
            if track.player.isBrowser { return matchesRecording(track) }
            return matches(track) || (allowingTrackChanges && track.pid > 0
                && processIdentifier == track.pid && matchesSession(track))
        }

        func signalsSeek(after previous: Snapshot) -> Bool {
            guard let elapsedTimeMicros, let previousElapsed = previous.elapsedTimeMicros,
                  elapsedTimeMicros.isFinite, previousElapsed.isFinite,
                  playing == previous.playing, playbackRate == previous.playbackRate else { return false }
            let change = (elapsedTimeMicros - previousElapsed) / 1_000_000
            if let timestampEpochMicros, let previousTime = previous.timestampEpochMicros,
               timestampEpochMicros.isFinite, previousTime.isFinite, timestampEpochMicros >= previousTime {
                let rate = playing == false ? 0 : playbackRate ?? 1
                return abs(change - (timestampEpochMicros - previousTime) / 1_000_000 * rate) >= 1
            }
            return change <= -1
        }

        func acceptsVerifiedWebCommand(for track: Track) -> Bool {
            guard let origin = browserLyricOrigin(for: track.player) else { return true }
            guard track.browserLyricOrigin == .musicSite, lyricMediaKind(for: track.player, origin: origin) != .playbackOnly else {
                return false
            }
            return origin == .musicSite || (origin == .unverified && matchesRecording(track))
        }

        @MainActor func track(at date: Date) -> Track? {
            guard let id = bundleIdentifier, !id.isEmpty, let title, !title.isEmpty else { return nil }
            let app = processIdentifier.flatMap(NSRunningApplication.init(processIdentifier:))
                ?? NSRunningApplication.runningApplications(withBundleIdentifier: id).first
            let player = Player.systemPlayer(identifier: id, localizedName: app?.localizedName)
            let origin = browserLyricOrigin(for: player)
            let reportedRate = max(0, min(16, playbackRate ?? 1))
            let isPlaying = playing ?? (reportedRate > 0)
            let rate = isPlaying ? (reportedRate > 0 ? reportedRate : 1) : 0
            let elapsed = (elapsedTimeMicros ?? 0) / 1_000_000
            let reportedAt = timestampEpochMicros.map { Date(timeIntervalSince1970: $0 / 1_000_000) }
            return Track(player: player, title: title, artist: artist ?? "", album: album ?? "",
                         duration: durationSeconds, position: max(0, elapsed), playing: isPlaying,
                         artworkURL: nil, pid: processIdentifier ?? app?.processIdentifier ?? 0,
                         observedAt: min(date, reportedAt ?? date), estimatedPosition: elapsedTimeMicros == nil,
                         systemSession: true, playbackRate: rate, lyricMediaKind: lyricMediaKind(for: player, origin: origin),
                         browserLyricOrigin: origin)
        }

        // Called only for the same recording and player session. Return true
        // when there was no usable clock sample to cache in this notification.
        func reconcileClock(of incoming: inout Track, after prior: Track, last: Snapshot, at now: Date) -> Bool {
            let stale = timestampEpochMicros.flatMap { time in last.timestampEpochMicros.map { time < $0 } } ?? false
            let missing = incoming.estimatedPosition || stale
            let sameTime = last.elapsedTimeMicros != nil && last.timestampEpochMicros == timestampEpochMicros
            let samePosition = elapsedTimeMicros != nil && last.elapsedTimeMicros == elapsedTimeMicros
            // NetEase first announces play at rate zero, then up to a few
            // hundred ms later repeats that position with a new timestamp.
            // The first event already started the clock. Do not start it twice.
            let rateConfirmation = samePosition && last.playing == true && last.playbackRate == 0
                && prior.playing && incoming.playing && prior.playbackRate == incoming.playbackRate
                && (playbackRate ?? 0) > 0 && (0...1.25).contains(now.timeIntervalSince(prior.observedAt))
            if missing || (sameTime && samePosition) || rateConfirmation {
                if incoming.playing != prior.playing || incoming.playbackRate != prior.playbackRate {
                    incoming.setPlaybackPosition(prior.position(at: now), at: now)
                } else {
                    incoming.setPlaybackPosition(prior.position, at: prior.observedAt)
                }
                if missing { incoming.estimatedPosition = prior.estimatedPosition }
            } else if sameTime {
                // Some players seek without updating the timestamp.
                incoming.setPlaybackPosition(incoming.position, at: now)
            }
            return missing
        }

        @MainActor func calibrating(_ current: Track, at date: Date) -> Track? {
            guard let elapsedTimeMicros, elapsedTimeMicros.isFinite, elapsedTimeMicros >= 0,
                  matchesRecording(current), let sample = track(at: date), sample.pid == current.pid,
                  sample.playing == current.playing, sample.playbackRate == current.playbackRate else { return nil }
            var updated = current
            updated.setPlaybackPosition(sample.position, at: sample.observedAt)
            updated.estimatedPosition = false
            return updated
        }
    }

    struct Event: Decodable {
        let type: String
        let payload: Snapshot?
    }

    enum Command: Equatable {
        case previous, playPause, next, seek(Double)

        var arguments: [String]? {
            switch self {
            case .previous: return ["previous-track"]
            case .playPause: return ["toggle-play-pause"]
            case .next: return ["next-track"]
            case .seek(let position):
                // Integer microseconds are also accepted for positions under one second.
                guard let micros = Int64(exactly: (position * 1_000_000).rounded()), micros >= 0 else { return nil }
                return ["seek", "--micros", String(micros)]
            }
        }
    }

    struct CommandReceipt {
        // An app-scoped command has no matching system snapshot while another player owns that slot.
        let before: Snapshot?
        let sentAt: Date
    }

    struct SeekConfirmation {
        let before: Track
        let target: Double
        let sentAt: Date
        private let positionTolerance = 0.35

        var alreadyAtTarget: Bool { abs(target - before.position(at: sentAt)) <= positionTolerance }

        func accepts(_ reported: Track) -> Bool {
            guard reported.key == before.key, reported.pid == before.pid, reported.systemSession,
                  !reported.estimatedPosition, reported.position.isFinite else { return false }
            let delay = reported.observedAt.timeIntervalSince(sentAt)
            guard delay >= (before.webDurationVerified ? 0 : -0.125),
                  reported.observedAt != before.observedAt || reported.position != before.position
            else { return false }

            // The player may report the new anchor after playback has already advanced from the target.
            let advance = reported.playing ? max(0, delay) * reported.playbackRate : 0
            // The web player's AX slider reports whole seconds.
            let tolerance = before.webDurationVerified ? 1.0 : positionTolerance
            let lower = target - tolerance
            let upper = min(before.duration, target + advance) + tolerance
            let originalPosition = before.position(at: reported.observedAt)
            let minimumJump = min(0.60, abs(target - before.position(at: sentAt)) / 2)
            return reported.position >= lower && reported.position <= upper
                && abs(reported.position - originalPosition) >= minimumJump
        }
    }

    private static let executableCache = Mutex(resolveExecutable())

    static var executable: URL? { executableCache.withLock { $0 } }

    static func refreshExecutable() -> URL? {
        let found = resolveExecutable()
        return executableCache.withLock { cached in
            cached = found
            return found
        }
    }

    private static func resolveExecutable() -> URL? {
        let bundled = Bundle.main.resourceURL?.appending(path: "media-control/bin/media-control")
        let system = ["/opt/homebrew/bin/media-control", "/usr/local/bin/media-control"]
            .map { URL(fileURLWithPath: $0) }
        return ([bundled].compactMap { $0 } + system).first { FileManager.default.isExecutableFile(atPath: $0.path) }
    }

    static func stream(using executable: URL) -> AsyncStream<Data> {
        MediaSubprocess.stream(executable, arguments: ["stream", "--no-diff", "--micros", "--no-artwork"])
    }

    static func snapshot(using executable: URL, artwork: Bool = false, timeout: TimeInterval = 3) async -> Snapshot? {
        let args = artwork ? ["get", "--micros"] : ["get", "--micros", "--no-artwork"]
        guard let data = await invoke(executable, args, timeout: timeout), data.count < 12_000_000 else { return nil }
        return try? JSONDecoder().decode(Snapshot.self, from: data)
    }

    static func send(_ command: Command, to track: Track, using executable: URL,
                     allowingTrackChanges: Bool, onlyVerifiedWebMusic: Bool) async -> CommandReceipt? {
        guard let arguments = command.arguments else { return nil }
        var observation: Snapshot?
        if case .seek(let target) = command {
            guard target.isFinite, track.duration > 0, target >= 0, target <= track.duration else { return nil }
            observation = await snapshot(using: executable, timeout: 0.65)
        } else {
            observation = await snapshot(using: executable)
        }
        if case .seek = command, observation?.bundleIdentifier == nil, !Task.isCancelled {
            observation = await snapshot(using: executable, timeout: 0.65)
        } else if allowingTrackChanges {
            // During a skip, Now Playing may briefly clear the session between songs.
            for _ in 0..<2 where observation?.bundleIdentifier == nil && !Task.isCancelled {
                do { try await Task.sleep(for: .milliseconds(80)) } catch { return nil }
                observation = await snapshot(using: executable, timeout: 0.65)
            }
        }
        guard !Task.isCancelled else { return nil }
        guard let observation, observation.matches(track, allowingTrackChanges: allowingTrackChanges),
              !onlyVerifiedWebMusic || observation.acceptsVerifiedWebCommand(for: track) else {
            let sentAt = Date.now
            let canTargetPlayer = await MainActor.run {
                guard track.pid > 0, track.player.isKnownDesktopMusic, track.isVerifiedMusic,
                      let app = NSRunningApplication(processIdentifier: track.pid),
                      app.bundleIdentifier == track.player.rawValue, !app.isTerminated else { return false }
                if let observation, observation.bundleIdentifier != nil {
                    guard let other = observation.track(at: .now) else { return false }
                    return track.keepsSelection(over: other)
                }
                return track.systemSession
            }
            guard canTargetPlayer, !Task.isCancelled else { return nil }
            if track.player == .netease {
                guard await NeteaseBridge.shared.sendLocal(command, to: track, trusted: AXIsProcessTrusted()) else { return nil }
            } else {
                guard await DesktopPlaybackMenu.shared.send(command, to: track) else { return nil }
            }
            return CommandReceipt(before: nil, sentAt: sentAt)
        }
        let sentAt = Date.now
        guard await invoke(executable, arguments) != nil else { return nil }
        return CommandReceipt(before: observation, sentAt: sentAt)
    }

    private static func invoke(_ executable: URL, _ arguments: [String], timeout: TimeInterval = 3) async -> Data? {
        guard case .exited(status: 0, output: let data) = await MediaSubprocess.capture(
            executable, arguments: arguments, timeout: timeout
        ) else { return nil }
        return data
    }
}
