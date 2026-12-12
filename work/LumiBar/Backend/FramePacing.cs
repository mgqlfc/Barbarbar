namespace LumiBar;

internal static class FramePacing
{
    internal static int Interval(bool awake,bool playing,bool interactive,bool preview,bool transport,bool settling)=>
        !awake?250:playing||interactive||preview||settling?16:transport?80:250;
}
