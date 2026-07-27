using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SharpDX.DirectInput;

namespace RadioRelay.Client.Input
{
    public class JoystickButtonEventArgs : EventArgs
    {
        public Guid DeviceGuid = Guid.Empty;
        public string DeviceName = "";
        public int ButtonIndex;
        public bool Pressed;
    }

    /// <summary>
    /// Identifies one analog axis of a DirectInput device.
    /// </summary>
    public enum JoystickAxis { X, Y, Z, RotationX, RotationY, RotationZ, Slider1, Slider2 }

    public class JoystickAxisEventArgs : EventArgs
    {
        public Guid DeviceGuid = Guid.Empty;
        public string DeviceName = "";
        public JoystickAxis Axis;
        /// <summary>Axis position from 0 at one extreme to 1 at the other.</summary>
        public float Position;
    }

    public static class JoystickAxes
    {
        public static readonly JoystickAxis[] All =
        [
            JoystickAxis.X, JoystickAxis.Y, JoystickAxis.Z,
            JoystickAxis.RotationX, JoystickAxis.RotationY, JoystickAxis.RotationZ,
            JoystickAxis.Slider1, JoystickAxis.Slider2
        ];

        public static string DisplayName(JoystickAxis axis) => axis switch
        {
            JoystickAxis.X => "X axis",
            JoystickAxis.Y => "Y axis",
            JoystickAxis.Z => "Z axis",
            JoystickAxis.RotationX => "X rotation",
            JoystickAxis.RotationY => "Y rotation",
            JoystickAxis.RotationZ => "Z rotation",
            JoystickAxis.Slider1 => "Slider 1",
            JoystickAxis.Slider2 => "Slider 2",
            _ => axis.ToString()
        };
    }

    /// <summary>
    /// Polls DirectInput devices for button changes, including HOTAS hardware
    /// not exposed through XInput.
    /// </summary>
    public class JoystickPoller : IDisposable
    {
        // Axes are normalized against an explicitly requested range so every
        // device reports positions on the same scale.
        private const int AxisRangeMax = 65535;
        // Ignore sub-step jitter; a full sweep still yields plenty of updates.
        private const float AxisEpsilon = 1f / 512f;

        private readonly DirectInput _directInput = new();
        private readonly Dictionary<Guid, Joystick> _devices = new();
        private readonly Dictionary<Guid, bool[]> _lastButtonStates = new();
        private readonly Dictionary<Guid, float[]> _lastAxisPositions = new();
        private readonly object _deviceLock = new();
        private System.Threading.Timer? _pollTimer;
        private int _polling;
        private int _pollCount;
        private volatile bool _disposed;

        public event EventHandler<JoystickButtonEventArgs>? ButtonChanged;
        public event EventHandler<JoystickAxisEventArgs>? AxisChanged;

        public void Start()
        {
            RefreshDevices();
            _pollTimer = new System.Threading.Timer(_ => Poll(), null, 0, 15);
        }

        /// <summary>
        /// Refreshes devices connected after startup.
        /// </summary>
        public void RefreshDevices()
        {
            if (_disposed) return;
            lock (_deviceLock)
            {
                if (_disposed) return;
                var found = _directInput.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly);
                foreach (var deviceInfo in found)
                {
                    if (_devices.ContainsKey(deviceInfo.InstanceGuid)) continue;
                    try
                    {
                        var joystick = new Joystick(_directInput, deviceInfo.InstanceGuid);
                        joystick.Properties.BufferSize = 128;
                        NormalizeAxisRanges(joystick);
                        joystick.Acquire();
                        _devices[deviceInfo.InstanceGuid] = joystick;
                        _lastButtonStates[deviceInfo.InstanceGuid] = Array.Empty<bool>();
                    }
                    catch
                    {
                        // Retry unavailable devices on the next refresh.
                    }
                }
            }
        }

