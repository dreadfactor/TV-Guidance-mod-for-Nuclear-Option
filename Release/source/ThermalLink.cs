using System;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;
using NuclearOption.MissionEditorScripts;

namespace TVGuidance;

public sealed partial class Plugin
{
    const string ThermalId = "local.nuclearoption.thermalcamera";
    BaseUnityPlugin thermal;
    FieldInfo fullscreen;
    Action leaveThermal;
    bool suspended;
    BepInEx.Configuration.ConfigEntry<int> thermalResolution;
    int FeedSize => Mathf.Clamp(thermalResolution?.Value ?? 1024, 128, 2048);

    void Start()
    {
        if (!Chainloader.PluginInfos.TryGetValue(ThermalId, out var info) || !info.Instance) return;
        var type = info.Instance.GetType();
        fullscreen = AccessTools.Field(type, "fullscreen");
        var leave = AccessTools.Method(type, "LeaveFullscreen", Type.EmptyTypes);
        if (fullscreen?.FieldType != typeof(bool) || leave == null || leave.ReturnType != typeof(void))
        {
            Logger.LogWarning("Unsupported Thermal Camera interface");
            return;
        }
        thermal = info.Instance;
        leaveThermal = (Action)leave.CreateDelegate(typeof(Action), thermal);
        var settings = AccessTools.Field(type, "settings")?.GetValue(thermal);
        if (settings != null)
            thermalResolution = AccessTools.Field(settings.GetType(), "Resolution")?.GetValue(settings) as BepInEx.Configuration.ConfigEntry<int>;
        Logger.LogInfo($"Thermal Camera linked, TV feed {FeedSize} x {FeedSize}");
    }

    bool HandleCameraKeys()
    {
        bool visible = thermal && thermal.isActiveAndEnabled && (bool)fullscreen.GetValue(thermal);
        bool previous = Input.GetKeyDown(KeyCode.PageUp);
        bool next = Input.GetKeyDown(KeyCode.PageDown);
        bool toggle = Input.GetKeyDown(KeyCode.Backspace);
        if (!toggle && (previous == next || flights.Count == 0)) return visible;
        if (!Application.isFocused || GameplayUI.GameIsPaused || InputFieldChecker.InsideInputField ||
            (CursorManager.GetFlags() & (CursorFlags.Chat | CursorFlags.Dialogue | CursorFlags.GameMenu | CursorFlags.Loading)) != 0)
            return visible;
        if (visible) leaveThermal();
        if (toggle)
        {
            if (current != null) hidden = !hidden;
        }
        else
        {
            int index = flights.IndexOf(current);
            if (index < 0 && previous) index = 0;
            SelectFlight(flights[(index + (next ? 1 : -1) + flights.Count) % flights.Count]);
        }
        return false;
    }
}
