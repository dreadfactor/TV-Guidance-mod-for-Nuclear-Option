using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Unity.Collections;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
#if UNITY_6000_0_OR_NEWER
using UnityEngine.Rendering.RenderGraphModule;
#endif
using Object = UnityEngine.Object;

namespace TVGuidance;

internal sealed class ThermalPass : ScriptableRenderPass, IDisposable
{
    private static readonly List<ShaderTagId> Tags = new()
    {
        new("UniversalForward"), new("UniversalForwardOnly"), new("SRPDefaultUnlit"), new("UniversalGBuffer")
    };
    private static readonly float[] Levels = { .25f, .5f, .75f, .875f, 1f };
    private readonly Material[] labels = new Material[Levels.Length];
    private readonly IntPtr callback;
    private IntPtr state;
    private RTHandle mask, heat;
    private float last;
    internal readonly ThermalObjects Objects = new();
    internal readonly ScriptableRenderPass Water;
    internal float LowLight;
    internal bool BoxesEnabled, SampleContacts;
    internal IReadOnlyList<(Unit Unit, Rect Area, float Scale)> Contacts => Objects.Contacts;

    internal ThermalPass()
    {
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !SystemInfo.supportsComputeShaders)
            throw new NotSupportedException("Thermal Camera requires Direct3D 11 (-force-d3d11).");
        callback = NativeRenderer.Callback();
        renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
#if UNITY_6000_0_OR_NEWER
        var waterType = typeof(LevelInfo).Assembly.GetType("NuclearOption.Effects.VolumetricClouds.VolumetricCloudFeature+PreCloudObjectsPass");
        if (waterType != null)
        {
            Water = (ScriptableRenderPass)Activator.CreateInstance(waterType, true);
            Water.renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
        }
#endif
        AccessTools.Property(typeof(ScriptableRenderPass), "useNativeRenderPass")?.SetValue(this, false);
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (!shader || !shader.isSupported) throw new InvalidOperationException("URP Lit unavailable");
        for (int i = 0; i < labels.Length; i++)
        {
            var mat = labels[i] = new Material(shader) { enableInstancing = true };
            mat.SetColor("_BaseColor", Color.black);
            mat.SetColor("_EmissionColor", Color.white * Levels[i]);
            mat.EnableKeyword("_EMISSION");
            mat.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            mat.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            mat.SetFloat("_ZWrite", 0);
            mat.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
            mat.SetFloat("_Cull", (float)(i >= 2 ? CullMode.Back : CullMode.Off));
        }
    }

    internal void Bind(RenderTexture feed)
    {
        Release();
        mask = RTHandles.Alloc(feed.width, feed.height, colorFormat: UnityEngine.Experimental.Rendering.GraphicsFormat.R8_UNorm,
            filterMode: FilterMode.Point, name: "Thermal classes");
        heat = RTHandles.Alloc(feed.width, feed.height, colorFormat: UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat,
            filterMode: FilterMode.Point, name: "Thermal particles");
        var error = NativeRenderer.CreatePipeline(feed.GetNativeTexturePtr(), mask.rt.GetNativeTexturePtr(), heat.rt.GetNativeTexturePtr(), out state);
        if (error != 0) throw new InvalidOperationException($"D3D11 pipeline creation failed at line {error}");
        last = Time.unscaledTime;
    }

    internal void Finish(bool whiteHot)
    {
        var now = Time.unscaledTime;
        var flags = Mathf.RoundToInt(Mathf.Clamp(now - last, 0, .25f) * 1000000) << 2;
        last = now;
        Queue(flags | (whiteHot ? 1 : 0) | (QualitySettings.activeColorSpace == ColorSpace.Linear ? 2 : 0));
    }

    private void Queue(int flags)
    {
        if (state == IntPtr.Zero) return;
        var cmd = CommandBufferPool.Get("Thermal exposure and tone");
        cmd.IssuePluginEventAndData(callback, flags, state);
        Graphics.ExecuteCommandBuffer(cmd);
        CommandBufferPool.Release(cmd);
    }

    private static RendererListParams ParticleList(CullingResults culled, DrawingSettings drawing, Camera camera) =>
        new(culled, drawing, new FilteringSettings(RenderQueueRange.transparent, camera.cullingMask, ThermalObjects.Heat));

    private NativeArray<ShaderTagId> tags;
    private NativeArray<RenderStateBlock> states;

    private RendererListParams Parameters(CullingResults culled, DrawingSettings drawing, Camera camera, int index)
    {
        var queue = index >= 2 ? RenderQueueRange.opaque : RenderQueueRange.all;
        var filter = new FilteringSettings(queue, camera.cullingMask, index switch { 3 => ThermalObjects.Engine, 4 => ThermalObjects.Nozzle, _ => ThermalObjects.Structure << index });
        var list = new RendererListParams(culled, drawing, filter);
        if (index < 2) return list;
        if (!states.IsCreated)
        {
            tags = new NativeArray<ShaderTagId>(1, Allocator.Persistent);
            states = new NativeArray<RenderStateBlock>(1, Allocator.Persistent);
            states[0] = new RenderStateBlock(RenderStateMask.Depth)
            {
                depthState = new DepthState(false, CompareFunction.Equal)
            };
        }
        list.tagValues = tags;
        list.stateBlocks = states;
        return list;
    }

