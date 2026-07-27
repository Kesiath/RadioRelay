using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using RadioRelay.Client.Radio;

namespace RadioRelay.Client.Input
{
    /// <summary>
    /// Identifies one of a radio's two independent PTT bindings.
    /// </summary>
    public enum PttSlot { Primary = 0, Secondary = 1 }

    /// <summary>
    /// Maps keyboard, mouse, and joystick input to per-radio PTT state and
    /// supports capture of new bindings.
    /// </summary>
    public class PttInputManager : IDisposable
    {
        private const int SlotCount = 2;

        private readonly PttHook _keyboard = new();
        private readonly PttMouseHook _mouse = new();
        private readonly JoystickPoller _joystick = new();

        private readonly Dictionary<RadioChannel, PttBinding?[]> _bindings = new();
        private readonly Dictionary<RadioChannel, bool[]> _slotDown = new();
        private readonly Dictionary<string, PttBinding> _actionBindings = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _actionDown = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AxisBinding> _axisBindings = new(StringComparer.Ordinal);
        private readonly Dictionary<(Guid, JoystickAxis), float> _axisCaptureOrigins = new();
        private readonly object _stateLock = new();

        /// <summary>Axis travel required to bind, so jitter cannot claim a slot.</summary>
        private const float AxisCaptureTravel = 0.25f;

        /// <summary>Reads currently held modifiers; replaced in tests.</summary>
        internal Func<PttModifiers> ModifierProbe { get; set; } = () => KeyboardModifiers.Current;

        private RadioChannel? _capturingChannel;
        private PttSlot _capturingSlot;
        private Action<PttBinding?>? _captureCallback;
        private bool _capturingIcpToggle;
        private string? _capturingActionId;
        private PttModifiers _captureModifiers;
        private string? _capturingAxisActionId;
        private Action<AxisBinding?>? _axisCaptureCallback;
        private PttBinding? _icpToggleBinding;
        private bool _icpToggleDown;
        private bool _escapeDown;

        public event Action<RadioChannel>? PttDown;
        public event Action<RadioChannel>? PttUp;
        public event Action? IcpTogglePressed;
        public event Action? EscapePressed;

        /// <summary>
        /// Raised with a <see cref="HotkeyActionCatalog"/> action id on the press edge
        /// of its bound input.
        /// </summary>
        public event Action<string>? ActionTriggered;

        /// <summary>
        /// Raised with an action id and its 0-to-1 value whenever a bound analog axis moves.
        /// </summary>
        public event Action<string, float>? AxisActionChanged;

        public void Start()
        {
            _keyboard.Start();
            _mouse.Start();
            _joystick.Start();

            _keyboard.KeyDown += vk => OnRawInput(PttBindingType.Keyboard, Guid.Empty, vk, true);
            _keyboard.KeyUp += vk => OnRawInput(PttBindingType.Keyboard, Guid.Empty, vk, false);
            _mouse.ButtonDown += button => OnRawInput(PttBindingType.MouseButton, Guid.Empty, button, true);
            _mouse.ButtonUp += button => OnRawInput(PttBindingType.MouseButton, Guid.Empty, button, false);
            _joystick.ButtonChanged += (_, e) =>
                OnRawInput(PttBindingType.JoystickButton, e.DeviceGuid, e.ButtonIndex, e.Pressed);
            _joystick.AxisChanged += (_, e) => OnRawAxis(e.DeviceGuid, e.Axis, e.Position);
        }

        public IEnumerable<(Guid Guid, string Name)> GetJoystickDevices() => _joystick.GetDeviceNames();

        public PttBinding? GetBinding(RadioChannel channel, PttSlot slot)
        {
            lock (_stateLock)
                return _bindings.TryGetValue(channel, out var slots) ? slots[(int)slot] : null;
        }

        public void SetBinding(RadioChannel channel, PttSlot slot, PttBinding? binding)
        {
            lock (_stateLock)
                SetBindingLocked(channel, slot, binding);
        }

