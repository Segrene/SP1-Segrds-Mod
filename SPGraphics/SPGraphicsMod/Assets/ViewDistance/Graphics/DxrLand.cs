using System.Collections.Generic;
using UnityEngine;

// Unity Terrain has no MeshRenderer. Cache heightfield tiles in source-local
// coordinates so that atlas motion only changes their instance transforms.
internal sealed partial class DxrTerrain
{
    const int LandCells=128, MaxLandTiles=36; // <= 1,179,648 of MaxTriangles
    struct LandRequest
    {
        public Terrain source;
        public int x,z,step;
        public float distance;
    }
    sealed class LandTile
    {
        public LandRequest key;
        public TerrainData data;
        public Vector3 size;
        public int resolution,triangles,minHeight;
        public Mesh mesh;
        public MeshRenderer proxy;
        public Material layers;
        public bool used,stale;
    }
    readonly List<LandRequest> landQueue=new List<LandRequest>();
    readonly List<LandTile> land=new List<LandTile>();
    struct WatchedLand
    {
        public Terrain source;
        public TerrainData data;
        public bool visible;
        public Vector3 position,size;
        public int resolution;
    }
    readonly List<Terrain> activeLand=new List<Terrain>();
    readonly Dictionary<Terrain,WatchedLand> watchedLand=new Dictionary<Terrain,WatchedLand>();
    struct LandGrid
    {
        public WatchedLand region;
        public int step,count;
    }
    readonly List<LandGrid> landGrids=new List<LandGrid>();
    float watchExtent;
    int landInstances;

    static bool Visible(Terrain source,Camera camera)
    {
        return source.drawHeightmap && (camera.cullingMask & (1<<source.gameObject.layer))!=0;
    }

    // Heightmap callbacks don't cover visibility, data replacement or unload.
    // Poll once per world update, not per tile or eye. Also watch hidden tiles
    // so restoring them works while the six-second simulation clock is paused.
    static bool InAtlas(Terrain source,Vector3 centre,float extent,out Vector3 p,out TerrainData data)
    {
        data=null;
        p=Vector3.zero;
        if(!source || !source.isActiveAndEnabled)return false;
        data=source.terrainData;
        if(!data || data.heightmapResolution<2)return false;
        p=source.GetPosition()-centre;
        var size=data.size;
        return p.x<=extent && p.x+size.x>=-extent && p.z<=extent && p.z+size.z>=-extent;
    }

    internal bool LandInvalid(Camera camera,Vector3 localCentre)
    {
        Terrain.GetActiveTerrains(activeLand);
        int count=0;
        foreach(var source in activeLand)
        {
            if(!InAtlas(source,localCentre,watchExtent,out var position,out var data))continue;
            count++;
            if(!watchedLand.TryGetValue(source,out var item) || data!=item.data ||
               item.visible!=Visible(source,camera) || item.size!=data.size ||
               item.resolution!=data.heightmapResolution ||
               (position-item.position).sqrMagnitude>.01f)return true;
        }
        return count!=watchedLand.Count;
    }

    internal void WatchLand(Vector3 centre,float extent,Camera cam)
    {
        watchExtent=extent;
        Terrain.GetActiveTerrains(activeLand);
        watchedLand.Clear();
        foreach(var source in activeLand)
        {
            if(!InAtlas(source,centre,extent,out var p,out var data))continue;
            watchedLand[source]=new WatchedLand{source=source,data=data,size=data.size,position=p,
                resolution=data.heightmapResolution,visible=Visible(source,cam)};
        }
        if(watchedLand.Count>0 && !listening)
        {
            TerrainCallbacks.heightmapChanged+=LandChanged;
            TerrainCallbacks.textureChanged+=TextureChanged;
            listening=true;
        }
    }

    bool listening;

    void LandChanged(Terrain source,RectInt region,bool synced)
    {
        if(!source || !watchedLand.TryGetValue(source,out var item))return;
        if(item.visible)Dirty=true;
        foreach(var tile in land)
            if(tile.key.source==source)
            {
                int span=LandCells*tile.key.step;
                // Both tiles own samples along a shared edge.
                if(new RectInt(tile.key.x,tile.key.z,span+1,span+1).Overlaps(region))
                    tile.stale=Dirty=true;
            }
    }

    void TextureChanged(Terrain source,string texture,RectInt region,bool synced)
    {
        if(texture==TerrainData.HolesTextureName)LandChanged(source,region,synced);
    }

    void ReleaseLand()
    {
        if(listening)
        {
            TerrainCallbacks.heightmapChanged-=LandChanged;
            TerrainCallbacks.textureChanged-=TextureChanged;
            listening=false;
        }
        // Geometry owns the proxy objects, but only these meshes are ours.
        foreach(var tile in land)
        {
            if(tile.mesh)TerrainLighting.ReleaseResource(tile.mesh);
            if(tile.layers)TerrainLighting.ReleaseResource(tile.layers);
        }
        Retired+=landInstances;
        landInstances=0;
        activeLand.Clear();
        watchedLand.Clear();
        landGrids.Clear();
        watchExtent=0;
        land.Clear();
        landQueue.Clear();
    }