#if UNITY_6000_0_OR_NEWER
    private sealed class Particles
    {
        internal RendererListHandle Items;
    }

    private sealed class Lists
    {
        internal readonly RendererListHandle[] Items = new RendererListHandle[Levels.Length];
    }

    public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
    {
        var camera = frame.Get<UniversalCameraData>();
        var render = frame.Get<UniversalRenderingData>();
        var resources = frame.Get<UniversalResourceData>();
        var drawing = CreateDrawingSettings(Tags, render, camera, frame.Get<UniversalLightData>(), SortingCriteria.OptimizeStateChanges);
        drawing.perObjectData = PerObjectData.None;
        using (var fx = graph.AddRasterRenderPass<Particles>("Thermal particles", out var particles))
        {
            var transparent = CreateDrawingSettings(Tags, render, camera, frame.Get<UniversalLightData>(), SortingCriteria.CommonTransparent);
            particles.Items = graph.CreateRendererList(ParticleList(render.cullResults, transparent, camera.camera));
            fx.UseRendererList(particles.Items);
            fx.UseAllGlobalTextures(true);
            fx.SetRenderAttachment(graph.ImportTexture(heat), 0, AccessFlags.Write);
            fx.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
            fx.AllowPassCulling(false);
            fx.SetRenderFunc(static (Particles data, RasterGraphContext ctx) =>
            {
                ctx.cmd.ClearRenderTarget(RTClearFlags.Color, Color.blue, 1, 0);
                ctx.cmd.DrawRendererList(data.Items);
            });
        }
        using var builder = graph.AddRasterRenderPass<Lists>("Thermal classes", out var lists);
        builder.SetRenderAttachment(graph.ImportTexture(mask), 0, AccessFlags.Write);
        builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
        for (int i = 0; i < labels.Length; i++)
        {
            drawing.overrideMaterial = labels[i];
            lists.Items[i] = graph.CreateRendererList(Parameters(render.cullResults, drawing, camera.camera, i));
            builder.UseRendererList(lists.Items[i]);
        }
        builder.AllowPassCulling(false);
        builder.SetRenderFunc(static (Lists data, RasterGraphContext ctx) =>
        {
            ctx.cmd.ClearRenderTarget(RTClearFlags.Color, Color.black, 1, 0);
            foreach (var list in data.Items) ctx.cmd.DrawRendererList(list);
        });
    }

#else
    public override void OnCameraSetup(CommandBuffer cmd, ref RenderingData data)
    {
        ConfigureTarget(mask, data.cameraData.renderer.cameraDepthTargetHandle);
        ConfigureClear(ClearFlag.Color, Color.black);
    }

    public override void Execute(ScriptableRenderContext context, ref RenderingData data)
    {
        var drawing = CreateDrawingSettings(Tags, ref data, SortingCriteria.OptimizeStateChanges);
        drawing.perObjectData = PerObjectData.None;
        var cmd = CommandBufferPool.Get("Thermal classes");
        for (int i = 0; i < labels.Length; i++)
        {
            drawing.overrideMaterial = labels[i];
            var parameters = Parameters(data.cullResults, drawing, data.cameraData.camera, i);
            var list = context.CreateRendererList(ref parameters);
            cmd.DrawRendererList(list);
        }
        var transparent = CreateDrawingSettings(Tags, ref data, SortingCriteria.CommonTransparent);
        var particles = ParticleList(data.cullResults, transparent, data.cameraData.camera);
        CoreUtils.SetRenderTarget(cmd, heat, data.cameraData.renderer.cameraDepthTargetHandle, ClearFlag.Color, Color.blue);
        cmd.DrawRendererList(context.CreateRendererList(ref particles));
        context.ExecuteCommandBuffer(cmd);
        CommandBufferPool.Release(cmd);
    }

#endif
    internal void Release()
    {
        Queue(-1);
        state = IntPtr.Zero;
        heat?.Release();
        heat = null;
        mask?.Release();
        mask = null;
        Objects.Clear();
    }

    public void Dispose()
    {
        Release();
        if (states.IsCreated) states.Dispose();
        if (tags.IsCreated) tags.Dispose();
        foreach (var material in labels) Object.Destroy(material);
    }
}
