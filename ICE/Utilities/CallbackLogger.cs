using Dalamud.Hooking;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Collections.Generic;
using System.Text;

namespace ICE.Utilities
{
    /// <summary>
    /// Debug: logs every AtkUnitBase.FireCallback (window name, close flag, values) while switched on.
    /// Used to learn the moon list's (WKSPlanetSelect) callbacks for moon travel. Off by default; the hook is only
    /// created the first time it's switched on, and only runs while on.
    /// </summary>
    internal static unsafe class CallbackLogger
    {
        private delegate byte FireCallbackDelegate(AtkUnitBase* unit, uint count, AtkValue* values, byte close);

        private static Hook<FireCallbackDelegate>? _hook;
        private static readonly List<string> _lines = new();
        private static readonly object _lock = new();
        private const int MaxLines = 300;

        public static bool Enabled => _hook?.IsEnabled == true;

        public static void SetEnabled(bool on)
        {
            try
            {
                if (on)
                {
                    _hook ??= Svc.Hook.HookFromAddress<FireCallbackDelegate>((nint)AtkUnitBase.MemberFunctionPointers.FireCallback, Detour);
                    _hook.Enable();
                }
                else
                    _hook?.Disable();
            }
            catch (Exception ex)
            {
                PluginLog.Error($"[Callback log] couldn't hook FireCallback: {ex}");
            }
        }

        public static List<string> Snapshot()
        {
            lock (_lock)
                return new List<string>(_lines);
        }

        public static void Clear()
        {
            lock (_lock)
                _lines.Clear();
        }

        public static void Dispose()
        {
            _hook?.Dispose();
            _hook = null;
        }

        private static byte Detour(AtkUnitBase* unit, uint count, AtkValue* values, byte close)
        {
            try
            {
                Log(unit, count, values, close);
            }
            catch (Exception ex)
            {
                PluginLog.Error($"[Callback log] {ex.Message}");
            }
            return _hook!.Original(unit, count, values, close);
        }

        private static void Log(AtkUnitBase* unit, uint count, AtkValue* values, byte close)
        {
            var name = unit == null ? "?" : unit->NameString;
            var sb = new StringBuilder($"{DateTime.Now:HH:mm:ss} {name} close={close != 0} [{count}]:");
            for (var i = 0; i < count && i < 20; i++)
                sb.Append(' ').Append(ValueText(values[i]));
            lock (_lock)
            {
                _lines.Add(sb.ToString());
                if (_lines.Count > MaxLines)
                    _lines.RemoveAt(0);
            }
        }

        private static string ValueText(AtkValue v)
        {
            try
            {
                var type = (int)v.Type & 0x1F;
                if (type == (int)AtkValueType.Int)
                    return $"i:{v.Int}";
                if (type == (int)AtkValueType.UInt)
                    return $"u:{v.UInt}";
                if (type == (int)AtkValueType.Bool)
                    return $"b:{v.Byte != 0}";
                if (type == (int)AtkValueType.Float)
                    return $"f:{v.Float}";
                if (type == (int)AtkValueType.String)
                    return "s:\"" + v.String.AsReadOnlySeStringSpan().ToString() + "\"";
                return $"<{v.Type}>";
            }
            catch (Exception ex)
            {
                return $"<error: {ex.Message}>";
            }
        }
    }
}
