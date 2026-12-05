using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 波形のグラフ。枠・0 の線・目安の横線（定格・最大、± 両方）と、データの折れ線を画像（テクスチャ）に描いて RawImage で出す。
/// データは古い順に並んだリングバッファ（start から count 個）。縦は ±yMax、横は data.Length 点で全幅（右端が一番新しい）
/// </summary>
public class MotorLoadGraph : MonoBehaviour
{
    public float[] data;
    /// <summary>各点の横の位置（0〜1。null なら点の番号で等間隔）</summary>
    public float[] xs;
    public int start;
    public int count;
    public float yMax = 1f;
    /// <summary>縦を ±yMax ではなく rangeMin〜rangeMax で描く（位置の波形など、0 が真ん中でない物）</summary>
    public bool useRange;
    public float rangeMin;
    public float rangeMax = 1f;
    public Color32 lineColor = new Color32(26, 204, 255, 255);
    public Color32 frameColor = new Color32(255, 255, 255, 90);

    /// <summary>目安の横線（値と色。±両方に引く）</summary>
    public readonly List<(float value, Color32 color)> references = new();

    private RawImage image;
    private Texture2D texture;
    private Color32[] pixels;
    private int width;
    private int height;

    private void Awake()
    {
        image = gameObject.AddComponent<RawImage>();
        image.raycastTarget = false;
        image.color = Color.white;
    }

    private void OnDestroy()
    {
        if (texture != null)
        {
            Destroy(texture);
        }
    }

    /// <summary>
    /// 今のデータで描き直す
    /// </summary>
    public void Redraw()
    {
        var rect = ((RectTransform)transform).rect;
        var w = Mathf.Max(2, Mathf.RoundToInt(rect.width));
        var h = Mathf.Max(2, Mathf.RoundToInt(rect.height));
        if ((texture == null) || (w != width) || (h != height))
        {
            if (texture != null)
            {
                Destroy(texture);
            }
            width = w;
            height = h;
            texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            pixels = new Color32[width * height];
            image.texture = texture;
        }
        System.Array.Clear(pixels, 0, pixels.Length);

        // 枠と 0 の線
        var top = height - 1;
        var mid = height / 2;
        HLine(0, frameColor);
        HLine(top, frameColor);
        HLine(mid, frameColor);
        VLine(0, frameColor);
        VLine(width - 1, frameColor);
        var scale = (yMax > 0f) ? (height - 1) * 0.5f / yMax : 0f;
        var span = rangeMax - rangeMin;
        // 値 → 縦の画素（±yMax は真ん中が 0、範囲指定は下が rangeMin）
        // 値が NaN・無限大の時や範囲の設定がおかしい時も、画素は必ず枠の中にする（枠の外の大きな座標で線を引くと終わらない）
        int Y(float v)
        {
            if (float.IsNaN(v))
            {
                v = 0f;
            }
            var y = useRange
                ? (Mathf.Clamp(v, rangeMin, rangeMax) - rangeMin) / ((span > 0f) ? span : 1f) * (height - 1)
                : mid + Mathf.Clamp(v, -yMax, yMax) * scale;
            return float.IsNaN(y) ? mid : Mathf.Clamp(Mathf.RoundToInt(y), 0, height - 1);
        }
        foreach (var (value, color) in references)
        {
            if (useRange || float.IsNaN(value) || (value <= 0f) || (value > yMax))
            {
                continue;
            }
            HLine(Mathf.RoundToInt(mid + value * scale), color);
            HLine(Mathf.RoundToInt(mid - value * scale), color);
        }

        // 折れ線
        if ((data != null) && (data.Length >= 2) && (count >= 2))
        {
            var dx = (width - 1f) / (data.Length - 1);
            var x0 = (data.Length - count) * dx;
            var px = 0;
            var py = 0;
            for (var i = 0; i < count; i++)
            {
                var k = (start + i) % data.Length;
                var v = data[k];
                var x = ((xs != null) && (k < xs.Length) && !float.IsNaN(xs[k])) ? Mathf.RoundToInt(Mathf.Clamp01(xs[k]) * (width - 1)) : Mathf.RoundToInt(x0 + i * dx);
                x = Mathf.Clamp(x, 0, width - 1);
                var y = Y(v);
                if (i > 0)
                {
                    Line(px, py, x, y, lineColor);
                    // 少し太く（縦に 1 画素足す）
                    Line(px, py + 1, x, y + 1, lineColor);
                }
                px = x;
                py = y;
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply(false);
    }

    private void Set(int x, int y, Color32 c)
    {
        if ((x >= 0) && (x < width) && (y >= 0) && (y < height))
        {
            pixels[y * width + x] = c;
        }
    }

    private void HLine(int y, Color32 c)
    {
        if ((y < 0) || (y >= height))
        {
            return;
        }
        for (var x = 0; x < width; x++)
        {
            pixels[y * width + x] = c;
        }
    }

    private void VLine(int x, Color32 c)
    {
        for (var y = 0; y < height; y++)
        {
            Set(x, y, c);
        }
    }

    /// <summary>直線（Bresenham）</summary>
    private void Line(int x0, int y0, int x1, int y1, Color32 c)
    {
        var dx = Mathf.Abs(x1 - x0);
        var dy = -Mathf.Abs(y1 - y0);
        var sx = (x0 < x1) ? 1 : -1;
        var sy = (y0 < y1) ? 1 : -1;
        var err = dx + dy;
        while (true)
        {
            Set(x0, y0, c);
            if ((x0 == x1) && (y0 == y1))
            {
                break;
            }
            var e2 = 2 * err;
            if (e2 >= dy)
            {
                err += dy;
                x0 += sx;
            }
            if (e2 <= dx)
            {
                err += dx;
                y0 += sy;
            }
        }
    }
}