        public IEnumerable<(Guid Guid, string Name)> GetDeviceNames()
        {
            RefreshDevices();
            lock (_deviceLock)
            {
                if (_disposed) return Array.Empty<(Guid, string)>();
                return _directInput.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly)
                    .Select(d => (d.InstanceGuid, d.InstanceName))
                    .ToArray();
            }
        }

        // Axis ranges must be requested before the device is acquired.
        private static void NormalizeAxisRanges(Joystick joystick)
        {
            foreach (var deviceObject in joystick.GetObjects(DeviceObjectTypeFlags.AbsoluteAxis))
            {
                try
                {
                    joystick.GetObjectPropertiesById(deviceObject.ObjectId).Range =
                        new InputRange(0, AxisRangeMax);
                }
                catch
                {
                    // Leave axes that refuse a range at their device default.
                }
            }
        }

        private static float ReadAxis(JoystickState state, JoystickAxis axis)
        {
            var raw = axis switch
            {
                JoystickAxis.X => state.X,
                JoystickAxis.Y => state.Y,
                JoystickAxis.Z => state.Z,
                JoystickAxis.RotationX => state.RotationX,
                JoystickAxis.RotationY => state.RotationY,
                JoystickAxis.RotationZ => state.RotationZ,
                JoystickAxis.Slider1 => state.Sliders is { Length: > 0 } ? state.Sliders[0] : 0,
                JoystickAxis.Slider2 => state.Sliders is { Length: > 1 } ? state.Sliders[1] : 0,
                _ => 0
            };
            return Math.Clamp(raw / (float)AxisRangeMax, 0f, 1f);
        }

        private void ReportAxisChanges(Guid guid, Joystick joystick, JoystickState state)
        {
            var axes = JoystickAxes.All;
            var current = new float[axes.Length];
            for (var i = 0; i < axes.Length; i++)
                current[i] = ReadAxis(state, axes[i]);

            float[]? last;
            lock (_deviceLock)
                _lastAxisPositions.TryGetValue(guid, out last);

            // Seed the baseline silently so a bound axis never yanks a value on startup.
            if (last == null || last.Length != current.Length)
            {
                lock (_deviceLock)
                {
                    if (_devices.ContainsKey(guid)) _lastAxisPositions[guid] = current;
                }
                return;
            }

            for (var i = 0; i < axes.Length; i++)
            {
                if (Math.Abs(current[i] - last[i]) < AxisEpsilon) continue;
                AxisChanged?.Invoke(this, new JoystickAxisEventArgs
                {
                    DeviceGuid = guid,
                    DeviceName = joystick.Information.InstanceName,
                    Axis = axes[i],
                    Position = current[i]
                });
            }

            lock (_deviceLock)
            {
                if (_devices.ContainsKey(guid)) _lastAxisPositions[guid] = current;
            }
        }

        private void Poll()
        {
            if (_disposed) return;
            if (Interlocked.Exchange(ref _polling, 1) != 0) return;
            try
            {
                if (_disposed) return;
                if (++_pollCount % 133 == 0)
                    RefreshDevices();

                KeyValuePair<Guid, Joystick>[] devices;
                lock (_deviceLock)
                    devices = _devices.ToArray();

                foreach (var kvp in devices)
                {
                    var guid = kvp.Key;
                    var joystick = kvp.Value;
                    JoystickState state;
                    try
                    {
                        joystick.Poll();
                        state = joystick.GetCurrentState();
                    }
                    catch
                    {
                        // Release held buttons before removing an unavailable device.
                        bool[]? heldButtons;
                        lock (_deviceLock)
                            _lastButtonStates.TryGetValue(guid, out heldButtons);
                        if (heldButtons != null)
                        {
                            for (int i = 0; i < heldButtons.Length; i++)
                            {
                                if (!heldButtons[i]) continue;
                                ButtonChanged?.Invoke(this, new JoystickButtonEventArgs
                                {
                                    DeviceGuid = guid,
                                    DeviceName = joystick.Information.InstanceName,
                                    ButtonIndex = i,
                                    Pressed = false
                                });
                            }
                        }

                        lock (_deviceLock)
                        {
                            _lastButtonStates.Remove(guid);
                            _lastAxisPositions.Remove(guid);
                            _devices.Remove(guid);
                        }
                        try { joystick.Dispose(); } catch { }
                        continue;
                    }

                    var buttons = state.Buttons;
                    bool[] last;
                    lock (_deviceLock)
                    {
                        if (!_lastButtonStates.TryGetValue(guid, out last!) || last.Length != buttons.Length)
                            last = new bool[buttons.Length];
                    }

                    for (int i = 0; i < buttons.Length; i++)
                    {
                        if (buttons[i] != last[i])
                        {
                            ButtonChanged?.Invoke(this, new JoystickButtonEventArgs
                            {
                                DeviceGuid = guid,
                                DeviceName = joystick.Information.InstanceName,
                                ButtonIndex = i,
                                Pressed = buttons[i]
                            });
                        }
                    }

                    lock (_deviceLock)
                    {
                        if (_devices.ContainsKey(guid))
                            _lastButtonStates[guid] = buttons;
                    }

                    ReportAxisChanges(guid, joystick, state);
                }
            }
            finally
            {
                Volatile.Write(ref _polling, 0);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _pollTimer?.Dispose();
            SpinWait.SpinUntil(() => Volatile.Read(ref _polling) == 0, TimeSpan.FromSeconds(1));
            lock (_deviceLock)
            {
                foreach (var d in _devices.Values) d.Dispose();
                _devices.Clear();
                _lastButtonStates.Clear();
                _lastAxisPositions.Clear();
                _directInput.Dispose();
            }
        }
    }
}
