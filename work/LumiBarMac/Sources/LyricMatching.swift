import Foundation

struct LyricRecording: Sendable {
    let id: String
    let title: String
    let artist: String
    let album: String
    let duration: Double
    var confirmedID = false
    var accessKey: String? = nil
    var allowsAlbumArtist = false

    func match(to track: Track) -> LyricMatchScore? {
        let titleKey = Self.identity(title)
        let artistKey = Self.identity(artist)
        let trackArtist = Self.identity(track.artist)
        let matchingArtist = !artistKey.isEmpty && artistKey == trackArtist
        let matchingTitle = !titleKey.isEmpty && titleKey == Self.identity(track.title)

        let albumKey = Self.identity(album)
        let trackAlbum = Self.identity(track.album)
        let sameAlbum = !albumKey.isEmpty && albumKey == trackAlbum
        if !confirmedID, !sameAlbum, Self.version(in: album) != Self.version(in: track.album) { return nil }
        let hasDurations = duration.isFinite && duration > 0 && track.duration.isFinite && track.duration > 0
        let difference = hasDurations ? abs(duration - track.duration) : nil
        let closeDuration = (difference ?? .infinity) <= 1.5
        let artistUsesAnotherScript = Self.crossScript(artistKey, trackArtist)
        let titleUsesAnotherScript = Self.crossScript(titleKey, Self.identity(track.title))
        let localizedTitle = titleUsesAnotherScript && matchingArtist && sameAlbum && closeDuration
            && Self.version(in: title) == Self.version(in: track.title)
        guard matchingTitle || localizedTitle || (confirmedID && matchingArtist) else { return nil }
        // Some soundtrack catalogs credit the production in place of the track performers.
        let productionName = album.components(separatedBy: " (")[0].components(separatedBy: " - ")[0]
        let matchingAlbumArtist = allowsAlbumArtist && sameAlbum && (difference ?? .infinity) <= 2
            && artistKey.count >= 5 && artistKey == Self.identity(productionName)
        let artistDiffers = matchingTitle && sameAlbum && !artistKey.isEmpty && !trackArtist.isEmpty
            && (artistUsesAnotherScript ? closeDuration : (difference ?? .infinity) <= 0.6)
        guard confirmedID || matchingArtist || matchingAlbumArtist || artistDiffers else { return nil }
        // An exact provider ID identifies a recording, but doesn't establish that a shorter
        // or longer version of its timeline will match this playback.
        if let difference, difference > 3 { return nil }
        guard difference != nil || sameAlbum || confirmedID else { return nil }

        var score = LyricMatchScore(points: matchingArtist ? 72 : 64,
                                    reasons: [matchingTitle && matchingArtist ? "歌名、歌手一致" : matchingTitle ? "歌名一致" : "歌手一致"])
        score.canPreview = confirmedID || (matchingTitle && (matchingArtist || matchingAlbumArtist))
        if !matchingTitle { score.add(confirmedID ? -18 : -66, "歌名写法不同") }
        if matchingAlbumArtist && !matchingArtist { score.add(0, "来源使用专辑制作团体署名") }
        if artistDiffers && !matchingArtist && !matchingAlbumArtist {
            if artistUsesAnotherScript && Self.closeTransliteration(artistKey, trackArtist) {
                score.add(-12, "歌手名为近似音译")
            } else {
                // Strong timing should not outweigh a more certain recording when the artist alias is unclear.
                score.add(artistUsesAnotherScript ? -58 : -62,
                          artistUsesAnotherScript ? "歌手名可能为不同语言写法" : "歌手名不同")
            }
        }
        if sameAlbum { score.add(8, "专辑一致") }
        if !sameAlbum, !albumKey.isEmpty, !trackAlbum.isEmpty { score.add(-3, "专辑名称不同") }
        if let difference {
            score.add(16 - Int((difference * 4).rounded()),
                      "曲长相差 \(difference.formatted(.number.precision(.fractionLength(1)))) 秒")
        }
        if confirmedID { score.add(8, "播放器曲目 ID 一致") }
        return score
    }

    private static func crossScript(_ first: String, _ second: String) -> Bool {
        let cjk = /[\p{Han}\p{Hiragana}\p{Katakana}\p{Hangul}]/
        let latin = /\p{Latin}/
        if first.contains(cjk) { return !second.contains(cjk) && second.contains(latin) }
        return second.contains(cjk) && first.contains(latin)
    }

