// Identical light transport for the visible and reflected sky. The reflected
// eye uses all casters, a fixed midpoint sample and no in-camera whiteout.
void scatter(inout float4 result, inout float cloudDepth, float optical, float height, float occlusion,
             float sunPhase, float glow, float distanceM, float3 relative)
{
    float alpha = 1 - exp2(-optical);
    float direct = exp2(-max(0,occlusion) * 4.0);
    float3 light = lerp(_Shade.rgb, _Light.rgb, 0.25 * height + 0.68 * direct);
    light += _Light.rgb * (direct * (0.13 + sunPhase)) + glow * float3(0.67,0.8,1);
    #if defined(WW_ULTRA)
    cloudDepth += (1 - result.a) * alpha * min(14500,distanceM);
    float secondary = exp2(-max(0,occlusion) * 1.45);
    if (_WWOptics.x > 0)
    {
        // Finite-order approximation. Successive scattering events have
        // shorter effective light paths and progressively lose directionality.
        // Weight the trapped fraction only, leaving a clear sun-facing edge
        // and the separate lightning source free of repeated emission.
        float tau = max(0,occlusion)*4;
        float3 diffuse = exp2(-tau*float3(0.46,0.22,0.11));
        float3 energy = float3(0.34,0.16,0.075);
        float3 phase = 1 + sunPhase*float3(1.32,0.50,0.15);
        float fill = (1-direct)*dot(energy,phase*diffuse);
        float3 sky = lerp(_Shade.rgb,_Light.rgb,0.45+height*0.48);
        light += sky*fill + _Light.rgb*(0.46*sunPhase*secondary);
        // Diffuse land / sea return falls off into the cloud. Only the
        // nearby lower surface sees a significant pool of light at night.
        float under = _WWBelow.w * (1-direct) * exp2(-4.8*height);
        float3 delta=(relative-_WWBelow.xyz)*float3(.002,.00065,.002);
        float3 bounce=_Light.rgb*float3(.115,.14,.145)*_WWReturn.w;
        light += under*(bounce+_WWReturn.rgb/(1+dot(delta,delta)));
    }
    else light += _Light.rgb * (0.19 * (secondary - direct) + sunPhase * secondary * 0.46);
    // Sunlit edges of thin cloud can see the disk even when the
    // local sky dome and the body of the storm are almost black.
    light *= lerp(float3(1,1,1),float3(0.58,0.86,1.18),_GapLight.w*(1-direct));
    light += _GapLight.rgb * (_GapLight.w * (direct*direct + 0.038 * secondary) *
             sunPhase * (0.45 + 22.0 * sunPhase));
    #endif
    float haze = 1 - exp2(-distanceM * 0.000066);
    light = lerp(light, _Light.rgb * float3(0.68,0.8,0.93), haze * 0.76);
    result += (1 - result.a) * alpha * float4(light,1);
}

