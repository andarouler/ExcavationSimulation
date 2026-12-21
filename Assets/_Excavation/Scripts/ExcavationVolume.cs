using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

// Owns the excavation mask (3D texture, same resolution as the dataset, 1 = removed) and
// switches the volume to the excavation shader, which skips removed voxels.
[DefaultExecutionOrder(100)] // after VolumeLoader has created the volume
[RequireComponent(typeof(VolumeLoader))]
public class ExcavationVolume : MonoBehaviour
{
    public Shader shader;
    public ComputeShader carveShader;

    RenderTexture mask;
    Transform box; // unit cube of the volume, texture coordinates = local position + 0.5
    Vector3Int size;
    int clearKernel, carveKernel;

    void Start()
    {
        var volume = GetComponent<VolumeLoader>().Volume;
        size = new Vector3Int(volume.dataset.dimX, volume.dataset.dimY, volume.dataset.dimZ);
        box = volume.meshRenderer.transform;

        mask = new RenderTexture(size.x, size.y, 0, MaskFormat())
        {
            dimension = TextureDimension.Tex3D,
            volumeDepth = size.z,
            enableRandomWrite = true,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
        mask.Create();

        clearKernel = carveShader.FindKernel("Clear");
        carveKernel = carveShader.FindKernel("Carve");
        carveShader.SetInts("_Size", size.x, size.y, size.z);
        carveShader.SetTexture(clearKernel, "_Mask", mask);
        carveShader.SetTexture(carveKernel, "_Mask", mask);
        carveShader.Dispatch(clearKernel, Groups(size.x), Groups(size.y), Groups(size.z));

        Material material = volume.meshRenderer.sharedMaterial;
        material.shader = shader;
        material.SetTexture("_MaskTex", mask);
    }

    // Smallest single-channel format the GPU can filter and read/write from compute (R8 often cannot)
    static GraphicsFormat MaskFormat()
    {
        foreach (var f in new[] { GraphicsFormat.R8_UNorm, GraphicsFormat.R16_UNorm, GraphicsFormat.R16_SFloat, GraphicsFormat.R32_SFloat })
            if (SystemInfo.IsFormatSupported(f, GraphicsFormatUsage.LoadStore) && SystemInfo.IsFormatSupported(f, GraphicsFormatUsage.Linear))
                return f;
        throw new System.NotSupportedException("No compute-writable mask format");
    }

    // Removes all material inside a sphere given in world space.
    public void Carve(Vector3 worldCenter, float worldRadius)
    {
        Vector3 center = Vector3.Scale(box.InverseTransformPoint(worldCenter) + Vector3.one * 0.5f, size);
        float voxelSize = box.TransformVector(1f / size.x, 0f, 0f).magnitude; // voxels are isotropic
        float radius = worldRadius / voxelSize;

        Vector3Int min = Vector3Int.FloorToInt(center - Vector3.one * (radius + 1f));
        int extent = Mathf.CeilToInt(2f * radius + 2f);
        carveShader.SetInts("_Min", min.x, min.y, min.z);
        carveShader.SetVector("_Center", center);
        carveShader.SetFloat("_Radius", radius);
        carveShader.Dispatch(carveKernel, Groups(extent), Groups(extent), Groups(extent));
    }

    static int Groups(int n) => (n + 7) / 8;

    void OnDestroy()
    {
        if (mask == null)
            return;
        // Unbind before releasing, otherwise the last frame binds a released texture
        if (box != null)
            box.GetComponent<Renderer>().sharedMaterial.SetTexture("_MaskTex", null);
        mask.Release();
    }
}