    func verifiedLatinCredit(for track: Track) -> String? {
        let credit = Self.identity(artist)
        let original = Self.identity(track.artist)
        let albumKey = Self.identity(album)
        guard !albumKey.isEmpty, albumKey == Self.identity(track.album),
              !title.isEmpty, Self.identity(title) == Self.identity(track.title),
              Self.version(in: title) == Self.version(in: track.title),
              !credit.contains(/[\p{Han}\p{Hiragana}\p{Katakana}\p{Hangul}]/),
              Self.crossScript(credit, original), Self.closeTransliteration(credit, original),
              duration.isFinite, track.duration.isFinite, duration > 0, track.duration > 0,
              abs(duration - track.duration) <= 1.5 else { return nil }
        return artist
    }

    private static func closeTransliteration(_ first: String, _ second: String) -> Bool {
        let left = identity(first.applyingTransform(.toLatin, reverse: false) ?? first)
        let right = identity(second.applyingTransform(.toLatin, reverse: false) ?? second)
        guard min(left.count, right.count) >= 4 else { return false }
        if left == right { return true }
        // Some Chinese transliterations add a final vowel, as in 肯特 (kente) and Kent.
        let (shorter, longer) = left.count < right.count ? (left, right) : (right, left)
        return longer.count == shorter.count + 1 && longer.hasPrefix(shorter) &&
            longer.last.map({ "aeiou".contains($0) }) == true
    }

    static func identity(_ raw: String) -> String {
        let decoded = raw.replacingOccurrences(of: "&nbsp;", with: " ")
            .replacingOccurrences(of: "&quot;", with: "\"")
            .replacingOccurrences(of: "&#39;", with: "'")
            .replacingOccurrences(of: "&amp;", with: "&")
        let folded = decoded.folding(options: [.caseInsensitive, .diacriticInsensitive, .widthInsensitive], locale: nil)
        return String(folded.unicodeScalars.filter { CharacterSet.alphanumerics.contains($0) })
    }