        private void SetBindingLocked(RadioChannel channel, PttSlot slot, PttBinding? binding)
        {
            if (!_bindings.TryGetValue(channel, out var slots))
            {
                slots = new PttBinding?[SlotCount];
                _bindings[channel] = slots;
                _slotDown[channel] = new bool[SlotCount];
            }

            bool wasDownOverall = _channelWasDown.TryGetValue(channel, out var previous) && previous;
            slots[(int)slot] = binding;
            _slotDown[channel][(int)slot] = false;
            bool isDownOverall = _slotDown[channel][0] || _slotDown[channel][1];
            _channelWasDown[channel] = isDownOverall;

            // Release a keyed radio when rebinding removes its last held slot.
            if (wasDownOverall && !isDownOverall)
                SafeInvoke(PttUp, channel);
        }

        /// <summary>
        /// Captures the next input for one channel and slot.
        /// </summary>
        public void StartCapture(RadioChannel channel, PttSlot slot, Action<PttBinding?> onCaptured)
        {
            lock (_stateLock)
            {
                ReleaseAllPttStatesLocked();
                _capturingIcpToggle = false;
                _capturingActionId = null;
                _capturingAxisActionId = null;
                _captureModifiers = PttModifiers.None;
                _capturingChannel = channel;
                _capturingSlot = slot;
                _captureCallback = onCaptured;
            }
        }

        public PttBinding? GetIcpToggleBinding()
        {
            lock (_stateLock) return _icpToggleBinding;
        }

        public void SetIcpToggleBinding(PttBinding? binding)
        {
            lock (_stateLock)
            {
                _icpToggleBinding = binding;
                _icpToggleDown = false;
            }
        }

        public void StartIcpToggleCapture(Action<PttBinding?> onCaptured)
        {
            lock (_stateLock)
            {
                ReleaseAllPttStatesLocked();
                _capturingChannel = null;
                _capturingActionId = null;
                _capturingAxisActionId = null;
                _captureModifiers = PttModifiers.None;
                _capturingIcpToggle = true;
                _captureCallback = onCaptured;
            }
        }

        public PttBinding? GetActionBinding(string actionId)
        {
            lock (_stateLock)
                return _actionBindings.TryGetValue(actionId, out var binding) ? binding : null;
        }

        public void SetActionBinding(string actionId, PttBinding? binding)
        {
            lock (_stateLock)
                SetActionBindingLocked(actionId, binding);
        }

        /// <summary>
        /// Snapshots the bound actions so settings can persist them.
        /// </summary>
        public IReadOnlyDictionary<string, PttBinding> GetActionBindings()
        {
            lock (_stateLock)
                return new Dictionary<string, PttBinding>(_actionBindings, StringComparer.Ordinal);
        }

        /// <summary>
        /// Captures the next input for one hotkey action.
        /// </summary>
        public void StartActionCapture(string actionId, Action<PttBinding?> onCaptured)
        {
            lock (_stateLock)
            {
                ReleaseAllPttStatesLocked();
                _capturingChannel = null;
                _capturingIcpToggle = false;
                _capturingAxisActionId = null;
                _captureModifiers = PttModifiers.None;
                _capturingActionId = actionId;
                _captureCallback = onCaptured;
            }
        }

        public AxisBinding? GetAxisBinding(string actionId)
        {
            lock (_stateLock)
                return _axisBindings.TryGetValue(actionId, out var binding) ? binding : null;
        }

        public void SetAxisBinding(string actionId, AxisBinding? binding)
        {
            lock (_stateLock)
            {
                if (binding == null) _axisBindings.Remove(actionId);
                else _axisBindings[actionId] = binding;
            }
        }

        /// <summary>
        /// Snapshots the bound axes so settings can persist them.
        /// </summary>
        public IReadOnlyDictionary<string, AxisBinding> GetAxisBindings()
        {
            lock (_stateLock)
                return new Dictionary<string, AxisBinding>(_axisBindings, StringComparer.Ordinal);
        }

        /// <summary>
        /// Binds the next axis moved far enough to be deliberate. The direction of that
        /// movement decides which end of the travel reads as maximum.
        /// </summary>
        public void StartAxisCapture(string actionId, Action<AxisBinding?> onCaptured)
        {
            lock (_stateLock)
            {
                ReleaseAllPttStatesLocked();
                _capturingChannel = null;
                _capturingIcpToggle = false;
                _capturingActionId = null;
                _captureCallback = null;
                _captureModifiers = PttModifiers.None;
                _axisCaptureOrigins.Clear();
                _capturingAxisActionId = actionId;
                _axisCaptureCallback = onCaptured;
            }
        }

