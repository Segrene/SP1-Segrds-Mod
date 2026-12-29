// Angular rain scattering for the real eye and Tides' virtual reflected eye.
// The centres and widths are art-directed RGB approximations in degrees.
float4 _WWBow; // illuminated rain, camera height, cloud transmission map, linear

// Project a camera-relative point along the light ray to sea level.
// Each texel stores extinction and the height and depth of its casters.
float occlusionAt(float3 p)
{
    float altitude = p.y + _LightGrid.w;
    float2 offset = (p.xz - altitude * _Sun.xz / max(_Sun.y,0.065) - _LightGrid.xy) / _LightGrid.z;
    float edge = 1 - smoothstep(0.39,0.499,max(abs(offset.x),abs(offset.y)));
    float4 field = tex2Dlod(_WWLightField, float4(saturate(0.5 + offset),0,0));
    float2 layer = field.gb / max(field.r,0.001);
    float over = smoothstep(-1,1,(layer.x-altitude) / max(80,layer.y));
    float roof = 1 - smoothstep(_Deck.x,_Deck.y,p.y);
    return edge * (1 - (1 - field.r * over) * (1 - field.a * roof));
}

float3 rainBands(float radius, float3 centres, float width)
{
    float3 d = (radius-centres)/width;
    return exp2(-d*d);
}

void sunShower(inout float4 colour, float3 dir, float3 origin, float available)
{
    if (_WWBow.x <= 0.001 || available < 40) return;
    float cosine = -dot(dir,_Sun.xyz);
    // Outside the two arcs skip the inverse cosine and all light samples.
    if (cosine < 0.53 || cosine > 0.82) return;
    float radius = degrees(acos(cosine));
    float3 primary = rainBands(radius,float3(42.18,41.42,40.58),0.60);
    float3 outer = rainBands(radius,float3(50.60,51.94,53.33),0.95);
    float fringe = 0.10*exp2(-2.3*abs(radius-39.68));
    primary += float3(fringe*0.65,0,fringe);
    float3 bands = primary + 0.32*outer;
    float contrast = smoothstep(42.3,43.3,radius)*(1-smoothstep(49.3,50.6,radius));
    // The reflected eye is below the sea plane. Start integrating where the
    // ray emerges from water, not inside its virtual submerged segment.
    float height = _WWBow.y + origin.y;
    if (height < 0 && dir.y <= 0) return;
    float start = height < 0 ? -height/max(dir.y,0.0001) : 0;
    float depth = min(2600,available-start);
    if (depth < 40) return;
    float coverage = _WWBow.x * smoothstep(40,1050,depth);
    float3 mid = origin + dir*(start+depth*0.46);
    coverage *= 1-smoothstep(3000,7000,height+dir.y*(start+depth*0.46));
    float light = 0;
    [unroll] for (int sampleIndex=0; sampleIndex<3; sampleIndex++)
    {
        float3 p = origin+dir*(start+depth*(0.16+sampleIndex*0.34));
        float sky = _WWBow.z>0.5 ? 1-occlusionAt(p) : 1;
        light += sky*(1-worldSunShadow(p));
    }
    coverage *= light*(1.0/3.0);
    // Stable variation follows the same travelling noise as the rain field.
    float ripple = baseNoise((mid+_Travel.xyz)*0.00072);
    coverage *= 0.70 + 0.48*ripple;
    float opacity = saturate(coverage*(0.145*max(bands.r,max(bands.g,bands.b))+0.038*contrast));
    float3 spectrum = bands*lerp(0.30,0.25,_WWBow.w)*coverage;
    colour = colour*(1-opacity) + float4(spectrum,opacity);
}
