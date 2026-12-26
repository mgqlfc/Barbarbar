import AppKit
import CoreLocation
import SwiftUI

// Reading these states must never request access or change the selected weather city.
@MainActor @Observable
private final class PermissionStatus: NSObject, CLLocationManagerDelegate {
    private let location = CLLocationManager()
    private(set) var locationAccess: CLAuthorizationStatus = .notDetermined
    private(set) var accessibility = false

    override init() {
        super.init()
        location.delegate = self
        refresh()
    }

    func refresh() {
        locationAccess = location.authorizationStatus
        accessibility = AppleMusicWebPlayback.canReadWebControls
    }

    func requestLocation() {
        guard location.authorizationStatus == .notDetermined else { refresh(); return }
        location.requestWhenInUseAuthorization()
    }

    nonisolated func locationManagerDidChangeAuthorization(_ manager: CLLocationManager) {
        Task { @MainActor [weak self] in self?.refresh() }
    }

    var locationDescription: String {
        switch locationAccess {
        case .authorizedWhenInUse, .authorizedAlways: "已允许"
        case .notDetermined: "未请求"
        case .restricted: "受限制"
        case .denied: "未开启"
        @unknown default: "请检查"
        }
    }
}

struct PermissionSettings: View {
    let music: MusicModel
    @Environment(\.dismiss) private var dismiss
    @ViewState private var status = PermissionStatus()
    @ViewState private var failedPane: Pane?

    enum Pane: String {
        case location = "LocationServices", audio = "ScreenCapture"
        case accessibility = "Accessibility", automation = "Automation"

        var title: String {
            switch self {
            case .location: "定位服务"
            case .audio: "系统音频"
            case .accessibility: "辅助功能"
            case .automation: "自动化"
            }
        }
        var settingsName: String { self == .audio ? "录屏与系统录音" : title }
        var url: URL? {
            URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_" + rawValue)
        }
    }

    private var hasPlayer: Bool { music.track?.playing == true && music.previewSpectrum == nil }

    private var monitorsAudio: Bool {
        hasPlayer && music.spectrumEnabled && music.audioError == nil
    }

    private var audioStatus: String {
        if !music.spectrumEnabled { return "频谱已关闭" }
        if !hasPlayer { return "等待播放" }
        if music.audioError != nil { return "连接失败" }
        switch music.spectrum.inputStatus {
        case .waiting: return "等待音频"
        case .silent: return "未检测到声音"
        case .received: return "已接收音频"
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            Text("权限管理").font(.system(size: 17, weight: .semibold)).accessibilityAddTraits(.isHeader)
            SettingsSectionCard(title: "天气Bar", trailing: EmptyView()) {
                row(.location, "自动定位当前城市", status.locationDescription)
            }
            SettingsSectionCard(title: "音乐Bar 与歌词 Bar", trailing: EmptyView()) {
                row(.audio, "实时频谱，仅采集播放器声音", audioStatus)
                row(.accessibility, "部分播放器和网页的识别与控制", status.accessibility ? "已允许" : "未开启")
                row(.automation, "Apple Music 和 Spotify 的备用播控",
                    music.automationError == nil ? "按应用授权" : "需检查")
            }
            HStack {
                if let pane = failedPane {
                    Text("请前往系统设置 → 隐私与安全性 → \(pane.settingsName)")
                        .font(.system(size: 12)).foregroundStyle(SettingsFormInk.note)
                }
                Spacer()
                Button("完成") { dismiss() }.keyboardShortcut(.defaultAction).buttonStyle(.glassProminent)
            }
        }
        .padding(22)
        .frame(width: 524)
        .fixedSize(horizontal: false, vertical: true)
        .onExitCommand { dismiss() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            status.refresh()
        }
        .task(id: monitorsAudio) {
            guard monitorsAudio else { return }
            while !Task.isCancelled {
                music.spectrum.refreshInputAvailability()
                try? await Task.sleep(for: .milliseconds(500))
            }
        }
    }

    private func row(_ pane: Pane, _ detail: String, _ value: String) -> some View {
        HStack(spacing: 10) {
            VStack(alignment: .leading, spacing: 3) {
                Text(pane.title).font(.system(size: 13, weight: .medium))
                Text(detail).font(.system(size: 11)).foregroundStyle(SettingsFormInk.note)
            }
            Spacer(minLength: 4)
            Text(value).font(.system(size: 12)).foregroundStyle(SettingsFormInk.label)
            if pane == .audio, hasPlayer, music.spectrumEnabled,
               music.audioError != nil || music.spectrum.inputStatus != .received {
                Button("重试", action: music.restartSpectrum)
            } else if pane == .automation, music.automationError != nil {
                Button("重试", action: music.retryAutomation)
            }
            let canAsk = pane == .location && status.locationAccess == .notDetermined
            Button(canAsk ? "请求授权" : "系统设置…") {
                failedPane = nil
                if canAsk { status.requestLocation(); return }
                if pane == .accessibility && !status.accessibility {
                    if AppleMusicWebPlayback.requestWebControlAccess() { status.refresh(); return }
                }
                guard let url = pane.url, NSWorkspace.shared.open(url) else { failedPane = pane; return }
            }
            .help(canAsk ? "请求定位权限，不切换当前城市" : "隐私与安全性 → \(pane.settingsName)")
            .accessibilityLabel("\(pane.title)，\(canAsk ? "请求授权" : "系统设置")")
            .accessibilityIdentifier("LumiBar.permission." + pane.rawValue)
        }
        .controlSize(.small)
        .buttonStyle(.glass)
    }
}