        public void CancelCapture()
        {
            lock (_stateLock)
            {
                _capturingChannel = null;
                _capturingIcpToggle = false;
                _capturingActionId = null;
                _captureCallback = null;
                _captureModifiers = PttModifiers.None;
                _capturingAxisActionId = null;
                _axisCaptureCallback = null;
                _axisCaptureOrigins.Clear();
            }
        }

        private void SetActionBindingLocked(string actionId, PttBinding? binding)
        {
            if (binding == null) _actionBindings.Remove(actionId);
            else _actionBindings[actionId] = binding;
            _actionDown[actionId] = false;
        }

        internal void HandleRawAxisForTest(Guid deviceGuid, JoystickAxis axis, float position) =>
            OnRawAxis(deviceGuid, axis, position);

        private void OnRawAxis(Guid deviceGuid, JoystickAxis axis, float position)
        {
            lock (_stateLock)
                OnRawAxisLocked(deviceGuid, axis, position);
        }

        private void OnRawAxisLocked(Guid deviceGuid, JoystickAxis axis, float position)
        {
            if (_capturingAxisActionId != null)
            {
                var key = (deviceGuid, axis);
                if (!_axisCaptureOrigins.TryGetValue(key, out var origin))
                {
                    // Remember where each axis started so only real travel counts.
                    _axisCaptureOrigins[key] = position;
                    return;
                }

                var travel = position - origin;
                if (Math.Abs(travel) < AxisCaptureTravel) return;

                var callback = _axisCaptureCallback;
                var actionId = _capturingAxisActionId;
                _capturingAxisActionId = null;
                _axisCaptureCallback = null;
                _axisCaptureOrigins.Clear();

                var binding = new AxisBinding
                {
                    DeviceGuid = deviceGuid,
                    Axis = axis,
                    // Moving toward lower raw values means that end is maximum.
                    Inverted = travel < 0f,
                    DisplayName = JoystickAxes.DisplayName(axis)
                };
                _axisBindings[actionId] = binding;
                SafeInvoke(callback, binding);
                return;
            }

            foreach (var kvp in _axisBindings.ToList())
            {
                var binding = kvp.Value;
                if (binding.DeviceGuid != deviceGuid || binding.Axis != axis) continue;
                SafeInvoke(AxisActionChanged, kvp.Key, binding.ValueFor(position));
            }
        }

        internal void HandleRawInputForTest(PttBindingType type, Guid deviceGuid, int code, bool pressed) =>
            OnRawInput(type, deviceGuid, code, pressed);

        internal void ReleaseAllPttStates()
        {
            lock (_stateLock)
                ReleaseAllPttStatesLocked();
        }

        private void ReleaseAllPttStatesLocked()
        {
            foreach (var channel in _bindings.Keys.ToList())
            {
                bool wasDown = _channelWasDown.TryGetValue(channel, out var previous) && previous;
                if (_slotDown.TryGetValue(channel, out var slots))
                    Array.Clear(slots, 0, slots.Length);
                _channelWasDown[channel] = false;
                if (wasDown) SafeInvoke(PttUp, channel);
            }
        }

        private static PttBinding CreateBinding(
            PttBindingType type,
            Guid deviceGuid,
            int code,
            PttModifiers modifiers) => type switch
        {
            PttBindingType.Keyboard => new PttBinding
            {
                Type = PttBindingType.Keyboard,
                KeyCode = code,
                Modifiers = modifiers,
                DisplayName = $"Keyboard: {KeyboardModifiers.DescribeCombination(modifiers, code)}"
            },
            PttBindingType.MouseButton => new PttBinding
            {
                Type = PttBindingType.MouseButton,
                ButtonIndex = code,
                DisplayName = MousePttButtons.DisplayName(code)
            },
            _ => new PttBinding
            {
                Type = PttBindingType.JoystickButton,
                DeviceGuid = deviceGuid,
                ButtonIndex = code,
                DisplayName = $"Joystick button {code + 1}"
            }
        };