    private static func version(in text: String) -> Set<String> {
        let words = text.folding(options: [.caseInsensitive, .widthInsensitive], locale: nil)
            .lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        var versions = Set<String>()
        if words.contains("现场") || words.contains("演唱会") || words == "live" ||
            words.contains(/\b(?:live (?:at|from|in)|live album|in concert)\b|(?:[(\[]|[-–—]\s*)\s*live\b/) {
            versions.insert("live")
        }
        if words.contains("伴奏") || words.contains(/\b(?:instrumental|karaoke)\b/) {
            versions.insert("instrumental")
        }
        // Mutually incompatible edits may have the same duration. These are
        // eligibility checks only, before ranking and translation alignment.
        if words.contains(/\bradio[ -](?:edit|mix|version)\b/) { versions.insert("radio") }
        if words.contains(/\bextended[ -](?:mix|edit|version)\b/) || words.contains("加长版") { versions.insert("extended") }
        if words.contains(/\bsped[ -]up\b/) || words.contains("加速版") { versions.insert("spedUp") }
        if words.contains(/\bslowed\b/) || words.contains("慢速版") || words.contains("降速版") { versions.insert("slowed") }
        if words.contains(/\bremix(?:es)?\b/) || words.contains("混音版") { versions.insert("remix") }
        if words.contains(/\b(?:acoustic|unplugged)\b/) || words.contains("不插电") { versions.insert("acoustic") }
        if words.contains(/\bdemos?\b/) || words.contains("小样版") { versions.insert("demo") }
        return versions
    }
}

struct LyricMatchScore: Sendable {
    // Name and artist (72), album (8), duration (16), provider ID (8), word timing (48), translation (4).
    private static let maximumRawPoints = 156

    private(set) var points: Int
    private(set) var reasons: [String]
    var hasWordTiming = false
    var canPreview = true
    static let conflictPrefix = "自动匹配跳过："
    var creditConflict: String?
    var allowsAutomaticUse: Bool { creditConflict == nil }

    mutating func add(_ points: Int, _ reason: String) {
        self.points += points
        reasons.append(reason)
    }

    static func displayPoints(_ rawPoints: Int) -> String {
        let bounded = min(max(rawPoints, 0), maximumRawPoints)
        let normalized = Double(bounded) * 100 / Double(maximumRawPoints)
        return normalized.formatted(.number.precision(.fractionLength(0)))
    }
}

struct LyricCandidate: Sendable, Identifiable {
    let source: MusicModel.LyricSource
    let recording: LyricRecording
    let lines: [Lyric]

    var id: String { "\(source.rawValue):\(recording.id)" }

    // Treat only explicit, unambiguous opening credits as evidence. Songwriters,
    // original artists, missing fields and localized credits aren't disqualifiers.
    static func creditConflict(in lines: [Lyric], for track: Track, verifiedArtist: String? = nil) -> String? {
        var artists = Set<String>(), albums = Set<String>()
        for line in lines.prefix(10) where line.time <= 45 {
            let text = line.text.trimmingCharacters(in: .whitespacesAndNewlines)
            guard let colon = text.firstIndex(where: { $0 == ":" || $0 == "：" }) else { continue }
            let trim = CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: "[]"))
            let label = text[..<colon].trimmingCharacters(in: trim).lowercased()
            let value = text[text.index(after: colon)...].trimmingCharacters(in: trim)
            guard !value.isEmpty, value.count <= 128 else { continue }
            switch label {
            case "artist", "ar", "歌手", "演唱", "演唱者", "艺人", "藝人": artists.insert(value)
            case "album", "al", "专辑", "專輯", "所属专辑": albums.insert(value)
            default: continue
            }
        }
        guard artists.count == 1, albums.count == 1, let artist = artists.first, let album = albums.first else { return nil }

        func differs(_ lhs: String, _ rhs: String) -> Bool {
            let a = LyricRecording.identity(lhs), b = LyricRecording.identity(rhs)
            let unknown = ["unknown", "unknownartist", "unknownalbum", "variousartists", "未知", "未知歌手", "未知专辑", "群星"]
            guard a.count >= 2, b.count >= 2, !unknown.contains(a), !unknown.contains(b),
                  !a.contains(b), !b.contains(a) else { return false }
            let cjk = /[\p{Han}\p{Hiragana}\p{Katakana}\p{Hangul}]/
            return (a.contains(cjk) && b.contains(cjk)) ||
                (a.contains(/\p{Latin}/) && b.contains(/\p{Latin}/) && !a.contains(cjk) && !b.contains(cjk))
        }
        guard differs(album, track.album), differs(artist, track.artist),
              verifiedArtist.map({ differs(artist, $0) }) ?? true else { return nil }
        let separators = CharacterSet(charactersIn: "/／、,，;；&")
        let performers = artist.components(separatedBy: separators)
        let expected = track.artist.components(separatedBy: separators)
        guard performers.allSatisfy({ name in expected.allSatisfy { differs(name, $0) } }) else { return nil }
        return LyricMatchScore.conflictPrefix + "歌词署名为「\(artist)」，专辑为「\(album)」，两项均与本曲不符"
    }

    func score(for track: Track, verifiedArtist: String? = nil) -> LyricMatchScore? {
        var base = recording.match(to: track)
        if let verifiedArtist {
            var query = track
            query.artist = verifiedArtist
            if let verified = recording.match(to: query), verified.points > (base?.points ?? Int.min) {
                base = verified
            }
        }
        guard var result = base,
              let vocalLines = timedLines(for: track) else { return nil }

        if let conflict = Self.creditConflict(in: lines, for: track, verifiedArtist: verifiedArtist) {
            result.creditConflict = conflict
            result.canPreview = false
            result.add(0, conflict)
        }
        let coverage = Self.wordTimingCoverage(in: vocalLines, for: track)
        if coverage.qualified {
            let measured = coverage.count
            result.hasWordTiming = true
            result.add(40 + measured * 8 / vocalLines.count, "真实逐字时间轴 \(measured)/\(vocalLines.count) 行")
        } else {
            result.add(0, "逐行时间轴")
            if coverage.count > 0 {
                result.add(0, "有效逐字覆盖 \(coverage.count)/\(vocalLines.count) 行，未达到逐字标准")
            }
        }
        let translated = vocalLines.filter { $0.translation?.isEmpty == false }.count
        if translated > 0 { result.add(max(1, translated * 4 / vocalLines.count), "有译文") }
        return result
    }

