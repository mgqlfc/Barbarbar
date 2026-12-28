import AppKit
import Combine
import SwiftUI

struct LyricLibraryView: View {
    let music: MusicModel
    let editing: LyricLibraryEditing
    @ViewState private var query = ""
    @ViewState private var filter: Filter = .all
    @ViewState private var sourceFilter: MusicModel.LyricSource?
    @ViewState private var selected: String?
    @ViewState private var scrollTarget: String?
    @ViewState private var translated = true
    @ViewState private var follow = true
    @ViewState private var dialog: Dialog?
    @ViewState private var searchingID: String?
    @ViewState private var lookupTask: Task<Void, Never>?
    @ViewState private var candidates: [RankedLyric] = []
    @ViewState private var candidateSongID: String?
    @ViewState private var searchedDecisions: [LyricLibraryEntry.Decision]?
    @ViewState private var candidateTitle = ""
    @ViewState private var candidateArtist = ""
    @ViewState private var expandedCandidate: String?
    @ViewState private var candidateSearchEmpty = false
    @ViewState private var candidateLockFailed = false
    @ViewState private var status: LyricOperationFeedback?
    @ViewState private var confirmingDeletion: DeletionRequest?
    @ViewState private var deleting = false
    @ViewState private var deletionFailed = false
    @ViewState private var showingSort = false
    @ViewState private var showingLibraryMenu = false
    @ViewState private var moreQuickFilters = false
    @ViewState private var showingFilter = false
    @ViewState private var showingInstrumentalActions = false
    @ViewState private var selectedForBatch: Set<String>?
    @ViewState private var rematchScope: Set<LyricLibraryRematchGroup> = [.missing]
    @ViewState private var includesAdjustedInSelection = false
    @ViewState private var batchTask: Task<Void, Never>?
    @ViewState private var batchProcessed = 0
    @ViewState private var batchTotal = 0
    @ViewState private var libraryStatus: LyricOperationFeedback?
    @ViewState private var toast: Toast?
    @ViewState private var showingActions = false
    @ViewState private var exportingLyrics = false
    @ViewState private var seekRequest: SeekRequest?
    @ViewState private var sidebarWidth: CGFloat = 300
    @ViewState private var sidebarHeaderHeight: CGFloat = 0
    @ViewState private var timelineHeaderHeight: CGFloat = 0
    @ViewState private var libraryHeight: CGFloat = 650
    @AppStorage("music.lyricLibrary.sort") private var sortOrder = SortOrder.updated
    @FocusState private var searchFocused: Bool
    @FocusState private var songListFocused: Bool
    @FocusState private var dialogFocused: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.colorScheme) private var scheme

    private struct Toast {
        let id = UUID()
        let message: String
    }

    private struct SeekRequest {
        let id = UUID()
        let track: Track
        let entryID: String
        let lineTime: Double
    }

    private struct DeletionRequest {
        let songs: [LyricLibraryEntry]
        var title: String { songs.count == 1 ? "删除本曲记录？" : "删除这 \(songs.count) 首的记录？" }
        var actionTitle: String { songs.count == 1 ? "删除本曲记录" : "删除 \(songs.count) 首" }
        var message: String {
            let titles = songs.prefix(3).map { "《\($0.title)》" }.joined(separator: "、")
            let subject = songs.count > 3 ? "\(titles)等 \(songs.count) 首已选歌曲" : titles
            return "将删除\(subject)在 Barbarbar 中的歌词、匹配记录和歌曲时移。"
        }
    }

    private enum Dialog {
        case batch, selectedRematch(Set<String>), candidates(LyricLibraryEntry), export(LyricLibraryEntry)

        func presented(for song: LyricLibraryEntry?) -> Self? {
            guard case let .candidates(opened) = self else { return self }
            guard let song, song.id == opened.id else { return nil }
            return .candidates(song)
        }
    }

    static let windowIdentifier = NSUserInterfaceItemIdentifier("LumiBar Lyric Library")
    private static let rematchSymbol = "wand.and.stars"

    private var editingSong: LyricLibraryEntry? { editing.session?.entry }

    private enum SortOrder: String, CaseIterable {
        case updated, updatedOldest, title, artist, album

        var label: String {
            switch self {
            case .updated: "更新时间（新→旧）"
            case .updatedOldest: "更新时间（旧→新）"
            case .title: "歌名"
            case .artist: "歌手"
            case .album: "专辑"
            }
        }

        func precedes(_ a: LyricLibraryEntry, _ b: LyricLibraryEntry) -> Bool {
            let comparison: ComparisonResult
            switch self {
            case .updated, .updatedOldest: comparison = .orderedSame
            case .title: comparison = a.title.localizedStandardCompare(b.title)
            case .artist: comparison = a.artist.localizedStandardCompare(b.artist)
            case .album: comparison = a.album.localizedStandardCompare(b.album)
            }
            if comparison != .orderedSame { return comparison == .orderedAscending }
            if a.updated != b.updated {
                return self == .updatedOldest ? a.updated < b.updated : a.updated > b.updated
            }
            return a.id < b.id
        }
    }

    private enum Filter: String, CaseIterable {
        case all = "全部"
        case missing = "缺少歌词"
        case instrumental = "纯音乐"
        case lineTiming = "逐行"
        case wordTiming = "逐字"
        case locked = "已锁定"
        case adjusted = "已调整"

        var shortLabel: String {
            switch self {
            case .missing: "缺词"
            default: rawValue
            }
        }

        var helpText: String {
            switch self {
            case .locked: "已锁定歌词版本的歌曲"
            case .adjusted: "已锁定，或编辑过歌词、调过时移、指定过来源的歌曲"
            default: rawValue
            }
        }
    }

    private var tint: Color { .accentColor }
    private var library: LyricLibrary { music.lyricLibrary }
    private var currentID: String? { music.currentLyricLibraryTrack.map { library.id(for: $0) } }
    private var filtersActive: Bool { filter != .all || sourceFilter != nil }
    private var libraryBusy: Bool { library.loading || deleting || searchingID != nil || batchTask != nil || editingSong != nil || music.isWritingLocalLyrics }

    private var entries: [LyricLibraryEntry] {
        var result = library.entries.values.map(music.displayedLibraryLyrics)
        if let track = music.track, let currentID, !music.libraryEntryIsRemoved(track), library.entries[currentID] == nil {
            var current = LyricLibraryEntry(track: track)
            current.lines = music.lyrics
            current.locked = music.lyricCandidateLocked
            current.translationSource = music.activeLyricTranslationSource
            result.append(current)
        }
        return result.sorted(by: sortOrder.precedes)
    }

    private var adjustedLyrics: [LyricLibraryEntry] {
        entries.filter { !$0.lines.isEmpty && music.libraryLyricsAreAdjusted($0) }
    }

    private var visible: [LyricLibraryEntry] { filtered(entries) }

    private func filtered(_ entries: [LyricLibraryEntry]) -> [LyricLibraryEntry] {
        let search = query.trimmingCharacters(in: .whitespacesAndNewlines)
        return entries.filter { entry in
            matchesSource(entry) && includes(entry, in: filter) && (search.isEmpty ||
                [entry.title, entry.artist, entry.album].contains { $0.localizedStandardContains(search) })
        }
    }

    private func matchesSource(_ entry: LyricLibraryEntry) -> Bool {
        sourceFilter == nil || entry.source == sourceFilter
    }

    private func includes(_ entry: LyricLibraryEntry, in filter: Filter) -> Bool {
        switch filter {
        case .all: true
        case .missing: entry.lines.isEmpty && !entry.isInstrumental
        case .instrumental: entry.isInstrumental
        case .wordTiming: entry.hasWordTiming
        case .lineTiming: !entry.lines.isEmpty && !entry.hasWordTiming
        case .locked: entry.locked
        case .adjusted: music.libraryLyricsAreAdjusted(entry)
        }
    }

    private var selection: LyricLibraryEntry? {
        if let editingSong { return entries.first(where: { $0.id == editingSong.id }) ?? editingSong }
        return selectedSong(in: visible)
    }

    private func selectedSong(in songs: [LyricLibraryEntry]) -> LyricLibraryEntry? {
        guard let selected else { return songs.first }
        let resolved = library.id(for: selected)
        return songs.first(where: { $0.id == resolved }) ?? songs.first
    }

    var body: some View {
        // Share the sorted snapshot only for this render. Deferred actions still resolve live data.
        let allSongs = entries
        let songs = filtered(allSongs)
        let song = editingSong ?? selectedSong(in: songs)
        let presentedDialog = dialog?.presented(for: song)
        let presentsDialog = presentedDialog != nil
        let alignedHeaderHeight: CGFloat? = if editingSong == nil, song?.lines.isEmpty == false {
            max(sidebarHeaderHeight, timelineHeaderHeight)
        } else {
            nil
        }
        HSplitView {
            sidebar(allSongs: allSongs, songs: songs, selectedID: song?.id, alignedHeaderHeight: alignedHeaderHeight)
                .frame(minWidth: 242, idealWidth: 300, maxWidth: 355)
                .onGeometryChange(for: CGFloat.self, of: { $0.size.width }) { sidebarWidth = $0 }
            // Keep the split pane's identity independent of the selected song and detail state.
            ZStack {
                if let song {
                    detail(song, alignedHeaderHeight: alignedHeaderHeight)
                } else if library.loading {
                    ProgressView("读取本地歌词…")
                } else if allSongs.isEmpty {
                    ContentUnavailableView("还没有歌词记录", systemImage: "music.note.list",
                                           description: Text("播放过的曲目会在歌词匹配后出现在这里。"))
                } else {
                    ContentUnavailableView {
                        Label(query.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                              ? "没有符合此筛选的歌曲" : "没有找到歌曲", systemImage: "magnifyingglass")
                    } actions: {
                        Button("清除筛选") { resetFilters(clearQuery: true) }.buttonStyle(.glass)
                    }
                }
            }.frame(minWidth: 485, maxWidth: .infinity, maxHeight: .infinity)
        }
        .background {
            LibraryAlbumLight(artwork: song.flatMap { $0.id == currentID ? music.artwork : nil },
                              archived: song?.cover, sidebarWidth: sidebarWidth, mode: music.capsuleLighting.mode)
                .ignoresSafeArea(.container, edges: .top)
        }
        .overlay {
            if let song, editingSong == nil {
                matchingActions(song)
                    .padding(.trailing, 17)
                    .frame(height: 32)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topTrailing)
                    .ignoresSafeArea(.container, edges: .top)
            }
        }
        .frame(minWidth: 770, minHeight: 490)
        .onGeometryChange(for: CGFloat.self, of: { $0.size.height }) { libraryHeight = $0 }
        .disabled(presentsDialog)
        .accessibilityHidden(presentsDialog)
        .overlay {
            ZStack {
                if let presentedDialog {
                    LibraryGlassDialog(onBackdropTap: { self.dialog = nil }) {
                        switch presentedDialog {
                        case .batch: rematchDialog
                        case let .selectedRematch(ids): selectedRematchDialog(ids)
                        case let .candidates(entry): candidateDetails(entry)
                        case let .export(entry):
                            LyricExportDialog(current: entry, adjusted: adjustedLyrics, cancel: { self.dialog = nil }) { songs, format in
                                self.dialog = nil
                                exportLyrics(songs, format: format)
                            }
                        }
                    }
                    .ignoresSafeArea()
                    .focusable()
                    .focusEffectDisabled()
                    .focused($dialogFocused)
                    .defaultFocus($dialogFocused, true)
                    .onAppear { dialogFocused = true }
                    .onExitCommand { self.dialog = nil }
                    .transition(.opacity)
                }
            }
            .animation(reduceMotion ? nil : .easeInOut(duration: 0.14), value: presentsDialog)
        }
        .overlay(alignment: .bottomTrailing) {
            ZStack {
                if let toast, library.writeFailureMessage == nil {
                    LibrarySuccessToast(message: toast.message)
                        .id(toast.id)
                        .transition(.opacity)
                }
            }
            .padding(14)
            .allowsHitTesting(false)
            .animation(reduceMotion ? nil : .easeOut(duration: 0.18), value: toast?.id)
        }
        .task(id: toast?.id) {
            guard let id = toast?.id else { return }
            do { try await Task.sleep(for: .seconds(2.5)) } catch { return }
            if toast?.id == id { toast = nil }
        }
        .task(id: seekRequest?.id) {
            guard let request = seekRequest else { return }
            let confirmed = await music.control(.seek(request.lineTime), trackKey: request.track.key, expectedPID: request.track.pid)
            guard !Task.isCancelled, seekRequest?.id == request.id else { return }
            seekRequest = nil
            if !confirmed, currentID == request.entryID, selection?.id == request.entryID {
                status = .warning("播放器未确认跳转。")
            }
        }
        .task {
            if music.previewSpectrum == nil { await library.load() }
            if selected == nil { selected = currentID ?? visible.first?.id }
        }
        .onChange(of: song?.id) { _, _ in
            status = nil
            showingActions = false
            if case .candidates = dialog { dialog = nil }
        }
        .onChange(of: editing.locationRequest, initial: true) { _, request in
            if let request { locateSong(request.songID) }
        }
        .onChange(of: music.lyricSourceFeedback) { _, feedback in
            if case let .success(message) = feedback, selection?.id == currentID {
                showSuccess(message)
            }
        }
        .onChange(of: presentsDialog) { _, presented in
            if presented { searchFocused = false }
        }
        .onChange(of: songs.map(\.id)) { _, ids in
            guard editingSong == nil, let selected,
                  !ids.contains(library.id(for: selected)) else { return }
            self.selected = ids.first
        }
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.willCloseNotification)) { notification in
            guard (notification.object as? NSWindow)?.identifier == Self.windowIdentifier else { return }
            dialog = nil
            editing.session = nil
            showingActions = false
            selectedForBatch = nil
            showingInstrumentalActions = false
            toast = nil
            cancelSearches()
        }
        .onAppear {
            editing.focusLibrarySearch = focusSearch
            editing.refreshLibrary = refreshLibrary
            editing.handleLibraryNavigationKey = handleNavigationKey
        }
        .onDisappear {
            editing.focusLibrarySearch = nil
            editing.refreshLibrary = nil
            editing.handleLibraryNavigationKey = nil
            cancelSearches()
        }
        .alert(confirmingDeletion?.title ?? "删除记录？", isPresented: Binding(
            get: { confirmingDeletion != nil },
            set: { if !$0 { confirmingDeletion = nil } }
        ), presenting: confirmingDeletion) { request in
            Button("取消", role: .cancel) {}.keyboardShortcut(.defaultAction)
            Button(request.actionTitle, role: .destructive) {
                delete(request)
            }
        } message: { request in
            Text(request.message)
        }
        .alert("无法删除本地数据", isPresented: $deletionFailed) {
            Button("好", role: .cancel) {}
        }
    }

    private func sidebar(allSongs: [LyricLibraryEntry], songs: [LyricLibraryEntry], selectedID: String?,
                         alignedHeaderHeight: CGFloat?) -> some View {
        let currentID = currentID
        let checkedIDs = selectedForBatch.map { Set($0.map { library.id(for: $0) }) }
        return VStack(alignment: .leading, spacing: 0) {
            VStack(alignment: .leading, spacing: 8) {
                sidebarToolbar(allSongs, visibleCount: songs.count)
                searchBar
                if let current = music.track, let currentID, !music.libraryEntryIsRemoved(current) {
                    nowPlaying(current, id: currentID)
                } else {
                    idlePlayback
                }
                quickFilters(allSongs.filter(matchesSource), allSongs: allSongs)
                if let sourceFilter {
                    Button { self.sourceFilter = nil } label: {
                        Label(sourceFilter.title, systemImage: "xmark").font(.caption2).lineLimit(1)
                    }
                    .buttonStyle(.glass).controlSize(.mini).disabled(editingSong != nil)
                    .accessibilityLabel("清除来源筛选")
                }
                if batchTask != nil {
                    HStack(spacing: 6) {
                        ProgressView(value: Double(batchProcessed), total: Double(batchTotal))
                            .controlSize(.mini).accessibilityHidden(true)
                        Text("\(batchProcessed)/\(batchTotal)").monospacedDigit()
                            .accessibilityLabel("已检查 \(batchProcessed) 首，共 \(batchTotal) 首")
                        Button("停止") { batchTask?.cancel() }.buttonStyle(.glass).controlSize(.small)
                    }.font(.caption).padding(.horizontal, 2)
                } else if let libraryStatus {
                    notice(libraryStatus)
                }
            }
            .padding(.horizontal, 12).padding(.top, 12).padding(.bottom, 9)
            .fixedSize(horizontal: false, vertical: true)
            .onGeometryChange(for: CGFloat.self, of: { $0.size.height }) { sidebarHeaderHeight = $0 }
            .frame(minHeight: alignedHeaderHeight, alignment: .topLeading)
            Divider().opacity(0.45)
            if let message = library.writeFailureMessage {
                InlineNoticeBanner(kind: .error, message: message,
                                   actionTitle: library.retryingWrites ? "重试中" : "重试",
                                   action: library.retryFailedWrites)
                    .disabled(library.retryingWrites || deleting)
                    .padding(.horizontal, 10).padding(.top, 6)
            }
            ScrollViewReader { proxy in
                ScrollView {
                    LazyVStack(spacing: 3) {
                        ForEach(songs) { entry in
                            let isSelected = checkedIDs?.contains(entry.id) ?? (entry.id == selectedID)
                            Button {
                                searchFocused = false
                                songListFocused = true
                                if selectedForBatch != nil {
                                    toggleBatchSelection(of: entry.id)
                                } else {
                                    selectSong(entry.id)
                                }
                            } label: {
                                HStack(spacing: 9) {
                                    if checkedIDs != nil {
                                        Image(systemName: isSelected ? "checkmark.square.fill" : "square")
                                            .font(.system(size: 13, weight: .medium))
                                            .foregroundStyle(isSelected ? tint : Color.secondary)
                                            .frame(width: 16)
                                            .accessibilityHidden(true)
                                    }
                                    cover(for: entry, size: 34)
                                        .overlay(alignment: .bottomTrailing) {
                                            if entry.id == currentID {
                                                LibraryPlaybackMarker(music: music, window: editing.window)
                                            }
                                        }
                                    VStack(alignment: .leading, spacing: 3) {
                                        Text(entry.title).font(.body.weight(.medium)).lineLimit(1)
                                        Text(entry.artist).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                                    }
                                    Spacer(minLength: 0)
                                    sidebarBadges(entry, selected: isSelected)
                                }.padding(6).contentShape(RoundedRectangle(cornerRadius: 10))
                            }
                            .buttonStyle(LibraryHoverStyle(radius: 10, enabled: !isSelected))
                            .disabled(checkedIDs != nil && libraryBusy)
                            .glassEffect(isSelected ? .regular.tint(tint.opacity(scheme == .dark ? 0.22 : 0.35)).interactive() : .identity,
                                         in: RoundedRectangle(cornerRadius: 10))
                            .accessibilityAddTraits(isSelected ? .isSelected : [])
                            .accessibilityValue(sidebarEntryAccessibility(entry, current: entry.id == currentID))
                            .contextMenu {
                                copySongMenu(title: entry.title, artist: entry.artist, album: entry.album)
                                if checkedIDs == nil {
                                    Divider()
                                    sidebarSongActions(entry)
                                }
                            }
                        }
                    }
                    .padding(.horizontal, 12).padding(.vertical, 7)
                    .nativeOverlayScrollIndicator()
                }
                .modifier(SettingsFormTopFade())
                .scrollBounceBehavior(.basedOnSize)
                .focusable()
                .focusEffectDisabled()
                .focused($songListFocused)
                .task(id: songs.map(\.id)) { scrollToLocatedSong(in: proxy, songs: songs) }
                .task(id: scrollTarget) { scrollToLocatedSong(in: proxy, songs: songs) }
            }
            if let checkedIDs {
                batchSelectionBar(allSongs.filter { checkedIDs.contains($0.id) },
                                  checkedIDs: checkedIDs, resultIDs: Set(songs.map(\.id)))
            }
        }
        .frame(maxHeight: .infinity, alignment: .top)
        .modifier(LibraryFilterHelpOverlay())
    }

    private func selectSong(_ id: String, scroll: Bool = false, action: @escaping @MainActor () -> Void = {}) {
        editing.selectSong(id) {
            // Recheck after a possible save/discard prompt without sorting unrelated songs.
            guard let entry = library.entries[id].map(music.displayedLibraryLyrics) ?? entries.first(where: { $0.id == id }),
                  !filtered([entry]).isEmpty else { return }
            selected = id
            status = nil
            if scroll { scrollTarget = id }
            action()
        }
    }

    private func moveSelection(_ step: Int) {
        let songs = visible
        guard !songs.isEmpty else { return }
        let selectedID = editingSong?.id ?? selectedSong(in: songs)?.id
        let index = songs.firstIndex(where: { $0.id == selectedID })
        let next = index.map { min(songs.count - 1, max(0, $0 + step)) } ?? 0
        if index != next { selectSong(songs[next].id, scroll: true) }
    }

    private func focusSearch() -> Bool {
        guard dialog == nil, editingSong == nil else { return false }
        showingFilter = false
        showingSort = false
        showingLibraryMenu = false
        showingActions = false
        songListFocused = false
        searchFocused = true
        return true
    }

    private func handleNavigationKey(_ keyCode: UInt16) -> Bool {
        guard let window = editing.window,
              (window.firstResponder as? NSTextView)?.hasMarkedText() != true,
              dialog == nil, !showingFilter, !showingSort, !showingLibraryMenu, !showingActions,
              !showingInstrumentalActions else { return false }
        let windowFocused = editingSong == nil && window.firstResponder === window
        switch keyCode {
        case 53 where searchFocused: exitSearch()
        case 53 where selectedForBatch != nil && !libraryBusy: selectedForBatch = nil
        case 125 where searchFocused || songListFocused || windowFocused: moveSelection(1)
        case 126 where searchFocused || songListFocused || windowFocused: moveSelection(-1)
        default: return false
        }
        return true
    }

    private func exitSearch() {
        guard searchFocused else { return }
        let editor = (editing.window?.firstResponder as? NSTextView).flatMap { $0.isFieldEditor ? $0 : nil }
        if query.isEmpty, editor?.string.isEmpty != false {
            searchFocused = false
            songListFocused = true
        } else {
            if let editor, !editor.string.isEmpty {
                editor.string = ""
                editor.didChangeText()
            }
            query = ""
        }
    }

    private var searchBar: some View {
        HStack(spacing: 7) {
            Image(systemName: "magnifyingglass").foregroundStyle(.secondary)
            TextField("搜索歌曲、歌手或专辑", text: $query)
                .textFieldStyle(.plain).focused($searchFocused).font(.subheadline)
                .accessibilityLabel("搜索歌曲、歌手或专辑")
            if !query.isEmpty {
                Button { query = "" } label: { Image(systemName: "xmark.circle.fill") }
                    .buttonStyle(.plain).foregroundStyle(.secondary).accessibilityLabel("清除搜索")
            } else if !searchFocused {
                Text("⌘F").font(.caption2).foregroundStyle(.secondary).accessibilityHidden(true)
            }
        }
        .padding(.horizontal, 10).frame(height: 29)
        .glassEffect(.regular, in: Capsule())
        .disabled(editingSong != nil)
    }

    private func nowPlaying(_ track: Track, id: String) -> some View {
        let credits = [track.artist, track.album].filter { !$0.isEmpty }.joined(separator: " · ")
        let shape = RoundedRectangle(cornerRadius: 10)
        return Button { editing.locateSong(id) } label: {
            HStack(spacing: 6) {
                LibraryArtwork(image: music.artwork ?? library.entries[id]?.cover.flatMap(NSImage.init(data:)), size: 20)
                Label(track.playing ? "正在播放" : "当前曲目", systemImage: track.playing ? "waveform" : "pause")
                    .font(.caption2.weight(.semibold))
                    .foregroundStyle(Color(nsColor: LibraryKaraokeLine.accent(for: scheme)))
                    .fixedSize()
                Text(track.title).font(.caption.weight(.semibold)).lineLimit(1)
                Spacer(minLength: 2)
                Image(systemName: "scope").font(.caption).foregroundStyle(.secondary)
            }
            .padding(.horizontal, 7).frame(height: 30)
            .background {
                shape.fill(LinearGradient(colors: [(music.capsulePalette.colors.first ?? tint).opacity(0.25), .clear],
                                          startPoint: .leading, endPoint: .trailing))
            }
            .contentShape(shape)
            .glassEffect(.regular.interactive(), in: shape)
        }
        .buttonStyle(.plain).help(credits.isEmpty ? track.title : "\(track.title) · \(credits)")
        .accessibilityLabel("定位当前曲目 \(track.title)").accessibilityValue(credits)
        .contextMenu { copySongMenu(title: track.title, artist: track.artist, album: track.album) }
    }

    private var idlePlayback: some View {
        HStack(spacing: 6) {
            Image(systemName: "music.note")
                .frame(width: 20)
                .accessibilityHidden(true)
            Text("暂无播放")
        }
        .font(.caption.weight(.medium))
        .foregroundStyle(.secondary)
        .padding(.horizontal, 7)
        .frame(maxWidth: .infinity, alignment: .leading)
        .frame(height: 30)
        .background(.primary.opacity(0.045), in: .rect(cornerRadius: 10))
    }

    private func quickFilters(_ songs: [LyricLibraryEntry], allSongs: [LyricLibraryEntry]) -> some View {
        HStack(spacing: 6) {
            ScrollViewReader { reader in
                ScrollView(.horizontal) {
                    HStack(spacing: 4) {
                        ForEach(Filter.allCases, id: \.self) { option in
                            let count = songs.count { includes($0, in: option) }
                            Button { filter = option } label: {
                                Text("\(option.shortLabel) \(count)").font(.caption.weight(.medium))
                                    .monospacedDigit().fixedSize()
                                    .padding(.horizontal, 7).frame(height: 23)
                                    .contentShape(Capsule())
                                    .glassEffect(.regular.tint(filter == option ? tint.opacity(0.50) : nil).interactive(), in: Capsule())
                            }
                            .buttonStyle(.plain).accessibilityLabel("\(option.rawValue) \(count)")
                            .modifier(LibraryFilterHelp(text: option.helpText))
                            .accessibilityAddTraits(filter == option ? .isSelected : []).id(option)
                        }
                    }
                }
                .scrollIndicators(.never, axes: .horizontal)
                .onScrollGeometryChange(for: Bool.self) {
                    $0.contentOffset.x + $0.containerSize.width < $0.contentSize.width - 1
                } action: { _, next in moreQuickFilters = next }
                .mask {
                    HStack(spacing: 0) {
                        Rectangle().fill(.white)
                        LinearGradient(colors: [.white, moreQuickFilters ? .clear : .white],
                                       startPoint: .leading, endPoint: .trailing).frame(width: 11)
                    }
                }
                .onChange(of: filter) { _, option in
                    if option == .all { reader.scrollTo(option, anchor: .leading) }
                    else { reader.scrollTo(option) }
                }
                .accessibilityLabel("快捷筛选歌曲")
            }
            Button { showingFilter.toggle() } label: {
                LibraryGlassMenuIcon(symbol: "line.3.horizontal.decrease", size: 25, selected: filtersActive)
            }
            .buttonStyle(.plain).accessibilityLabel("更多筛选")
            .accessibilityValue([filter == .all ? nil : filter.rawValue, sourceFilter?.title].compactMap { $0 }.joined(separator: " · "))
            .help("按歌词状态或来源筛选")
            .popover(isPresented: $showingFilter, arrowEdge: .top) { filterMenu(allSongs) }
        }
        .disabled(editingSong != nil)
    }

    private func resetFilters(clearQuery: Bool = false) {
        filter = .all
        sourceFilter = nil
        if clearQuery { query = "" }
    }

    @discardableResult
    private func refreshLibrary() -> Bool {
        guard !libraryBusy, music.previewSpectrum == nil, dialog == nil else { return false }
        showingLibraryMenu = false
        libraryStatus = nil
        Task {
            await library.load(refresh: true)
            showSuccess("已检查歌曲记录。")
        }
        return true
    }

    private func locateSong(_ id: String) {
        query = ""
        filter = .all
        sourceFilter = nil
        dialog = nil
        selected = id
        scrollTarget = id
    }

    private func scrollToLocatedSong(in proxy: ScrollViewProxy, songs: [LyricLibraryEntry]) {
        guard let scrollTarget else { return }
        let id = library.id(for: scrollTarget)
        guard songs.contains(where: { $0.id == id }) else { return }
        proxy.scrollTo(id, anchor: .center)
        self.scrollTarget = nil
    }

    private func sidebarToolbar(_ songs: [LyricLibraryEntry], visibleCount: Int) -> some View {
        let filtered = filter != .all || sourceFilter != nil || !query.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        return HStack(spacing: 4) {
            Text(filtered ? "显示 \(visibleCount) / \(songs.count) 首" : "全部歌曲共 \(songs.count) 首")
                .font(.subheadline.weight(.semibold)).monospacedDigit()
                .lineLimit(1).minimumScaleFactor(0.8)
            Spacer(minLength: 2)
            Button { showingSort.toggle() } label: {
                LibraryFlatIcon(symbol: "arrow.up.arrow.down", selected: sortOrder != .updated)
            }
            .accessibilityLabel("歌曲排序").accessibilityValue(sortOrder.label)
            .help("歌曲排序 · \(sortOrder.label)")
            .popover(isPresented: $showingSort, arrowEdge: .top) {
                LibraryMenu {
                    ForEach(SortOrder.allCases, id: \.self) { order in
                        LibraryMenuItem(order.label, symbol: order == sortOrder ? "checkmark" : nil,
                                        selected: order == sortOrder) {
                            sortOrder = order
                            showingSort = false
                        }.accessibilityAddTraits(order == sortOrder ? .isSelected : [])
                    }
                }
            }
            Button { showingLibraryMenu.toggle() } label: {
                LibraryFlatIcon(symbol: "ellipsis", selected: showingLibraryMenu)
            }
            .accessibilityLabel("曲库菜单").help("曲库菜单")
            .popover(isPresented: $showingLibraryMenu, arrowEdge: .top) {
                LibraryMenu {
                    LibraryMenuItem(selectedForBatch == nil ? "多选歌曲…" : "结束多选", symbol: "checklist") {
                        showingLibraryMenu = false
                        selectedForBatch = selectedForBatch == nil ? [] : nil
                    }.disabled(libraryBusy || songs.isEmpty)
                    Divider()
                    LibraryMenuItem("批量重新匹配…", symbol: Self.rematchSymbol) {
                        showingLibraryMenu = false
                        rematchScope = [.missing]
                        dialog = .batch
                    }.disabled(libraryBusy || songs.isEmpty || !onlineCandidateSearch)
                    LibraryMenuItem("刷新歌曲记录     ⌘R", symbol: "arrow.clockwise") {
                        refreshLibrary()
                    }.disabled(libraryBusy || music.previewSpectrum != nil)
                }
            }
        }.buttonStyle(LibraryHoverStyle(radius: 13))
    }

    private func filterMenu(_ songs: [LyricLibraryEntry]) -> some View {
        let sources = MusicModel.LyricSource.allCases.filter { $0 != .automatic }
        let statusSongs = songs.filter(matchesSource)
        let counts = Dictionary(grouping: songs.filter { includes($0, in: filter) }, by: \.source)
        return VStack(alignment: .leading, spacing: 4) {
            Text("歌词状态").font(.caption).foregroundStyle(.secondary).padding(.leading, 8)
            ForEach(Filter.allCases, id: \.self) { option in
                filterMenuRow(option.rawValue, count: statusSongs.count { includes($0, in: option) },
                              selected: option == filter) { filter = option }
                    .modifier(LibraryFilterHelp(text: option.helpText))
            }
            Divider().opacity(0.6).padding(.vertical, 2)
            Text("歌词来源").font(.caption).foregroundStyle(.secondary).padding(.leading, 8)
            ScrollView {
                VStack(spacing: 2) {
                    filterMenuRow("所有来源", count: counts.values.reduce(0) { $0 + $1.count },
                                  selected: sourceFilter == nil) { sourceFilter = nil }
                    ForEach(sources, id: \.self) { source in
                        let style = LibraryBadge.Kind.source(source).appearance
                        filterMenuRow(source.title, count: counts[source]?.count ?? 0,
                                      selected: sourceFilter == source,
                                      dot: Color.rgb(scheme == .dark ? style.night : style.day)) { sourceFilter = source }
                    }
                }.padding(.trailing, 7).nativeOverlayScrollIndicator()
            }
            .frame(height: 180)
            .scrollBounceBehavior(.basedOnSize)
            Divider().opacity(0.6).padding(.top, 2)
            Button("重置全部筛选") { resetFilters() }
                .buttonStyle(.glass).controlSize(.small).disabled(!filtersActive)
                .frame(maxWidth: .infinity)
        }.padding(8).frame(minWidth: 196, idealWidth: 208)
            .modifier(LibraryFilterHelpOverlay())
    }

    private func filterMenuRow(_ title: String, count: Int, selected: Bool, dot: Color? = nil,
                               action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 6) {
                if let dot { Circle().fill(dot).frame(width: 6, height: 6).accessibilityHidden(true) }
                Text(title).lineLimit(1).fixedSize(horizontal: true, vertical: false)
                Spacer(minLength: 12)
                Text("\(count)").monospacedDigit().foregroundStyle(.secondary)
                Image(systemName: "checkmark").font(.caption2.weight(.semibold))
                    .foregroundStyle(tint).opacity(selected ? 1 : 0).accessibilityHidden(true)
            }
            .font(.caption)
            .padding(.horizontal, 7).frame(height: 24)
            .background(tint.opacity(selected ? 0.13 : 0), in: .rect(cornerRadius: 6))
            .contentShape(.rect(cornerRadius: 6))
        }
        .buttonStyle(LibraryHoverStyle(radius: 6))
        .accessibilityLabel(title).accessibilityValue("\(count) 首")
        .accessibilityAddTraits(selected ? .isSelected : [])
    }

    private func toggleBatchSelection(of id: String) {
        guard !libraryBusy, let selectedForBatch else { return }
        var ids = Set(selectedForBatch.map { library.id(for: $0) })
        if ids.remove(id) == nil { ids.insert(id) }
        self.selectedForBatch = ids
    }

    private func batchSelectionBar(_ songs: [LyricLibraryEntry], checkedIDs: Set<String>,
                                   resultIDs: Set<String>) -> some View {
        VStack(alignment: .leading, spacing: 5) {
            HStack(spacing: 5) {
                Text("已选 \(songs.count) 首").monospacedDigit().font(.caption.weight(.medium))
                if deleting {
                    ProgressView().controlSize(.mini).accessibilityLabel("正在删除记录")
                }
                Spacer(minLength: 0)
                Button("全选结果") { selectedForBatch = checkedIDs.union(resultIDs) }
                    .disabled(libraryBusy || resultIDs.isSubset(of: checkedIDs))
                    .help("勾选当前搜索和筛选结果中的全部歌曲")
                Button("完成") { selectedForBatch = nil }.disabled(libraryBusy)
            }
            HStack(spacing: 6) {
                Button("重新匹配") {
                    includesAdjustedInSelection = false
                    dialog = .selectedRematch(Set(songs.map(\.id)))
                }.disabled(libraryBusy || songs.isEmpty || (!onlineCandidateSearch && music.previewSpectrum == nil))
                Button("删除", systemImage: "trash", role: .destructive) {
                    confirmingDeletion = DeletionRequest(songs: songs)
                }
                .disabled(libraryBusy || songs.isEmpty || (music.previewSpectrum != nil && songs.contains { $0.id == currentID }))
                Button("纯音乐") { showingInstrumentalActions.toggle() }
                    .help("批量标记或取消纯音乐")
                    .disabled(libraryBusy || songs.isEmpty)
                    .popover(isPresented: $showingInstrumentalActions, arrowEdge: .top) {
                        LibraryMenu {
                            LibraryMenuItem("标记为纯音乐", symbol: "music.note") {
                                showingInstrumentalActions = false
                                setInstrumental(true, for: songs)
                            }.disabled(songs.allSatisfy(\.isInstrumental) || libraryBusy)
                            LibraryMenuItem("取消纯音乐标记", symbol: "arrow.uturn.backward") {
                                showingInstrumentalActions = false
                                setInstrumental(false, for: songs)
                            }.disabled(!songs.contains(where: \.isInstrumental) || libraryBusy)
                        }
                    }
                Spacer(minLength: 0)
            }
        }
        .buttonStyle(.glass).controlSize(.small)
        .padding(8)
        .glassEffect(.regular, in: .rect(cornerRadius: 12))
        .padding(.horizontal, 12).padding(.vertical, 6)
    }

    private func selectedRematchDialog(_ ids: Set<String>) -> some View {
        let selection = Set(ids.map { library.id(for: $0) })
        let songs = entries.filter { selection.contains($0.id) }
        let defaultScope: Set<LyricLibraryRematchGroup> = [.missing, .matched]
        let scope = includesAdjustedInSelection ? Set(LyricLibraryRematchGroup.allCases) : defaultScope
        let eligible = songs.filter { !$0.isInstrumental && scope.contains(music.libraryRematchGroup(for: $0)) }
        let adjusted = songs.count { !$0.isInstrumental && !defaultScope.contains(music.libraryRematchGroup(for: $0)) }
        let instrumental = songs.count(where: \.isInstrumental)
        return VStack(alignment: .leading, spacing: 12) {
            Text("重新匹配已选歌曲").font(.title2.weight(.semibold))
            Text("已手动选中 \(songs.count) 首。找到可用歌词后才会替换当前版本。")
                .font(.subheadline).foregroundStyle(.secondary)
            if instrumental > 0 {
                Text("将跳过 \(instrumental) 首已标记为纯音乐的曲目。")
                    .font(.caption).foregroundStyle(.secondary)
            }
            if adjusted > 0 {
                Toggle("包括已锁定或调整过的 \(adjusted) 首", isOn: $includesAdjustedInSelection)
                    .toggleStyle(.checkbox)
            }
            HStack {
                Spacer()
                Button("取消") { dialog = nil }.keyboardShortcut(.cancelAction)
                Button("重新匹配 \(eligible.count) 首") {
                    dialog = nil
                    rematch(eligible, scope: scope)
                }.keyboardShortcut(.defaultAction).buttonStyle(.glassProminent)
                    .disabled(eligible.isEmpty || libraryBusy || !onlineCandidateSearch)
            }.buttonStyle(.glass)
        }.padding(21).frame(width: 386)
    }

    private var rematchDialog: some View {
        let groups = LyricLibraryRematchGroup.allCases
        let songs = Dictionary(grouping: entries.filter { !$0.isInstrumental }, by: music.libraryRematchGroup(for:))
        let count = rematchScope.reduce(0) { $0 + (songs[$1]?.count ?? 0) }
        let allSelected = Binding(get: { rematchScope.count == groups.count }, set: {
            rematchScope = $0 ? Set(groups) : [.missing]
        })
        return VStack(alignment: .leading, spacing: 12) {
            Text("批量重新匹配歌词").font(.title2.weight(.semibold))
            Text("勾选要重新匹配的歌曲。找到可用歌词后才会替换当前版本。")
                .font(.subheadline).foregroundStyle(.secondary)
            VStack(alignment: .leading, spacing: 9) {
                ForEach(groups, id: \.self) { group in
                    Toggle("\(group.rawValue)（\(songs[group]?.count ?? 0) 首）", isOn: Binding(
                        get: { rematchScope.contains(group) },
                        set: { if $0 { rematchScope.insert(group) } else { rematchScope.remove(group) } }
                    ))
                }
                Divider()
                Toggle("全部重新匹配", isOn: allSelected)
            }.toggleStyle(.checkbox)
            HStack {
                Spacer()
                Button("取消") { dialog = nil }.keyboardShortcut(.cancelAction)
                Button("重新匹配 \(count) 首") {
                    let scope = rematchScope
                    let tracks = entries.filter { !$0.isInstrumental && scope.contains(music.libraryRematchGroup(for: $0)) }
                    dialog = nil
                    rematch(tracks, scope: scope)
                }.keyboardShortcut(.defaultAction).buttonStyle(.glassProminent)
                    .disabled(count == 0 || libraryBusy || !music.onlineLyrics)
            }.buttonStyle(.glass)
        }.padding(21).frame(width: 386)
    }

    private func rematch(_ tracks: [LyricLibraryEntry], scope: Set<LyricLibraryRematchGroup>) {
        guard !libraryBusy, !tracks.isEmpty else { return }
        batchProcessed = 0
        batchTotal = tracks.count
        libraryStatus = nil
        batchTask = Task {
            var updated = 0
            for track in tracks {
                guard !Task.isCancelled, music.onlineLyrics else { break }
                let result = await music.searchLibraryLyrics(for: track, rematch: true, batchScope: scope)
                guard !Task.isCancelled else { break }
                batchProcessed += 1
                if result.applied { updated += 1 }
            }
            if batchProcessed == batchTotal {
                showSuccess("匹配完成 · 已更新 \(updated)/\(batchProcessed) 首")
            } else {
                libraryStatus = .warning("匹配已停止 · 已更新 \(updated)/\(batchProcessed) 首")
            }
            batchTask = nil
        }
    }

    @ViewBuilder
    private func detail(_ entry: LyricLibraryEntry, alignedHeaderHeight: CGFloat?) -> some View {
        if entry.lines.isEmpty && editing.session?.entry.id != entry.id {
            LyricLibraryEmptyLayout {
                detailSummary(entry)
                ContentUnavailableView {
                    if entry.isInstrumental {
                        Label("已标记为纯音乐", systemImage: "music.note")
                    } else {
                        Label("没有本地时间轴", systemImage: "text.alignleft")
                    }
                } actions: {
                    VStack(spacing: 8) {
                        if !entry.isInstrumental {
                            HStack(spacing: 7) {
                                Button("自动匹配", systemImage: Self.rematchSymbol) { lookUp(entry, rematch: true) }
                                    .disabled(!canRematch(entry))
                                Button("切换歌词", systemImage: "text.magnifyingglass") { openCandidates(entry) }
                                Button("导入本地歌词", systemImage: "square.and.arrow.down") { importLyrics(entry) }
                                    .disabled(libraryBusy || music.previewSpectrum != nil)
                            }
                        }
                        Button(instrumentalAction(for: entry), systemImage: entry.isInstrumental ? "arrow.uturn.backward" : "music.note") {
                            setInstrumental(!entry.isInstrumental, for: [entry])
                        }.disabled(libraryBusy)
                    }.buttonStyle(.glass).controlSize(.small).lineLimit(1)
                }
            }
        } else {
            timelineDetail(entry, alignedHeaderHeight: alignedHeaderHeight)
        }
    }

    private func timelineDetail(_ entry: LyricLibraryEntry, alignedHeaderHeight: CGFloat?) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            VStack(alignment: .leading, spacing: 0) {
                detailSummary(entry)
                if alignedHeaderHeight != nil {
                    timelineToolbar(entry).padding(.horizontal, 20).padding(.vertical, 7)
                }
            }
            .fixedSize(horizontal: false, vertical: true)
            .onGeometryChange(for: CGFloat.self, of: { $0.size.height }) { height in
                if alignedHeaderHeight != nil { timelineHeaderHeight = height }
            }
            .frame(minHeight: alignedHeaderHeight, alignment: .topLeading)
            if let session = editing.session, session.entry.id == entry.id {
                Divider().padding(.top, 6)
                LyricLibraryEditor(session: session, track: currentID == entry.id ? music.track : nil, playbackPosition: {
                    guard currentID == entry.id else { return nil }
                    return music.track?.position(at: .now)
                }, save: { lines, completion in
                    let finished: (Bool) -> Void = { succeeded in
                        if succeeded { showSuccess("已保存《\(session.entry.title)》的歌词。") }
                        editing.finishSave(for: session, succeeded: succeeded)
                        completion(succeeded)
                    }
                    if music.previewSpectrum != nil {
                        var sample = entry
                        sample.lines = lines
                        sample.edited = true
                        library.populatePreview(library.entries.values.filter { $0.id != sample.id } + [sample])
                        if currentID == entry.id { music.lyrics = lines }
                        finished(true)
                    } else {
                        music.saveEditedLyrics(lines, for: session.entry, completion: finished)
                    }
                }, cancel: editing.cancel)
                .id(session.entry.id)
            } else {
                Divider().opacity(0.45)
                LyricLibraryTimeline(entry: entry, music: music, window: editing.window, showTranslation: translated, follow: follow,
                                     canSeek: currentID == entry.id && (music.previewSpectrum != nil ||
                                        (music.track?.systemSession == true && SystemMedia.executable != nil)),
                                     seek: { seek(to: $0, in: entry) })
                    .id(entry.id)
            }
        }.frame(maxHeight: .infinity, alignment: .top)
    }

    private func detailSummary(_ entry: LyricLibraryEntry) -> some View {
        VStack(alignment: .leading, spacing: 9) {
            HStack(alignment: .top, spacing: 13) {
                cover(for: entry, size: 67)
                    .shadow(color: .black.opacity(scheme == .dark ? 0.18 : 0.10), radius: 5, y: 2)
                VStack(alignment: .leading, spacing: 5) {
                    Text(entry.title).font(.system(size: 22, weight: .semibold))
                        .lineLimit(2).fixedSize(horizontal: false, vertical: true).help(entry.title)
                    let credits = [entry.artist, entry.album].filter { !$0.isEmpty }.joined(separator: " · ")
                    if !credits.isEmpty {
                        Text(credits).font(.subheadline).foregroundStyle(.secondary).lineLimit(1).help(credits)
                    }
                    ViewThatFits(in: .horizontal) {
                        HStack(spacing: 12) { trackMetadata(entry) }
                            .fixedSize(horizontal: true, vertical: false)
                        VStack(alignment: .leading, spacing: 3) { trackMetadata(entry) }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .contentShape(Rectangle())
            .contextMenu {
                copySongMenu(title: entry.title, artist: entry.artist, album: entry.album)
            }
            ViewThatFits(in: .horizontal) {
                detailBadges(entry, showTranslationSource: true)
                detailBadges(entry, showTranslationSource: false)
            }
            if let status { notice(status) }
            if currentID == entry.id, let feedback = music.lyricSourceFeedback, status != feedback {
                notice(feedback)
            }
        }
        .padding(.horizontal, 20).padding(.top, 12).padding(.bottom, 5)
        .transaction { $0.animation = nil }
    }

    @ViewBuilder
    private func copySongMenu(title: String, artist: String, album: String) -> some View {
        copyTextButton("复制歌名", text: title)
        copyTextButton("复制歌手名", text: artist)
        copyTextButton("复制专辑名", text: album)
        Divider()
        let combined = [title, artist, album]
            .filter { !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
            .joined(separator: " · ")
        copyTextButton("全部复制", text: combined)
    }

    private func copyTextButton(_ label: String, text: String) -> some View {
        Button(label) {
            copyLibraryText(text)
        }
        .disabled(text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
    }

    private func matchingActions(_ entry: LyricLibraryEntry) -> some View {
        GlassEffectContainer(spacing: 5) {
            HStack(spacing: 8) {
                if searchingID == entry.id { ProgressView().controlSize(.small) }
                Button("切换歌词", systemImage: "text.magnifyingglass") { openCandidates(entry) }
                    .disabled(deleting || batchTask != nil || entry.isInstrumental)
                Button("编辑", systemImage: "pencil") { startEditing(entry) }
                    .disabled(libraryBusy || entry.isInstrumental || selectedForBatch != nil)
                    .help(selectedForBatch != nil ? "结束多选后可编辑歌词" : "编辑歌词")
                Button { showingActions.toggle() } label: {
                    Image(systemName: "ellipsis").frame(height: 14)
                }
                .accessibilityLabel("更多歌词操作").help("更多歌词操作")
                .popover(isPresented: $showingActions, arrowEdge: .bottom) { actionMenu(for: entry) }
            }
            .lineLimit(1).fixedSize(horizontal: true, vertical: false)
            .controlSize(.small).buttonStyle(.glass)
        }
    }

    private func timelineToolbar(_ entry: LyricLibraryEntry) -> some View {
        let offset = music.lyricOffset(for: entry.id)
        return HStack(spacing: 12) {
            HStack(spacing: 4) {
                Button { adjustOffset(-1, entry: entry) } label: {
                    Image(systemName: "minus").frame(width: 32, height: 26).contentShape(Rectangle())
                }.help("歌词延后 0.2 秒 · 按住 ⌥ 点击延后 1 秒").accessibilityLabel("歌词延后 0.2 秒")
                if offset == 0 {
                    offsetReadout(offset)
                } else {
                    Button { music.adjustOffset(-offset, for: entry.id) } label: { offsetReadout(offset) }
                        .help("重置本曲歌词时移").accessibilityLabel("重置本曲歌词时移")
                        .accessibilityValue("\(offset) 秒")
                }
                Button { adjustOffset(1, entry: entry) } label: {
                    Image(systemName: "plus").frame(width: 32, height: 26).contentShape(Rectangle())
                }.help("歌词提前 0.2 秒 · 按住 ⌥ 点击提前 1 秒").accessibilityLabel("歌词提前 0.2 秒")
            }
            .buttonStyle(.borderless).padding(.horizontal, 3)
            .glassEffect(.regular.tint(offset == 0 ? nil : tint.opacity(0.25)), in: Capsule())
            .disabled(entry.lines.isEmpty)
            .transaction { $0.animation = nil }
            if entry.hasTranslation {
                LibraryGlassSegments(selection: $translated, choices: [false, true]) { $0 ? "原文与译文" : "原文" }
                    .accessibilityElement(children: .contain).accessibilityLabel("显示译文")
            }
            Spacer(minLength: 0)
            if entry.id == currentID, !entry.lines.isEmpty {
                Button { follow.toggle() } label: {
                    Label("跟随播放", systemImage: follow ? "checkmark" : "waveform")
                        .font(.caption.weight(.medium))
                        .padding(.horizontal, 9).frame(height: 25).contentShape(Capsule())
                        .glassEffect(.regular.tint(follow ? tint.opacity(0.34) : nil).interactive(), in: Capsule())
                }.buttonStyle(.plain).accessibilityAddTraits(follow ? .isSelected : [])
            }
        }
        .frame(minHeight: 29)
        .controlSize(.small)
    }

    private func offsetReadout(_ offset: Double) -> some View {
        HStack(spacing: 4) {
            if offset != 0 { Image(systemName: "arrow.counterclockwise").font(.caption2).foregroundStyle(.secondary) }
            Text("时移").font(.caption2).foregroundStyle(.secondary)
            Text(offset.formatted(.number.precision(.fractionLength(1))
                .sign(strategy: .always(includingZero: false))) + " 秒").monospacedDigit()
        }
        .lineLimit(1).fixedSize(horizontal: true, vertical: false)
        .frame(minWidth: 79, minHeight: 26).contentShape(Rectangle())
    }

    private func adjustOffset(_ direction: Double, entry: LyricLibraryEntry) {
        let step = NSEvent.modifierFlags.contains(.option) ? 1.0 : 0.2
        music.adjustOffset(direction * step, for: entry.id)
    }

    private func seek(to lineTime: Double, in entry: LyricLibraryEntry) {
        guard lineTime.isFinite, currentID == entry.id, let track = music.track else { return }
        let time = max(0, lineTime - music.playbackCalibration - music.lyricOffset(for: entry.id))
        let target = track.duration > 0 ? min(time, track.duration) : time
        if music.previewSpectrum != nil {
            var sample = track
            sample.setPlaybackPosition(target)
            music.track = sample
            return
        }
        guard track.systemSession else { return }
        status = nil
        seekRequest = SeekRequest(track: track, entryID: entry.id, lineTime: target)
    }

    private func startEditing(_ entry: LyricLibraryEntry) {
        guard selectedForBatch == nil, editing.session == nil, !entry.isInstrumental else { return }
        follow = false
        searchFocused = false
        songListFocused = false
        editing.session = LyricEditSession(library.entries[entry.id].map(music.displayedLibraryLyrics) ?? entry)
    }

    private func importLyrics(_ entry: LyricLibraryEntry) {
        music.importLyrics(for: entry.track) { feedback in
            if selection?.id == entry.id { presentFeedback(feedback) }
        }
    }

    private func canRematch(_ entry: LyricLibraryEntry, fromDialog: Bool = false) -> Bool {
        !libraryBusy && !entry.locked && !entry.isInstrumental && onlineCandidateSearch && (fromDialog || dialog == nil)
    }

    private func instrumentalAction(for entry: LyricLibraryEntry) -> String {
        entry.isInstrumental ? "取消纯音乐标记" : "标记为纯音乐"
    }

    private func setInstrumental(_ instrumental: Bool, for songs: [LyricLibraryEntry]) {
        guard !libraryBusy else { return }
        music.setLibraryInstrumental(instrumental, for: songs)
    }

    private func delete(_ request: DeletionRequest) {
        guard !libraryBusy, !request.songs.isEmpty else { return }
        let requestedIDs = Set(request.songs.map(\.id))
        let checked = selectedForBatch.map { Set($0.map { library.id(for: $0) }) }
        if music.previewSpectrum != nil {
            guard currentID.map(requestedIDs.contains) != true else { return }
            library.populatePreview(library.entries.values.filter { !requestedIDs.contains($0.id) })
            selectedForBatch = checked?.subtracting(requestedIDs)
            return
        }
        deleting = true
        libraryStatus = nil
        Task {
            var removed: Set<String> = []
            for song in request.songs {
                if await music.deleteLibrarySong(song) { removed.insert(song.id) }
            }
            if selectedForBatch != nil { selectedForBatch = checked?.subtracting(removed) }
            deleting = false
            let failed = request.songs.count - removed.count
            if request.songs.count == 1 {
                deletionFailed = failed > 0
            } else if failed > 0 {
                libraryStatus = .warning("已删除 \(removed.count) 首，\(failed) 首删除失败。")
            } else {
                showSuccess("已删除 \(removed.count) 首歌曲的本地记录。")
            }
        }
    }

    @ViewBuilder private func sidebarSongActions(_ entry: LyricLibraryEntry) -> some View {
        Button(instrumentalAction(for: entry), systemImage: entry.isInstrumental ? "arrow.uturn.backward" : "music.note") {
            setInstrumental(!entry.isInstrumental, for: [entry])
        }.disabled(libraryBusy)
        Button("重新匹配") { selectSong(entry.id) { lookUp(entry, rematch: true) } }
            .disabled(!canRematch(entry))
        Button("编辑歌词") { selectSong(entry.id) { startEditing(entry) } }
            .disabled(libraryBusy || entry.isInstrumental)
        Button("导出歌词…") { selectSong(entry.id) { dialog = .export(entry) } }
            .disabled(libraryBusy || exportingLyrics || (entry.lines.isEmpty && adjustedLyrics.isEmpty))
        Divider()
        Button("删除本曲记录…", systemImage: "trash", role: .destructive) {
            confirmingDeletion = DeletionRequest(songs: [entry])
        }
            .disabled(libraryBusy || (music.previewSpectrum != nil && entry.id == currentID))
    }

    private func actionMenu(for entry: LyricLibraryEntry) -> some View {
        LibraryMenu {
            LibraryMenuItem(instrumentalAction(for: entry), symbol: entry.isInstrumental ? "arrow.uturn.backward" : "music.note") {
                showingActions = false
                setInstrumental(!entry.isInstrumental, for: [entry])
            }.disabled(libraryBusy)
            LibraryMenuItem("重新自动匹配", symbol: Self.rematchSymbol) {
                showingActions = false
                lookUp(entry, rematch: true)
            }.disabled(!canRematch(entry))
            LibraryMenuItem("导入本地歌词…", symbol: "square.and.arrow.down") {
                showingActions = false
                importLyrics(entry)
            }.disabled(libraryBusy || music.previewSpectrum != nil || entry.isInstrumental)
            LibraryMenuItem("导出歌词文件…", symbol: "square.and.arrow.up") {
                showingActions = false
                dialog = .export(entry)
            }.disabled(libraryBusy || exportingLyrics || (entry.lines.isEmpty && adjustedLyrics.isEmpty))
            if let id = entry.selectionID, entry.source != .local {
                LibraryMenuItem("标记当前歌词匹配错误", symbol: "flag") {
                    showingActions = false
                    markMatch(true, id: id, entry: entry)
                }.disabled(libraryBusy)
            }
            if entry.locked, entry.source != .local {
                LibraryMenuItem("恢复自动匹配", symbol: "arrow.counterclockwise") {
                    showingActions = false
                    presentFeedback(music.unlockLibraryLyrics(for: entry) ? .success("已取消锁定。") : .error("无法取消锁定。"))
                }.disabled(libraryBusy || music.previewSpectrum != nil)
            }
            Divider()
            LibraryMenuItem("删除本曲记录…", symbol: "trash", destructive: true) {
                showingActions = false
                confirmingDeletion = DeletionRequest(songs: [entry])
            }.disabled(libraryBusy || (music.previewSpectrum != nil && entry.id == currentID))
        }
    }

    private func exportLyrics(_ entries: [LyricLibraryEntry], format: LocalLyricFile) {
        guard !exportingLyrics, !entries.isEmpty else { return }
        exportingLyrics = true
        let songs = entries.map { entry in
            LyricExportPanel.Song(track: entry.track, lines: entry.lines, offset: music.lyricOffset(for: entry.id))
        }
        let window = NSApp.windows.first { $0.identifier == Self.windowIdentifier && $0.isVisible }
        LyricExportPanel.begin(songs: songs, format: format, attachedTo: window) { feedback in
            exportingLyrics = false
            guard let feedback else { return }
            if case let .success(message) = feedback { showSuccess(message) }
            else { libraryStatus = feedback }
        }
    }

    private var onlineCandidateSearch: Bool { music.onlineLyrics && music.previewSpectrum == nil }

    private func openCandidates(_ entry: LyricLibraryEntry) {
        if candidateSongID != entry.id {
            candidates = currentID == entry.id ? music.rankedLyrics : []
            candidateSongID = entry.id
        }
        expandedCandidate = nil
        candidateSearchEmpty = false
        candidateLockFailed = false
        searchedDecisions = nil
        candidateTitle = entry.title
        candidateArtist = entry.artist
        dialog = .candidates(entry)
    }

    private func candidateDetails(_ entry: LyricLibraryEntry) -> some View {
        let canSearch = onlineCandidateSearch && !libraryBusy &&
            !candidateTitle.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        let rejected = music.lyricRejections(for: entry.track)
        let decisions = searchedDecisions ?? entry.decisions
        let unlisted = rejected.subtracting(decisions.map(\.id)).sorted()
        let hasSeparateCurrent = !entry.lines.isEmpty && !decisions.contains(where: { $0.id == entry.selectionID })
        return VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 8) {
                Text("切换歌词").font(.title2.weight(.semibold))
                Spacer()
                if let searchingID {
                    if searchingID == entry.id {
                        ProgressView().controlSize(.small).accessibilityLabel("正在搜索歌词")
                    } else {
                        Label("正在为另一首歌搜索歌词", systemImage: "clock")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                }
                Button("完成") { dialog = nil }.buttonStyle(.glass)
            }
            HStack(spacing: 7) {
                candidateSearchField("歌名", text: $candidateTitle, original: entry.title)
                candidateSearchField("歌手", text: $candidateArtist, original: entry.artist)
                Button("联网搜索", systemImage: "magnifyingglass") { searchCandidates(entry) }
                    .buttonStyle(.glassProminent)
                    .disabled(!canSearch)
                Button("自动匹配", systemImage: Self.rematchSymbol) { lookUp(entry, rematch: true) }
                    .buttonStyle(.glass).help("重新自动匹配")
                    .disabled(!canRematch(entry, fromDialog: true))
            }
            .controlSize(.small).lineLimit(1)
            .onSubmit { searchCandidates(entry) }
            if entry.missingSelectionReport && searchedDecisions == nil {
                InlineNoticeBanner(kind: .info, message: onlineCandidateSearch
                    ? "这份歌词未保存完整的历史评分。联网搜索可查看当前评分，不会更换歌词。"
                    : "这份歌词未保存完整的历史评分。已保存的歌词仍可使用。")
            } else if searchedDecisions?.isEmpty == false {
                Text("本次搜索结果 · 未更改已采用的歌词").font(.caption).foregroundStyle(.secondary)
            }
            if candidateLockFailed {
                InlineNoticeBanner(kind: .error, message: "无法锁定这份歌词，请重试或选择其他候选。")
            }
            if candidateSearchEmpty {
                InlineNoticeBanner(kind: .warning, message: "本次没有找到新的候选歌词。")
            } else if let status {
                notice(status)
            }
            if !hasSeparateCurrent && decisions.isEmpty && unlisted.isEmpty && searchingID != entry.id {
                ContentUnavailableView {
                    Label("没有候选记录", systemImage: "text.magnifyingglass")
                } description: {
                    Text("可按上方的歌名和歌手联网搜索。")
                } actions: {
                    Button("搜索这首歌") { searchCandidates(entry) }
                        .buttonStyle(.glass).disabled(!canSearch)
                }
            }
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 6) {
                    if hasSeparateCurrent { currentCandidate(entry) }
                    ForEach(decisions) { decision in
                        candidateRow(decision, marked: rejected.contains(decision.id), entry: entry)
                    }
                    ForEach(unlisted, id: \.self) { id in
                        if let provider = id.split(separator: ":", maxSplits: 1).first.flatMap({ MusicModel.LyricSource(rawValue: String($0)) }) {
                            HStack(spacing: 10) {
                                candidateScore(nil, reasons: "已标记为匹配错误")
                                VStack(alignment: .leading, spacing: 4) {
                                    LibraryBadge(kind: .source(provider))
                                    Text("已标记为匹配错误").font(.caption).foregroundStyle(.secondary)
                                }
                                Spacer()
                                matchFlag(true, id: id, source: provider, entry: entry)
                            }
                            .padding(9).background(.primary.opacity(0.045), in: .rect(cornerRadius: 11))
                        }
                    }
                }.padding(.trailing, 8).nativeOverlayScrollIndicator()
            }.scrollBounceBehavior(.basedOnSize)
        }
        .padding(20).frame(width: 590, height: min(570, max(345, libraryHeight * 0.76)))
    }

    private func candidateSearchField(_ label: String, text: Binding<String>, original: String) -> some View {
        HStack(spacing: 6) {
            Text(label).font(.caption2).foregroundStyle(.secondary).fixedSize()
            TextField(label, text: text).textFieldStyle(.plain)
                .accessibilityLabel("候选搜索" + label)
            if text.wrappedValue != original {
                Button {
                    text.wrappedValue = original
                } label: {
                    Image(systemName: "arrow.counterclockwise").font(.caption2.weight(.semibold))
                        .foregroundStyle(tint).frame(width: 16, height: 20)
                }
                .buttonStyle(.plain).help("还原" + label).accessibilityLabel("还原" + label)
            }
        }
        .padding(.horizontal, 8).frame(height: 25)
        .background(.primary.opacity(0.045), in: .rect(cornerRadius: 7))
        .overlay { RoundedRectangle(cornerRadius: 7).strokeBorder(.primary.opacity(0.12), lineWidth: 0.5).allowsHitTesting(false) }
    }

    private func currentCandidate(_ entry: LyricLibraryEntry) -> some View {
        let isExpanded = expandedCandidate == "current"
        return VStack(alignment: .leading, spacing: 7) {
            Button {
                expandedCandidate = isExpanded ? nil : "current"
            } label: {
                HStack(spacing: 8) {
                    Image(systemName: isExpanded ? "chevron.down" : "chevron.right").frame(width: 15)
                    LibraryBadge(kind: entry.edited == true ? .edited : entry.source.map(LibraryBadge.Kind.source)
                                 ?? .unassigned(hasLyrics: true))
                    if entry.hasWordTiming { LibraryBadge(kind: .wordTiming, compact: true) }
                    if entry.hasTranslation { LibraryBadge(kind: .translation(nil), compact: true) }
                    Spacer()
                    Label("已采用", systemImage: "checkmark").font(.caption).foregroundStyle(tint)
                }.contentShape(Rectangle())
            }.buttonStyle(.plain).accessibilityLabel(isExpanded ? "收起当前歌词预览" : "展开当前歌词预览")
            if isExpanded {
                if entry.edited != true, entry.source != .local,
                   let warning = LyricCandidate.creditConflict(in: entry.lines, for: entry.track) {
                    Text(warning).font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
                candidatePreview(entry.lines, entry: entry)
            }
        }.padding(9).background(.primary.opacity(0.045), in: RoundedRectangle(cornerRadius: 8))
    }

    private func searchCandidates(_ entry: LyricLibraryEntry) {
        let title = candidateTitle.trimmingCharacters(in: .whitespacesAndNewlines)
        let artist = candidateArtist.trimmingCharacters(in: .whitespacesAndNewlines)
        guard onlineCandidateSearch, !libraryBusy, !title.isEmpty else { return }
        lookUp(entry, rematch: false, keywords: (title, artist))
    }

    private func candidateRow(_ decision: LyricLibraryEntry.Decision, marked: Bool, entry: LyricLibraryEntry) -> some View {
        let cached = candidateSongID == entry.id ? candidates.first(where: { $0.id == decision.id }) : nil
        let results = cached != nil ? candidates : (currentID == entry.id ? music.rankedLyrics : [])
        let match = cached ?? results.first(where: { $0.id == decision.id })
        let adopted = decision.id == entry.selectionID
        let lines = adopted && searchedDecisions == nil ? entry.lines : (match?.candidate.lines ?? (adopted ? entry.lines : []))
        let opened = expandedCandidate == decision.id
        let score = marked ? nil : decision.points
        let savedConflict = decision.reasons.first { $0.hasPrefix(LyricMatchScore.conflictPrefix) }
        let conflict = savedConflict ?? (adopted && searchedDecisions == nil && entry.edited != true && entry.source != .local
            ? LyricCandidate.creditConflict(in: lines, for: entry.track) : nil)
        var notes = decision.reasons
        if savedConflict == nil, let conflict { notes.append(conflict) }
        if marked && !notes.contains("已标记为匹配错误") { notes.insert("已标记为匹配错误", at: 0) }
        let reasons = notes.joined(separator: " · ")
        let metadata = [decision.artist, decision.album, decision.duration.flatMap { lengthDifference($0, entry.duration) }]
            .compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: " · ")
        return VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                Button { expandedCandidate = opened ? nil : decision.id } label: {
                    HStack(spacing: 9) {
                        if adopted && !marked && score == nil {
                            Text("未记录").font(.caption2).foregroundStyle(.secondary).frame(width: 42, height: 38)
                        } else {
                            candidateScore(score, reasons: reasons)
                        }
                        VStack(alignment: .leading, spacing: 4) {
                            HStack(spacing: 4) {
                                LibraryBadge(kind: .source(decision.source))
                                if decision.showsWordTiming(lines: lines, track: entry.track) {
                                    LibraryBadge(kind: .wordTiming, compact: true)
                                }
                                if decision.hasTranslation == true || lines.contains(where: { $0.translation?.isEmpty == false }) || (decision.hasTranslation == nil &&
                                    decision.reasons.contains(where: { $0.contains("译文") })) {
                                    LibraryBadge(kind: .translation(nil), compact: true)
                                }
                            }
                            let summary = marked || decision.points == nil ? reasons : (conflict ?? metadata)
                            if !summary.isEmpty {
                                Text(summary).font(.caption).foregroundStyle(.secondary).lineLimit(1).help(summary)
                            }
                        }.frame(maxWidth: .infinity, alignment: .leading)
                        Image(systemName: opened ? "chevron.down" : "chevron.right")
                            .font(.system(size: 8, weight: .semibold)).foregroundStyle(.secondary)
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(LibraryHoverStyle(radius: 8))
                .accessibilityLabel(opened ? "收起歌词预览" : "展开歌词预览")
                .accessibilityValue(decision.source.title + (score.map { " · 得分 \(LyricMatchScore.displayPoints($0))" }
                    ?? (adopted && !marked ? " · 评分未记录" : " · 排除")))
                if adopted {
                    Label("已采用", systemImage: "checkmark").font(.caption.weight(.medium)).foregroundStyle(tint)
                }
                if (!adopted || !entry.locked), !marked, let match, match.canLock(for: entry.track), music.previewSpectrum == nil {
                    Button("选用") {
                        music.lockLyricCandidate(match, for: entry.track, results: results) { succeeded in
                            if succeeded { presentFeedback(.success("已锁定这份歌词。")) }
                            if case .candidates(let open) = dialog, open.id == entry.id {
                                if succeeded { dialog = nil }
                                else { candidateLockFailed = true }
                            }
                        }
                    }.buttonStyle(.glass).controlSize(.small).disabled(libraryBusy)
                        .help("选用并锁定").accessibilityLabel("选用并锁定")
                } else if !adopted, !marked, decision.points != nil, music.previewSpectrum != nil {
                    Button("选用") {}.buttonStyle(.glass).controlSize(.small).disabled(true)
                }
                if decision.source != .local && decision.source != .automatic {
                    matchFlag(marked, id: decision.id, source: decision.source, entry: entry)
                        .disabled(music.previewSpectrum != nil || libraryBusy)
                }
            }
            if opened {
                Divider().opacity(0.56)
                if !reasons.isEmpty {
                    Text("\(Text("评分依据").fontWeight(.semibold))  \(Text(reasons).foregroundStyle(.secondary))")
                        .font(.caption).fixedSize(horizontal: false, vertical: true)
                }
                candidatePreview(lines, entry: entry)
            }
        }
        .padding(9).background(.primary.opacity(0.045), in: .rect(cornerRadius: 11))
        .overlay { RoundedRectangle(cornerRadius: 11).strokeBorder(.primary.opacity(0.07), lineWidth: 0.5).allowsHitTesting(false) }
    }

    private func candidateScore(_ score: Int?, reasons: String) -> some View {
        let ink: Color = if let score {
            score >= 140 ? Color.rgb(scheme == .dark ? 0x81DEAF : 0x15744A)
                         : Color.rgb(scheme == .dark ? 0x94C3FF : 0x165CB7)
        } else { .secondary }
        return VStack(spacing: 1) {
            if let score {
                Text(LyricMatchScore.displayPoints(score)).font(.system(size: 15, weight: .semibold)).monospacedDigit()
                Text("得分").font(.system(size: 9))
            } else { Text("排除").font(.caption2.weight(.medium)) }
        }
        .foregroundStyle(ink).frame(width: 42, height: 38)
        .background(ink.opacity(0.09), in: .rect(cornerRadius: 8))
        .overlay { RoundedRectangle(cornerRadius: 8).strokeBorder(ink.opacity(0.19), lineWidth: 0.5) }
        .help(reasons)
    }

    @ViewBuilder private func candidatePreview(_ lines: [Lyric], entry: LyricLibraryEntry) -> some View {
        if lines.isEmpty {
            HStack {
                Text("这条历史记录没有保存歌词正文。").font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("搜索正文") { lookUp(entry, rematch: false) }
                    .buttonStyle(.glass).controlSize(.small).disabled(!onlineCandidateSearch || libraryBusy)
            }
        } else {
            let maximumHeight = min(176, max(92, libraryHeight * 0.23))
            ViewThatFits(in: .vertical) {
                if lines.count <= 4 {
                    VStack(alignment: .leading, spacing: 6) {
                        candidatePreviewRows(lines)
                    }
                    .padding(9)
                }
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 6) {
                        candidatePreviewRows(lines)
                    }
                    .padding(9)
                    .background(alignment: .topLeading) {
                        CandidatePreviewScrollBoundary()
                            .frame(width: 0, height: 0)
                            .allowsHitTesting(false)
                            .accessibilityHidden(true)
                    }
                }
                .frame(height: maximumHeight)
                .scrollIndicators(.never, axes: .vertical)
                .scrollBounceBehavior(.basedOnSize)
                .accessibilityLabel("完整歌词预览")
            }
            .frame(maxWidth: .infinity, maxHeight: maximumHeight, alignment: .topLeading)
            .background(.primary.opacity(0.065), in: .rect(cornerRadius: 7))
        }
    }

    private func candidatePreviewRows(_ lines: [Lyric]) -> some View {
        ForEach(lines.indices, id: \.self) { index in
            let line = lines[index]
            HStack(alignment: .firstTextBaseline, spacing: 10) {
                Text(previewTimestamp(line.time)).font(.caption2.monospacedDigit())
                    .foregroundStyle(.secondary).frame(width: 35, alignment: .leading)
                VStack(alignment: .leading, spacing: 2) {
                    Text(line.text).font(.callout.weight(.medium))
                    if let translation = line.translation, !translation.isEmpty {
                        Text(translation).font(.caption).foregroundStyle(.secondary)
                    }
                }.fixedSize(horizontal: false, vertical: true)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private func previewTimestamp(_ time: Double) -> String {
        guard time.isFinite, (0...86_400).contains(time) else { return "—" }
        let seconds = Int(time)
        return String(format: "%02d:%02d", seconds / 60, seconds % 60)
    }

    private func lengthDifference(_ candidate: Double, _ track: Double) -> String? {
        guard candidate > 0, track > 0, candidate.isFinite, track.isFinite else { return nil }
        let difference = (candidate - track).formatted(.number.precision(.fractionLength(0...1))
            .sign(strategy: .always(includingZero: false)))
        return "时长差 \(difference) 秒"
    }

    private func matchFlag(_ marked: Bool, id: String, source: MusicModel.LyricSource, entry: LyricLibraryEntry) -> some View {
        let label = marked ? "撤销匹配错误标记" : "标记为匹配错误"
        return Button { markMatch(!marked, id: id, entry: entry) } label: {
            Image(systemName: marked ? "arrow.uturn.backward" : "flag").frame(minWidth: 14)
        }
        .buttonStyle(.glass).controlSize(.small).help(label).accessibilityLabel(source.title + " · " + label)
    }

    private func markMatch(_ rejected: Bool, id: String, entry: LyricLibraryEntry) {
        music.setLyricMatchRejected(rejected, id: id, for: entry)
        presentFeedback(.success(rejected ? "已标记，自动匹配会跳过这份歌词。" : "已撤销匹配错误标记。"))
    }

    private func lookUp(_ entry: LyricLibraryEntry, rematch: Bool, keywords: (title: String, artist: String)? = nil) {
        guard lookupTask == nil, onlineCandidateSearch else { return }
        searchingID = entry.id
        status = nil
        candidateSearchEmpty = false
        candidateLockFailed = false
        if keywords != nil { searchedDecisions = [] }
        else if rematch { searchedDecisions = nil }
        lookupTask = Task {
            defer {
                searchingID = nil
                lookupTask = nil
            }
            let result = await music.searchLibraryLyrics(for: entry, rematch: rematch, keywords: keywords)
            guard !Task.isCancelled, selection?.id == entry.id else { return }
            if keywords != nil || (!result.applied && !result.candidates.isEmpty) {
                searchedDecisions = result.candidates.map(LyricLibraryEntry.Decision.init)
            }
            if keywords != nil || !result.candidates.isEmpty {
                candidates = result.candidates
                candidateSongID = entry.id
            }
            if result.candidates.isEmpty {
                if rematch { status = .warning("本次没有找到可用歌词。") }
                else { candidateSearchEmpty = true }
            } else if rematch {
                if result.applied {
                    showSuccess("已更新匹配结果。")
                } else if !result.candidates.contains(where: \.allowsAutomaticUse),
                          result.candidates.contains(where: { $0.score?.creditConflict != nil }) {
                    status = .warning("已跳过歌手和专辑均不符的歌词。")
                } else if result.candidates.contains(where: { $0.score != nil }) {
                    status = .info("已保留当前选用的歌词。")
                } else {
                    status = .warning("本次没有找到可用歌词。")
                }
            }
        }
    }

    @ViewBuilder
    private func notice(_ feedback: LyricOperationFeedback) -> some View {
        switch feedback {
        case let .info(message): InlineNoticeBanner(kind: .info, message: message)
        case let .warning(message): InlineNoticeBanner(kind: .warning, message: message)
        case let .error(message): InlineNoticeBanner(kind: .error, message: message)
        case .success: EmptyView()
        }
    }

    private func presentFeedback(_ feedback: LyricOperationFeedback) {
        if case let .success(message) = feedback {
            status = nil
            showSuccess(message)
        } else {
            status = feedback
        }
    }

    private func showSuccess(_ message: String) {
        guard editing.window?.isVisible != false else { return }
        toast = Toast(message: message)
    }

    private func cancelSearches() {
        lookupTask?.cancel()
        batchTask?.cancel()
    }

    private func cover(for entry: LyricLibraryEntry, size: CGFloat) -> some View {
        let image = entry.id == currentID ? music.artwork ?? entry.cover.flatMap(NSImage.init(data:))
            : entry.cover.flatMap(NSImage.init(data:))
        return LibraryArtwork(image: image, size: size)
    }

    private func sidebarBadges(_ entry: LyricLibraryEntry, selected: Bool) -> some View {
        VStack(alignment: .trailing, spacing: 3) {
            if entry.isInstrumental {
                LibraryBadge(kind: .instrumental, compact: true, selected: selected)
            } else if entry.edited == true {
                LibraryBadge(kind: .edited, compact: true, selected: selected)
            } else if let source = entry.source {
                LibraryBadge(kind: .source(source), compact: true, selected: selected)
            } else if entry.lines.isEmpty {
                Text("缺词").font(.caption2).foregroundStyle(.secondary)
                    .padding(.horizontal, 5).frame(height: 15)
                    .overlay { Capsule().strokeBorder(.secondary.opacity(0.45), style: StrokeStyle(lineWidth: 0.6, dash: [2, 2])) }
            } else {
                LibraryBadge(kind: .unassigned(hasLyrics: true), compact: true, selected: selected)
            }
            HStack(spacing: 3) {
                if entry.locked {
                    LibraryBadge(kind: .locked, compact: true, iconOnly: true, selected: selected)
                }
                sidebarFeatureBadge(.wordTiming, available: entry.hasWordTiming, width: 21, selected: selected)
                sidebarFeatureBadge(.translation(entry.translationSource), available: entry.hasTranslation, width: 26, selected: selected)
            }
        }.fixedSize(horizontal: true, vertical: false)
    }

    @ViewBuilder
    private func sidebarFeatureBadge(_ kind: LibraryBadge.Kind, available: Bool, width: CGFloat, selected: Bool) -> some View {
        if available {
            LibraryBadge(kind: kind, compact: true, iconOnly: true, selected: selected, width: width)
        } else {
            Capsule()
                .strokeBorder(.primary.opacity(scheme == .dark ? 0.23 : 0.19),
                              style: StrokeStyle(lineWidth: 0.6, dash: [2, 2]))
                .frame(width: width, height: 15)
                .accessibilityHidden(true)
        }
    }

    private func sidebarEntryAccessibility(_ entry: LyricLibraryEntry, current: Bool) -> String {
        [current ? (music.track?.playing == true ? "正在播放" : "当前曲目") : nil,
         entry.hasWordTiming ? "逐字" : nil,
         entry.hasTranslation ? LibraryBadge.Kind.translation(entry.translationSource).title : nil,
         entry.locked ? "已锁定" : nil].compactMap { $0 }.joined(separator: "，")
    }

    private func detailBadges(_ entry: LyricLibraryEntry, showTranslationSource: Bool) -> some View {
        HStack(spacing: 5) {
            LibraryBadge(kind: entry.isInstrumental ? .instrumental : entry.edited == true ? .edited
                : entry.source.map(LibraryBadge.Kind.source) ?? .unassigned(hasLyrics: !entry.lines.isEmpty))
            if entry.hasWordTiming { LibraryBadge(kind: .wordTiming) }
            if entry.hasTranslation {
                LibraryBadge(kind: .translation(showTranslationSource && entry.edited != true ? entry.translationSource : nil))
            }
            if entry.locked { LibraryBadge(kind: .locked, quiet: true) }
        }.fixedSize(horizontal: true, vertical: false)
    }

    @ViewBuilder
    private func trackMetadata(_ entry: LyricLibraryEntry) -> some View {
        Label(duration(entry.duration), systemImage: "clock")
            .font(.caption.monospacedDigit()).foregroundStyle(.secondary)
            .accessibilityLabel("歌曲时长 \(duration(entry.duration))")
        if entry.source != nil {
            let date = entry.updated.formatted(.dateTime.month().day())
            Label("\(date) 更新", systemImage: "calendar")
                .font(.caption).foregroundStyle(.secondary)
                .accessibilityLabel("歌词更新 \(date)")
        }
    }

    private func duration(_ value: Double) -> String {
        guard value.isFinite, (0...86_400).contains(value), value > 0 else { return "—" }
        let seconds = Int(value)
        return String(format: "%d:%02d", seconds / 60, seconds % 60)
    }
}

private struct LibraryFilterHelpAnchor {
    let text: String
    let bounds: Anchor<CGRect>
}

private struct LibraryFilterHelpKey: PreferenceKey {
    static var defaultValue: LibraryFilterHelpAnchor? { nil }

    static func reduce(value: inout LibraryFilterHelpAnchor?, nextValue: () -> LibraryFilterHelpAnchor?) {
        if let next = nextValue() { value = next }
    }
}

private struct LibraryFilterHelp: ViewModifier {
    let text: String
    @Environment(\.isEnabled) private var isEnabled
    @ViewState private var hovered = false
    @ViewState private var visible = false

    func body(content: Content) -> some View {
        content
            .accessibilityHint(Text(text))
            .onHover { inside in
                if !inside { visible = false }
                hovered = inside
            }
            .task(id: hovered && isEnabled) {
                visible = false
                guard hovered, isEnabled else { return }
                do {
                    try await Task.sleep(for: .milliseconds(320))
                    guard !Task.isCancelled, hovered, isEnabled else { return }
                    visible = true
                } catch {}
            }
            .anchorPreference(key: LibraryFilterHelpKey.self, value: .bounds) {
                visible && hovered && isEnabled ? LibraryFilterHelpAnchor(text: text, bounds: $0) : nil
            }
    }
}

private struct LibraryFilterHelpOverlay: ViewModifier {
    func body(content: Content) -> some View {
        content.overlayPreferenceValue(LibraryFilterHelpKey.self) { help in
            GeometryReader { proxy in
                if let help {
                    let target = proxy[help.bounds]
                    let width = max(0, min(190, proxy.size.width - 8))
                    let x = min(max(target.midX - width / 2, 4), proxy.size.width - width - 4)
                    Text(help.text)
                        .font(.system(size: 11))
                        .multilineTextAlignment(.center)
                        .padding(.horizontal, 8).padding(.vertical, 5)
                        .fixedSize(horizontal: false, vertical: true)
                        .background(.regularMaterial, in: .rect(cornerRadius: 7))
                        .overlay(RoundedRectangle(cornerRadius: 7).strokeBorder(.primary.opacity(0.12), lineWidth: 0.5))
                        .shadow(color: .black.opacity(0.16), radius: 3, y: 2)
                        .frame(width: width)
                        .offset(x: x, y: target.maxY + 4)
                }
            }
            .allowsHitTesting(false)
            .accessibilityHidden(true)
        }
    }
}

private struct LyricLibraryEmptyLayout: Layout {
    private let headerGap: CGFloat = 12

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let width = proposal.width.flatMap { $0.isFinite ? $0 : nil }
        let natural = ProposedViewSize(width: width, height: nil)
        let header = subviews[0].sizeThatFits(natural)
        let placeholder = subviews[1].sizeThatFits(natural)
        let height = proposal.height.flatMap { $0.isFinite ? $0 : nil } ?? 0
        return CGSize(width: width ?? max(header.width, placeholder.width),
                      height: max(height, header.height + headerGap + placeholder.height))
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        let natural = ProposedViewSize(width: bounds.width, height: nil)
        let headerHeight = subviews[0].sizeThatFits(natural).height
        let placeholderHeight = subviews[1].sizeThatFits(natural).height
        let top = max(bounds.midY - placeholderHeight / 2, bounds.minY + headerHeight + headerGap)
        subviews[0].place(at: bounds.origin, anchor: .topLeading, proposal: natural)
        subviews[1].place(at: CGPoint(x: bounds.midX, y: top), anchor: .top, proposal: natural)
    }
}

private struct LibraryPlaybackMarker: View {
    private static let restingLevels = [0.36, 0.67, 0.44]
    let music: MusicModel
    let window: NSWindow?
    @ViewState private var rowIsVisible = false
    @ViewState private var windowIsActive = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var animates: Bool {
        rowIsVisible && windowIsActive && !reduceMotion && music.track?.playing == true &&
            (music.previewSpectrum != nil || (music.spectrumEnabled && music.spectrum.hasActiveInput))
    }

    var body: some View {
        Group {
            if animates {
                TimelineView(.animation(minimumInterval: 0.12)) { _ in
                    columns(groupedLevels(music.previewSpectrum ?? music.spectrum.levels))
                }
            } else if music.track?.playing == true {
                columns(Self.restingLevels)
            } else {
                Image(systemName: "pause.fill").font(.system(size: 7, weight: .semibold))
            }
        }
        .frame(width: 14, height: 10)
        .padding(2)
        .background(.regularMaterial, in: .rect(cornerRadius: 4))
        .padding(1)
        .allowsHitTesting(false)
        .accessibilityHidden(true)
        .onScrollVisibilityChange(threshold: 0.2) { rowIsVisible = $0 }
        .modifier(LibraryWindowActivity(window: window, isActive: $windowIsActive))
    }

    private func columns(_ levels: [Double]) -> some View {
        SpectrumColumns(levels: levels, color: .primary, opacity: 0.9, columnCount: 3, solid: true)
    }

    private func groupedLevels(_ levels: [Double]) -> [Double] {
        guard !levels.isEmpty else { return Self.restingLevels }
        return Self.restingLevels.enumerated().map { index, minimum in
            let start = index * levels.count / 3
            let end = max(start + 1, (index + 1) * levels.count / 3)
            let peak = levels[start..<end].max() ?? 0
            return min(1, minimum + (1 - minimum) * max(0, peak))
        }
    }
}

private struct LibraryWindowActivity: ViewModifier {
    let window: NSWindow?
    @Binding var isActive: Bool

    func body(content: Content) -> some View {
        content
            .onChange(of: window, initial: true) { refreshWindow() }
            .onReceive(Publishers.MergeMany(
                [NSApplication.didBecomeActiveNotification, NSApplication.didResignActiveNotification].map {
                    NotificationCenter.default.publisher(for: $0, object: NSApp)
                } + [NSWindow.didBecomeKeyNotification, NSWindow.didResignKeyNotification,
                     NSWindow.didChangeOcclusionStateNotification, NSWindow.didMiniaturizeNotification,
                     NSWindow.didDeminiaturizeNotification, NSWindow.willCloseNotification].map {
                    NotificationCenter.default.publisher(for: $0, object: window)
                }
            )) { notification in
                switch notification.name {
                case NSApplication.didResignActiveNotification, NSWindow.didResignKeyNotification,
                     NSWindow.didMiniaturizeNotification, NSWindow.willCloseNotification:
                    isActive = false
                default:
                    refreshWindow()
                }
            }
    }

    private func refreshWindow() {
        isActive = NSApp.isActive && window?.isKeyWindow == true && window?.isVisible == true &&
            window?.isMiniaturized == false && window?.occlusionState.contains(.visible) == true
    }
}

private struct LyricLibraryTimeline: View {
    let entry: LyricLibraryEntry
    let music: MusicModel
    let window: NSWindow?
    let showTranslation: Bool
    let follow: Bool
    let canSeek: Bool
    let seek: (Double) -> Void
    @ViewState private var windowIsActive = false
    @ViewState private var expandedLine: Int?
    @ViewState private var scrollWidth: CGFloat = 450
    @ViewState private var hoveredLine: Int?
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.colorScheme) private var scheme
    private static let timelineScale: CGFloat = 1.15
    private let timelineInset: CGFloat = 20
    private let verticalRowInset = 8 * Self.timelineScale
    private let columnGap = 12 * Self.timelineScale
    private let timestampWidth: CGFloat = 81
    private var playIndicatorWidth: CGFloat { canSeek ? 43 : 0 }
    private let timingFont = Font.system(size: 11 * Self.timelineScale).monospacedDigit()

    private var lyricWidth: CGFloat {
        max(110, scrollWidth - 2 * timelineInset - timestampWidth - columnGap - playIndicatorWidth)
    }

    var body: some View {
        let activeTrack = music.track.flatMap { music.lyricLibrary.id(for: $0) == entry.id ? $0 : nil }
        TimelineView(.animation(minimumInterval: 1.0 / 30, paused: !windowIsActive || activeTrack?.playing != true)) { context in
            let position = activeTrack?.lyricPosition(at: context.date,
                offset: music.playbackCalibration + music.lyricOffset(for: entry.id))
            let active = position.flatMap { time in entry.lines.lastIndex(where: { $0.time <= time }) }
            ScrollViewReader { reader in
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 3 * Self.timelineScale) {
                        ForEach(entry.lines.indices, id: \.self) { index in
                            row(entry.lines[index], index: index, active: active == index, position: position)
                                .id(index)
                        }
                    }
                    .padding(.horizontal, timelineInset)
                    .padding(.vertical, 11)
                    .nativeOverlayScrollIndicator()
                }
                .modifier(SettingsFormTopFade())
                .onGeometryChange(for: CGFloat.self, of: { $0.size.width }) { scrollWidth = $0 }
                .onChange(of: active, initial: true) { previous, line in
                    guard follow, let line else { return }
                    scroll(to: line, in: reader, animated: previous.map { abs($0 - line) == 1 } == true)
                }
                .onChange(of: follow) { _, enabled in
                    if enabled, let active { scroll(to: active, in: reader, animated: true) }
                }
            }
        }
        .modifier(LibraryWindowActivity(window: window, isActive: $windowIsActive))
    }

    private func scroll(to index: Int, in reader: ScrollViewProxy, animated: Bool) {
        withAnimation(animated && !reduceMotion ? .smooth(duration: 0.25) : nil) {
            reader.scrollTo(index, anchor: .center)
        }
    }

    private func row(_ lyric: Lyric, index: Int, active: Bool, position: Double?) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: columnGap) {
            Group {
                if lyric.words.isEmpty {
                    timestampLabel(lyric.time)
                } else {
                    Button {
                        expandedLine = expandedLine == index ? nil : index
                    } label: {
                        timestampLabel(lyric.time, arrow: expandedLine == index ? "chevron.down" : "chevron.right")
                            .frame(minHeight: 21 * Self.timelineScale)
                            .contentShape(Capsule())
                            .glassEffect(expandedLine == index ? .regular.interactive() : .identity, in: Capsule())
                    }.buttonStyle(.plain).help("查看这一行的逐字时间")
                }
            }.font(timingFont)
                .foregroundStyle(active ? Color(nsColor: LibraryKaraokeLine.accent(for: scheme)) : .secondary)
                .frame(width: timestampWidth, alignment: .leading)
            VStack(alignment: .leading, spacing: 5 * Self.timelineScale) {
                if canSeek {
                    Button { seek(lyric.time) } label: {
                        HStack(alignment: .firstTextBaseline, spacing: 0) {
                            lyricContent(lyric, active: active, position: position)
                                .frame(maxWidth: .infinity, alignment: .leading)
                            Image(systemName: "play.fill").font(.system(size: 9, weight: .semibold))
                                .foregroundStyle(Color.accentColor)
                                .frame(width: playIndicatorWidth, alignment: .trailing)
                                .opacity(hoveredLine == index ? 1 : 0)
                                .animation(reduceMotion ? nil : .easeOut(duration: 0.13), value: hoveredLine == index)
                                .accessibilityHidden(true)
                        }.contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .help("跳到 \(timestamp(lyric.time)) 播放")
                    .accessibilityLabel("跳到 \(timestamp(lyric.time))，\(lyric.text)")
                } else {
                    lyricContent(lyric, active: active, position: position)
                }
                if expandedLine == index {
                    Text(lyric.words.map { timestamp($0.time) + " " + $0.text }.joined(separator: "  ·  "))
                        .font(timingFont).foregroundStyle(.secondary).textSelection(.enabled)
                }
            }.frame(maxWidth: .infinity, alignment: .leading)
        }
        .padding(.vertical, verticalRowInset)
        .contentShape(Rectangle())
        .onHover { hovering in
            if hovering && canSeek { hoveredLine = index }
            else if hoveredLine == index { hoveredLine = nil }
        }
        .background {
            if active || hoveredLine == index {
                RoundedRectangle(cornerRadius: 8)
                    .fill(active ? Color.accentColor.opacity(0.095) : Color.primary.opacity(0.055))
                    .padding(.horizontal, -8)
            }
        }
        .contextMenu {
            Button("复制此句原文") { copyLibraryText(lyric.text) }
            if let translation = lyric.translation, !translation.isEmpty {
                Button("复制原文与译文") { copyLibraryText(lyric.text + "\n" + translation) }
            }
            if canSeek {
                Divider()
                Button("跳到此处播放") { seek(lyric.time) }
            }
        }
    }

    private func lyricContent(_ lyric: Lyric, active: Bool, position: Double?) -> some View {
        let track = active && !lyric.words.isEmpty ? music.track : nil
        let animate = windowIsActive && track?.playing == true && position != nil
        let offset = animate ? music.playbackCalibration + music.lyricOffset(for: entry.id) : 0
        return TimelineView(.animation(paused: !animate)) { tick in
            let sample = animate ? track?.lyricPosition(at: tick.date, offset: offset) : position
            LibraryKaraokeLine(lyric: lyric, active: active, position: active ? sample : nil,
                               showTranslation: showTranslation, width: lyricWidth, scale: Self.timelineScale,
                               options: music.notchLyrics.styled(dark: scheme == .dark), playing: animate,
                               daylight: active ? LyricDaylight(music: music, dark: scheme == .dark) : nil)
        }
    }

    private func timestampLabel(_ time: Double, arrow: String? = nil) -> some View {
        HStack(spacing: 4) {
            Text(timestamp(time)).lineLimit(1).minimumScaleFactor(0.82)
            if let arrow {
                Image(systemName: arrow).font(.system(size: 8, weight: .semibold)).accessibilityHidden(true)
            }
        }
    }

    private func timestamp(_ value: Double) -> String {
        guard value.isFinite, (0...86_400).contains(value) else { return "—" }
        let centiseconds = Int((value * 100).rounded())
        return String(format: "%02d:%02d.%02d", centiseconds / 6000, centiseconds / 100 % 60, centiseconds % 100)
    }
}