        /// <summary>
        /// Decides what a raw input means while a button capture is listening.
        /// Returns false to keep waiting, which is how a modifier held on its way to a
        /// combination avoids claiming the slot by itself.
        /// </summary>
        private bool TryResolveCapture(
            PttBindingType type,
            Guid deviceGuid,
            int code,
            bool pressed,
            out PttBinding? binding,
            out bool clear)
        {
            binding = null;
            clear = false;

            if (type != PttBindingType.Keyboard)
            {
                if (!pressed) return false; // Bind on press, not release.
                binding = CreateBinding(type, deviceGuid, code, PttModifiers.None);
                return true;
            }

            var modifier = KeyboardModifiers.ForKey(code);
            if (modifier != PttModifiers.None)
            {
                if (pressed)
                {
                    // Wait: the operator may be reaching for a combination.
                    _captureModifiers |= modifier;
                    return false;
                }

                // Released as the only modifier held, so the modifier is the binding.
                if (_captureModifiers == modifier)
                {
                    binding = CreateBinding(type, deviceGuid, code, PttModifiers.None);
                    return true;
                }

                _captureModifiers &= ~modifier;
                return false;
            }

            if (!pressed) return false;

            // Escape clears the binding instead of assigning it.
            if (code == (int)Keys.Escape)
            {
                clear = true;
                return true;
            }

            binding = CreateBinding(type, deviceGuid, code, ModifierProbe());
            return true;
        }

        private void OnRawInput(PttBindingType type, Guid deviceGuid, int code, bool pressed)
        {
            lock (_stateLock)
                OnRawInputLocked(type, deviceGuid, code, pressed);
        }

        private void OnRawInputLocked(PttBindingType type, Guid deviceGuid, int code, bool pressed)
        {
            // An axis capture ignores buttons and keys; only Escape ends it, by clearing.
            if (_capturingAxisActionId != null)
            {
                if (!pressed || type != PttBindingType.Keyboard || code != (int)Keys.Escape) return;

                var axisCallback = _axisCaptureCallback;
                var axisActionId = _capturingAxisActionId;
                _capturingAxisActionId = null;
                _axisCaptureCallback = null;
                _axisCaptureOrigins.Clear();
                _axisBindings.Remove(axisActionId);
                SafeInvoke(axisCallback, null);
                return;
            }

            if (_capturingActionId != null)
            {
                if (!TryResolveCapture(type, deviceGuid, code, pressed, out var actionBinding, out var clearAction))
                    return;

                var callback = _captureCallback;
                var actionId = _capturingActionId;
                _capturingActionId = null;
                _captureCallback = null;
                _captureModifiers = PttModifiers.None;

                if (clearAction)
                {
                    SetActionBindingLocked(actionId, null);
                    SafeInvoke(callback, null);
                    return;
                }

                SetActionBindingLocked(actionId, actionBinding);
                // The bound input is still held, so key repeat must not fire the action now.
                _actionDown[actionId] = true;
                SafeInvoke(callback, actionBinding);
                return;
            }

            if (_capturingIcpToggle)
            {
                if (!TryResolveCapture(type, deviceGuid, code, pressed, out var icpBinding, out var clearIcp))
                    return;

                var callback = _captureCallback;
                _capturingIcpToggle = false;
                _captureCallback = null;
                _captureModifiers = PttModifiers.None;

                if (clearIcp)
                {
                    SetIcpToggleBinding(null);
                    SafeInvoke(callback, null);
                    return;
                }

                SetIcpToggleBinding(icpBinding);
                SafeInvoke(callback, icpBinding);
                return;
            }

            if (_capturingChannel != null)
            {
                if (!TryResolveCapture(type, deviceGuid, code, pressed, out var binding, out var clearChannel))
                    return;

                var callback = _captureCallback;
                var channel = _capturingChannel;
                var slot = _capturingSlot;

                _capturingChannel = null;
                _captureCallback = null;
                _captureModifiers = PttModifiers.None;

                if (clearChannel)
                {
                    SetBinding(channel, slot, null);
                    SafeInvoke(callback, null);
                    return;
                }

                SetBinding(channel, slot, binding);
                SafeInvoke(callback, binding);
                return;
            }

            if (type == PttBindingType.Keyboard && code == (int)Keys.Escape)
            {
                bool wasDown = _escapeDown;
                _escapeDown = pressed;
                if (pressed && !wasDown) SafeInvoke(EscapePressed);
            }

            // Only keyboard bindings are modifier-qualified, so this costs nothing elsewhere.
            var heldModifiers = type == PttBindingType.Keyboard ? ModifierProbe() : PttModifiers.None;

            if (_icpToggleBinding != null &&
                type == _icpToggleBinding.Type &&
                BindingMatches(type, deviceGuid, code, _icpToggleBinding))
            {
                if (!pressed) _icpToggleDown = false;
                else if (_icpToggleBinding.AcceptsModifiers(heldModifiers))
                {
                    if (!_icpToggleDown) SafeInvoke(IcpTogglePressed);
                    _icpToggleDown = true;
                }
            }

            // Fire momentary hotkey actions once per press, not per key repeat.
            foreach (var kvp in _actionBindings.ToList())
            {
                if (type != kvp.Value.Type || !BindingMatches(type, deviceGuid, code, kvp.Value)) continue;

                // A release always clears, so a combination cannot get stuck down.
                if (!pressed)
                {
                    _actionDown[kvp.Key] = false;
                    continue;
                }
                if (!kvp.Value.AcceptsModifiers(heldModifiers)) continue;

                _actionDown.TryGetValue(kvp.Key, out var wasDown);
                _actionDown[kvp.Key] = true;
                if (!wasDown) SafeInvoke(ActionTriggered, kvp.Key);
            }

            // Apply one physical input to every matching radio binding.
            foreach (var kvp in _bindings.ToList())
            {
                var channel = kvp.Key;
                var slots = kvp.Value;
                var downFlags = _slotDown[channel];

                bool anyMatchedThisChannel = false;
                for (int i = 0; i < SlotCount; i++)
                {
                    var binding = slots[i];
                    if (binding == null) continue;

                    bool matches = type == binding.Type && BindingMatches(type, deviceGuid, code, binding);
                    if (!matches) continue;

                    // Keying requires the modifiers, but releasing never does: taking or
                    // letting go of a modifier mid-transmission must not strand the radio.
                    if (pressed && !binding.AcceptsModifiers(heldModifiers)) continue;

                    anyMatchedThisChannel = true;
                    downFlags[i] = pressed;
                }

                if (!anyMatchedThisChannel) continue;

                // Keep the channel keyed while either slot remains held.
                bool wasDownOverall = _channelWasDown.TryGetValue(channel, out var prev) && prev;
                bool isDownOverall = downFlags[0] || downFlags[1];

                if (isDownOverall && !wasDownOverall) SafeInvoke(PttDown, channel);
                else if (!isDownOverall && wasDownOverall) SafeInvoke(PttUp, channel);

                _channelWasDown[channel] = isDownOverall;
            }
        }