    static func hasWordTiming(in lines: [Lyric], for track: Track) -> Bool {
        guard lines.contains(where: { $0.words.count >= 2 }),
              let vocalLines = timedLines(in: lines, for: track) else { return false }
        return wordTimingCoverage(in: vocalLines, for: track).qualified
    }

    private static func wordTimingCoverage(in vocalLines: [Lyric], for track: Track) -> (count: Int, qualified: Bool) {
        let measured = vocalLines.filter { line in
            let timed = line.words.filter { word in
                word.duration.isFinite && word.duration > 0 && word.time.isFinite
                    && word.time >= max(0, line.time - 0.3)
                    && (track.duration <= 0 || word.time < track.duration + 2)
                    && !word.text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
            }
            return Set(timed.map(\.time)).count >= 2
        }.count
        return (measured, measured >= min(2, vocalLines.count) && measured * 5 >= vocalLines.count * 3)
    }

    fileprivate func timedLines(for track: Track) -> [Lyric]? {
        Self.timedLines(in: lines, for: track)
    }

    // Some providers append one timestamp per production credit, even after the audio ends.
    // Only skip an explicit credit suffix. A sung line beyond the limit still rejects the take.
    private static func isClosingCredit(_ line: Lyric) -> Bool {
        guard line.words.count <= 1 else { return false }
        let text = line.text.trimmingCharacters(in: .whitespacesAndNewlines)
        if Lyric.isCreditText(text) { return true }
        if text.wholeMatch(of: /ISRC\s*[:：]?\s*[A-Z]{2}-?[A-Z0-9]{3}-?\d{2}-?\d{5}/.ignoresCase()) != nil {
            return true
        }
        return text.firstMatch(of: /^(?:[制製]作行政|弦[乐樂][编編][写寫]|第[一二]小提琴|[小中大]提琴|吉他|吉它|和[声聲][编編][写寫]|[录錄]音室|[录錄]音[师師]助理|混音室|OP|SP)\s*[:：]\s*\S/.ignoresCase()) != nil
    }

    static func timedLines(in lines: [Lyric], for track: Track) -> [Lyric]? {
        guard let first = Lyric.firstVocal(in: lines, for: track) else { return nil }
        var vocalLines = lines[first.index...].filter {
            $0.time.isFinite && !$0.text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        }
        while let last = vocalLines.last, isClosingCredit(last) { vocalLines.removeLast() }
        if track.duration.isFinite, track.duration > 0 {
            guard first.time < track.duration, vocalLines.allSatisfy({ $0.time <= track.duration + 2 }) else { return nil }
        }
        return vocalLines.isEmpty ? nil : vocalLines
    }
}

struct RankedLyric: Sendable, Identifiable {
    let candidate: LyricCandidate
    fileprivate(set) var score: LyricMatchScore?
    var translationSource: MusicModel.LyricSource? = nil
    var rejected = false
    fileprivate(set) var manualSearchTrackKey: String? = nil
    fileprivate var verifiedSearchCredit: (key: String, artist: String)?
    var id: String { candidate.id }
    var allowsAutomaticUse: Bool { !rejected && score?.allowsAutomaticUse == true }

    init(candidate: LyricCandidate, score: LyricMatchScore?, translationSource: MusicModel.LyricSource? = nil,
         rejected: Bool = false) {
        self.candidate = candidate
        self.score = score
        self.translationSource = translationSource
        self.rejected = rejected
    }

    func canLock(for track: Track) -> Bool {
        guard !rejected, score != nil else { return false }
        if let manualSearchTrackKey {
            return manualSearchTrackKey == track.key && candidate.timedLines(for: track) != nil
        }
        if let verifiedSearchCredit {
            guard verifiedSearchCredit.key == track.key else { return false }
            return candidate.score(for: track, verifiedArtist: verifiedSearchCredit.artist) != nil
        }
        return candidate.score(for: track) != nil
    }

