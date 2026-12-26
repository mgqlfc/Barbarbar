import Accelerate
import CoreAudio
import Foundation
import Observation
import Synchronization

enum AudioInputStatus: Int, AtomicRepresentable {
    case waiting, silent, received
}

enum AudioPlayback {
    static func object(for pid: pid_t) -> AudioObjectID? {
        var pid = pid
        var process = AudioObjectID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioObjectID>.size)
        var address = property(kAudioHardwarePropertyTranslatePIDToProcessObject)
        guard AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address,
                                         UInt32(MemoryLayout<pid_t>.size), &pid, &size, &process) == noErr,
              process != kAudioObjectUnknown else { return nil }
        return process
    }

    static func applicationObjects(pid: pid_t, bundleID: String) -> [AudioObjectID] {
        let main = object(for: pid)
        var propertySize: UInt32 = 0
        var address = property(kAudioHardwarePropertyProcessObjectList)
        let system = AudioObjectID(kAudioObjectSystemObject)
        guard AudioObjectGetPropertyDataSize(system, &address, 0, nil, &propertySize) == noErr,
              propertySize > 0 else { return main.map { [$0] } ?? [] }
        let count = Int(propertySize) / MemoryLayout<AudioObjectID>.stride
        guard count > 0 else { return main.map { [$0] } ?? [] }
        var processes = [AudioObjectID](repeating: 0, count: count)
        let status = processes.withUnsafeMutableBytes {
            AudioObjectGetPropertyData(system, &address, 0, nil, &propertySize, $0.baseAddress!)
        }
        guard status == noErr else { return main.map { [$0] } ?? [] }
        let returnedCount = Int(propertySize) / MemoryLayout<AudioObjectID>.stride
        let matching = processes.prefix(returnedCount).filter { process in
            if let main, process == main { return true }
            guard process != kAudioObjectUnknown, let id = identifier(process) else { return false }
            return id == bundleID || id.hasPrefix(bundleID + ".")
        }
        return matching.isEmpty ? main.map { [$0] } ?? [] : matching
    }

    static func hasOutput(_ processes: [AudioObjectID]) -> Bool {
        processes.contains { process in
            var value: UInt32 = 0
            var size = UInt32(MemoryLayout<UInt32>.size)
            var address = property(kAudioProcessPropertyIsRunningOutput)
            return AudioObjectGetPropertyData(process, &address, 0, nil, &size, &value) == noErr && value == 1
        }
    }

    private static func identifier(_ process: AudioObjectID) -> String? {
        var value: Unmanaged<CFString>?
        var size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        var address = property(kAudioProcessPropertyBundleID)
        guard AudioObjectGetPropertyData(process, &address, 0, nil, &size, &value) == noErr else { return nil }
        return value.map { $0.takeRetainedValue() as String }
    }

    private static func property(_ selector: AudioObjectPropertySelector) -> AudioObjectPropertyAddress {
        .init(mSelector: selector, mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
    }
}

@MainActor @Observable
final class Spectrum {
    @ObservationIgnored private var tap = AudioObjectID(kAudioObjectUnknown)
    @ObservationIgnored private var device = AudioObjectID(kAudioObjectUnknown)
    @ObservationIgnored private var callback: AudioDeviceIOProcID?
    @ObservationIgnored private var running = false
    private(set) var hasActiveInput = false
    private(set) var inputStatus = AudioInputStatus.waiting
    @ObservationIgnored private var analyzer: Analyzer?
    @ObservationIgnored private var lastFrame = Array(repeating: 0.0, count: 24)

    var levels: [Double] {
        if let frame = analyzer?.levels { lastFrame = frame }
        return lastFrame
    }

    func refreshInputAvailability() {
        if !hasActiveInput, analyzer?.hasProducedFrame == true { hasActiveInput = true }
        inputStatus = analyzer?.inputStatus ?? .waiting
    }

