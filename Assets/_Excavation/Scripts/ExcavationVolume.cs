using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

// Owns the excavation masks and switches the volume to the excavation shader, which skips removed voxels.
// Each trigger stroke is one step: every voxel stores the step that removed it, so undo/redo only
// moves currentStep and rebuilds the render mask. A new stroke after undo discards the undone steps.
[DefaultExecutionOrder(100)] // after VolumeLoader has created the volume
[RequireComponent(typeof(VolumeLoader))]
public class ExcavationVolume : MonoBehaviour
{
    public Shader shader;
    public ComputeShader carveShader;

    RenderTexture mask, steps;
    Transform box; // unit cube of the volume, texture coordinates = local position + 0.5
    Vector3Int size;
    int clearKernel, carveKernel, resolveKernel, discardKernel;
    int currentStep, lastStep;
    bool inStroke;

    public int CurrentStep => currentStep;
    public int LastStep => lastStep;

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
        // ponytail: R16 caps the timeline at 65535 strokes
        var stepFormat = SystemInfo.IsFormatSupported(GraphicsFormat.R16_UInt, GraphicsFormatUsage.LoadStore)
            ? GraphicsFormat.R16_UInt : GraphicsFormat.R32_UInt;
        steps = new RenderTexture(size.x, size.y, 0, stepFormat)
        {
            dimension = TextureDimension.Tex3D,
            volumeDepth = size.z,
            enableRandomWrite = true,
            filterMode = FilterMode.Point,
        };
        steps.Create();

        clearKernel = carveShader.FindKernel("Clear");
        carveKernel = carveShader.FindKernel("Carve");
        resolveKernel = carveShader.FindKernel("Resolve");
        discardKernel = carveShader.FindKernel("Discard");
        carveShader.SetInts("_Size", size.x, size.y, size.z);
        foreach (int k in new[] { clearKernel, carveKernel, resolveKernel, discardKernel })
        {
            carveShader.SetTexture(k, "_Mask", mask);
            carveShader.SetTexture(k, "_Steps", steps);
        }
        DispatchAll(clearKernel);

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
        Vector3Int max = min + Vector3Int.one * extent;
        if (max.x <= 0 || max.y <= 0 || max.z <= 0 || min.x >= size.x || min.y >= size.y || min.z >= size.z)
            return; // outside the block: no empty steps on the timeline

        if (!inStroke)
        {
            inStroke = true;
            if (currentStep < lastStep)
            {
                carveShader.SetInt("_Step", currentStep);
                DispatchAll(discardKernel);
            }
            lastStep = ++currentStep;
        }
        carveShader.SetInt("_Step", currentStep);
        carveShader.SetInts("_Min", min.x, min.y, min.z);
        carveShader.SetVector("_Center", center);
        carveShader.SetFloat("_Radius", radius);
        carveShader.Dispatch(carveKernel, Groups(extent), Groups(extent), Groups(extent));
    }

    public void EndStroke() => inStroke = false;

    public void Undo()
    {
        if (!inStroke && currentStep > 0)
            ShowStep(currentStep - 1);
    }

    public void Redo()
    {
        if (!inStroke && currentStep < lastStep)
            ShowStep(currentStep + 1);
    }

    // Shows the excavation as it was after the given step (0 = untouched block)
    public void ShowStep(int step)
    {
        currentStep = Mathf.Clamp(step, 0, lastStep);
        carveShader.SetInt("_Step", currentStep);
        DispatchAll(resolveKernel);
    }

    void DispatchAll(int kernel) => carveShader.Dispatch(kernel, Groups(size.x), Groups(size.y), Groups(size.z));

    static int Groups(int n) => (n + 7) / 8;

    void OnDestroy()
    {
        if (mask == null)
            return;
        // Unbind before releasing, otherwise the last frame binds a released texture
        if (box != null)
            box.GetComponent<Renderer>().sharedMaterial.SetTexture("_MaskTex", null);
        mask.Release();
        steps.Release();
    }
}