    // Land has no paint or emission maps. Reuse those five texture bindings
    // for one control map and up to four diffuse layers on photo queries.
    static readonly string[] LayerMaps={"_WTPartMetallic","_WTAlbedo","_WTMetal","_WTGlow"};
    static void BindLand(Material target,TerrainData data)
    {
        target.SetVector("_PTLand",Vector4.zero);
        if(!data || data.alphamapTextureCount!=1 || data.size.x<=0 || data.size.z<=0)return;
        var layers=data.terrainLayers;
        var control=data.GetAlphamapTexture(0);
        if(!control || layers.Length<1 || layers.Length>4)return;
        target.SetTexture("_WTPartColour",control);
        for(int i=0;i<layers.Length;i++)
        {
            var l=layers[i];
            if(!l || !l.diffuseTexture || l.tileSize.x<=0 || l.tileSize.y<=0)return;
            var s=l.tileSize;
            var o=l.tileOffset;
            target.SetTexture(LayerMaps[i],l.diffuseTexture);
            target.SetVector("_PTLayer"+i,new Vector4(1/s.x,1/s.y,o.x/s.x,o.y/s.y));
        }
        target.SetVector("_PTLand",new Vector4(1/data.size.x,1/data.size.z,1f/control.width,1f/control.height));
    }

    static Mesh LandMesh(TerrainData data,int x0,int z0,int step,int minHeight)
    {
        int cells=Mathf.Min(LandCells*step,data.heightmapResolution-1);
        int side=cells/step+1;
        var h=data.GetHeights(x0,z0,cells+1,cells+1);
        var scale=data.heightmapScale;
        float floor=minHeight/scale.y;
        if(minHeight>0)
        {
            bool dry=false;
            for(int v=0;v<=cells && !dry;v+=step)
            for(int u=0;u<=cells;u+=step)
                if(h[v,u]>=floor){dry=true;break;}
            if(!dry)return null;
        }
        var solid=data.GetHoles(x0,z0,cells,cells);
        var vertices=new Vector3[side*side];
        var indices=new List<int>((side-1)*(side-1)*6);
        for(int z=0;z<side;z++)
        for(int x=0;x<side;x++)
        {
            int i=z*side+x, u=x*step, v=z*step;
            vertices[i]=new Vector3((x0+u)*scale.x,h[v,u]*scale.y,(z0+v)*scale.z);
            if(x==side-1 || z==side-1)continue;
            // GI and mirrors reject submerged hits. Keep the entire shoreline
            // cell whenever any corner reaches the receiver band.
            if(h[v,u]<floor && h[v+step,u]<floor && h[v,u+step]<floor && h[v+step,u+step]<floor)continue;
            // Never seal a tunnel when reducing a dense heightmap.
            bool fill=true;
            for(int j=v;j<v+step && fill;j++)
            for(int k=u;k<u+step;k++)
                if(!solid[j,k]){fill=false;break;}
            if(!fill)continue;
            // Match Terrain.SampleHeight's (0,0) to (1,1) diagonal.
            indices.Add(i); indices.Add(i+side); indices.Add(i+side+1);
            indices.Add(i); indices.Add(i+side+1); indices.Add(i+1);
        }
        if(indices.Count==0)return null;
        // TerrainHit derives its geometric normal directly from the positions.
        var mesh=new Mesh { name="SPGraphics DXR terrain", hideFlags=HideFlags.HideAndDontSave };
        mesh.vertices=vertices;
        mesh.SetTriangles(indices,0);
        return mesh;
    }

    // Sample the same vertices as LandMesh into one reusable array only
    // when a grid would exceed the instance budget. This is a density hint,
    // never a culling test. All tile requests still reach the exact mesher.
    float[,] heightProbe;
    int probesLeft;
    bool MayContainLand(WatchedLand area,int x,int z,int step,int span)
    {
        int floor=Mathf.RoundToInt(-area.position.y)-5;
        foreach(var tile in land)
        {
            if(!tile.stale && tile.key.source==area.source && tile.data==area.data &&
                tile.size==area.size && tile.resolution==area.resolution && tile.minHeight==floor &&
                tile.key.x==x && tile.key.z==z && tile.key.step==step)return tile.mesh;
        }
        if(floor<=0 || probesLeft<=0)return true;
        probesLeft--;
        if(heightProbe==null)heightProbe=new float[LandCells+1,LandCells+1];
        float scale=1f/(area.resolution-1);
        int count=span/step+1;
        area.data.GetInterpolatedHeights(heightProbe,0,0,x*scale,z*scale,count,count,step*scale,step*scale);
        for(int row=0;row<count;row++)
        for(int col=0;col<count;col++)
            if(heightProbe[row,col]>=floor-.01f)return true;
        return false;
    }

