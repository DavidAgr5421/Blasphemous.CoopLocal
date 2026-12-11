using UnityEngine;

namespace Blasphemous.CoopLocal.MultiPlayer;

/// <summary>
/// Procedural, slightly blurred pixel-art forest used behind the skin preview of the online customization screen.
/// Low-res texture with point filtering: misty sky with a pale moon, three layers of dark pine / broadleaf silhouettes
/// (far ones fogged), a grassy foreground, then a 3x3 box blur. Deterministic and cached; no external assets.
/// </summary>
internal static class CoopForestBackdrop
{
    private const int W = 192, H = 128;
    private static Sprite cached;

    internal static Sprite Get()
    {
        if (cached != null) return cached;
        Texture2D tex = new Texture2D(W, H, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        tex.SetPixels32(BoxBlur(BoxBlur(Paint())));
        tex.Apply(false);
        cached = Sprite.Create(tex, new Rect(0, 0, W, H), new Vector2(0.5f, 0.5f), 100f);
        Object.DontDestroyOnLoad(tex);
        Object.DontDestroyOnLoad(cached);
        return cached;
    }

    private struct Layer
    {
        public int Ground, MinH, MaxH, MinW, MaxW, Trees;
        public Color32 Color;
        public float Fog;
    }

    private static Color32[] Paint()
    {
        Color32[] px = new Color32[W * H];
        System.Random rng = new System.Random(7177);

        // Sky: cold dark top fading into a dim warm haze at the horizon
        Color32 top = new Color32(12, 14, 22, 255);
        Color32 horizon = new Color32(62, 54, 58, 255);
        for (int y = 0; y < H; y++)
        {
            Color32 c = Color32.Lerp(horizon, top, Mathf.Pow(y / (float)(H - 1), 0.8f));
            for (int x = 0; x < W; x++) px[y * W + x] = c;
        }

        // Pale moon with a soft halo
        const int mx = 148, my = 98;
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                float d = Mathf.Sqrt((x - mx) * (x - mx) + (y - my) * (y - my));
                if (d < 8f) px[y * W + x] = new Color32(206, 196, 168, 255);
                else if (d < 22f) px[y * W + x] = Color32.Lerp(px[y * W + x], new Color32(110, 104, 96, 255), (22f - d) / 14f * 0.35f);
            }
        }

        Color32 fog = new Color32(70, 74, 72, 255);
        Layer[] layers =
        {
            new Layer { Ground = 52, MinH = 18, MaxH = 34, MinW = 4, MaxW = 8, Trees = 30, Color = new Color32(44, 56, 52, 255), Fog = 0.45f },
            new Layer { Ground = 34, MinH = 24, MaxH = 48, MinW = 6, MaxW = 11, Trees = 20, Color = new Color32(26, 38, 32, 255), Fog = 0.2f },
            new Layer { Ground = 16, MinH = 34, MaxH = 70, MinW = 8, MaxW = 15, Trees = 12, Color = new Color32(10, 16, 13, 255), Fog = 0f },
        };

        foreach (Layer layer in layers)
        {
            // Mist band right above the previous layers
            for (int y = layer.Ground; y < Mathf.Min(H, layer.Ground + 10); y++)
                for (int x = 0; x < W; x++)
                    px[y * W + x] = Color32.Lerp(px[y * W + x], fog, 0.25f * (1f - (y - layer.Ground) / 10f));

            // Skyline of the layer: rolling ground plus tree silhouettes
            int[] sky = new int[W];
            float phase = (float)rng.NextDouble() * 6.28f;
            for (int x = 0; x < W; x++) sky[x] = layer.Ground + (int)(Mathf.Sin(x * 0.045f + phase) * 3f);

            for (int t = 0; t < layer.Trees; t++)
            {
                int cx = rng.Next(-8, W + 8);
                int h = rng.Next(layer.MinH, layer.MaxH + 1);
                int hw = rng.Next(layer.MinW, layer.MaxW + 1);
                bool pine = rng.NextDouble() < 0.7;
                int baseY = layer.Ground;
                for (int x = cx - hw; x <= cx + hw; x++)
                {
                    if (x < 0 || x >= W) continue;
                    int dx = Mathf.Abs(x - cx);
                    int topY;
                    if (pine)
                    {
                        // Stepped conifer: narrows linearly, with a jagged branch edge
                        topY = baseY + (int)(h * (1f - dx / (float)(hw + 1)));
                        if ((dx + t) % 3 == 0) topY -= 2;
                    }
                    else
                    {
                        // Broadleaf: round crown on a trunk
                        int r = hw;
                        int cy = baseY + h - r;
                        topY = dx <= r ? cy + (int)Mathf.Sqrt(r * r - dx * dx) : baseY;
                        if (dx <= 1) topY = Mathf.Max(topY, baseY + h / 2);
                    }
                    if (topY > sky[x]) sky[x] = Mathf.Min(topY, H - 1);
                }
                // Trunk below the crown (pines show it at the bottom only)
                for (int x = cx; x <= cx + (hw > 9 ? 1 : 0); x++)
                    if (x >= 0 && x < W) sky[x] = Mathf.Max(sky[x], baseY + h / 4);
            }

            Color32 layerColor = Color32.Lerp(layer.Color, fog, layer.Fog);
            for (int x = 0; x < W; x++)
            {
                for (int y = 0; y < sky[x] && y < H; y++)
                {
                    int n = rng.Next(-3, 4);
                    // Faint moonlight on the upper edge of each silhouette
                    int rim = (sky[x] - y) <= 1 ? 10 : 0;
                    px[y * W + x] = new Color32(Clamp(layerColor.r + n + rim / 2), Clamp(layerColor.g + n + rim), Clamp(layerColor.b + n + rim / 2), 255);
                }
            }
        }

        // Grassy foreground with tufts
        for (int x = 0; x < W; x++)
        {
            int tuft = 6 + rng.Next(0, 4) + ((x % 7 == 0) ? 3 : 0);
            for (int y = 0; y < tuft; y++)
            {
                int n = rng.Next(-3, 4);
                px[y * W + x] = y < 4 ? new Color32(Clamp(14 + n), Clamp(20 + n), Clamp(12 + n), 255) : new Color32(Clamp(30 + n), Clamp(46 + n), Clamp(26 + n), 255);
            }
        }

        // Vignette
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                float dx = (x - W * 0.5f) / (W * 0.5f), dy = (y - H * 0.5f) / (H * 0.5f);
                float v = Mathf.Clamp01(1f - 0.45f * (dx * dx + dy * dy));
                Color32 c = px[y * W + x];
                px[y * W + x] = new Color32((byte)(c.r * v), (byte)(c.g * v), (byte)(c.b * v), 255);
            }
        }
        return px;
    }

    private static byte Clamp(int v) { return (byte)(v < 0 ? 0 : (v > 255 ? 255 : v)); }

    private static Color32[] BoxBlur(Color32[] src)
    {
        Color32[] dst = new Color32[src.Length];
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                int r = 0, g = 0, b = 0, n = 0;
                for (int oy = -1; oy <= 1; oy++)
                {
                    int yy = y + oy;
                    if (yy < 0 || yy >= H) continue;
                    for (int ox = -1; ox <= 1; ox++)
                    {
                        int xx = x + ox;
                        if (xx < 0 || xx >= W) continue;
                        Color32 c = src[yy * W + xx];
                        r += c.r; g += c.g; b += c.b; n++;
                    }
                }
                dst[y * W + x] = new Color32((byte)(r / n), (byte)(g / n), (byte)(b / n), 255);
            }
        }
        return dst;
    }
}
