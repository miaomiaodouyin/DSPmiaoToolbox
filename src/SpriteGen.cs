// ---------------------------------------------------------------------------
// SpriteGen.cs —— 程序生成的筛选按钮图标（漏斗，64px，4x 超采样抗锯齿）
// ---------------------------------------------------------------------------
using System.Collections.Generic;
using UnityEngine;

namespace DSPBlueprintOffset
{
    internal static class SpriteGen
    {
        private static Sprite _funnel;

        /// <summary>白色漏斗图标（着色交给 Image.color）。</summary>
        internal static Sprite FunnelSprite()
        {
            if (_funnel != null) return _funnel;

            const int S = 64;                 // 输出尺寸
            const int SS = 4;                 // 超采样倍数
            int N = S * SS;

            Texture2D tex = new Texture2D(S, S, TextureFormat.RGBA32, false);
            tex.name = "FD_Funnel";

            // 漏斗多边形（输出坐标系，y 向下，左上原点）：
            //   口沿 (9,12)-(55,12)，收口到 (38,33)-(26,33)，柄 (38,33)-(38,52)-(26,52)-(26,33)
            // 转成以左下为原点、y 向上的多边形用于点包含测试
            Vector2[] poly = new Vector2[]
            {
                new Vector2(9f,  12f),
                new Vector2(55f, 12f),
                new Vector2(38f, 33f),
                new Vector2(38f, 52f),
                new Vector2(26f, 52f),
                new Vector2(26f, 33f),
            };

            Color32[] px = new Color32[N * N];
            for (int y = 0; y < N; y++)
            {
                for (int x = 0; x < N; x++)
                {
                    // 输出坐标（y 向下）→ 多边形坐标（y 向上）
                    float ox = (x + 0.5f) / (float)SS;
                    float oy = S - (y + 0.5f) / (float)SS;
                    int hits = 0;
                    // 2x2 细分抖动，进一步平滑边缘
                    for (int sy = 0; sy < 2; sy++)
                        for (int sx = 0; sx < 2; sx++)
                        {
                            float fx = ox + (sx - 0.5f) * 0.45f;
                            float fy = oy + (sy - 0.5f) * 0.45f;
                            if (PointInPoly(fx, fy, poly)) hits++;
                        }
                    byte a = (byte)Mathf.RoundToInt(255f * hits / 4f);
                    px[y * N + x] = new Color32(255, 255, 255, a);
                }
            }

            // 降采样到 S x S
            Color32[] outPx = new Color32[S * S];
            for (int y = 0; y < S; y++)
            {
                for (int x = 0; x < S; x++)
                {
                    int r = 0, g = 0, b = 0, a = 0;
                    for (int sy = 0; sy < SS; sy++)
                        for (int sx = 0; sx < SS; sx++)
                        {
                            Color32 c = px[(y * SS + sy) * N + (x * SS + sx)];
                            r += c.r; g += c.g; b += c.b; a += c.a;
                        }
                    int cnt = SS * SS;
                    outPx[y * S + x] = new Color32((byte)(r / cnt), (byte)(g / cnt), (byte)(b / cnt), (byte)(a / cnt));
                }
            }

            tex.SetPixels32(outPx);
            tex.Apply(false, true);
            _funnel = Sprite.Create(tex, new Rect(0f, 0f, S, S), new Vector2(0.5f, 0.5f), 100f);
            _funnel.name = "FD_Funnel";
            return _funnel;
        }

        private static bool PointInPoly(float px, float py, Vector2[] poly)
        {
            bool inside = false;
            int j = poly.Length - 1;
            for (int i = 0; i < poly.Length; j = i++)
            {
                Vector2 a = poly[i], b = poly[j];
                if ((a.y > py) != (b.y > py))
                {
                    float t = (py - a.y) / (b.y - a.y);
                    float cx = a.x + t * (b.x - a.x);
                    if (px < cx) inside = !inside;
                }
            }
            return inside;
        }
    }
}
