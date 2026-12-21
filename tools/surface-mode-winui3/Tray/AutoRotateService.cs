using System;
using Windows.Devices.Sensors;

namespace ShengControlCenter;

// Subscribes to the HID-backed SimpleOrientationSensor so auto-rotation also
// works in Desktop/Laptop posture (ConvertibleSlateMode=1) where Windows 11
// normally suppresses automatic orientation changes.
internal sealed class AutoRotateService : IDisposable
{
    readonly Action<int> onRotation;
    readonly Action<string> onError;
    readonly object gate = new();
    SimpleOrientationSensor sensor;
    bool enabled, disposed;

    internal AutoRotateService(Action<int> onRotation, Action<string> onError)
    {
        this.onRotation = onRotation;
        this.onError = onError;
    }

    internal bool Enabled
    {
        get { lock (gate) return enabled; }
    }

    internal void SetEnabled(bool value)
    {
        int initial = -1;
        string error = null;
        lock (gate)
        {
            if (disposed || enabled == value) return;
            enabled = value;
            if (!value)
            {
                DetachLocked();
                return;
            }
            try
            {
                sensor = SimpleOrientationSensor.GetDefault();
                if (sensor == null)
                {
                    enabled = false;
                    error = Lang.T("未检测到方向传感器", "Orientation sensor not found");
                }
                else
                {
                    sensor.OrientationChanged += OnOrientationChanged;
                    initial = MapOrientation(sensor.GetCurrentOrientation());
                }
            }
            catch (Exception ex)
            {
                enabled = false;
                DetachLocked();
                error = Lang.T("自动旋转不可用：", "Auto-rotate unavailable: ") + ex.Message;
            }
        }
        if (error != null) onError?.Invoke(error);
        else if (initial >= 0) onRotation?.Invoke(initial);
    }

    void OnOrientationChanged(SimpleOrientationSensor sender, SimpleOrientationSensorOrientationChangedEventArgs args)
    {
        int rot = MapOrientation(args.Orientation);
        if (rot < 0) return;
        bool active;
        lock (gate) active = enabled && !disposed;
        if (active) onRotation?.Invoke(rot);
    }

    static int MapOrientation(SimpleOrientation orientation) => orientation switch
    {
        SimpleOrientation.NotRotated => 0,
        SimpleOrientation.Rotated90DegreesCounterclockwise => 1,
        SimpleOrientation.Rotated180DegreesCounterclockwise => 2,
        SimpleOrientation.Rotated270DegreesCounterclockwise => 3,
        _ => -1, // Faceup / Facedown: keep current orientation
    };

    void DetachLocked()
    {
        if (sensor == null) return;
        try { sensor.OrientationChanged -= OnOrientationChanged; }
        catch (Exception) { }
        sensor = null;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            enabled = false;
            DetachLocked();
        }
    }
}
