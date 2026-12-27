using UnityEngine;

[RequireComponent(typeof(Camera))]
public sealed class SPGOutput : MonoBehaviour
{
    internal RenderTexture frame;
    internal Material material;
    internal bool resolveEdges;
    void OnRenderImage(RenderTexture source, RenderTexture destination)
    {
        if (frame && material) Graphics.Blit(frame, destination, material, resolveEdges?8:2);
        else Graphics.Blit(source, destination);
    }
}
