using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Per-submesh hit materials share the source textures. No readback, material
// instantiation on source renderers or scanning in the frame dispatch.
internal sealed partial class DxrTerrain
{
    sealed partial class Geometry
    {
        sealed class Binding
        {
            public Material hit;
            public bool used, initialized, uv, cutout, detailed, vertex, palette, beaconGlow;
            public string shader;
            public bool hasGlow,keywordGlow,srgbGlow,srgbTint,gammaMetal,shared,affectsStatic;
            public bool probeOcclusion;
            public float structureRole;
            public ulong revision;
            public Material source;
            public Transform terminal;
            public SurfaceValues values;
            public Vector4 receiver;
        }

        struct SurfaceValues
        {
            public Vector4 tint, emission, uv, flags, clip, finish, anchor;
            public float gloss;
            public int projection;
            public uint colourRevision, glowRevision, metalRevision;
            public Texture map, metal, glow;

            public bool Matches(SurfaceValues b)
            {
                return tint.Equals(b.tint) && emission.Equals(b.emission) && uv.Equals(b.uv) &&
                    flags.Equals(b.flags) && clip.Equals(b.clip) && gloss==b.gloss &&
                    finish.Equals(b.finish) && anchor.Equals(b.anchor) && projection==b.projection &&
                    colourRevision==b.colourRevision && glowRevision==b.glowRevision && metalRevision==b.metalRevision &&
                    ReferenceEquals(map,b.map) && ReferenceEquals(metal,b.metal) && ReferenceEquals(glow,b.glow);
            }
        }
        readonly Dictionary<long,Binding> bindings=new Dictionary<long,Binding>();
        readonly List<long> unused=new List<long>();
        readonly List<Material> sourceSlots=new List<Material>(4);
        readonly List<Material> hitSlots=new List<Material>(4);
        // Static local rows are immutable for the lifetime of a material.
        // A pack change detaches the old scene before the next collection.
        static readonly string[] Projection={
            "_RunwayBounds","_RunwayEdge","_RunwayTaxi","_RunwayLanes","_RunwayEdgeTint","_RunwayTaxiTint"
        };

        public static bool PaintedVertices(Material source)
        {
            string shader=source.shader.name;
            return shader=="SimplePlanes/Vertex Colored" ||
                (shader=="SPGraphics/Structure" && source.GetFloat("_Vertices")>0.5f);
        }

        readonly MaterialPropertyBlock perObject=new MaterialPropertyBlock();
        readonly MaterialPropertyBlock perSlot=new MaterialPropertyBlock();

        static float Scalar(Material source,MaterialPropertyBlock block,string name)
        {
            return block!=null && block.HasFloat(name) ? block.GetFloat(name) : source.GetFloat(name);
        }

        static Vector4 Parameter(Material source,MaterialPropertyBlock block,string name)
        {
            return block!=null && block.HasVector(name) ? block.GetVector(name) : source.GetVector(name);
        }

        static Texture Map(Material source,MaterialPropertyBlock block,string name)
        {
            var t=block!=null && block.HasTexture(name) ? block.GetTexture(name) : source.GetTexture(name);
            return t && t.dimension==TextureDimension.Tex2D ? t : null;
        }

        static bool IsColour(Shader shader,string property)
        {
            if(property==null || QualitySettings.activeColorSpace!=ColorSpace.Linear)return false;
            int i=shader.FindPropertyIndex(property);
            return i>=0 && shader.GetPropertyType(i)==ShaderPropertyType.Color &&
                (shader.GetPropertyFlags(i)&ShaderPropertyFlags.HDR)==0;
        }

        // Material colours follow their ShaderLab declaration. A property
        // block already holds the shader vector, even for SetVector overrides.
        static Color ReadColour(Material source,MaterialPropertyBlock block,string name,bool srgb)
        {
            if(block!=null && block.HasVector(name))return block.GetVector(name);
            var c=source.GetColor(name);
            return srgb ? c.linear : c;
        }