    static func rank(_ candidates: [LyricCandidate], for track: Track, verifiedArtist: String? = nil,
                     sourceOrder: [MusicModel.LyricSource], rejecting rejectedIDs: Set<String> = []) -> [Self] {
        let priorities = Dictionary(uniqueKeysWithValues: sourceOrder.enumerated().map { ($1, $0) })
        func precedes(_ lhs: Self, _ rhs: Self) -> Bool {
            let first = lhs.score?.points ?? Int.min
            let second = rhs.score?.points ?? Int.min
            if first != second { return first > second }
            let left = priorities[lhs.candidate.source] ?? sourceOrder.count
            let right = priorities[rhs.candidate.source] ?? sourceOrder.count
            if left != right { return left < right }
            return lhs.id < rhs.id
        }
        let scored = candidates.map { candidate in
            let rejected = rejectedIDs.contains(candidate.id)
            return Self(candidate: candidate, score: rejected ? nil : candidate.score(for: track, verifiedArtist: verifiedArtist), rejected: rejected)
        }.sorted(by: precedes)
        let donors = scored.filter { $0.allowsAutomaticUse && $0.candidate.lines.contains { $0.translation?.isEmpty == false } }
        guard !donors.isEmpty else { return scored }
        return scored.map { $0.withTranslation(from: donors, for: track) }.sorted(by: precedes)
    }

    private func withTranslation(from donors: [Self], for track: Track) -> Self {
        guard var score, score.allowsAutomaticUse, score.hasWordTiming, let start = Lyric.firstVocal(in: candidate.lines, for: track)?.index else { return self }
        let body = candidate.lines[start...]
        let missing = body.filter { $0.translation?.isEmpty != false }.count
        guard missing > 0 else { return self }

        var best: (source: MusicModel.LyricSource, matches: [Range<Int>: String], filled: Int)?
        for donor in donors where donor.candidate.source != candidate.source {
            guard let donorStart = Lyric.firstVocal(in: donor.candidate.lines, for: track)?.index else { continue }
            let additions = Self.alignedTranslation(for: body, from: donor.candidate.lines[donorStart...])
            let filled = additions.keys.reduce(0) { $0 + $1.count }
            if filled > (best?.filled ?? 0) { best = (donor.candidate.source, additions, filled) }
            if filled == missing { break }
        }
        guard let best else { return self }
        var combined = candidate.lines
        for (range, translation) in best.matches.sorted(by: { $0.key.lowerBound > $1.key.lowerBound }) {
            if range.count == 1 {
                combined[range.lowerBound].translation = translation
            } else {
                let line = Self.joinTranslatedLine(combined[range], translation: translation)
                combined.replaceSubrange(range, with: CollectionOfOne(line))
            }
        }
        let hadTranslation = body.count - missing
        func translationPoints(_ count: Int) -> Int { count == 0 ? 0 : max(1, count * 4 / body.count) }
        let bonus = translationPoints(hadTranslation + best.filled) - translationPoints(hadTranslation)
        score.add(bonus, "译文来自\(best.source.title) · 对齐 \(best.matches.count) 行")
        return Self(candidate: LyricCandidate(source: candidate.source, recording: candidate.recording, lines: combined),
                    score: score, translationSource: best.source)
    }

    private static func alignedTranslation(for primary: ArraySlice<Lyric>, from donor: ArraySlice<Lyric>) -> [Range<Int>: String] {
        let tolerance = 1.2
        let primaryKeys = primary.map { LyricRecording.identity($0.text) }
        let donorKeys = donor.map { LyricRecording.identity($0.text) }
        var start = donor.startIndex
        var agreed = 0
        var distinct = Set<String>()
        var translations: [Range<Int>: String] = [:]
        var index = primary.startIndex
        while index < primary.endIndex {
            let line = primary[index]
            while start < donor.endIndex, donor[start].time < line.time - tolerance { start += 1 }
            // Some catalogs publish successive clauses as separate timed lines.
            var joinedKeys: [String] = []
            var joined = ""
            for fragment in primaryKeys.dropFirst(index - primary.startIndex).prefix(3) {
                guard !fragment.isEmpty else { break }
                joined += fragment
                joinedKeys.append(joined)
            }
            var nearest: (donorIndex: Int, nextIndex: Int, difference: Double)?
            for other in start..<donor.endIndex {
                let difference = donor[other].time - line.time
                if difference > tolerance { break }
                let donorKey = donorKeys[other - donor.startIndex]
                guard abs(difference) < (nearest?.difference ?? .infinity),
                      let length = joinedKeys.firstIndex(of: donorKey) else { continue }
                let lastIndex = index + length
                if length > 0, donor.indices.contains(other + 1),
                   primary[lastIndex].time >= donor[other + 1].time + tolerance { continue }
                nearest = (other, lastIndex + 1, abs(difference))
            }
            if let match = nearest {
                let range = index..<match.nextIndex
                let key = donorKeys[match.donorIndex - donor.startIndex]
                start = match.donorIndex + 1
                agreed += range.count
                distinct.insert(key)
                if let text = donor[match.donorIndex].translation, !text.isEmpty, LyricRecording.identity(text) != key,
                   primary[range].allSatisfy({ $0.translation?.isEmpty != false && (range.count == 1 || !$0.words.isEmpty) }) {
                    translations[range] = text
                }
                index = match.nextIndex
            } else {
                index += 1
            }
        }
        // Several distinct original lines must agree in time and order before borrowing a translation.
        guard distinct.count >= 3, agreed * 5 >= primary.count * 3 else { return [:] }
        return translations
    }

