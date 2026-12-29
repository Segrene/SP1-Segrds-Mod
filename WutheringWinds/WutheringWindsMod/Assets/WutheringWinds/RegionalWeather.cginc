#ifndef WW_REGIONAL_WEATHER
#define WW_REGIONAL_WEATHER

// Only the final sky colour is shared with Tides. No extra optical depth
// goes to the simulated cloud field or to SPGraphics' motion moments.
float4 _WWRegion;       // province, visibility, solar daylight, simulation seconds
float4 _WWRegionEye;    // eye in local kilometres above MSL, linear colour flag

float3 regionalColour(float3 c)
{
    // The compute queue has no Unity colour-space variant. Match the colour
    // transfer in both paths with the same polynomial used for sRGB input.
    float3 linearRGB = c * (c * (c * 0.305306 + 0.682171) + 0.012523);
    return lerp(c,linearRGB,_WWRegionEye.w);
}

// The gold shafts on the lake belong to WorldWonders. These cool, slowly
// moving curtains are behind the mountains and the weather, on sky rays only.
float3 northCurtain(float3 eye, float3 dir, float altitudePlane, float seed)
{
    float t = (altitudePlane-eye.z)/max(0.15,dir.z);
    float2 p = eye.xy + dir.xy*t;
    float clock = _WWRegion.w;
    float east = p.x + 0.12*p.y + seed;
    float drift = east*0.027 + clock*0.030;
    float fold = sin(drift) + 0.34*sin(2.83*drift-0.069*clock);
    float edge = 99 + 11*fold + 3.5*sin(east*0.18+0.057*clock);
    float h = p.y-edge;
    float body = smoothstep(-4,2,h) * (1-smoothstep(2,52,h));
    float rim = exp2(-0.098*h*h);
    float filament = baseNoise(float3(east*0.043,seed,clock*0.004));
    float wash = baseNoise(float3(east*0.011,0.31,seed+clock*0.002));
    float3 tint = lerp(float3(0.16,0.94,0.76),float3(0.60,0.34,0.95),smoothstep(2,43,h));
    float luminous = (0.42*body+0.34*rim) * (0.37+0.83*filament) * (0.34+0.86*wash);
    return regionalColour(tint)*luminous;
}

