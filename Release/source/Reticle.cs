using BepInEx.Configuration;
using UnityEngine;

namespace TVGuidance;

public sealed partial class Plugin
{
    Texture2D reticle;
    ConfigEntry<int> sight;
    static float ScreenAspect => Screen.height > 0 && Screen.width > 0 ? (float)Screen.width / Screen.height : 16f / 9;

    void CycleSight()
    {
        if (!Input.GetKeyDown(KeyCode.F7) || !Application.isFocused) return;
        sight.Value = sight.Value % 4 + 1;
        if (reticle) Destroy(reticle);
        reticle = null;
    }

    int DrawReticle(float x, float y, float height)
    {
        int radius = Mathf.Clamp(Mathf.RoundToInt(height / 21.6f), 38, 116);
        int size = 2 * radius + 1;
        if (!reticle || reticle.width != size)
        {
            if (reticle) Destroy(reticle);
            reticle = BuildReticle(radius, sight.Value);
        }
        GUI.color = Color.white;
        GUI.DrawTexture(new Rect(Mathf.Round(x)-radius, Mathf.Round(y)-radius, size, size), reticle);
        return radius;
    }

    static Texture2D BuildReticle(int radius, int style)
    {
        int size = 2 * radius + 1;
        int Unit(float pixels) => Mathf.RoundToInt(pixels * radius / 50f);
        int corner = Unit(17), tip = Unit(9), start = Unit(24), end = Unit(46);
        int stroke = radius >= 90 ? 1 : 0;
        float scale = style switch { 3 => .75f, 4 => 1f, 1 => 1.35f, _ => 0f };
        int inner = Unit(8 * scale), outer = Unit(33 * scale);
        var pixels = new Color32[size * size];
        for (int j = -radius; j <= radius; j++)
        for (int i = -radius; i <= radius; i++)
        {
            int x = Mathf.Abs(i), y = Mathf.Abs(j);
            int a = Mathf.Max(x,y), b = Mathf.Min(x,y);
            if (style != 2)
            {
                if (b < inner - 1 || a > outer + 1) continue;
                float distance = Mathf.Max((a-b) * .707107f, Mathf.Max(inner-b, a-outer));
                float core = Mathf.Clamp01(1f + stroke - distance);
                float alpha = Mathf.Max(core, .78f * Mathf.Clamp01(2.1f + stroke - distance));
                if (alpha > 0)
                {
                    float value = core / alpha;
                    pixels[(j+radius)*size+i+radius] = new Color(value,value,value,alpha);
                }
                continue;
            }
            int line = Mathf.Max(b, Mathf.Max(start-a, a-end));
            int dot = Mathf.Max(0, x+y-1);
            int edge = Mathf.Min(dot, Mathf.Min(line, Mathf.Max(Mathf.Abs(a-corner), tip-b)));
            if (edge > stroke + 1) continue;
            pixels[(j+radius)*size+i+radius] = edge <= stroke
                ? new Color32(255,255,255,255) : new Color32(8,8,8,192);
        }
        var texture = new Texture2D(size,size,TextureFormat.RGBA32,false)
        {
            name = "TV Reticle", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
        };
        texture.SetPixels32(pixels);
        texture.Apply(false,true);
        return texture;
    }
}