        static Color EncodeTint(Color c)
        {
            // The ray payload uses 7 bits per channel and a 2.2 transfer.
            if(QualitySettings.activeColorSpace==ColorSpace.Linear)
            {
                c.r=Mathf.Pow(Mathf.Max(0,c.r),1f/2.2f);
                c.g=Mathf.Pow(Mathf.Max(0,c.g),1f/2.2f);
                c.b=Mathf.Pow(Mathf.Max(0,c.b),1f/2.2f);
            }
            return c;
        }

        static uint Tint(Material mat,MaterialPropertyBlock block)
        {
            string name=mat.HasProperty("_BaseColor") ? "_BaseColor" : mat.HasProperty("_Color") ? "_Color" : null;
            Color c=name!=null ? ReadColour(mat,block,name,IsColour(mat.shader,name)) : Color.gray;
            if(mat.HasProperty("_EmissionColor") && mat.IsKeywordEnabled("_EMISSION"))
                c+=ReadColour(mat,block,"_EmissionColor",IsColour(mat.shader,"_EmissionColor"));
            return PackTint(EncodeTint(c));
        }

        public uint FirstTint(Renderer renderer,List<Material> slots,uint mask)
        {
            bool overrides=renderer.HasPropertyBlock();
            if(overrides)renderer.GetPropertyBlock(perObject);
            for(int i=0;i<slots.Count && i<32;i++)
                if((mask&(1u<<i))!=0)return Tint(slots[i],overrides ? Properties(renderer,i) : null);
            return 0;
        }

        Material Surface(Material source, bool uv, bool colors, bool detailed, Renderer renderer, int slot, bool overrides, bool cutout, bool beacon)
        {
            if (!source || !source.shader || source.renderQueue>2500) return material;
            string shaderName=source.shader.name;
            // Paint can change on one renderer or slot independently of the
            // two atlas textures. Share its binding only while unmodified.
            bool palette=uv && !cutout && (shaderName=="SimplePlanes/Part - Standard" || shaderName=="SPGraphics/Paint") &&
                source.HasProperty("_MetallicGlossMap") && source.HasProperty("_MainTex");
            bool beaconGlow=beacon && shaderName=="Unlit/Color" && source.HasProperty("_Color");
            if(!detailed && !cutout && !palette && !beaconGlow)return material;
            bool hasGlow=source.HasProperty("_EmissionColor");
            // These coatings can toggle vertex paint through a property block.
            bool airport=shaderName=="SPGraphics/Airfield";
            bool vertex=colors && (airport || shaderName=="SPGraphics/Structure" || PaintedVertices(source) ||
                                  shaderName=="WorldWonders/Coast" || shaderName=="WorldWonders/Needle" ||
                                  shaderName=="WorldWonders/Garden");
            string tint=source.HasProperty("_BaseColor") ? "_BaseColor" : source.HasProperty("_Color") ? "_Color" : null;
            string albedo=source.HasProperty("_BaseMap") ? "_BaseMap" : source.HasProperty("_MainTex") ? "_MainTex" : null;
            if (!cutout && !vertex && !hasGlow && tint==null && (!uv || albedo==null)) return material;
            // Keep common scenery shared. A renderer that acquires its own
            // block gets a private target and keeps it across block clears.
            long instanceKey=(1L<<40) | ((long)(uint)renderer.GetInstanceID()<<5) | (uint)slot;
            bool unique=beaconGlow || airport || overrides || shaderName=="Standard" || cutout || hasGlow || bindings.ContainsKey(instanceKey);
            long key=unique ? instanceKey : ((long)(uint)source.GetInstanceID()<<2) | (vertex ? 2L : 0L) | (uv ? 1L : 0L);
            Binding b;
            if (!bindings.TryGetValue(key,out b))
            {
                b=new Binding { hit=new Material(material) { hideFlags=HideFlags.HideAndDontSave } };
                bindings.Add(key,b);
            }
            Track(slot,b);
            if (b.used) return b.hit;
            b.terminal=airport ? renderer.transform : null;
            b.shared=!unique;
            b.used=true;
            b.shader=shaderName;
            b.source=source;
            b.hasGlow=hasGlow;
            b.keywordGlow=hasGlow && (shaderName=="Standard" || source.shader.keywordSpace.FindKeyword("_EMISSION").isValid);
            b.srgbGlow=hasGlow && IsColour(source.shader,"_EmissionColor");
            b.srgbTint=IsColour(source.shader,tint);
            // [Gamma] scalar conversion applies to the material default.
            // Property blocks and metal textures already hold shader values.
            int mi=source.shader.FindPropertyIndex("_Metallic");
            b.gammaMetal=mi>=0 && QualitySettings.activeColorSpace==ColorSpace.Linear &&
                (source.shader.GetPropertyFlags(mi)&ShaderPropertyFlags.Gamma)!=0;
            b.palette=palette;
            b.beaconGlow=beaconGlow;
            b.uv=uv;
            b.vertex=vertex;
            b.detailed=detailed;
            b.cutout=cutout;
            Apply(b,overrides ? Properties(renderer,slot) : null,vertex);
            return b.hit;
        }

