using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TVGuidance;

internal sealed class ThermalObjects
{
    internal const uint Engine = 1u << 21, Nozzle = 1u << 20;
    private readonly Dictionary<Renderer, JetNozzle> jets = new();
    internal const uint Heat = 1u << 22;
    private float scanAt;
    internal const uint Structure = 1u << 23, Water = 1u << 24, Vehicle = 1u << 25;
    private static readonly AccessTools.FieldRef<LevelInfo, Transform> Plane =
        AccessTools.FieldRefAccess<LevelInfo, Transform>("waterPlane");
    private readonly Dictionary<Renderer, uint> added = new();
    private readonly List<Renderer> scratch = new();
    private readonly HashSet<Unit> units = new();
    private readonly HashSet<Unit> pending = new();
    internal readonly List<(Unit Unit, Rect Area, float Scale)> Contacts = new();
    private readonly List<Renderer> sky = new();
    private readonly List<Renderer> hidden = new();
    private LevelInfo level;
    private bool active;

    internal void Open()
    {
        active = true;
        scanAt = 0;
        foreach (var cloud in Object.FindObjectsByType<MushroomCloud>(FindObjectsSortMode.None))
            Explosion(cloud.transform);
        foreach (var unit in UnitRegistry.allUnits) Register(unit);
        foreach (var building in Object.FindObjectsByType<MapBuilding>(FindObjectsSortMode.None))
            Mark(building.transform, Structure);
    }

    internal void Register(Unit unit)
    {
        if (active && unit is Aircraft or Ship or GroundVehicle or Missile or PilotDismounted or Building or Scenery)
            pending.Add(unit);
    }

    internal void Prepare()
    {
        if (Time.unscaledTime >= scanAt)
        {
            scanAt = Time.unscaledTime + .75f;
            foreach (var r in Object.FindObjectsByType<ParticleSystemRenderer>(FindObjectsSortMode.None))
                MarkHeat(r);
            foreach (var r in Object.FindObjectsByType<TrailRenderer>(FindObjectsSortMode.None))
                MarkHeat(r);
            scratch.Clear();
            foreach (var r in added.Keys) if (!r) scratch.Add(r);
            foreach (var r in scratch) { added.Remove(r); jets.Remove(r); }
            scratch.Clear();
        }
        var current = NetworkSceneSingleton<LevelInfo>.i;
        if (current && current != level)
        {
            level = current;
            sky.Clear();
            if (level.moonObject) sky.AddRange(level.moonObject.GetComponentsInChildren<Renderer>(true));
            if (level.sunObject) sky.AddRange(level.sunObject.GetComponentsInChildren<Renderer>(true));
            if (level.ocean) Mark(level.ocean.transform, Water);
            Mark(Plane(level), Water);
        }

        foreach (var r in sky)
        {
            if (!r || r.forceRenderingOff) continue;
            hidden.Add(r);
            r.forceRenderingOff = true;
        }
        foreach (var unit in pending)
        {
            if (!unit) continue;
            var structure = unit is Building or Scenery;
            if (!structure) units.Add(unit);
            Mark(unit.transform, structure ? Structure : Vehicle);
            if (unit is Aircraft aircraft && aircraft.partLookup != null)
                foreach (var part in aircraft.partLookup)
                    if (part && !part.IsDetached() && !part.transform.IsChildOf(unit.transform))
                        Mark(part.transform, Vehicle);
        }
        pending.Clear();
        foreach (var (renderer, jet) in jets)
        {
            if (!renderer || !jet) continue;
            var power = Mathf.Max(jet.rpmRatio, jet.thrustRatio);
            var hot = power > .65f ? Nozzle : power > .12f ? Engine : 0u;
            var bits = (renderer.renderingLayerMask & ~(Engine | Nozzle)) | hot;
            if (bits != renderer.renderingLayerMask) renderer.renderingLayerMask = bits;
        }
    }

    internal void RestoreSky()
    {
        foreach (var r in hidden) if (r) r.forceRenderingOff = false;
        hidden.Clear();
    }

    internal void Wave(GameObject cloud)
    {
        if (!active || !cloud) return;
        cloud.GetComponentsInChildren(true, scratch);
        foreach (var r in scratch)
            if ((r.renderingLayerMask & Heat) == 0) Tag(r, Heat);
        scratch.Clear();
    }

    internal void Explosion(Transform root)
    {
        if (!active) return;
        root.GetComponentsInChildren(true, scratch);
        foreach (var r in scratch)
        {
            if (r is ParticleSystemRenderer or TrailRenderer or LineRenderer)
            {
                if ((r.renderingLayerMask & Heat) == 0) Tag(r, Heat);
            }
            else MarkHeat(r);
        }
        scratch.Clear();
    }