        private readonly Dictionary<RadioChannel, bool> _channelWasDown = new();

        private static bool BindingMatches(PttBindingType type, Guid deviceGuid, int code, PttBinding binding) => type switch
        {
            PttBindingType.Keyboard => code == binding.KeyCode,
            PttBindingType.MouseButton => code == binding.ButtonIndex,
            _ => deviceGuid == binding.DeviceGuid && code == binding.ButtonIndex
        };

        private static void SafeInvoke<T>(Action<T>? handler, T arg)
        {
            if (handler == null) return;

            foreach (Action<T> subscriber in handler.GetInvocationList().Cast<Action<T>>())
            {
                try { subscriber(arg); }
                catch
                {
                    // Isolate input hooks from subscriber and shutdown failures.
                }
            }
        }

        private static void SafeInvoke<T1, T2>(Action<T1, T2>? handler, T1 first, T2 second)
        {
            if (handler == null) return;

            foreach (Action<T1, T2> subscriber in handler.GetInvocationList().Cast<Action<T1, T2>>())
            {
                try { subscriber(first, second); }
                catch
                {
                    // Isolate input hooks from subscriber and shutdown failures.
                }
            }
        }

        private static void SafeInvoke(Action? handler)
        {
            if (handler == null) return;
            foreach (Action subscriber in handler.GetInvocationList().Cast<Action>())
            {
                try { subscriber(); }
                catch { }
            }
        }

        public void Dispose()
        {
            ReleaseAllPttStates();
            _keyboard.Dispose();
            _mouse.Dispose();
            _joystick.Dispose();
        }
    }
}