    func start(pid: pid_t, bundleID: String) -> Bool {
        stop()
        let processes = AudioPlayback.applicationObjects(pid: pid, bundleID: bundleID)
        guard !processes.isEmpty else { return false }
        let description = CATapDescription(monoMixdownOfProcesses: processes)
        description.name = "Barbarbar Spectrum"
        description.isPrivate = true
        description.muteBehavior = .unmuted
        guard AudioHardwareCreateProcessTap(description, &tap) == noErr else { return false }

        var format = AudioStreamBasicDescription()
        var size = UInt32(MemoryLayout<AudioStreamBasicDescription>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioTapPropertyFormat,
                                                mScope: kAudioObjectPropertyScopeGlobal,
                                                mElement: kAudioObjectPropertyElementMain)
        guard AudioObjectGetPropertyData(tap, &address, 0, nil, &size, &format) == noErr,
              format.mFormatID == kAudioFormatLinearPCM, format.mFormatFlags & kAudioFormatFlagIsFloat != 0,
              format.mBitsPerChannel == 32, format.mChannelsPerFrame == 1,
              let analyzer = Analyzer(sampleRate: format.mSampleRate) else {
            stop()
            return false
        }

        let properties: [String: Any] = [
            kAudioAggregateDeviceNameKey: "Barbarbar Spectrum",
            kAudioAggregateDeviceUIDKey: UUID().uuidString,
            kAudioAggregateDeviceIsPrivateKey: true,
            kAudioAggregateDeviceTapAutoStartKey: true,
            kAudioAggregateDeviceTapListKey: [[kAudioSubTapUIDKey: description.uuid.uuidString,
                                              kAudioSubTapDriftCompensationKey: true]]
        ]
        guard AudioHardwareCreateAggregateDevice(properties as CFDictionary, &device) == noErr,
              AudioDeviceCreateIOProcIDWithBlock(&callback, device, nil, Self.audioCallback(analyzer)) == noErr,
              let callback, AudioDeviceStart(device, callback) == noErr else {
            stop()
            return false
        }
        self.analyzer = analyzer
        running = true
        return true
    }

    // Core Audio invokes this block on the device's realtime thread.
    private nonisolated static func audioCallback(_ analyzer: Analyzer) -> AudioDeviceIOBlock {
        { _, input, _, _, _ in
            let buffers = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: input))
            for buffer in buffers {
                guard let samples = buffer.mData?.assumingMemoryBound(to: Float.self) else { continue }
                analyzer.add(UnsafeBufferPointer(start: samples, count: Int(buffer.mDataByteSize) / 4))
            }
        }
    }

    func stop() {
        if let callback {
            if running { AudioDeviceStop(device, callback) }
            AudioDeviceDestroyIOProcID(device, callback)
        }
        if device != kAudioObjectUnknown { AudioHardwareDestroyAggregateDevice(device) }
        if tap != kAudioObjectUnknown { AudioHardwareDestroyProcessTap(tap) }
        running = false
        hasActiveInput = false
        inputStatus = .waiting
        callback = nil
        device = kAudioObjectUnknown
        tap = kAudioObjectUnknown
        analyzer = nil
        lastFrame = Array(repeating: 0, count: lastFrame.count)
    }
}

// The audio callback owns all FFT buffers and publishes complete frames without taking a lock.
private final class Analyzer: @unchecked Sendable {
    private static let count = 4096
    private static let step = 1024
    private static let bandCount = 24
    private let setup: FFTSetup
    private let window: [Float]
    private let bands: [Range<Int>]
    private let generation = Atomic<UInt64>(0)
    private let low = Atomic<UInt64>(0)
    private let mid = Atomic<UInt64>(0)
    private let high = Atomic<UInt64>(0)
    private let lastFrameTime = Atomic<UInt64>(0)
    private let activity = Atomic<AudioInputStatus>(.waiting)
    private let silenceLength: Int
    private var consecutiveZeros = 0
    private var receivedSignal = false
    private var input = [Float](repeating: 0, count: count)
    private var real = [Float](repeating: 0, count: count)
    private var imaginary = [Float](repeating: 0, count: count)
    private var cursor = 0
    private var untilFrame = count
    private var publishedGeneration: UInt64 = 0

