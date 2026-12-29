// A 24-bit integer is represented exactly by a float. Preserve linear depth
// and the sun visibility channel used by the existing water composite.
float Guide(float3 value)
{
    uint3 q=(uint3)round(saturate(value)*255);
    return float(q.x|(q.y<<8)|(q.z<<16));
}
// The linked Tides shader reads RG directly. Keep depth and shadow
// unchanged. Only mobile guides trade a few colour bits for a stable key.
float MaterialGuide(float3 value,uint key)
{
    if(key==0)return Guide(value);
    uint3 q=(uint3)round(saturate(value)*float3(31,31,15));
    return -float((key<<14)|q.x|(q.y<<5)|(q.z<<10));
}
