using System;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace TVGuidance;

[BepInPlugin(Id, "TV Guidance mod for Nuclear Option", "0.6.3")]
[BepInDependency("com.nikkorap.blueprinter", BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(ThermalId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInProcess("NuclearOption.exe")]
[HarmonyPatch]
public sealed partial class Plugin : BaseUnityPlugin
{
    const string Id = "local.nuclearoption.tvguidance";
    static Plugin self;
    readonly Harmony patches = new(Id);
    Aircraft pilot;
    sealed class Flight
    {
        public Missile missile;
        public bool bomb;
        public MissileSeeker coordinateSeeker;
        public System.Reflection.FieldInfo destination;
        public float delay, zoom = 1;
        public Vector3 direction, offset;
        public GlobalPosition? point;
        public Transform anchor;

        public bool Alive => missile && !missile.disabled && missile.isActiveAndEnabled;

        public void Track()
        {
            if (anchor && anchor.gameObject.activeInHierarchy)
                point = anchor.TransformPoint(offset).ToGlobalPosition();
            else anchor = null;
        }
    }

    readonly System.Collections.Generic.List<Flight> flights = new();
    Flight current;
    Missile active => current?.missile;
    bool hidden;
    string pending;
    float deadline, yaw, pitch, zoom, range;

    Flight FindFlight(Missile missile)
    {
        foreach (var flight in flights)
            if (flight.missile == missile && flight.Alive) return flight;
        return null;
    }

    Flight FindFlight(MissileSeeker seeker)
    {
        foreach (var flight in flights)
            if (flight.Alive && flight.missile.transform == seeker.transform) return flight;
        return null;
    }

    bool launching;

    void Awake()
    {
        self = this;
        sight = Config.Bind("HUD", "Reticle", 2, new BepInEx.Configuration.ConfigDescription("F7: 2 Brackets, 3 X 75%, 4 X 100%, 1 X 135%", new BepInEx.Configuration.AcceptableValueRange<int>(1,4)));
        patches.PatchAll(typeof(Plugin).Assembly);
        FilterRotationWarning();
        RenderPipelineManager.beginCameraRendering += Begin;
        RenderPipelineManager.endCameraRendering += End;
        Logger.LogInfo("TV Guidance ready");
    }

    void FilterRotationWarning()
    {
        try
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var monitor = assembly.GetType("Blueprinter.ErrorFloodMonitor");
                if (monitor == null) continue;
                var callback = AccessTools.DeclaredMethod(monitor, "OnLog", new[] { typeof(string), typeof(string), typeof(LogType) });
                if (callback == null) continue;
                patches.Patch(callback, prefix: new HarmonyMethod(typeof(Plugin), nameof(CountForPopup)));
                Logger.LogInfo("Blueprinter rotation warning filter active");
                return;
            }
        }
        catch (Exception e) { Logger.LogWarning(e.Message); }
    }

    static bool CountForPopup(string __0) => __0?.Trim() != "Rotation quaternions must be unit length.";

    static string Model(WeaponInfo info) => info?.weaponName?.ToUpperInvariant().Replace("-", "").Replace(" ", "") ?? "";
    static bool Supported(WeaponStation station)
    {
        var info = station?.WeaponInfo;
        if (!info) return false;
        if (Legacy(Model(info))) return true;
        if (info.gun) return false;
        var prefab = info.weaponPrefab;
        if (!prefab || !prefab.GetComponent<Missile>())
        {
            foreach (var weapon in station.Weapons)
                if (weapon is MissileLauncher launcher && launcher.missile)
                {
                    prefab = launcher.missile.unitPrefab;
                    break;
                }
        }
        if (!prefab || !prefab.GetComponent<Missile>()) return false;
        var seeker = prefab.GetComponent<MissileSeeker>();
        if (!seeker || seeker is InertialSeekerShell) return false;
        if (seeker is OpticalSeekerBomb or OpticalSeekerShell) return true;
        if (seeker is OpticalSeeker or OpticalSeekerCruiseMissile or OpticalSeekerHighDrag or BallisticMissileGuidance) return true;
        if (IsAryx(seeker)) return true;
        try { return GuidanceLabel(seeker.GetSeekerType()); }
        catch (Exception ex)
        {
            self.Logger.LogWarning($"Cannot identify {info.weaponName}: {ex.Message}");
            return false;
        }
    }

    static bool IsAryx(MissileSeeker seeker) => seeker.GetType().FullName == "AryxWeaponryExpansion.AryxInertialSeeker";

    static bool GuidanceLabel(string label)
    {
        if (string.IsNullOrEmpty(label)) return false;
        foreach (var part in label.ToUpperInvariant().Split('/', '+', ' ', '-', ','))
            if (part is "OPTICAL" or "OPT." or "EO" or "GPS" or "INS" or "GNSS" or "INERTIAL") return true;
        return false;
    }

    static bool Legacy(string name) => name.StartsWith("AGM") || name.StartsWith("ASHM") ||
        name.StartsWith("AHSM") || name.StartsWith("AT145") || name.StartsWith("ALMC450");

    [HarmonyPrefix, HarmonyPatch(typeof(WeaponManager), "Fire")]
    static bool Fire(WeaponManager __instance)
    {
        if (!GameManager.GetLocalAircraft(out var local) || local.weaponManager != __instance) return true;
        if (self.pending != null) return false;
        var station = __instance.currentWeaponStation;
        if (!Input.GetKey(KeyCode.RightAlt) || !Supported(station)) return self.hidden || !self.active;
        var model = Model(station.WeaponInfo);
        if (__instance.GetTargetList().Count != 0 || !local.IsServer || !CameraStateManager.i?.mainCamera ||
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11) return false;
        self.pilot = local;
        self.pending = model;
        self.launching = true;
        self.deadline = Time.time + 8;
        return true;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(WeaponManager), "Fire")]
    static void Fired(WeaponManager __instance)
    {
        if (!self.launching || !self.pilot || self.pilot.weaponManager != __instance) return;
        self.launching = false;
        if (self.pending != null && !self.released) self.pending = null;
        self.released = false;
    }

    bool released;

    [HarmonyPrefix, HarmonyPatch(typeof(MountedMissile), "Fire")]

    static void ReleaseMount(Unit owner)
    {
        if (self.launching && owner == self.pilot) self.released = true;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Missile), "LocalStart")]
    static void Spawned(Missile __instance)
    {
        var p = self;
        if (p.flights.Count > 0)
        {
            if (p.active == __instance) p.Close();
            p.flights.RemoveAll(f => f.missile == __instance);
        }
        if (p.pending == null || !__instance.LocalSim || __instance.owner != p.pilot ||
            Time.time > p.deadline || !__instance.targetID.NotValid) return;
        var model = Model(__instance.GetWeaponInfo());
        if (model.Length > 0 && !model.StartsWith(p.pending) && !p.pending.StartsWith(model)) return;
        p.Logger.LogInfo("TV launch " + p.pending);
        p.pending = null;
        var flight = new Flight { missile = __instance };
        p.flights.Add(flight);
        var seeker = __instance.GetComponent<MissileSeeker>();
        var info = __instance.GetWeaponInfo();
        flight.bomb = seeker is OpticalSeekerBomb or OpticalSeekerHighDrag || (info && (info.bomb || info.glideBomb));
        flight.coordinateSeeker = seeker;
        flight.destination = seeker && (IsAryx(seeker) || seeker is BallisticMissileGuidance or OpticalSeekerBomb or OpticalSeekerShell)
            ? AccessTools.Field(seeker.GetType(), "knownPos") : null;
        if (flight.destination?.FieldType != typeof(GlobalPosition)) flight.destination = null;
        p.Logger.LogInfo($"TV seeker {seeker?.GetType().FullName}, coordinate link {flight.destination != null}");
        flight.delay = seeker ? (float?)AccessTools.Field(seeker.GetType(), "guidanceDelay")?.GetValue(seeker) ?? 0 : 0;
        flight.direction = p.pilot.transform.forward;
        if (seeker is OpticalSeekerBomb && flight.destination?.GetValue(seeker) is GlobalPosition impact)
        {
            Vector3 drop = impact - __instance.GlobalPosition();
            if (drop.sqrMagnitude > 1f) flight.direction = drop.normalized;
        }
        else if (flight.bomb)
            flight.direction = (flight.direction + Vector3.down * .3f).normalized;
        p.SelectFlight(flight);
    }

    void SelectFlight(Flight flight)
    {
        if (current != null) current.zoom = zoom;
        current = flight;
        hidden = false;
        suspended = true;
        zoom = flight.zoom;
        var angles = Quaternion.LookRotation(flight.direction).eulerAngles;
        yaw = angles.y;
        pitch = Mathf.DeltaAngle(0, angles.x);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Missile), "ServerFixedUpdate")]
    static void UpdateDestination(Missile __instance)
    {
        var flight = self.FindFlight(__instance);
        if (flight == null) return;
        flight.Track();
        if (flight.destination == null || !flight.coordinateSeeker) return;
        if (flight.coordinateSeeker is OpticalSeekerBomb or OpticalSeekerShell && !flight.point.HasValue) return;
        var target = flight.point ?? (__instance.GlobalPosition() + flight.direction * 50000f);
        flight.destination.SetValue(flight.coordinateSeeker, target);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Missile), "Steering")]
    static void Guide(Missile __instance)
    {
        var m = __instance;
        var flight = self.FindFlight(m);
        if (flight == null || m.timeSinceSpawn < flight.delay) return;
        if (flight.point.HasValue && flight.coordinateSeeker is OpticalSeekerBomb or OpticalSeekerShell) return;
        var pos = m.GlobalPosition();
        var aim = flight.point ?? (pos + flight.direction * 50000f);
        Vector3 path = aim - pos;
        var velocity = m.rb.linearVelocity;
        float speed = Mathf.Max(1, velocity.magnitude);
        float remaining = path.magnitude / speed;
        float assist = Mathf.InverseLerp(1.1f, 3f, remaining) * Mathf.InverseLerp(-.18f, -.025f, path.normalized.y);
        if (!flight.bomb && assist > 0)
        {
            var origin = m.transform.position;
            float clearance = origin.GlobalY();
            if (Physics.Raycast(origin, Vector3.down, out var hit, 60f, PhysicsLayers.StaticsMask, QueryTriggerInteraction.Ignore))
                clearance = Mathf.Min(clearance, hit.distance);
            float predicted = clearance + Mathf.Min(0, velocity.y) * .45f;
            float lift = Mathf.SmoothStep(0, .065f, Mathf.InverseLerp(22, 5, predicted)) * assist;
            aim += Vector3.up * (path.magnitude * lift);
        }
        m.SetAimpoint(aim, Vector3.zero);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(OpticalSeekerCruiseMissile), "SlowChecks")]
    static bool CruiseCheck(OpticalSeekerCruiseMissile __instance)
    {
        var flight = self.FindFlight(__instance);
        var m = flight?.missile;
        if (!m || m.disabled) return true;
        if (m.timeSinceSpawn > 10 && m.speed < 100) return true;
        m.UpdateRadarAlt();
        if (!m.IsTangible() && m.timeSinceSpawn > 2) m.SetTangible(true);
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(OpticalSeekerCruiseMissile), "PreTerminalMode")]
    static bool Cruise(OpticalSeekerCruiseMissile __instance)
    {
        var flight = self.FindFlight(__instance);
        var m = flight?.missile;
        if (!m) return true;
        if (m.timeSinceSpawn > 6 && !m.IsArmed()) m.Arm();
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(ARHSeeker), "SlowChecks")]
    static bool RadarCheck(ARHSeeker __instance, float ___selfDestructAtSpeed)
    {
        var flight = self.FindFlight(__instance);
        var m = flight?.missile;
        return !m || m.speed < ___selfDestructAtSpeed;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(MissileLauncher), "Fire")]
    static void ReleaseLauncher(Unit owner) => ReleaseMount(owner);

    [HarmonyPostfix, HarmonyPatch(typeof(ARHSeeker), "Seek")]
    static void RadarFins(ARHSeeker __instance, ref bool ___guidance)
    {
        var flight = self.FindFlight(__instance);
        var m = flight?.missile;
        if (!m || ___guidance || m.timeSinceSpawn <= flight.delay) return;
        ___guidance = true;
        m.DeployFins();
    }

    void OnDestroy()
    {
        RenderPipelineManager.beginCameraRendering -= Begin;
        RenderPipelineManager.endCameraRendering -= End;
        patches.UnpatchSelf();
        flights.Clear();
        Close();
        self = null;
    }
}