        MaterialPropertyBlock Properties(Renderer renderer,int slot)
        {
            renderer.GetPropertyBlock(perSlot,slot);
            // A nonempty per-slot block replaces the entire renderer block.
            var props=perSlot.isEmpty ? perObject : perSlot;
            return props.isEmpty ? null : props;
        }

        static bool Apply(Binding b, MaterialPropertyBlock props, bool vertex)
        {
            var source=b.source;
            string shaderName=b.shader;
            bool standard=shaderName=="Standard", cutout=b.cutout, uv=b.uv;
            // A block can change ForwardBase's probe without changing any
            // ray-hit material value. Refresh eligibility before Matches.
            if(standard)
            {
                var occlusion=props!=null && props.HasTexture("_OcclusionMap") ?
                    props.GetTexture("_OcclusionMap") : source.GetTexture("_OcclusionMap");
                b.probeOcclusion=occlusion && occlusion!=Texture2D.whiteTexture &&
                    Scalar(source,props,"_OcclusionStrength")!=0;
            }
            string tint=source.HasProperty("_BaseColor") ? "_BaseColor" : source.HasProperty("_Color") ? "_Color" : null;
            string albedo=source.HasProperty("_BaseMap") ? "_BaseMap" : source.HasProperty("_MainTex") ? "_MainTex" : null;
            bool airport=shaderName=="SPGraphics/Airfield", structure=shaderName=="SPGraphics/Structure";
            float kind=airport ? Scalar(source,props,"_Finish") : 0;
            if(airport)vertex&=kind>=.5f && kind<1.5f;
            if(structure)vertex&=Scalar(source,props,"_Vertices")>.5f;
            // WorldWonders terrain uses painted vertices plus procedural detail.
            // Its apron and grain masks are not base-color textures.
            Texture map=(uv || cutout) && !vertex && albedo!=null ? Map(source,props,albedo) : null;
            var scale=(uv || cutout) && albedo!=null ? source.GetTextureScale(albedo) : Vector2.one;
            var offset=(uv || cutout) && albedo!=null ? source.GetTextureOffset(albedo) : Vector2.zero;
            string transform=albedo=="_BaseMap" ? "_BaseMap_ST" : "_MainTex_ST";
            if(props!=null && props.HasVector(transform))
            {
                var st=props.GetVector(transform);
                scale=new Vector2(st.x,st.y);
                offset=new Vector2(st.z,st.w);
            }
            if(b.palette)
            {
                var finish=Map(source,props,"_MetallicGlossMap");
                // Live palettes may change size after the paint was bound.
                if(map && finish)
                {
                    bool enhanced=shaderName=="SPGraphics/Paint";
                    var paint=new SurfaceValues {
                        map=map, metal=finish, colourRevision=map.updateCount, metalRevision=finish.updateCount,
                        tint=enhanced ? ReadColour(source,props,"_Color",b.srgbTint) : Color.white,
                        uv=new Vector4(scale.x,scale.y,offset.x,offset.y),
                        anchor=enhanced ? Parameter(source,props,"_PaintGloss") : Vector4.zero,
                        flags=new Vector4(enhanced ? -2 : -1,0,0,0)
                    };
                    if(b.initialized && b.values.Matches(paint))return false;
                    b.initialized=true;
                    b.values=paint;
                    b.hit.SetVector("_WTBaseTint",paint.tint);
                    b.hit.SetVector("_WTUV",paint.uv);
                    b.hit.SetVector("_WTAnchor",paint.anchor);
                    b.hit.SetVector("_WTMaterial",paint.flags);
                    b.hit.SetTexture("_WTPartColour",map);
                    b.hit.SetTexture("_WTPartMetallic",finish);
                    return true;
                }
            }
            Texture metal=uv && source.HasProperty("_MetallicGlossMap") &&
                source.IsKeywordEnabled("_METALLICGLOSSMAP") ? Map(source,props,"_MetallicGlossMap") : null;
            float metallic=source.HasProperty("_Metallic") ? Mathf.Clamp01(Scalar(source,props,"_Metallic")) : 0;
            if(b.gammaMetal && !metal && (props==null || !props.HasFloat("_Metallic")))
                metallic=Mathf.GammaToLinearSpace(metallic);
            var emission=b.hasGlow && (!b.keywordGlow || source.IsKeywordEnabled("_EMISSION"))
                ? ReadColour(source,props,"_EmissionColor",b.srgbGlow) : Color.black;
            Color color=tint!=null ? ReadColour(source,props,tint,b.srgbTint)
                : b.hasGlow && !vertex && albedo==null ? Color.black : Color.white;
            if(b.beaconGlow)
            {
                // The stock Unlit/Color cap already displays its final colour.
                // A black albedo keeps sunlight out of secondary-ray radiance.
                emission=color;
                color=Color.black;
            }
            Texture glow=uv && source.HasProperty("_EmissionMap") && emission.maxColorComponent>0
                ? Map(source,props,"_EmissionMap") : null;

            float smooth=source.HasProperty("_Smoothness")?Scalar(source,props,"_Smoothness"):
                         source.HasProperty("_Glossiness")?Scalar(source,props,"_Glossiness"):0.32f;
            bool alphaSmooth=standard && source.IsKeywordEnabled("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A");
            bool alphaGloss=alphaSmooth && uv;

            if(standard && (metal || alphaGloss))smooth=Scalar(source,props,"_GlossMapScale");
            else if(metal)smooth=1;
            Vector4 coating=Vector4.zero,anchor=Vector4.zero;
            if(structure || airport)
            {
                // In both raster shaders the vertex colour replaces tinted albedo.
                if(vertex)color=Color.white;
                // Only some roles need a coating payload, but all of them
                // determine the raster shader's indirect specular limit.
                b.structureRole=structure ? Scalar(source,props,"_Role") : 0;
                int role=Mathf.Clamp(Mathf.RoundToInt(b.structureRole),0,10);
                if(airport)
                {
                    if(kind<.5f || kind>=1.5f)
                    {
                        role=kind<.5f ? 11 : 12;
                        if(role==12)
                        {
                            color=Parameter(source,props,"_GlassTint");
                            map=null;
                        }
                        Vector3 datum=props!=null && props.HasVector("_Anchor") ?
                            props.GetVector("_Anchor") : source.GetVector("_Anchor");
                        // The acceleration structure is camera-relative.
                        anchor=b.terminal.position-datum;
                    }
                }
                else
                {
                    var neutral=Parameter(source,props,"_FinishValues");
                    smooth=neutral.y;
                    metallic=neutral.z;
                    // The deck blend uses the interpolated object-space normal
                    // and the paint at the hit. Leave the source tint intact.
                    if(role==5)
                    {
                        coating=new Vector4(role,neutral.x,neutral.y,neutral.z);
                        anchor=Parameter(source,props,"_DeckValues");
                    }
                    else
                    {
                        color.r*=neutral.x;color.g*=neutral.x;color.b*=neutral.x;
                    }
                }
                if(role==1 || role==4 || role==7 || role==10 || role==11 || role==12)
                {
                    float power=Scalar(source,props,role==10?"_BayPower":"_Night");
                    // Avoid invalidating the static field for sub-byte changes at dusk.
                    coating=new Vector4(role,Mathf.Round(Mathf.Max(0,power)*255)/255,0,0);
                }
            }
            var values=new SurfaceValues
            {
                projection=airport && kind<.5f ? source.GetInstanceID() : 0,
                tint=color, emission=emission, finish=coating, anchor=anchor, uv=new Vector4(scale.x,scale.y,offset.x,offset.y),
                gloss=Mathf.Clamp01(smooth), map=map, metal=metal, glow=glow,
                colourRevision=map ? map.updateCount : 0, glowRevision=glow ? glow.updateCount : 0,
                metalRevision=metal ? metal.updateCount : 0,
                clip=new Vector4(cutout ? Scalar(source,props,"_Cutoff") : -1,
                    cutout && !alphaSmooth && map ? (uv ? 1 : 2) : 0,0,0),
                // A palette binding reserves the instance ID for motion.
                // If a map was cleared, write a real tint even in simple mode.
                flags=b.detailed || b.palette || b.beaconGlow ? new Vector4(vertex ? 2 : 1,alphaGloss ? 2 : uv && map ? 1 : 0,
                    metal ? -1 : metallic,glow ? 1 : 0) : Vector4.zero
            };
            if(b.initialized && b.values.Matches(values))return false;
            b.initialized=true;
            if(values.projection!=0 && b.values.projection!=values.projection)
                foreach(var key in Projection)b.hit.SetVector(key,source.GetVector(key));
            b.values=values;
            b.hit.SetVector("_WTBaseTint",EncodeTint(values.tint));
            b.hit.SetVector("_WTClip",values.clip);
            b.hit.SetFloat("_WTGloss",values.gloss);
            b.hit.SetVector("_WTCoating",values.finish);
            b.hit.SetVector("_WTAnchor",values.anchor);
            b.hit.SetVector("_WTEmission",values.emission);
            b.hit.SetVector("_WTMaterial",values.flags);
            b.hit.SetVector("_WTUV",values.uv);
            b.hit.SetTexture("_WTAlbedo",map ? map : Texture2D.whiteTexture);
            b.hit.SetTexture("_WTMetal",metal ? metal : Texture2D.blackTexture);
            b.hit.SetTexture("_WTGlow",glow ? glow : Texture2D.whiteTexture);
            return true;
        }

