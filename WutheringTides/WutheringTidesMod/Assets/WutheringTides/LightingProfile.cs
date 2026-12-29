using UnityEngine;

// SPGraphics and the self-contained Tides fallback compile this same contract.
// CLR identity differs between .spmod assemblies. Only Unity objects and value
// types cross the delegate boundary. The packet is allocated once per client.
public class LightingProfile
{
    public const int QualityFast = 0;
    public const int QualityBalanced = 1;
    public const int QualityHigh = 2;
    public const int QualityUltra = 3;
    public int Quality = QualityBalanced;
    public float ReflectionStrength = 100f;    // 0..150 %
    public int RayQuality;
    public bool PreferDXR = true;
    public bool RayReflections = true, LiveGI = true, SecondBounce = true;
    public bool WorldSun = true;
    public bool SharpReflections = true, MaterialGI = true;
    public float SurfaceRange = 55f;
    public float RayBounce = 100f;
    public float RayOcclusion = 65f;
    public float RaySun = 70f;
    public float RayRange = 1200f;

    internal void Write(Vector4[] p)
    {
        p[0]=new Vector4(Quality,RayQuality,RayRange,SurfaceRange);
        p[1]=new Vector4(RayBounce,RayOcclusion,RaySun,ReflectionStrength);
        p[2]=new Vector4(PreferDXR?1:0,RayReflections?1:0,LiveGI?1:0,SecondBounce?1:0);
        p[3]=new Vector4(WorldSun?1:0,SharpReflections?1:0,MaterialGI?1:0,0);
    }

    internal void Read(Vector4[] p)
    {
        Quality=(int)p[0].x; RayQuality=(int)p[0].y; RayRange=p[0].z; SurfaceRange=p[0].w;
        RayBounce=p[1].x; RayOcclusion=p[1].y; RaySun=p[1].z; ReflectionStrength=p[1].w;
        PreferDXR=p[2].x>0; RayReflections=p[2].y>0; LiveGI=p[2].z>0; SecondBounce=p[2].w>0;
        WorldSun=p[3].x>0; SharpReflections=p[3].y>0; MaterialGI=p[3].z>0;
    }
}

public struct LightingSun
{
    public Vector3 SunDirection;
    public float Daylight, SunVisibility;
}