    private void MarkHeat(Renderer r)
    {
        if ((r.renderingLayerMask & Heat) != 0 || !r.sharedMaterial) return;
        var name = (r.name + " " + r.sharedMaterial.name).ToLowerInvariant();
        if (name.Contains("dust") || name.Contains("contrail")) return;
        if (name.Contains("shockwave") || name.Contains("shock wave") || name.Contains("flash") ||
            name.Contains("fire") || name.Contains("flame") || name.Contains("smoke") ||
            name.Contains("ember") || name.Contains("explosion") || name.Contains("mushroom") ||
            name.Contains("blast") || name.Contains("debris") || name.Contains("shrapnel") ||
            name.Contains("spark") || name.Contains("burn")) Tag(r, Heat);
    }

    private void Tag(Renderer r, uint bit)
    {
        added.TryGetValue(r, out var previous);
        added[r] = previous | bit;
        r.renderingLayerMask |= bit;
    }

    private void Mark(Transform root, uint bit)
    {
        if (!root) return;
        root.GetComponentsInChildren(true, scratch);
        foreach (var r in scratch)
        {
            if (r is not (MeshRenderer or SkinnedMeshRenderer)) continue;
            if ((r.renderingLayerMask & bit) != 0) continue;
            Tag(r, bit);
            if (bit != Vehicle) continue;
            var name = r.name.ToLowerInvariant();
            var material = r.sharedMaterial ? r.sharedMaterial.name.ToLowerInvariant() : "";
            if (name.Contains("afterburn") || material.Contains("afterburn") || name.Contains("exhaust") || name.Contains("nozzle"))
                Tag(r, Heat);
            if (name.Contains("nozzle") || material.Contains("nozzle"))
            {
                var jet = r.GetComponentInParent<JetNozzle>(true);
                if (jet)
                {
                    jets[r] = jet;
                    added[r] |= Engine | Nozzle;
                }
                else Tag(r, Nozzle);
            }
            else if (name.Contains("engine") || name.Contains("exhaust") || name.Contains("turbine") || name.Contains("motor"))
                Tag(r, Engine);
        }
        scratch.Clear();
    }

    internal void Remove(Unit unit)
    {
        pending.Remove(unit);
        if (!units.Remove(unit) || !unit) return;
        unit.GetComponentsInChildren(true, scratch);
        foreach (var renderer in scratch)
        {
            jets.Remove(renderer);
            if (added.Remove(renderer, out var bits)) renderer.renderingLayerMask &= ~bits;
        }
        scratch.Clear();
    }

    internal static float BoxScale(float distance, float zoom) =>
        1f - .2f * Mathf.InverseLerp(1000f, 10000f, distance) * Mathf.InverseLerp(1.28f, 1f, zoom);

    internal void Sample(Camera camera, Aircraft own, bool enabled, float zoom)
    {
        if (!enabled) { Contacts.Clear(); return; }
        Contacts.Clear();
        var eye = camera.transform.position;
        var focal = .5f / Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f);
        foreach (var unit in units)
        {
            if (!unit || unit == own || !unit.isActiveAndEnabled) continue;
            var point = unit.transform.position + Vector3.up * (unit.definition ? Mathf.Min(unit.definition.height * .25f, 10f) : 0f);
            var view = camera.WorldToViewportPoint(point);
            if (view.z <= 0 || view.z > camera.farClipPlane) continue;
            var radius = Mathf.Max(1f, unit.maxRadius);
            var h = focal * radius / view.z;
            var w = h / camera.aspect;
            if (view.x < -w || view.x > 1+w || view.y < -h || view.y > 1+h) continue;
            var ray = point - eye;
            var distance = ray.magnitude;
            if (Physics.Raycast(eye, ray, distance - radius, PhysicsLayers.StaticsMask | PhysicsLayers.ShipsMask,
                QueryTriggerInteraction.Ignore)) continue;
            Contacts.Add((unit, Rect.MinMaxRect(Mathf.Max(0,view.x-w), Mathf.Max(0,1-view.y-h),
                Mathf.Min(1,view.x+w), Mathf.Min(1,1-view.y+h)), BoxScale(distance, zoom)));
        }
    }

    internal void Clear()
    {
        RestoreSky();
        sky.Clear();
        active = false;
        foreach (var (renderer, bits) in added)
            if (renderer) renderer.renderingLayerMask &= ~bits;
        jets.Clear();
        added.Clear();
        pending.Clear();
        units.Clear();
        Contacts.Clear();
        level = null;
    }
}
