using System;
using HarmonyLib;
using NuclearOption.Effects;
using NuclearOption.UIStyleSystem;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace TVGuidance;

public sealed partial class Plugin
{
    ThermalPass pass;
    Camera sensor;
    Light nightFill, sceneSun;
    RenderTexture feed;
    SpleenFont font;
    int fontWidth;
    readonly RaycastHit[] hits = new RaycastHit[48];

    const float MinimumLongRange = 200000f;
    readonly System.Collections.Generic.List<Terrain> mapTerrains = new();
    float nextRangeCheck, previousLod;
    bool previousFog, rendering;

    private float MapDrawDistance()
    {
        Terrain.GetActiveTerrains(mapTerrains);
        var position = sensor.transform.position;
        var distance = MinimumLongRange;
        foreach (var terrain in mapTerrains)
        {
            if (!terrain || !terrain.terrainData)
                continue;
            var bounds = terrain.terrainData.bounds;
            var offset = bounds.center + terrain.transform.position - position;
            var farthestCorner = new Vector3(Mathf.Abs(offset.x), Mathf.Abs(offset.y), Mathf.Abs(offset.z)) + bounds.extents;
            distance = Mathf.Max(distance, farthestCorner.magnitude + 100f);
        }
        return distance;
    }

    void Open(Camera main)
    {
        pass = new ThermalPass { BoxesEnabled = true, SampleContacts = true };
        sensor = new GameObject("TV Guidance").AddComponent<Camera>();
        sensor.CopyFrom(main);
        sensor.enabled = false;
        sensor.clearFlags = CameraClearFlags.SolidColor;
        sensor.backgroundColor = Color.black;
        var fill = new GameObject("TV Guidance Low Light");
        fill.transform.SetParent(sensor.transform, false);
        nightFill = fill.AddComponent<Light>();
        nightFill.enabled = false;
        nightFill.type = LightType.Directional;
        nightFill.shadows = LightShadows.None;
        sensor.cullingMask = (main.cullingMask | PhysicsLayers.EffectsMask) &
            ~(PhysicsLayers.CockpitMask | PhysicsLayers.HUDMask | PhysicsLayers.UIMask | PhysicsLayers.PreviewRenderMask);
        sensor.nearClipPlane = .12f;
        sensor.useOcclusionCulling = false;
        sensor.farClipPlane = MinimumLongRange;
        nextRangeCheck = 0;
        sensor.layerCullDistances = new float[32];
        sensor.allowHDR = true;
        sensor.allowMSAA = sensor.allowDynamicResolution = false;
        var urp = sensor.GetUniversalAdditionalCameraData();
        urp.renderPostProcessing = urp.renderShadows = false;
        urp.volumeLayerMask = 0;
        urp.requiresColorOption = urp.requiresDepthOption = CameraOverrideOption.Off;
        var size = FeedSize;
        feed = new RenderTexture(size, size, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        if (!feed.Create()) throw new InvalidOperationException("TV feed unavailable");
        sensor.targetTexture = feed;
        sensor.rect = new Rect(0,0,1,1);
        sensor.aspect = ScreenAspect;
        pass.Bind(feed);
        pass.Objects.Open();
        sensor.enabled = true;
    }

    void LateUpdate()
    {
        if (pending != null && (Time.time > deadline || !pilot || pilot.disabled)) pending = null;
        if (flights.Count > 0) flights.RemoveAll(f => !f.Alive);
        var thermalVisible = HandleCameraKeys();
        if (current == null) return;
        var main = CameraStateManager.i?.mainCamera;
        if (!active || active.disabled || !active.isActiveAndEnabled || !pilot || pilot.disabled ||
            !GameManager.GetLocalAircraft(out var local) || local != pilot)
        {
            Close();
            return;
        }
        try
        {
            if (hidden || thermalVisible || !main)
            {
                if (sensor) sensor.enabled = false;
                suspended = true;
                return;
            }
            if (!sensor) Open(main);
            sensor.enabled = !GameplayUI.GameIsPaused && (CursorManager.GetFlags() &
                (CursorFlags.GameMenu | CursorFlags.Chat | CursorFlags.Dialogue | CursorFlags.Loading)) == 0;
            if (!sensor.enabled) return;
            CycleSight();
            if (!Mathf.Approximately(sensor.aspect, ScreenAspect)) sensor.aspect = ScreenAspect;
            var resume = suspended;
            suspended = false;
            if (!resume) zoom = Mathf.Clamp(zoom * Mathf.Pow(1.28f, Input.mouseScrollDelta.y), 1, 200);
            float sensitivity = 1.8f / Mathf.Pow(zoom, .84f);
            var t = active.transform;
            var origin = t.position + t.forward * Mathf.Max(1f, active.maxRadius + .25f);
            var delta = resume ? Vector2.zero : new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y")) * sensitivity;
            current.Track();
            if (current.point.HasValue)
            {
                var toPoint = current.point.Value.ToLocalPosition() - origin;
                if (toPoint.sqrMagnitude > .25f && (resume || Vector3.Dot(toPoint, current.direction) > .5f))
                {
                    var angles = Quaternion.LookRotation(toPoint).eulerAngles;
                    yaw = angles.y;
                    pitch = Mathf.DeltaAngle(0, angles.x);
                }
                else current.point = null;
            }
            yaw += delta.x;
            pitch = Mathf.Clamp(pitch - delta.y, -89.9f, 89.9f);
            var view = Quaternion.Euler(pitch, yaw, 0);
            current.direction = view * Vector3.forward;
            sensor.transform.SetPositionAndRotation(origin, view);
            if (Time.unscaledTime >= nextRangeCheck)
            {
                sensor.farClipPlane = MapDrawDistance();
                nextRangeCheck = Time.unscaledTime + 1f;
            }
            if (!current.point.HasValue || delta.sqrMagnitude > 0) Acquire(origin);
            range = current.point.HasValue ? Vector3.Distance(t.position, current.point.Value.ToLocalPosition()) : float.PositiveInfinity;

            sensor.fieldOfView = 2 * Mathf.Rad2Deg * Mathf.Atan(Mathf.Tan(26 * Mathf.Deg2Rad) / zoom);
            var level = NetworkSceneSingleton<LevelInfo>.i;
            pass.LowLight = level ? Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.26f, .025f, level.GetAmbientLight())) : 0;
            pass.Objects.Sample(sensor, pilot, true, zoom);
        }
        catch (Exception e) { Logger.LogError(e); Close(); }
    }

    void Acquire(Vector3 origin)
    {
        current.anchor = null;
        current.point = null;
        float nearest = sensor.farClipPlane;
        int count = Physics.RaycastNonAlloc(origin, current.direction, hits, nearest,
            sensor.cullingMask | PhysicsLayers.StaticsMask | PhysicsLayers.WaterMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            var hit = hits[i];
            if (hit.distance >= nearest || hit.rigidbody == active.rb || hit.rigidbody == pilot.rb) continue;
            nearest = hit.distance;
            current.point = hit.point.ToGlobalPosition();
            current.anchor = hit.rigidbody ? hit.rigidbody.transform : null;
            if (current.anchor) current.offset = current.anchor.InverseTransformPoint(hit.point);
        }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(ScriptableRenderer), "AddRenderPasses")]
    static void Enqueue(ScriptableRenderer __instance, ref RenderingData renderingData)
    {
        if (!self.sensor || renderingData.cameraData.camera != self.sensor) return;
        if (self.pass.Water != null) __instance.EnqueuePass(self.pass.Water);
        __instance.EnqueuePass(self.pass);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(UnitRegistry), "RegisterUnit")]
    static void Register(Unit __0) => self.pass?.Objects.Register(__0);

    [HarmonyPrefix, HarmonyPatch(typeof(UnitRegistry), "UnregisterUnit")]
    static void Remove(Unit __0) => self.pass?.Objects.Remove(__0);

    [HarmonyPostfix, HarmonyPatch(typeof(ExplosionAudio), "Start")]
    static void TrackExplosion(ExplosionAudio __instance) => self.pass?.Objects.Explosion(__instance.transform);

    [HarmonyPostfix, HarmonyPatch(typeof(MushroomCloud), "Start")]
    static void TrackCloud(MushroomCloud __instance) => self.pass?.Objects.Explosion(__instance.transform);

    [HarmonyPostfix, HarmonyPatch(typeof(Shockwave), "Start")]
    static void TrackWave(GameObject ___vaporCloud) => self.pass?.Objects.Wave(___vaporCloud);

    void Begin(ScriptableRenderContext _, Camera camera)
    {
        RestoreScene();
        if (camera != sensor) return;
        previousFog = RenderSettings.fog;
        previousLod = QualitySettings.lodBias;
        rendering = true;
        pass.Objects.Prepare();
        if (pass.LowLight > .01f)
        {
            sceneSun = RenderSettings.sun;
            nightFill.transform.rotation = Quaternion.Euler(42f, 135f, 0f);
            nightFill.intensity = .16f * pass.LowLight;
            nightFill.enabled = true;
            RenderSettings.sun = nightFill;
        }
        RenderSettings.fog = false;
        QualitySettings.lodBias = previousLod * 2f;
    }

    void End(ScriptableRenderContext _, Camera camera)
    {
        if (camera != sensor) return;
        RestoreScene();
        pass.Finish(true);
    }

    void RestoreScene()
    {
        if (!rendering) return;
        pass?.Objects.RestoreSky();
        if (nightFill && nightFill.enabled)
        {
            RenderSettings.sun = sceneSun;
            nightFill.enabled = false;
            sceneSun = null;
        }
        RenderSettings.fog = previousFog;
        QualitySettings.lodBias = previousLod;
        rendering = false;
    }

    void Close()
    {
        RestoreScene();
        suspended = false;
        mapTerrains.Clear();
        current = null;
        hidden = false;
        font?.Dispose();
        font = null;
        if (reticle) Destroy(reticle);
        reticle = null;
        if (sensor)
        {
            sensor.enabled = false;
            sensor.targetTexture = null;
            Destroy(sensor.gameObject);
        }
        sensor = null;
        pass?.Dispose();
        pass = null;
        if (feed) { feed.Release(); Destroy(feed); }
        feed = null;
    }

    void OnGUI()
    {
        if (!sensor || !sensor.enabled || !active || Event.current.type != EventType.Repaint) return;
        GUI.depth = -10000;
        float w = Screen.width, h = Screen.height, x = w/2, y = h/2;
        GUI.DrawTexture(new Rect(0,0,w,h), feed, ScaleMode.StretchToFill, false);
        var theme = ThemeManager.Active ? ThemeManager.Active.ColorTheme : null;
        foreach (var (unit, area, scale) in pass.Contacts)
        {
            if (!unit || unit == active) continue;
            var side = DynamicMap.i ? DynamicMap.GetFactionMode(unit.NetworkHQ, false) : FactionMode.NoFaction;
            var ink = side switch
            {
                FactionMode.Friendly => theme ? theme.HudUnitFriendly : Color.white,
                FactionMode.Enemy => theme ? theme.HudUnitHostile : Color.red,
                _ => theme ? theme.HudUnitNeutral : Color.gray
            };
            var r = HighlightBox(area,w,h,scale);
            Stroke(r.x,r.y,r.width,1,ink);
            Stroke(r.x,r.yMax,r.width,1,ink);
            Stroke(r.x,r.y,1,r.height,ink);
            Stroke(r.xMax,r.y,1,r.height,ink);
        }
        var radius = DrawReticle(x,y,h);
        int width = h >= 1400 && w >= 1600 ? 16 : h >= 1000 && w >= 1280 ? 12 : 8;
        if (font == null || width != fontWidth)
        {
            font?.Dispose();
            font = new SpleenFont(fontWidth = width);
        }
        int fontScale = h >= 2000 && w >= 3000 ? 2 : 1;
        var speed = active.rb.linearVelocity.magnitude;
        var label = speed > 1 && !float.IsInfinity(range) ? $"TTI  {range/speed:0.0} s" : "TTI  —";
        font.Draw(new Rect(x-150,y+radius+6,300,2*width*fontScale+4),label,TextAnchor.MiddleCenter,fontScale);
    }

    static void Stroke(float x,float y,float w,float h, Color ink)
    {
        GUI.color = new Color(0,0,0,.65f);
        GUI.DrawTexture(new Rect(x-1,y-1,w+2,h+2),Texture2D.whiteTexture);
        GUI.color = ink;
        GUI.DrawTexture(new Rect(x,y,w,h),Texture2D.whiteTexture);
    }
    internal static Rect HighlightBox(Rect area, float width, float height, float boxScale)
    {
        var scale = Mathf.Clamp(height / 1080f, 0.65f, 1.65f);
        var padding = Mathf.Max(3f, 4f * scale);
        var minimum = Mathf.Max(20f, 27f * scale);
        var boxWidth = Mathf.Min(width, boxScale * Mathf.Max(minimum, area.width * width + 2f * padding));
        var boxHeight = Mathf.Min(height, boxScale * Mathf.Max(minimum, area.height * height + 2f * padding));
        var left = Mathf.Clamp(area.center.x * width - boxWidth * 0.5f, 0f, width - boxWidth);
        var top = Mathf.Clamp(area.center.y * height - boxHeight * 0.5f, 0f, height - boxHeight);
        return new Rect(left, top, boxWidth, boxHeight);
    }

}
