// Sector table in wind-relative metres. Both the eye and the mirrored eye
// use the same ellipsoids, seed and opacity hand-off as the near volume.
#if defined(WW_COMPUTE)
Texture2D<float4> _HorizonTable;
SamplerState sampler_HorizonTable;
float4 horizonRead(float4 uv) { return _HorizonTable.SampleLevel(sampler_HorizonTable,uv.xy,0); }
#else
sampler2D _HorizonTable;
float4 horizonRead(float4 uv) { return tex2Dlod(_HorizonTable,uv); }
#endif
float4 _HorizonShape, _HorizonEye, _HorizonLOD, _HorizonLayer;

float4 distantCells(float3 dir, float3 eyeOff, float start, float limit, float phase, out float depth)
{
    depth = 0;
    if (_HorizonLOD.w < 0.5) return 0;
    // A detached camera outside the simulated field has no matching local
    // immersion or weather. Restrict that camera to the horizon band.
    start = max(start,12000*smoothstep(6400,18000,length(_HorizonLOD.xy)));
    limit = min(limit,_HorizonEye.w);
    float y = _HorizonEye.z + eyeOff.y;
    if (limit <= start || max(y+dir.y*start,y+dir.y*limit) < _HorizonLayer.x ||
        min(y+dir.y*start,y+dir.y*limit) > _HorizonLayer.y) return 0;

    float angle = frac(atan2(dir.x,dir.z)*0.159154943 + 0.5);
    float row = (floor(angle*_HorizonShape.z)+0.5)*_HorizonShape.y;
    float stride = _HorizonShape.x;
    int count = (int)horizonRead(float4(0.5*stride,row,0,0)).r;
    float4 sum = 0;
    [loop] for (int j=0;j<count;j++)
    {
        float4 cell = horizonRead(float4((1.5+2*j)*stride,row,0,0));
        cell.xz -= _HorizonEye.xy;
        cell.y -= _HorizonEye.z;
        float playerDist = length(cell.xz-_HorizonLOD.xy);
        float weight = smoothstep(0.65,1,playerDist/_HorizonLOD.z);
        float distanceM = length(cell.xz);
        weight *= 1-smoothstep(0.68,1,distanceM/_HorizonEye.w);
        if (weight < 0.001) continue;
        float2 shape = horizonRead(float4((2.5+2*j)*stride,row,0,0)).xy;
        float3 invR = float3(cell.w,shape.x,cell.w);
        float3 o = (eyeOff-cell.xyz)*invR;
        float3 v = dir*invR;
        float a = dot(v,v), b = dot(o,v);
        float det = b*b - a*(dot(o,o)-1.33);
        if (det <= 0) continue;
        float chord = sqrt(det);
        float enter = max(start,(-b-chord)/a), leave = min(limit,(-b+chord)/a);
        if (enter >= leave) continue;

        // Preserve lit front faces through the hand-off. A single shadow
        // lookup per occupied sample replaces the near volume's sun march.
        float3 scale = billowScale(cell.w,shape.x);
        float coarse = smoothstep(5600,14000,distanceM);
        float opacity = 0, illumination = 0;
        float3 sunStep = _Sun.xyz*invR*(0.23/cell.w);
        #if defined(WW_ULTRA)
        const int steps = 10;
        #else
        const int steps = 7;
        #endif
        float stepM = (leave-enter)/steps;
        [loop] for (int k=0;k<steps;k++)
        {
            float3 p = o + v*(enter+(k+0.5)*stepM);
            float3 q = p*scale + shape.y;
            float macro = baseNoise(q);
            float billow = baseNoise(q.zxy*3.27+macro*0.18);
            float noise = macro*0.58 + billow*0.42;
            float d = saturate((0.78-dot(p,p)+(noise-0.5)*1.95)*4.6);
            if (coarse < 1) d = lerp(cellDensity(p,q),d,coarse);
            if (d<0.001) continue;
            float3 lit = p+sunStep;
            float blocker = baseNoise(lit*scale+shape.y);
            float shade = saturate((0.78-dot(lit,lit)+(blocker-0.5)*1.35)*3.5);
            float h = saturate(0.5*p.y+0.5);
            float direct = exp2(-3.8*(shade*0.86+0.31*(1-h)));
            float da = (1-opacity)*(1-exp2(-d*stepM*cell.w*7.8));
            illumination += da*saturate(h*0.25+(0.78+phase)*direct+0.17*(billow-0.5));
            opacity += da;
            if (opacity>0.99) break;
        }
        float3 light = lerp(_Shade.rgb,_Light.rgb,illumination/max(0.001,opacity));
        float haze = 1-exp2(-0.000066*distanceM);
        light = lerp(light,_Light.rgb*float3(0.68,0.8,0.93),haze*0.76);
        // Cross-fade optical depth near the aircraft, radiance at the far edge.
        float alpha = (1-sum.a)*(1-pow(max(0.0001,1-opacity),smoothstep(0.65,1,playerDist/_HorizonLOD.z)))
                      * (1-smoothstep(0.68,1,distanceM/_HorizonEye.w));
        sum += alpha*float4(light,1);
        depth += alpha*min(14500,(enter+leave)*0.5);
        if (sum.a>0.985) break;
    }
    return sum;
}