    init?(sampleRate: Double) {
        guard sampleRate > 90, let silenceLength = Int(exactly: sampleRate.rounded(.up)),
              let setup = vDSP_create_fftsetup(12, FFTRadix(kFFTRadix2)) else { return nil }
        self.setup = setup
        self.silenceLength = silenceLength
        window = (0..<Self.count).map { Float(0.5 - 0.5 * cos(2 * .pi * Double($0) / Double(Self.count - 1))) }
        let topBin = Self.count / 2
        let upperFrequency = min(16_000, sampleRate / 2)
        let binScale = Double(Self.count) / sampleRate
        var edge = min(topBin - Self.bandCount, max(1, Int(ceil(45 * binScale))))
        var ranges: [Range<Int>] = []
        for band in 0..<Self.bandCount {
            let frequency = 45 * pow(upperFrequency / 45, Double(band + 1) / Double(Self.bandCount))
            let end = min(topBin - (Self.bandCount - band - 1), max(edge + 1, Int(ceil(frequency * binScale))))
            ranges.append(edge..<end)
            edge = end
        }
        bands = ranges
    }

    deinit { vDSP_destroy_fftsetup(setup) }

    var hasProducedFrame: Bool { lastFrameTime.load(ordering: .acquiring) != 0 }

    var inputStatus: AudioInputStatus {
        // A stopped callback is different from a stream of silent frames.
        let last = lastFrameTime.load(ordering: .acquiring)
        guard last != 0, DispatchTime.now().uptimeNanoseconds - last < 1_000_000_000 else { return .waiting }
        return activity.load(ordering: .relaxed)
    }

    var levels: [Double]? {
        for _ in 0..<3 {
            let version = generation.load(ordering: .sequentiallyConsistent)
            guard version.isMultiple(of: 2) else { continue }
            let words = [low.load(ordering: .sequentiallyConsistent),
                         mid.load(ordering: .sequentiallyConsistent),
                         high.load(ordering: .sequentiallyConsistent)]
            if generation.load(ordering: .sequentiallyConsistent) == version {
                return words.flatMap { word in (0..<8).map { Double((word >> ($0 * 8)) & 255) / 255 } }
            }
        }
        return nil
    }

    func add(_ samples: UnsafeBufferPointer<Float>) {
        for sample in samples {
            // Test the mono PCM before windowing or quantizing the spectrum.
            let value = sample.isFinite ? sample : 0
            if value == 0 {
                consecutiveZeros &+= 1
            } else {
                consecutiveZeros = 0
                receivedSignal = true
            }
            input[cursor] = value
            cursor = (cursor + 1) & (Self.count - 1)
            untilFrame -= 1
            if untilFrame == 0 {
                analyze()
                untilFrame = Self.step
            }
        }
    }

    private func analyze() {
        for index in 0..<Self.count {
            real[index] = input[(cursor + index) & (Self.count - 1)] * window[index]
            imaginary[index] = 0
        }
        real.withUnsafeMutableBufferPointer { real in
            imaginary.withUnsafeMutableBufferPointer { imaginary in
                var values = DSPSplitComplex(realp: real.baseAddress!, imagp: imaginary.baseAddress!)
                vDSP_fft_zip(setup, &values, 1, 12, FFTDirection(FFT_FORWARD))
            }
        }
        var frame = (low: UInt64(0), mid: UInt64(0), high: UInt64(0))
        for (index, band) in bands.enumerated() {
            var power: Float = 0
            for bin in band { power = max(power, real[bin] * real[bin] + imaginary[bin] * imaginary[bin]) }
            let decibels = 20 * log10(sqrt(power) / Float(Self.count) + 1e-9)
            let level = max(0, min(1, (decibels + 75) / 65))
            let bits = UInt64(level * 255) << ((index % 8) * 8)
            switch index {
            case 0..<8: frame.low |= bits
            case 8..<16: frame.mid |= bits
            default: frame.high |= bits
            }
        }
        publishedGeneration &+= 1
        generation.store(publishedGeneration, ordering: .sequentiallyConsistent)
        low.store(frame.low, ordering: .sequentiallyConsistent)
        mid.store(frame.mid, ordering: .sequentiallyConsistent)
        high.store(frame.high, ordering: .sequentiallyConsistent)
        publishedGeneration &+= 1
        generation.store(publishedGeneration, ordering: .sequentiallyConsistent)
        // Allow a one-second pause without flashing a warning between phrases.
        let recent: AudioInputStatus = receivedSignal ? .received : .waiting
        activity.store(consecutiveZeros >= silenceLength ? .silent : recent, ordering: .relaxed)
        lastFrameTime.store(DispatchTime.now().uptimeNanoseconds, ordering: .releasing)
    }
}
