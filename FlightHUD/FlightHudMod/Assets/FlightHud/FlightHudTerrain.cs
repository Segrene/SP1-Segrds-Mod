using System.Collections.Generic;
using UnityEngine;

public partial class FlightHud
{
    // 북쪽이 위인 지형 텍스처를 넉넉히 만들어 두고 카메라 대신 UV만 이동·회전한다.
    // 진행 중인 작업과 화면에 표시할 지도의 좌표를 분리해 갱신 중에도 이전 지도를 쓸 수 있다.
    sealed class TerrainChart
    {
        const int Rows = 32;
        readonly int N;
        readonly bool contours;
        const float Border = 1.85f;
        struct Tile
        {
            public TerrainData Data;
            public Vector3 Origin, Size;
        }

        readonly List<Tile> tiles = new List<Tile>();
        readonly float[,] samples;
        readonly float[] heights;
        readonly Color32[] pixels;
        public TerrainChart() : this(448) { }
        public TerrainChart(int size) : this(size, false) { }
        public TerrainChart(int size, bool contourLines)
        {
            contours = contourLines;
            N = size;
            samples = new float[Rows, N];
            heights = new float[N * N];
            pixels = new Color32[N * N];
        }
        public static readonly Color32 Ocean = new Color32(8, 29, 42, 235);
        public Texture2D Texture;
        public Vector2 Center;
        public float Span;
        Vector2 pending;
        float pendingSpan, pitch, nextCheck;
        int signature, row = -1;

        public bool Covers(Vector2 position, float radius)
        {
            Vector2 d = position - Center;
            return Texture != null && Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.y)) + radius * 1.415f < Span * 0.5f;
        }

        public void Tick(Vector2 player, float radius, Vector3 offset, float? localSea, float now)
        {
            float span = radius * (2f * Border);
            if (row >= 0 && (pendingSpan != span || (player - pending).sqrMagnitude > radius * radius))
                row = -1;
            if (row < 0)
            {
                bool moved = Texture == null || Span != span || (player - Center).sqrMagnitude > radius * radius * 0.0625f;
                if (!moved && now < nextCheck) return;
                nextCheck = now + 2f;
                tiles.Clear();
                int stamp = 0;
                foreach (var terrain in Terrain.activeTerrains)
                {
                    if (terrain == null || terrain.terrainData == null) continue;
                    TerrainData data = terrain.terrainData;
                    Vector3 origin = terrain.GetPosition(), size = data.size;
                    origin.x += offset.x;
                    origin.z += offset.z;
                    origin.y = localSea.HasValue ? origin.y - localSea.Value : 1f;
                    if (size.x <= 0f || size.z <= 0f || origin.x > player.x + span * 0.5f ||
                        origin.z > player.y + span * 0.5f || origin.x + size.x < player.x - span * 0.5f ||
                        origin.z + size.z < player.y - span * 0.5f) continue;
                    tiles.Add(new Tile { Data = data, Origin = origin, Size = size });
                    stamp ^= terrain.GetInstanceID() * 397 ^ data.GetInstanceID() ^ Mathf.RoundToInt(origin.y);
                }
                if (!moved && signature == stamp) return;
                signature = stamp;
                pending = player;
                pendingSpan = span;
                pitch = span / N;
                row = 0;
            }

            if (row < N) SampleRows(row);
            else ShadeRows(row - N);
            row += Rows;
            if (row < N * 2) return;
            if (Texture == null)
                Texture = new Texture2D(N, N, TextureFormat.RGBA32, false)
                {
                    name = "FlightHUD terrain", wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave
                };
            Texture.SetPixels32(pixels);
            Texture.Apply(false, false);
            Center = pending;
            Span = pendingSpan;
            row = -1;
            tiles.Clear();
        }

        void SampleRows(int first)
        {
            System.Array.Clear(heights, first * N, Rows * N);
            // 픽셀 중심과 수평면의 동쪽(+X)·북쪽(+Z) 좌표를 대응시킨다.
            Vector2 start = pending - Vector2.one * ((N - 1) * 0.5f * pitch);
            foreach (var tile in tiles)
            {
                if (tile.Data == null) continue;
                float x = tile.Origin.x - start.x, z = tile.Origin.z - start.y;
                int left = Mathf.Max(0, Mathf.CeilToInt(x / pitch));
                int bottom = Mathf.Max(first, Mathf.CeilToInt(z / pitch));
                int right = Mathf.Min(N - 1, Mathf.FloorToInt((x + tile.Size.x) / pitch));
                int top = Mathf.Min(first + Rows - 1, Mathf.FloorToInt((z + tile.Size.z) / pitch));
                if (right < left || top < bottom) continue;
                tile.Data.GetInterpolatedHeights(samples, 0, 0,
                    Mathf.Clamp01((left * pitch - x) / tile.Size.x), Mathf.Clamp01((bottom * pitch - z) / tile.Size.z),
                    right - left + 1, top - bottom + 1, pitch / tile.Size.x, pitch / tile.Size.z);
                for (int j = bottom; j <= top; j++)
                    for (int i = left; i <= right; i++)
                    {
                        int k = j * N + i;
                        heights[k] = Mathf.Max(heights[k], samples[j - bottom, i - left] + tile.Origin.y);
                    }
            }
        }

        void ShadeRows(int first)
        {
            for (int k = first * N; k < (first + Rows) * N; k++)
            {
                float h = heights[k];
                if (h <= 0.1f) { pixels[k] = Ocean; continue; }
                float west = k % N == 0 ? h : heights[k - 1];
                float east = k % N == N - 1 ? h : heights[k + 1];
                float south = k < N ? h : heights[k - N];
                float north = k >= N * (N - 1) ? h : heights[k + N];
                if (west <= 0.1f || east <= 0.1f || south <= 0.1f || north <= 0.1f)
                {
                    pixels[k] = new Color32(103, 201, 179, 250);
                    continue;
                }
                float light = Mathf.Clamp((east - west + south - north) / pitch * 13f, -21f, 27f);
                float hill = Mathf.Min(Mathf.Sqrt(h) * 1.7f, 82f);
                if (contours)
                {
                    // Draw the uphill edge of each interval only once. Use wider
                    // intervals when zoomed out to avoid a carpet of fine lines.
                    float interval = pitch < 40f ? 100f : pitch < 110f ? 200f : 500f;
                    float low = Mathf.Min(Mathf.Min(west, east), Mathf.Min(south, north));
                    bool ridge = h >= interval && (int)(h / interval) != (int)(low / interval);
                    float trace = ridge ? 22f : 0f;
                    pixels[k] = new Color32((byte)(27f + hill * 0.74f + light + trace * 0.6f),
                        (byte)(72f + hill * 0.74f + light + trace),
                        (byte)(64f + hill * 0.43f + light + trace * 0.82f), 255);
                    continue;
                }
                pixels[k] = new Color32((byte)(30f + light + hill), (byte)(78f + light + hill * 0.74f),
                    (byte)(77f + light + hill * 0.52f), 245);
            }
        }
    }
}