    int Tiles(WatchedLand area,int step,float extent,Vector3 eye,bool emit,bool estimate=false)
    {
        var p=area.position;
        var size=area.size;
        int n=area.resolution-1;
        int span=Mathf.Min(n,LandCells*step),count=0;
        var tileSize=new Vector3(size.x*span/n,size.y,size.z*span/n);
        var box=new Bounds(Vector3.zero,tileSize);
        for(int z=0;z<n;z+=span)
        for(int x=0;x<n;x+=span)
        {
            var b=p+new Vector3(size.x*x/n,0,size.z*z/n);
            if(b.x>extent || b.x+tileSize.x< -extent || b.z>extent || b.z+tileSize.z< -extent)continue;
            if(!estimate || MayContainLand(area,x,z,step,span))count++;
            if(!emit)continue;
            box.center=b+tileSize*.5f;
            landQueue.Add(new LandRequest{source=area.source,x=x,z=z,step=step,distance=box.SqrDistance(eye)});
        }
        return count;
    }

    void SyncLand(Vector3 centre,float extent,Camera cam)
    {
        landQueue.Clear();
        WatchLand(centre,extent,cam);
        landGrids.Clear();
        var eye=cam.transform.position-centre;
        int total=0;
        foreach(var area in watchedLand.Values)
        {
            if(!area.visible || area.position.y+area.size.y< -6)continue;
            int step=1;
            while(step<4 && step*Mathf.Max(area.size.x,area.size.z)/(area.resolution-1)<extent/360f)step*=2;
            int count=Tiles(area,step,extent,eye,false);
            landGrids.Add(new LandGrid{region=area,step=step,count=count});
            total+=count;
        }
        if(total>MaxLandTiles)
        {
            // Bound the extra work on exceptionally large modded maps.
            probesLeft=96;
            total=0;
            for(int i=0;i<landGrids.Count;i++)
            {
                var grid=landGrids[i];
                grid.count=Tiles(grid.region,grid.step,extent,eye,false,true);
                landGrids[i]=grid;
                total+=grid.count;
            }
        }
        // Reduce the densest grid first, keeping one sampling interval across
        // each Terrain's internal seams. Cap the size of a single CPU read.
        while(total>MaxLandTiles)
        {
            int best=-1,largest=1;
            for(int i=0;i<landGrids.Count;i++)
            {
                var grid=landGrids[i];
                if(grid.step<8 && grid.count>largest){best=i;largest=grid.count;}
            }
            if(best<0)break;
            var coarse=landGrids[best];
            coarse.step*=2;
            coarse.count=Tiles(coarse.region,coarse.step,extent,eye,false,true);
            landGrids[best]=coarse;
            total+=coarse.count-largest;
        }
        foreach(var grid in landGrids)Tiles(grid.region,grid.step,extent,eye,true);
        landGrids.Clear();
        landQueue.Sort((a,b)=>a.distance.CompareTo(b.distance));
        landInstances=0;
        foreach(var tile in land)tile.used=false;
        for(int i=0;i<landQueue.Count && landInstances<MaxLandTiles;i++)
        {
            var q=landQueue[i];
            var data=q.source.terrainData;
            Vector3 pos=q.source.GetPosition()-centre;
            int minHeight=Mathf.RoundToInt(-pos.y)-5;
            LandTile current=null;
            foreach(var tile in land)
                if(!tile.stale && tile.minHeight==minHeight && tile.key.source==q.source && tile.key.x==q.x && tile.key.z==q.z &&
                    tile.key.step==q.step && tile.data==data && tile.size==data.size && tile.resolution==data.heightmapResolution)
                { current=tile; break; }
            if(current==null)
            {
                current=new LandTile{key=q,data=data,size=data.size,resolution=data.heightmapResolution,minHeight=minHeight};
                land.Add(current);
                current.mesh=LandMesh(data,q.x,q.z,q.step,minHeight);
                if(current.mesh)
                {
                    if(sceneGeometry==null)sceneGeometry=new Geometry(hit);
                    current.layers=new Material(hit){hideFlags=HideFlags.HideAndDontSave};
                    current.proxy=sceneGeometry.Add(current.mesh,pos,Quaternion.identity,Vector3.one,
                        surfaces:new[]{current.layers});
                    current.triangles=(int)(current.mesh.GetIndexCount(0)/3);
                    Created++;
                }
            }
            else if(current.proxy)
            {
                if(current.proxy.transform.position!=pos)
                {
                    current.proxy.transform.position=pos;
                    sceneGeometry.scene.UpdateInstanceTransform(current.proxy);
                }
                Reused++;
            }
            current.used=true;
            if(current.proxy)landInstances++;
            Triangles+=current.triangles;
        }
        for(int i=land.Count-1;i>=0;i--)
        {
            var tile=land[i];
            if(tile.used)continue;
            if(tile.proxy)
            {
                sceneGeometry.scene.RemoveInstance(tile.proxy);
                TerrainLighting.ReleaseResource(tile.proxy.gameObject);
                Retired++;
            }
            if(tile.mesh)TerrainLighting.ReleaseResource(tile.mesh);
            if(tile.layers)TerrainLighting.ReleaseResource(tile.layers);
            land.RemoveAt(i);
        }
        landQueue.Clear();
    }
}
