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
    [Tooltip("Smoothed density gradient mapped to layer-boundary strength 0..1 (normalised density units)")]
    public float boundaryLo = 0.015f, boundaryHi = 0.03f;

    RenderTexture mask, steps, boundary, occupancy;
    Material material;
    Texture lastData, lastTF;
    float lastBoundaryAlpha = -1f;
    Transform box; // unit cube of the volume, texture coordinates = local position + 0.5
    Vector3Int size;
    int clearKernel, carveKernel, resolveKernel, discardKernel, boundaryKernel, occupancyKernel;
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

        boundary = Create3D(size, GraphicsFormat.R8_UNorm, FilterMode.Bilinear);
        var bricks = new Vector3Int((size.x + 7) / 8, (size.y + 7) / 8, (size.z + 7) / 8);
        occupancy = Create3D(bricks, GraphicsFormat.R8_UNorm, FilterMode.Point);
        boundaryKernel = carveShader.FindKernel("Boundary");
        occupancyKernel = carveShader.FindKernel("Occupancy");
        carveShader.SetInts("_BrickCount", bricks.x, bricks.y, bricks.z);
        carveShader.SetTexture(boundaryKernel, "_Boundary", boundary);
        carveShader.SetTexture(occupancyKernel, "_Boundary", boundary);
        carveShader.SetTexture(occupancyKernel, "_Occupancy", occupancy);

        material = volume.meshRenderer.sharedMaterial;
        material.shader = shader;
        material.SetTexture("_MaskTex", mask);
        material.SetTexture("_BoundaryTex", boundary);
        material.SetTexture("_OccupancyTex", occupancy);
    }

    static RenderTexture Create3D(Vector3Int size, GraphicsFormat format, FilterMode filter)
    {
        var rt = new RenderTexture(size.x, size.y, 0, format)
        {
            dimension = TextureDimension.Tex3D,
            volumeDepth = size.z,
            enableRandomWrite = true,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = filter,
        };
        rt.Create();
        return rt;
    }

    // MingRay assigns data and transfer function textures asynchronously, so watch the material
    void Update()
    {
        var data = material.GetTexture("_DataTex");
        var tf = material.GetTexture("_TFTex");
        if (data == null || tf == null)
            return;
        if (data != lastData)
        {
            lastData = data;
            lastTF = null;
            carveShader.SetFloat("_BoundaryLo", boundaryLo);
            carveShader.SetFloat("_BoundaryHi", boundaryHi);
            carveShader.SetTexture(boundaryKernel, "_Data", data);
            carveShader.SetTexture(occupancyKernel, "_Data", data);
            DispatchAll(boundaryKernel);
        }
        float boundaryAlpha = material.GetFloat("_BoundaryAlpha");
        if (tf != lastTF || boundaryAlpha != lastBoundaryAlpha)
        {
            lastTF = tf;
            lastBoundaryAlpha = boundaryAlpha;
            carveShader.SetFloat("_BoundaryAlpha", boundaryAlpha);
            carveShader.SetTexture(occupancyKernel, "_TF", tf);
            carveShader.Dispatch(occupancyKernel, (occupancy.width + 3) / 4, (occupancy.height + 3) / 4, (occupancy.volumeDepth + 3) / 4);
        }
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
        // World-space voxel edges in mm, per axis: voxels need not be cubes and the block can be scaled at any time
        var voxel = new Vector3(
            box.TransformVector(1f / size.x, 0f, 0f).magnitude,
            box.TransformVector(0f, 1f / size.y, 0f).magnitude,
            box.TransformVector(0f, 0f, 1f / size.z).magnitude) * 1000f;
        float radius = worldRadius * 1000f;
        float edge = Mathf.Max(voxel.x, voxel.y, voxel.z); // width of the anti-aliased rim

        float outer = radius + 0.5f * edge;
        var reach = new Vector3(outer / voxel.x, outer / voxel.y, outer / voxel.z);
        Vector3Int min = Vector3Int.FloorToInt(center - reach);
        Vector3Int max = Vector3Int.CeilToInt(center + reach);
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
        carveShader.SetVector("_VoxelSize", voxel);
        carveShader.SetFloat("_EdgeWidth", edge);
        carveShader.Dispatch(carveKernel, Groups(max.x - min.x), Groups(max.y - min.y), Groups(max.z - min.z));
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
        {
            material.SetTexture("_MaskTex", null);
            material.SetTexture("_BoundaryTex", null);
            material.SetTexture("_OccupancyTex", null);
        }
        mask.Release();
        steps.Release();
        boundary.Release();
        occupancy.Release();
    }
}
