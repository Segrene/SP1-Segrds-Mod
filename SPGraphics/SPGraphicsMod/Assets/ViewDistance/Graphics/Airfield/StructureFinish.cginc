#ifndef SPG_STRUCTURE_FINISH
#define SPG_STRUCTURE_FINISH
// The raster material and its ray hit share the same finish parameters.
float SPGDeck(float localY) { return smoothstep(0.76,0.97,localY); }
float SPGStripe(float3 colour) { return smoothstep(0.4,0.9,max(colour.r,max(colour.g,colour.b))); }
float3 SPGNavalFinish(float deck,float stripe,float3 hullValues,float4 deckValues)
{
    float3 finish=lerp(hullValues,deckValues.xyz,deck);
    finish.x=lerp(finish.x,deckValues.w,stripe);
    return finish;
}
#endif