void deck(inout float4 result, inout float cloudDepth, float3 dir, float3 eyeOff, float limit, float phase, float jitter)
{
    if (_Deck.z < 0.002 || result.a > 0.985) return;
    // Slab boundaries are camera relative, in metres.
    float2 slab = _Deck.xy - eyeOff.y;
    float dy = abs(dir.y) < 0.0001 ? 0.0001 : dir.y;
    float2 hit = slab / dy;
    float start = max(0, min(hit.x,hit.y));
    float end = min(limit, max(hit.x,hit.y));
    if (end <= start) return;
    float thickness = _Deck.y - _Deck.x;
    float stepM = min((end - start) / _Steps, max(180, thickness * 0.13));
    float3 sun = _Sun.xyz;
    [loop] for (int k = 0; k < _Steps; k++)
    {
        float t = start + (k + jitter) * stepM;
        if (t >= end || result.a > 0.987) break;
        float3 p = dir * t;
        float h = saturate((p.y - slab.x) / thickness);
        float3 uv = (p + eyeOff + _Travel.xyz) * float3(0.000167,0.00024,0.000167);
        float d = deckDensity(uv, h);
        if (d < 0.005) continue;
        #if defined(WW_ULTRA)
        // Light samples cover a broader footprint than the eye ray.
        // Only the eye and the shared shadow map need fine erosion.
        float3 delta = sun * thickness * float3(0.000167,0.00024,0.000167);
        float2 levels = h + sun.y * float2(0.055,0.20);
        float2 macro = float2(baseNoise(uv + delta * 0.055),baseNoise(uv + delta * 0.20));
        float2 density = saturate((min(levels*3.8,(1-levels)*2.1) + (macro-0.5)*1.35
            - lerp(0.95,0.52,saturate(_Deck.z*0.74))) * 3);
        float shadow = 0.31 * (1-h) + dot(density,float2(0.35,0.48));
        #else
        float3 toward = uv + sun * 0.032;
        float shade = (baseNoise(toward) * 0.56 + baseNoise(toward.zxy * 3.27 + 0.09) * 0.44 - 0.50);
        float shadow = saturate((1 - h) * 1.26 + shade * 1.24 - 0.16);
        #endif
        scatter(result,cloudDepth,d * stepM * _Deck.z * 13.0 / thickness, h, shadow, phase, _Deck.w, t, p+eyeOff);
    }
}

void cells(inout float4 result, inout float cloudDepth, float3 dir, float3 eyeOff, float startM, float cellLimit, float phase, float jitter)
{
    // Cull each ellipsoid analytically before any 3D texture reads.
    [loop] for (int j = 0; j < _Count; j++)
    {
        if (result.a > 0.985) break;
        float4 cell = _Cells[j], shape = _Shape[j];
        float3 invR = float3(cell.w, shape.x, cell.w);
        float3 o = (eyeOff - cell.xyz) * invR;
        float3 v = dir * invR;
        float a = dot(v,v), b = dot(o,v);
        float det = b*b - a * (dot(o,o) - 1.33);
        if (det <= 0) continue;
        float halfChord = sqrt(det);
        float begin = max(startM, (-b - halfChord) / a);
        float end = min(cellLimit, (-b + halfChord) / a);
        if (end <= begin) continue;
        float glow = 0;
        if (shape.w > 0.001)
        {
            // Scattering peaks along the current bolt direction, with a soft halo.
            float3 toBolt = cell.xyz - eyeOff + _Flashes[j].xyz;
            float aim = saturate(dot(dir,toBolt) * rsqrt(max(1,dot(toBolt,toBolt))));
            glow = shape.w * (0.12 + 0.38 * pow(aim,4) + 0.72 * pow(aim,24));
        }
        int steps = _Steps >> 1;
        float stepM = (end - begin) / steps;
        // Keep billows close to world proportions in tall convection.
        float3 scale = billowScale(cell.w, shape.x);
        [loop] for (int i = 0; i < steps; i++)
        {
            if (result.a > 0.985) break;
            float t = begin + (i + jitter) * stepM;
            float3 p = o + v * t;
            float3 q = p * scale + shape.y;
            float h = saturate(p.y * 0.5 + 0.5);
            float d = cellDensity(p,q) * shape.z;
            if (d < 0.003) continue;
            #if defined(WW_ULTRA)
            float3 lightStep = _Sun.xyz * invR / cell.w;
            float3 a1 = p + lightStep * 0.09, a2 = p + lightStep * 0.36;
            float2 blockers = float2(baseNoise(a1*scale+shape.y),baseNoise(a2*scale+shape.y));
            float2 density = saturate((0.78 - float2(dot(a1,a1),dot(a2,a2)) + (blockers-0.5)*1.3)*3.5);
            float blocker = blockers.x;
            float shadow = shape.z * dot(density,float2(0.40,0.57));
            // Resolve fine sun-facing edges only near the disk.
            if (_GapLight.w > 0.05 && phase > 0.15)
            {
                float fine = cellDensity(a1,a1*scale+shape.y);
                shadow = lerp(shadow,shape.z*(0.62*fine+0.36*density.y),
                              smoothstep(0.15,0.30,phase));
            }
            #else
            float3 lit = p + _Sun.xyz * 0.19;
            float3 toward = q + _Sun.xyz * scale * 0.18;
            float blocker = baseNoise(toward) * 0.65 + baseNoise(toward.zxy * 3.27 + 0.09) * 0.35;
            float shadow = saturate(0.74 - dot(lit,lit) + (blocker - 0.5) * 1.8);
            #endif
            float emission = glow;
            if (_Darkness > 0.001 || glow > 0.001)
            {
                float billow = baseNoise(q.zxy * 5.6 + blocker * 0.3);
                shadow *= 1 - _Darkness * saturate(billow * 2.40 - 0.64);
                emission *= 0.24 + billow * 1.28;
            }
            scatter(result,cloudDepth,d * stepM * cell.w * 7.8,h,shadow + 0.31 * (1-h),phase,emission,t,dir*t+eyeOff);
        }
    }
}