// Clip the march to one finite volume. Coordinates, radii and segment
// lengths are expressed in kilometres for both real and reflected eyes.
void regionalWeather(inout float4 result, float3 dir, float3 eyeOff, float limit, bool sky)
{
    if (_WWRegion.y <= 0 || result.a >= 0.999) return;
    float3 eye = _WWRegionEye.xyz + eyeOff*0.001;
    float strength = (1-saturate(result.a))*_WWRegion.y;
    if (_WWRegion.x < 1.5)
    {
        if (!sky || dir.z <= 0.15 || dir.y <= 0) return;
        float3 aurora = northCurtain(eye,dir,233,0) + 0.48*northCurtain(eye,dir,316,12.7);
        result.rgb += strength * smoothstep(0.15,0.52,dir.z) * smoothstep(0,0.1,dir.y) * aurora;
        return;
    }

    float3 centre, radius;
    float extinction, cap;
    float day = _WWRegion.z;
    float3 dim, bright;
    if (_WWRegion.x < 2.5)
    {
        centre = float3(0,3.55,0);
        radius = float3(4.6,0.82,6.3);
        extinction = 2.1;
        cap = 0.76;
        dim = float3(0.53,0.65,0.74);
        bright = float3(1,0.97,0.87);
    }
    else if (_WWRegion.x < 3.5)
    {
        centre = float3(0,0.17,0);
        radius = float3(13,0.17,9);
        extinction = 1.2;
        cap = 0.49;
        dim = float3(0.48,0.69,0.76);
        bright = float3(0.81,0.93,0.99);
    }
    else if (_WWRegion.x < 4.5)
    {
        centre = float3(0,3.18,5.4);
        radius = float3(8,3,6);
        extinction = 0.75;
        cap = 0.66;
        dim = float3(0.26,0.20,0.25);
        bright = float3(0.96,0.43,0.17);
    }
    else
    {
        centre = float3(0,0.43,0);
        radius = float3(4.9,0.36,4.9);
        extinction = 1.7;
        cap = 0.64;
        dim = float3(0.49,0.60,0.72);
        bright = float3(0.95,0.94,0.88);
    }

    float3 o = (eye-centre)/radius;
    float3 v = dir/radius;
    // Closest point form avoids subtracting two large squares on long,
    // nearly vertical views of the thin marine layer.
    float inv = rcp(dot(v,v));
    float closest = -dot(o,v)*inv;
    float3 nearPoint = o + closest*v;
    float radial = 1-dot(nearPoint,nearPoint);
    if (radial <= 0) return;
    float halfLength = sqrt(radial*inv);
    float enter = max(0.02,closest-halfLength);
    float leave = min(limit*0.001,closest+halfLength);
    if (leave <= enter) return;

    float dt = (leave-enter)/8;
    float clock = _WWRegion.w;
    float mass = 0, lit = 0;
    [loop] for (int k=0; k<8; k++)
    {
        float3 q = o+v*(enter+(k+0.5)*dt);
        float3 p = centre+q*radius;
        float edge = saturate(1-dot(q,q));
        float light = saturate(0.59+0.54*q.y);
        float density;
        if (_WWRegion.x < 2.5)
        {
            // Stationary stacked lenses. Condensation drifts through the
            // crests; the silhouette stays over the 2,400 m plateau.
            float f = baseNoise(p*float3(0.15,0.44,0.14)-float3(clock*0.004,0,0));
            float h = q.y+0.35*dot(q.xz,q.xz)+(f-0.5)*0.13;
            float lower = 1-smoothstep(0.09,0.32,abs(h+0.21));
            float upper = 1-smoothstep(0.05,0.19,abs(h-0.44));
            density = (lower+upper)*smoothstep(0.05,0.55,edge+0.22*(f-0.5));
            light = saturate(0.7+0.55*h+0.32*(f-0.5));
        }
        else if (_WWRegion.x < 3.5)
        {
            // Two moving banks outside the 09/27 final approach corridor.
            float f = baseNoise(float3(p.x*0.063,0.38*q.y,p.z*0.19-clock*0.005));
            float band = 0.5+0.5*sin(p.z*2.5+p.x*0.45+3*f-clock*0.038);
            float shore = smoothstep(0.72,1.55,abs(p.z));
            density = shore*edge*edge*smoothstep(0.14,0.83,f*0.61+band*0.65);
        }
        else if (_WWRegion.x < 4.5)
        {
            // The bottom of this volume is the solid lake at 180 m.
            // Warm turbulent plumes taper from orange to cool ash with height.
            float3 flow = float3(p.x-0.33*p.y,p.y-clock*0.064,p.z);
            float f = baseNoise(flow*float3(0.12,0.085,0.19));
            float roll = baseNoise(flow.zxy*0.41+f*0.19);
            density = edge*smoothstep(0.30,0.78,f*0.67+roll*0.33)*(1-0.48*q.y);
            light = saturate(0.92-p.y*0.19+0.20*(roll-0.5));
        }
        else
        {
            // A hollow cap with an open eye, enclosed by the crater rim.
            float f = baseNoise(float3(p.x*0.19+clock*0.002,p.y*0.64,p.z*0.19));
            float ring = length(q.xz)+0.19*(f-0.5);
            density = edge*smoothstep(0.16,0.45,ring)*smoothstep(0.14,0.74,f+0.13);
            light = saturate(light+(f-0.5)*0.48);
        }
        mass += density;
        lit += density*light;
    }
    float illumination = lit/max(mass,0.0001);
    float3 colour = lerp(dim,bright,illumination);
    float night = _WWRegion.x == 4 ? 0.26 + 0.68*illumination : 0.18;
    float opacity = cap*(1-exp2(-mass*dt*extinction));
    result += strength*opacity*float4(regionalColour(colour*lerp(night,1,day)),1);
}
#endif