    private static func joinTranslatedLine(_ lines: ArraySlice<Lyric>, translation: String) -> Lyric {
        var words: [Lyric.Word] = []
        for line in lines {
            let first = line.words[0]
            let separator: String
            if let left = words.last?.text.last, let right = first.text.first,
               !left.isWhitespace, !right.isWhitespace, !right.isPunctuation,
               String([left, right]).wholeMatch(of: /[\p{Han}\p{Hiragana}\p{Katakana}、。，！？]{2}/) == nil {
                separator = " "
            } else {
                separator = ""
            }
            words.append(Lyric.Word(time: first.time, duration: first.duration, text: separator + first.text))
            words.append(contentsOf: line.words.dropFirst())
        }
        return Lyric(time: lines[lines.startIndex].time, text: words.map(\.text).joined(),
                     translation: translation, words: words)
    }
}

enum LyricLookup {
    typealias Source = MusicModel.LyricSource
    typealias Report = @Sendable (LyricCandidate) async -> Void

    private actor Results {
        let track: Track
        let verifiedArtist: String?
        let rejectedIDs: Set<String>
        let firstMatch: @MainActor @Sendable (RankedLyric) -> Void
        private(set) var received: [String: LyricCandidate] = [:]
        private var announcedFirstMatch = false

        init(track: Track, verifiedArtist: String?, rejectedIDs: Set<String>, firstMatch: @escaping @MainActor @Sendable (RankedLyric) -> Void) {
            self.track = track
            self.verifiedArtist = verifiedArtist
            self.rejectedIDs = rejectedIDs
            self.firstMatch = firstMatch
        }

        func accept(_ candidate: LyricCandidate) async {
            guard !candidate.lines.isEmpty, !Task.isCancelled else { return }
            let score = candidate.score(for: track, verifiedArtist: verifiedArtist)
            if let previous = received[candidate.id] {
                func priority(_ score: LyricMatchScore?) -> (Int, Int) {
                    (score?.allowsAutomaticUse == true ? 1 : 0, score?.points ?? Int.min)
                }
                guard priority(score) > priority(previous.score(for: track, verifiedArtist: verifiedArtist)) else { return }
            }
            received[candidate.id] = candidate
            if !announcedFirstMatch, !rejectedIDs.contains(candidate.id), let score, score.canPreview {
                announcedFirstMatch = true
                await firstMatch(RankedLyric(candidate: candidate, score: score))
            }
        }
    }

