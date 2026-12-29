using UnityEngine;

// Azimuth lists for the volume shader. A ray only visits cells that can
// intersect its bearing. Coordinates are in the same drifting frame as Tile().
public sealed class CloudHorizon
{
    public const int Sectors = 96, Capacity = 96;
    const int Width = 1 + 2 * Capacity;
    const float Margin = 256f;
    readonly int[] counts = new int[Sectors];
    readonly Color[] entries = new Color[Width * Sectors];
    Texture2D table;
    internal Texture2D Table { get { return table; } }
    Vector3 anchor;
    int preset, count;
    float radius, bottom, top, range;
    public int Candidates { get; private set; }
    public int MaxSector { get; private set; }
    public int Rebuilds { get; private set; }

    public bool Sync(Material material, StormCellField field, WutheringWindsConfig cfg, Vector3 eye, float clip)
    {
        float limit = Mathf.Min(clip, cfg.CloudRangeKm*1000f);
        if (!cfg.DistantClouds || !cfg.Clouds3DEnabled || limit <= 6500 || field.DetailEnd <= 0 ||
            !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
        {
            // The compute queue copies these uniforms even before the first
            // horizon table has been generated. Avoid undefined material reads.
            material.SetVector("_HorizonEye",Vector4.zero);
            material.SetVector("_HorizonShape",Vector4.zero);
            material.SetVector("_HorizonLayer",Vector4.zero);
            material.SetVector("_HorizonLOD",Vector4.zero);
            return false;
        }
        Vector3 relative = eye - field.CloudTravel;
        relative.y = 0;
        if (!table || (relative-anchor).sqrMagnitude > Margin*Margin || count != cfg.CloudCellCount ||
            preset != cfg.Preset || radius != cfg.CloudRadiusM || bottom != cfg.CloudBaseAltM ||
            top != cfg.CloudTopAltM || range != cfg.CloudRangeKm)
        {
            anchor = relative;
            Rebuild(cfg);
        }
        Vector3 offset = relative-anchor;
        Vector3 player = field.PlayerCenter-eye;
        material.SetTexture("_HorizonTable",table);
        material.SetVector("_HorizonEye",new Vector4(offset.x,offset.z,eye.y,limit));
        material.SetVector("_HorizonLOD",new Vector4(player.x,player.z,field.DetailEnd,1f));
        material.SetVector("_HorizonLayer",new Vector4(Mathf.Max(0,bottom-900),top+1200,0,0));
        material.SetVector("_HorizonShape",new Vector4(1f/Width,1f/Sectors,Sectors,Capacity));
        return true;
    }

    void Rebuild(WutheringWindsConfig cfg)
    {
        count = cfg.CloudCellCount;
        radius = cfg.CloudRadiusM;
        bottom = cfg.CloudBaseAltM;
        top = cfg.CloudTopAltM;
        range = cfg.CloudRangeKm;
        preset = cfg.Preset;
        Candidates = MaxSector = 0;
        Rebuilds++;
        System.Array.Clear(counts,0,counts.Length);
        float pitch = StormCellField.TileSize(count);
        float limit = range*1000f + Margin;
        int ix = Mathf.FloorToInt(anchor.x/pitch), iz = Mathf.FloorToInt(anchor.z/pitch);
        int half = Mathf.CeilToInt(limit/pitch)+1;
        for (int z=iz-half; z<=iz+half; z++)
        for (int x=ix-half; x<=ix+half; x++)
        {
            StormCell c = StormCellField.Tile(x,z,pitch,cfg);
            Vector3 d = c.AbsCenter-anchor;
            float r2 = d.x*d.x + d.z*d.z;
            if (r2 > limit*limit) continue;
            Candidates++;
            float dist = Mathf.Sqrt(r2);
            // Cover both eyes, the entire displacement until the next rebuild
            // and the 1.33 density envelope, including the wrap across north.
            float reach = c.Radius*1.16f + Margin + 2f;
            float sector = (Mathf.Atan2(d.x,d.z)/(2*Mathf.PI)+0.5f)*Sectors;
            float spread = Mathf.Asin(Mathf.Min(1f,reach/Mathf.Max(1f,dist))) * (Sectors/(2*Mathf.PI));
            int lo = dist<=reach ? 0 : Mathf.FloorToInt(sector-spread);
            int hi = dist<=reach ? Sectors-1 : Mathf.FloorToInt(sector+spread);
            var centre = new Color(d.x,c.AbsCenter.y,d.z,1f/c.Radius);
            var shape = new Color(2f/(c.TopAlt-c.BaseAlt),(c.Seed & 65535)/65536f,r2,0f);
            for (int j=lo; j<=hi; j++) Insert((j+Sectors)%Sectors,centre,shape);
        }
        for (int i=0;i<Sectors;i++)
        {
            MaxSector = Mathf.Max(MaxSector,counts[i]);
            entries[i*Width] = new Color(counts[i],0,0,0);
        }
        if (!table)
            table = new Texture2D(Width,Sectors,TextureFormat.RGBAFloat,false,true)
            {
                name="WW Horizon", hideFlags=HideFlags.HideAndDontSave,
                filterMode=FilterMode.Point, wrapMode=TextureWrapMode.Clamp
            };
        table.SetPixels(entries);
        table.Apply(false,false);
    }

    // Keep the nearest cells first for early opacity termination.
    void Insert(int sector, Color centre, Color shape)
    {
        int start = sector*Width+1, n = counts[sector];
        if (n==Capacity && entries[start+2*n-1].b <= shape.b) return;
        int idx = start + 2*Mathf.Min(n,Capacity-1);
        while (idx>start && entries[idx-1].b > shape.b)
        {
            entries[idx]=entries[idx-2];
            entries[idx+1]=entries[idx-1];
            idx-=2;
        }
        entries[idx]=centre;
        entries[idx+1]=shape;
        counts[sector]=Mathf.Min(n+1,Capacity);
    }

    public void Dispose()
    {
        if (table)
        {
            if (Application.isPlaying) Object.Destroy(table);
            else Object.DestroyImmediate(table);
        }
        table=null;
    }
}
