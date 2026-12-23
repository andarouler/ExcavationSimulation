using System.Collections.Generic;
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
    [Tooltip("Optional; 0 sediment, 1 find, 2 transition zone. Without it no damage is counted")]
    public Texture3D labels;
    [Tooltip("Optional; distance to the find in 0.1 mm steps")]
    public Texture3D distance;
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
    const int CountSlots = 9; // see _Counts in Carve.compute
    ComputeBuffer counts;
    Texture3D noLabels;
    readonly List<StrokeEvent> strokes = new(); // strokes[i] made step i + 1
    ExcavationLog log;

    public int CurrentStep => currentStep;
    public int LastStep => lastStep;
    public IReadOnlyList<StrokeEvent> Strokes => strokes;
    public Vector3 VoxelMm { get; private set; } // at scale 1
    public string LogPath => log.FilePath;

    void Start()
    {
        var volume = GetComponent<VolumeLoader>().Volume;
        size = new Vector3Int(volume.dataset.dimX, volume.dataset.dimY, volume.dataset.dimZ);
        box = volume.meshRenderer.transform;
        var metres = volume.dataset.scale;
        VoxelMm = new Vector3(metres.x / size.x, metres.y / size.y, metres.z / size.z) * 1000f;
        log = new ExcavationLog(new SessionEvent { dataset = volume.dataset.datasetName, voxels = size, voxelMm = VoxelMm });

        mask = new RenderTexture(size.x, size.y, 0, MaskFormat())
        {
            dimension = TextureDimension.Tex3D,
            volumeDepth = size.z,
            enableRandomWrite = true,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
        mask.Create();
        // Limitation: R16 caps the timeline at 65535 strokes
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

        counts = new ComputeBuffer(CountSlots, sizeof(uint));
        carveShader.SetBuffer(carveKernel, "_Counts", counts);
        noLabels = new Texture3D(1, 1, 1, GraphicsFormat.R8_UNorm, TextureCreationFlags.None);
        noLabels.SetPixelData(new byte[1], 0);
        noLabels.Apply(false);
        carveShader.SetTexture(carveKernel, "_Labels", Fits(labels) ? labels : noLabels);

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
        if (Fits(distance))
            material.SetTexture("_DistanceTex", distance);
    }

    bool Fits(Texture3D texture)
    {
        if (texture == null)
            return false;
        if (texture.width == size.x && texture.height == size.y && texture.depth == size.z)
            return true;
        Debug.LogError($"'{texture.name}' does not have the dimensions of the volume {size} and is ignored");
        return false;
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
            carveShader.SetTexture(carveKernel, "_Data", data);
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

    // Removes all material inside a sphere around the tool tip (world space). The radius is in real mm,
    // independent of the block's scale.
    public void Carve(Pose tool, float radiusMm, string toolName)
    {
        if (lastData == null)
            return; // volume still loading
        Vector3 center = Vector3.Scale(box.InverseTransformPoint(tool.position) + Vector3.one * 0.5f, size);
        // World-space voxel edges in mm, per axis: voxels need not be cubes and the block can be scaled at any time
        var voxel = new Vector3(
            box.TransformVector(1f / size.x, 0f, 0f).magnitude,
            box.TransformVector(0f, 1f / size.y, 0f).magnitude,
            box.TransformVector(0f, 0f, 1f / size.z).magnitude) * 1000f;
        float edge = Mathf.Max(voxel.x, voxel.y, voxel.z); // width of the anti-aliased rim

        float outer = radiusMm + 0.5f * edge;
        var reach = new Vector3(outer / voxel.x, outer / voxel.y, outer / voxel.z);
        Vector3Int min = Vector3Int.FloorToInt(center - reach);
        Vector3Int max = Vector3Int.CeilToInt(center + reach);
        if (max.x <= 0 || max.y <= 0 || max.z <= 0 || min.x >= size.x || min.y >= size.y || min.z >= size.z)
            return; // outside the block: no empty steps on the timeline

        var state = new ToolState
        {
            tool = tool,
            radiusMm = radiusMm,
            block = new Pose(transform.position, transform.rotation),
            blockScale = transform.lossyScale.x,
        };
        if (!inStroke)
            BeginStroke(state, toolName);
        var stroke = strokes[currentStep - 1];
        stroke.end = state;
        carveShader.SetInt("_Step", currentStep);
        carveShader.SetInts("_Min", min.x, min.y, min.z);
        carveShader.SetVector("_Center", center);
        carveShader.SetFloat("_Radius", radiusMm);
        carveShader.SetVector("_VoxelSize", voxel);
        carveShader.SetFloat("_EdgeWidth", edge);
        carveShader.Dispatch(carveKernel, Groups(max.x - min.x), Groups(max.y - min.y), Groups(max.z - min.z));

        // Counts are totals of the stroke so far. The callback keeps its own stroke object, so late values
        // reach the right stroke even after release, undo or a new stroke that reuses the step number.
        stroke.pendingReadbacks++;
        AsyncGPUReadback.Request(counts, request => OnCounts(stroke, request));
    }

    void BeginStroke(ToolState state, string toolName)
    {
        inStroke = true;
        if (currentStep < lastStep)
        {
            carveShader.SetInt("_Step", currentStep);
            DispatchAll(discardKernel);
            strokes.RemoveRange(currentStep, strokes.Count - currentStep);
        }
        lastStep = ++currentStep;
        counts.SetData(new uint[CountSlots]); // ordered after the readbacks already requested
        var stroke = new StrokeEvent { type = "stroke", time = log.Now, step = currentStep, head = HeadPose(), tool = toolName, start = state };
        strokes.Add(stroke);
        log.Add(stroke);
    }

    void OnCounts(StrokeEvent stroke, AsyncGPUReadbackRequest request)
    {
        stroke.pendingReadbacks--;
        stroke.countsValid = !request.hasError; // the next readback of the stroke makes up for a failed one
        if (!request.hasError)
        {
            var c = request.GetData<uint>();
            stroke.removedVoxels = c[0];
            stroke.findVoxels = c[1];
            stroke.transitionVoxels = c[2];
            if (c[1] > 0)
                stroke.damageCentreVoxel = new Vector3(Mean(c[3], c[4], c[1]), Mean(c[5], c[6], c[1]), Mean(c[7], c[8], c[1]));
        }
        log.Flush();
    }

    static float Mean(uint low, uint high, uint n) => (float)((((ulong)high << 32) | low) / (double)n);

    static Pose HeadPose()
    {
        var cam = Camera.main;
        return cam != null ? new Pose(cam.transform.position, cam.transform.rotation) : Pose.identity;
    }

    public void EndStroke()
    {
        if (!inStroke)
            return;
        inStroke = false;
        var stroke = strokes[currentStep - 1];
        stroke.duration = log.Now - stroke.time;
        stroke.ended = true;
        log.Flush();
    }

    public void Undo()
    {
        if (inStroke || currentStep == 0)
            return;
        ShowStep(currentStep - 1);
        LogStep("undo");
    }

    public void Redo()
    {
        if (inStroke || currentStep >= lastStep)
            return;
        ShowStep(currentStep + 1);
        LogStep("redo");
    }

    void LogStep(string type) => log.Add(new ExcavationEvent { type = type, time = log.Now, step = currentStep, head = HeadPose() });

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
        EndStroke();
        AsyncGPUReadback.WaitAllRequests(); // only on shutdown: the last stroke still needs its counts
        log.Dispose();
        counts.Release();
        Destroy(noLabels);
        mask.Release();
        steps.Release();
        boundary.Release();
        occupancy.Release();
    }
}
