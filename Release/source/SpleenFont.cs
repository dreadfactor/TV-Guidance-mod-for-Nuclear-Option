using System;
using UnityEngine;

namespace TVGuidance;

internal sealed class SpleenFont : IDisposable
{
    private const int Columns = 16;
    private const int Rows = 7;
    private const int SymbolSize = 96;
    private static readonly Color32[] Palette =
    {
        new(0, 0, 0, 0),
        new(14, 14, 14, 225),
        new(255, 255, 255, 248)
    };
    internal Texture2D Texture { get; }
    internal Vector2 WhiteUv => new(0.5f / Texture.width, 0.5f / Texture.height);
    private readonly int width, height, glyphAtlasWidth;
    internal Rect CompassUv => SymbolUv(0);
    internal Rect NeedleUv => SymbolUv(1);

    internal SpleenFont(int width)
    {
        this.width = width;
        height = width * 2;
        glyphAtlasWidth = (width + 2) * Columns;
        var atlasWidth = glyphAtlasWidth + 2 * SymbolSize;
        var atlasHeight = (height + 2) * Rows;
        var pixels = new Color32[atlasWidth * atlasHeight];
        using var data = typeof(SpleenFont).Assembly.GetManifestResourceStream($"Spleen.{width}x{height}.atlas");
        for (var y = 0; y < atlasHeight; y++)
        for (var x = 0; x < glyphAtlasWidth; x++)
            pixels[y * atlasWidth + x] = Palette[data.ReadByte()];
        WriteSymbol(pixels, atlasWidth, 0, Compass);
        WriteSymbol(pixels, atlasWidth, 1, Needle);
        pixels[0] = new Color32(255, 255, 255, 255);
        Texture = new Texture2D(atlasWidth, atlasHeight, TextureFormat.RGBA32, false)
        {
            name = $"Spleen {width}×{height}",
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        Texture.SetPixels32(pixels);
        Texture.Apply(false, true);
    }

    internal void Draw(Rect area, string value, TextAnchor alignment, int scale, Action<Rect, Rect> draw = null)
    {
        var stride = width * scale;
        var textWidth = value.Length * stride;
        var x = Mathf.Round(alignment switch
        {
            TextAnchor.MiddleCenter => area.center.x - textWidth * 0.5f,
            TextAnchor.MiddleRight => area.xMax - textWidth,
            _ => area.x
        });
        var y = Mathf.Round(area.center.y - height * scale * 0.5f);
        var glyphWidth = (width + 2) * scale;
        var glyphHeight = (height + 2) * scale;
        if (draw == null)
            GUI.color = Color.white;
        foreach (var character in value)
        {
            if (character != ' ')
            {
                var index = GlyphIndex(char.ToUpperInvariant(character));
                var cellWidth = (width + 2f) / Texture.width;
                var uv = new Rect((index % Columns) * cellWidth, (Rows - 1 - index / Columns) / (float)Rows,
                    cellWidth, 1f / Rows);
                var rect = new Rect(x - scale, y - scale, glyphWidth, glyphHeight);
                if (draw == null)
                    GUI.DrawTextureWithTexCoords(rect, Texture, uv, true);
                else
                    draw(rect, uv);
            }
            x += stride;
        }
    }

    private Rect SymbolUv(int index) => new((glyphAtlasWidth + index * SymbolSize) / (float)Texture.width,
        0f, SymbolSize / (float)Texture.width, SymbolSize / (float)Texture.height);

    private void WriteSymbol(Color32[] pixels, int stride, int index, Func<float, float, bool> contains)
    {
        var start = glyphAtlasWidth + index * SymbolSize;
        for (var y = 0; y < SymbolSize; y++)
        for (var x = 0; x < SymbolSize; x++)
        {
            var coverage = 0;
            for (var sy = 0; sy < 2; sy++)
            for (var sx = 0; sx < 2; sx++)
                if (contains((2f * x + sx + 0.5f) / SymbolSize - 1f, (2f * y + sy + 0.5f) / SymbolSize - 1f))
                    coverage++;

            pixels[y * stride + start + x] = new Color32(255, 255, 255, (byte)(coverage * 255 / 4));
        }
    }

    private static bool Compass(float x, float y)
    {
        var radius = x * x + y * y;
        return radius >= 0.94f * 0.94f && radius <= 0.98f * 0.98f ||
            Mathf.Abs(x) < 0.025f && (y > 0.77f && y < 0.96f || y < -0.84f && y > -0.96f) ||
            Mathf.Abs(y) < 0.022f && Mathf.Abs(x) > 0.84f && Mathf.Abs(x) < 0.96f;
    }

    private static bool Needle(float x, float y)
    {
        var width = Mathf.Abs(x);
        if (y < -0.82f || y > 0.86f)
            return false;
        if (width <= 0.055f)
            return true;
        return y >= 0.33f && Mathf.Abs(width - (0.82f - y) * 0.56f) <= 0.058f;
    }

    private static int GlyphIndex(char character) => character switch
    {
        >= ' ' and <= '~' => character - ' ',
        '°' => 95,
        '·' => 96,
        '×' => 97,
        '—' => 98,
        _ => '?' - ' '
    };

    public void Dispose() => UnityEngine.Object.Destroy(Texture);
}