    @concurrent
    static func ranked(for track: Track, manualSelectionFor originalTrack: Track? = nil, verifiedArtist: String? = nil, sources: [Source],
                       sourceOrder: [Source], rejecting rejectedIDs: Set<String> = [],
                       firstMatch: @escaping @MainActor @Sendable (RankedLyric) -> Void = { _ in }) async -> [RankedLyric] {
        let sources = sources.filter { $0 != .automatic && $0 != .local }
        var scoringTrack = track
        if let verifiedArtist { scoringTrack.artist = verifiedArtist }
        let queries = verifiedArtist == nil ? [track] : [scoringTrack, track]
        let results = Results(track: track, verifiedArtist: verifiedArtist, rejectedIDs: rejectedIDs, firstMatch: firstMatch)
        await withTaskGroup(of: Bool.self) { tasks in
            let catalogs = queries.map { query in
                sources.contains(.netease) ? Task { await NeteaseBridge.lyricsRecordings(for: query) } : nil
            }
            for (query, catalog) in zip(queries, catalogs) {
                for source in sources {
                    tasks.addTask {
                        await fetch(source, for: query, catalog: catalog, report: { await results.accept($0) })
                        return true
                    }
                }
            }
            tasks.addTask {
                try? await Task.sleep(for: .seconds(8))
                return false
            }

            for _ in 0..<(queries.count * sources.count) {
                guard await tasks.next() == true, !Task.isCancelled else { break }
            }
            tasks.cancelAll()
            for catalog in catalogs { catalog?.cancel() }
        }
        guard !Task.isCancelled else { return [] }
        let candidates = await Array(results.received.values)
        let ranked = RankedLyric.rank(candidates, for: track, verifiedArtist: verifiedArtist, sourceOrder: sourceOrder, rejecting: rejectedIDs)
        return ranked.map { result in
            var result = result
            result.manualSearchTrackKey = originalTrack?.key
            if let verifiedArtist {
                result.verifiedSearchCredit = (track.key, verifiedArtist)
                if LyricRecording.identity(result.candidate.recording.artist) == LyricRecording.identity(verifiedArtist) {
                    result.score?.add(0, "使用已核实的歌手别名：\(verifiedArtist)")
                }
            }
            return result
        }
    }

    private static func fetch(_ source: Source, for track: Track,
                              catalog: Task<[LyricRecording], Never>?, report: @escaping Report) async {
        switch source {
        case .qqMusic: _ = await OnlineLyricCatalogs.qqMusic(for: track, report: report)
        case .kugou: _ = await OnlineLyricCatalogs.kugou(for: track, report: report)
        case .kuwo: _ = await OnlineLyricCatalogs.kuwo(for: track, report: report)
        case .lrclib:
            for candidate in await OnlineLyricCatalogs.lrclib(for: track) { await report(candidate) }
        case .megalobiz: _ = await OnlineLyricCatalogs.megalobiz(for: track, report: report)
        case .migu: _ = await OnlineLyricCatalogs.migu(for: track, report: report)
        case .soda: _ = await OnlineLyricCatalogs.soda(for: track, report: report)
        case .deezer: _ = await OnlineLyricCatalogs.deezer(for: track, report: report)
        case .appleMusic: await AppleMusicLyrics.shared.candidates(for: track, report: report)
        case .automatic, .local: break
        case .amll:
            // Race the independent catalog and the legacy index so a slow endpoint cannot consume both paths' time.
            await withTaskGroup(of: [LyricCandidate].self) { variants in
                variants.addTask { await OnlineLyricCatalogs.amll(for: track) }
                variants.addTask {
                    let recordings = if let catalog { await catalog.value }
                        else { await NeteaseBridge.lyricsRecordings(for: track) }
                    guard !Task.isCancelled else { return [] }
                    return await OnlineLyricCatalogs.fetch(recordings, from: .amll, report: { _ in }) { recording in
                        await OnlineLyricCatalogs.amll(neteaseID: recording.id, for: track)
                    }
                }
                var otherCandidates: [LyricCandidate] = []
                for await candidates in variants {
                    guard !Task.isCancelled else { return }
                    if candidates.contains(where: {
                        guard let score = $0.score(for: track) else { return false }
                        return score.allowsAutomaticUse && score.hasWordTiming
                    }) {
                        variants.cancelAll()
                        for candidate in candidates { await report(candidate) }
                        return
                    }
                    otherCandidates.append(contentsOf: candidates)
                }
                var seen = Set<String>()
                for candidate in otherCandidates where seen.insert(candidate.id).inserted { await report(candidate) }
            }
        case .netease:
            let recordings = await catalog?.value ?? []
            await withTaskGroup(of: Void.self) { variants in
                for recording in recordings {
                    variants.addTask {
                        let lines = await NeteaseBridge.syncLyrics(catalogID: recording.id, for: track)
                        await report(LyricCandidate(source: source, recording: recording, lines: lines))
                    }
                }
            }
        }
    }
}