        public Material[] Surfaces(Renderer renderer,MeshFilter filter,Mesh mesh,Material[] previous,uint opaqueMask,uint cutouts,bool detailed,bool mobile,bool deforming,bool beacon,Material[] originalPaint=null)
        {
            if(originalPaint==null)renderer.GetSharedMaterials(sourceSlots);
            else {sourceSlots.Clear();sourceSlots.AddRange(originalPaint);}
            Observe(renderer,filter,mesh,sourceSlots,mobile,deforming,false);
            bool uv=mesh.HasVertexAttribute(VertexAttribute.TexCoord0);
            bool colors=mesh.HasVertexAttribute(VertexAttribute.Color);
            bool overrides=renderer.HasPropertyBlock();
            if(overrides)renderer.GetPropertyBlock(perObject);
            hitSlots.Clear();
            bool custom=false, same=previous!=null && previous.Length==mesh.subMeshCount;
            for (int i=0;i<mesh.subMeshCount;i++)
            {
                var m=(opaqueMask&(1u<<i))!=0 && i<sourceSlots.Count
                    ? Surface(sourceSlots[i],uv,colors,detailed,renderer,i,overrides,(cutouts&(1u<<i))!=0,beacon) : material;
                hitSlots.Add(m);
                custom|=m!=material;
                if (same && previous[i]!=m) same=false;
            }
            sourceSlots.Clear();
            return !custom ? null : same ? previous : hitSlots.ToArray();
        }

        public bool FullyBound(Material[] slots,uint opaqueMask)
        {
            if(slots==null)return false;
            for(int i=0;i<slots.Length;i++)
                if((opaqueMask&(1u<<i))!=0 && slots[i]==material)return false;
            return true;
        }

        public void TrimBindings()
        {
            unused.Clear();
            foreach (var pair in bindings)
            {
                if (!pair.Value.used) unused.Add(pair.Key);
                pair.Value.used=false;
            }
            foreach (long key in unused)
            {
                TerrainLighting.ReleaseResource(bindings[key].hit);
                bindings.Remove(key);
            }
        }
    }
}
