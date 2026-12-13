using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace LumiBar;
internal sealed partial class SpectrumService : IDisposable
{
    private sealed class EndpointNotifications(SpectrumService owner):IMMNotificationClient
    {
        public void OnDeviceStateChanged(string id,DeviceState state)=>owner.EndpointChanged(id);
        public void OnDeviceAdded(string id)=>owner.EndpointChanged(id);
        public void OnDeviceRemoved(string id)=>owner.EndpointChanged(id);
        public void OnDefaultDeviceChanged(DataFlow flow,Role role,string id)
        {if(flow==DataFlow.Render&&role==Role.Multimedia)owner.EndpointChanged(null);}
        // Volume/property notifications do not change the capture endpoint.
        public void OnPropertyValueChanged(string id,PropertyKey key){}
    }
    private sealed class CaptureSession : IDisposable
    {
        internal readonly MMDevice Device;internal readonly string DeviceId;internal readonly WasapiLoopbackCapture Capture;
        internal readonly SpectrumAnalyzer Analyzer=new();internal readonly WaveFormat Format;internal readonly bool Floating;internal readonly long Token;
        private readonly EventHandler<WaveInEventArgs> _data;private readonly EventHandler<StoppedEventArgs> _stopped;private int _disposed;
        internal CaptureSession(SpectrumService owner,MMDevice device,WasapiLoopbackCapture capture,long token,bool floating)
        {
            Device=device;DeviceId=device.ID;Capture=capture;Format=capture.WaveFormat;Token=token;Floating=floating;
            _data=(_,args)=>owner.OnData(this,args);_stopped=(_,args)=>owner.OnStopped(this,args);
            Capture.DataAvailable+=_data;Capture.RecordingStopped+=_stopped;
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref _disposed,1)!=0)return;
            Capture.DataAvailable-=_data;
            Capture.RecordingStopped-=_stopped;
            Release(Capture.StopRecording);
            Release(Capture.Dispose);
            Release(Device.Dispose);
        }
    }
    private readonly object _queueGate=new();
    private readonly Queue<CaptureSession> _retired=new();
    private readonly AudioCaptureState _state=new();
    private CaptureSession? _current;
    private Task _worker=Task.CompletedTask;
    private MMDeviceEnumerator? _notificationSource;
    private EndpointNotifications? _notifications;
    private bool? _captureRequested;
    private bool _running,_disposed,_captureEnabled;
    private long _endpointEventAt;
    public string Status=>_state.Status;
    internal bool HasEndpointNotifications=>Volatile.Read(ref _notificationSource)!=null;
    public void EnsureDevice()=>RequestCapture(true);
    public void Stop()=>RequestCapture(false);
    private void RequestCapture(bool capture)
    {
        lock(_queueGate)
        {
            if(_disposed)return;
            _captureEnabled=capture;
            _captureRequested=capture;
            Schedule();
        }
    }

    private void EndpointChanged(string? id)
    {
        // CoreAudio invokes this on its notification thread. Queue only; never
        // stop WASAPI, wait for a thread, or invoke the WinUI dispatcher here.
        lock(_queueGate)
        {
            if(_disposed||!_captureEnabled)return;
            var current=Volatile.Read(ref _current);
            if(id!=null&&current!=null&&!StringComparer.Ordinal.Equals(id,current.DeviceId))return;
            _endpointEventAt=Environment.TickCount64;
            _captureRequested=true;
            Schedule();
        }
    }

    private void EnsureNotifications()
    {
        if(_notificationSource!=null)return;
        var source=new MMDeviceEnumerator();
        var listener=new EndpointNotifications(this);
        try
        {
            var result=source.RegisterEndpointNotificationCallback(listener);
            System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(result);
            _notifications=listener;_notificationSource=source;
        }
        catch{source.Dispose();throw;}
    }

    private void ReleaseNotifications()
    {
        var source=_notificationSource;var listener=_notifications;
        _notificationSource=null;_notifications=null;
        if(source==null)return;
        if(listener!=null)Release(()=>System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(
            source.UnregisterEndpointNotificationCallback(listener)));
        Release(source.Dispose);
    }

    private void Schedule()
    {
        if(_running)return;
        _running=true;
        _worker=Task.Run(Drain);
    }

    private void Drain()
    {
        while(true)
        {
            CaptureSession? retired;
            bool? requested;
            lock(_queueGate)
            {
                if(_retired.Count==0&&_captureRequested==null){_running=false;return;}
                _retired.TryDequeue(out retired);
                requested=_captureRequested;
                _captureRequested=null;
            }
            retired?.Dispose();
            if(requested==true)EnsureDeviceCore();
            else if(requested==false){StopCore("音频已停止");ReleaseNotifications();}
        }
    }

    private void EnsureDeviceCore()
    {
        MMDevice? device=null;
        WasapiLoopbackCapture? capture=null;
        try
        {
            EnsureNotifications();
            using var enumerator=new MMDeviceEnumerator();
            device=enumerator.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
            if(Volatile.Read(ref _current)?.DeviceId==device.ID)return;
            StopCore("正在切换音频设备");
            capture=new WasapiLoopbackCapture(device);
            var format=capture.WaveFormat;
            var floating=format.Encoding==WaveFormatEncoding.IeeeFloat||format is WaveFormatExtensible ext&&ext.SubFormat==new Guid("00000003-0000-0010-8000-00aa00389b71");
            var pcm=format.Encoding==WaveFormatEncoding.Pcm||format is WaveFormatExtensible pcmExt&&pcmExt.SubFormat==new Guid("00000001-0000-0010-8000-00aa00389b71");
            if((!floating&&!pcm)||!AudioSamples.Supported(format.BitsPerSample,floating)||format.Channels<1||format.BlockAlign<format.Channels*(format.BitsPerSample/8))throw new NotSupportedException("音频格式暂不支持");
            var session=new CaptureSession(this,device,capture,_state.Begin(),floating);
            device=null;capture=null;
            Volatile.Write(ref _current,session);
            session.Capture.StartRecording();
            var eventAt=Interlocked.Exchange(ref _endpointEventAt,0);
            if(eventAt!=0)App.Trace("audio-device",$"default output refreshed in {Math.Max(0,Environment.TickCount64-eventAt)}ms");
        }
        catch(Exception ex){StopCore(ex is NotSupportedException?"音频格式暂不支持":"音频设备暂不可用");App.Log("audio",ex);}
        finally
        {
            if(capture!=null)Release(capture.Dispose);
            if(device!=null)Release(device.Dispose);
        }
    }
    private void OnData(CaptureSession session,WaveInEventArgs e)
    {
        if(!ReferenceEquals(Volatile.Read(ref _current),session))return;
        var format=session.Format;var bytes=format.BitsPerSample/8;float[]? latest=null;
        Span<float> bars=stackalloc float[SpectrumMotion.Count];
        bars.Clear();
        for(var offset=0;offset+format.BlockAlign<=e.BytesRecorded;offset+=format.BlockAlign){
            float sum=0;for(var ch=0;ch<format.Channels;ch++)sum+=AudioSamples.Read(e.Buffer.AsSpan(offset+ch*bytes,bytes),format.BitsPerSample,session.Floating);
            var levels=session.Analyzer.Add(sum/format.Channels,format.SampleRate);
            if(levels==null)continue;
            latest=levels;
            // Do not lose a short attack at the beginning of a batched callback.
            var frame=session.Analyzer.Bars;
            for(var i=0;i<bars.Length;i++)bars[i]=Math.Max(bars[i],frame[i]);
        }
        if(latest!=null)_state.Publish(session.Token,latest,Environment.TickCount64,bars);
    }
    private void OnStopped(CaptureSession session,StoppedEventArgs e)
    {
        // Never wait for the capture thread from its own callback.
        lock(_queueGate)
        {
            if(!ReferenceEquals(Interlocked.CompareExchange(ref _current,null,session),session))return;
            _state.End(session.Token,e.Exception==null?"音频已停止":"音频设备已断开");
            _retired.Enqueue(session);
            if(!_disposed&&_captureEnabled)_captureRequested=true;
            Schedule();
        }
    }
    public float[] Levels()=>_state.Read(Environment.TickCount64);
    internal float[] DisplayLevels()=>_state.ReadBars(Environment.TickCount64);
    private void StopCore(string status){var session=Interlocked.Exchange(ref _current,null);_state.Reset(status);session?.Dispose();}
    private static void Release(Action release)
    {
        try{release();}
        catch(Exception ex){App.Log("audio-release",ex);}
    }
    internal Task ShutdownAsync()
    {
        lock(_queueGate)
        {
            if(!_disposed)
            {
                _disposed=true;
                _captureEnabled=false;
                if(!_running&&_current==null&&_retired.Count==0&&_notificationSource==null)
                {
                    _state.Reset("音频已停止");
                    return _worker;
                }
                _captureRequested=false;
                Schedule();
            }
            return _worker;
        }
    }
    public void Dispose()=>_=ShutdownAsync();
}