void banks(inout float4 result, inout float cloudDepth, float3 dir, float3 eyeOff, float startM, float limit, float phase)
{
    if (result.a > 0.985 || _Veil >= 1) return;
    float depth;
    float4 farClouds = distantCells(dir,eyeOff,startM,limit,phase,depth);
    float transmission = (1-result.a)*(1-_Veil);
    result += transmission*farClouds;
    cloudDepth += transmission*depth;
}

void integrateClouds(inout float4 result, inout float cloudDepth, float3 dir, float3 eyeOff,
                     float limit, float phase, float jitter, out float2 moment)
{
    // A tower can protrude through the deck. Integrate the near section
    // first and then composite the layer, rather than hiding its anvil.
    float2 deckSlab = _Deck.xy - eyeOff.y;
    bool inDeck = deckSlab.x < 0 && deckSlab.y >= 0;
    if (inDeck) deck(result,cloudDepth,dir,eyeOff,limit,phase,jitter);
    float cellLimit = limit;
    if (_Deck.z >= 0.002 && !inDeck)
    {
        if (deckSlab.y < 0 && dir.y < -0.0001) cellLimit = min(limit,deckSlab.y / dir.y);
        if (deckSlab.x >= 0 && dir.y > 0.0001) cellLimit = min(limit,deckSlab.x / dir.y);
    }
    cells(result,cloudDepth,dir,eyeOff,0,cellLimit,phase,jitter);
    // Sub-pixel holes in the noisy cell boundary must not expose
    // distant sky. Fill only the remaining transmission beyond 180 m.
    float veilWeight = 0;
    if (_Veil > 0 && result.a < 1)
    {
        float3 mist = lerp(_Shade.rgb,_Light.rgb,0.29 + 0.1 * dir.y);
        mist += _Deck.w * float3(0.31,0.38,0.51);
        float a = smoothstep(180,1050,limit) * _Veil;
        veilWeight = (1 - result.a) * a;
        result += veilWeight * float4(mist,1);
    }
    banks(result,cloudDepth,dir,eyeOff,0,cellLimit,phase);
    if (!inDeck) deck(result,cloudDepth,dir,eyeOff,limit,phase,jitter);
    // Clear patches of a broken deck still reveal cells beyond the slab.
    if (cellLimit < limit && result.a <= 0.985)
    {
        cells(result,cloudDepth,dir,eyeOff,cellLimit,limit,phase,jitter);
        banks(result,cloudDepth,dir,eyeOff,cellLimit,limit,phase);
    }
    // Exclude both the camera-local veil and the empty tail.
    moment = float2(cloudDepth, saturate(result.a - veilWeight));
    cloudDepth += (1 - result.a) * min(limit,14500);
    #if defined(WW_ULTRA)
    // The march terminates at 98.5% opacity. A residual 1% of an HDR
    // solar disk can still outshine the entire storm in the upscaler
    // input. Close the tail smoothly only where clouds are opaque.
    result.a = lerp(result.a,1.0,smoothstep(0.955,0.985,result.a));
    #endif
}
