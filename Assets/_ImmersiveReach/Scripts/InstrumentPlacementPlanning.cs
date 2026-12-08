using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.InputSystem.XR;
using Debug = UnityEngine.Debug;

public class InstrumentPlacementPlanning
{
    public Transform instrument;
    public Transform controller;

    public GameObject objectStudied;
    public bool debug = false;
    public LayerMask layerMask;
    public float maxHitDistance = 50f;
    public int ppu;
    public int textureScaleFactor = 6;
    public int nbDepthLines = 3;
    public float rotationAngle;
    public int instrumentSamplingPoints = 50;
    public int coneSamplingRotations;
    public InstrumentSamplingMethod instrumentSamplingMethod;
    public bool isActive;
    public ParticleSystem instrumentPointsParticleSystem;
    public int reachabilityPercentage;
    public Color placementColor = Color.black;
    public bool displayInstrumentObject = true;
    public bool displayInstrumentCone = false;
    public bool displayInstrumentPoints = false;

    private Camera camera;
    private Vector3 screenCenter;
    private RaycastObject raycastObject;
    private float isoDepthOffset;
    private int[,] textureData;
    private readonly int isoDepthCount = 10;
    private RaycastHit objectHit;
    private GameObject cameraInstrument;
    private readonly float particleSize = 0.005f;
    private NativeArray<RaycastHit> raycastResults;
    private NativeArray<RaycastCommand> raycastCommands;
    private NativeArray<InstrumentSamplePoint> instrumentSamplePoints;
    private int nbRaysTotal;
    private List<InstrumentSamplePoint> initialInstrumentSampledPoints; // Store the initial sampled points for the instrument to avoid recomputing them
    private List<InstrumentSamplePoint> reducedSampledPoints; // Store the reduced sampled points for the instrument to avoid recomputing them
    private List<InstrumentSamplePoint> sampledInstrumentPoints;
    private Bounds instrumentBounds;
    private Vector3 instrumentOriginOffset;
    private Stopwatch stopwatch;
    private QueryParameters raycastCommandParams => new(layerMask);
    private int passedInstrumentSamplingPoints; // Store the value of the passed parameter instrument sampling points
    private Mesh pointsMesh;
    private MeshFilter pointsMeshFilter;
    private MeshRenderer pointsMeshRenderer;
    private NativeArray<ObjectSamplePoint> objectSamplePoints;
    private bool raycastResultsAvailable = false;
    private GameObject instrumentCone;
    private Renderer instrumentRenderer;
    private Color initialInstrumentColor;

    // Asynchronous computation: the depth isolines are computed on a background thread and the raycast jobs run across frames,
    // so the main thread (and therefore the VR rendering) is not blocked while computing
    private Task<DepthIsolinesResult> isolinesTask;
    private JobHandle raycastJobHandle;
    private bool raycastJobPending = false;
    private bool raycastRequested = false; // raycasting requested while a computation was running, started once it is done
    private bool IsComputing => isolinesTask != null || raycastJobPending;

    private class DepthIsolinesResult
    {
        public ObjectSamplePoint[] objectSamplePoints;
        public Color[] textureColors;
    }

    public void SetNbDepthLines(int value)
    {
        WaitForPendingComputation();
        nbDepthLines = value;
        if (isActive)
        {
            PerformRaycasting();
        }
    }

    public void SetTextureScaleFactor(int value)
    {
        WaitForPendingComputation();
        textureScaleFactor = value;
        raycastObject.SetTextureScaleFactor(textureScaleFactor, isActive);
        textureData = new int[raycastObject.textureWidth, raycastObject.textureHeight];
        if (isActive)
        {
            PerformRaycasting();
        }
    }

    public void SetInstrumentSamplingPoints(int value)
    {
        WaitForPendingComputation();
        instrumentSamplingPoints = value;
        passedInstrumentSamplingPoints = value;
        ComputeInstrumentPoints(true);
        DisposeNativeArrays();
        instrumentSamplePoints = new NativeArray<InstrumentSamplePoint>(instrumentSamplingPoints, Allocator.Persistent);
        raycastResultsAvailable = false;
        if (isActive)
        {
            PerformRaycasting();
        }
    }

    public void SetRotationAngle(float value)
    {
        WaitForPendingComputation();
        rotationAngle = value;
        if (instrumentSamplingMethod == InstrumentSamplingMethod.ConeUniformSampling || instrumentSamplingMethod == InstrumentSamplingMethod.InstrumentSamplingWithRotations)
        {
            int previousInstrumentSamplingPoints = instrumentSamplingPoints;
            instrumentSamplingPoints = passedInstrumentSamplingPoints;
            ComputeInstrumentPoints(false);
            if (instrumentSamplingPoints != previousInstrumentSamplingPoints)
            {
                DisposeNativeArrays();
                instrumentSamplePoints = new NativeArray<InstrumentSamplePoint>(instrumentSamplingPoints, Allocator.Persistent);
            }
            raycastResultsAvailable = false;
            if (isActive)
            {
                PerformRaycasting();
            }
        }
    }

    public void SetConeSamplingRotations(int value)
    {
        WaitForPendingComputation();
        coneSamplingRotations = value;
        if (instrumentSamplingMethod == InstrumentSamplingMethod.InstrumentSamplingWithRotations)
        {
            int previousInstrumentSamplingPoints = instrumentSamplingPoints;
            instrumentSamplingPoints = passedInstrumentSamplingPoints;
            ComputeInstrumentPoints(false);
            if (instrumentSamplingPoints != previousInstrumentSamplingPoints)
            {
                DisposeNativeArrays();
                instrumentSamplePoints = new NativeArray<InstrumentSamplePoint>(instrumentSamplingPoints, Allocator.Persistent);
            }
            raycastResultsAvailable = false;
            if (isActive)
            {
                PerformRaycasting();
            }
        }
    }

    public void SetInstrumentSamplingMethod(InstrumentSamplingMethod value)
    {
        WaitForPendingComputation();
        instrumentSamplingMethod = value;
        int previousInstrumentSamplingPoints = instrumentSamplingPoints;
        instrumentSamplingPoints = passedInstrumentSamplingPoints;
        bool reduceSampledPoints = reducedSampledPoints == null;
        ComputeInstrumentPoints(reduceSampledPoints);
        if (instrumentSamplingPoints != previousInstrumentSamplingPoints)
        {
            DisposeNativeArrays();
            instrumentSamplePoints = new NativeArray<InstrumentSamplePoint>(instrumentSamplingPoints, Allocator.Persistent);
        }
        raycastResultsAvailable = false;
        if (isActive)
        {
            PerformRaycasting();
        }
    }

    public void SetMaxHitDistance(float value)
    {
        WaitForPendingComputation();
        maxHitDistance = value;
    }

    public void SetReachabilityPercentage(int value)
    {
        WaitForPendingComputation();
        reachabilityPercentage = value;
        if (isActive)
        {
            UpdateInstrumentReachability();
        }
    }

    public void SetDisplayInstrumentObject(bool value)
    {
        WaitForPendingComputation();
        displayInstrumentObject = value;
        if (isActive)
        {
            instrumentRenderer.enabled = displayInstrumentObject;
        }
    }

    public void SetDisplayInstrumentCone(bool value)
    {
        WaitForPendingComputation();
        displayInstrumentCone = value;
        if (isActive)
        {
            instrumentCone.GetComponent<Renderer>().enabled = displayInstrumentCone;
            if (displayInstrumentCone && raycastResultsAvailable)
            {
                // Check tip
                float exactLocalTipZ = InstrumentHelper.GetLocalTipZ(instrument);
                InstrumentHelper.UpdateConeReachability(instrumentCone, instrument, exactLocalTipZ, instrumentBounds.size.z, instrumentSamplePoints, rotationAngle);
            }
        }
    }

    public void SetDisplayInstrumentPoints(bool value)
    {
        WaitForPendingComputation();
        displayInstrumentPoints = value;
        if (isActive)
        {
            if (displayInstrumentPoints)
            {
                instrumentPointsParticleSystem.gameObject.SetActive(true);
                if (raycastResultsAvailable)
                {
                    TextureColoringHelper.UpdateParticleSystem(instrumentSamplePoints, instrumentPointsParticleSystem, particleSize);
                }
            }
            else
            {
                if (!debug)
                {
                    instrumentPointsParticleSystem.gameObject.SetActive(false);
                }
            }
        }
    }

    public void SetIsActive(bool value)
    {
        WaitForPendingComputation(value);
        isActive = value;
        if (isActive)
        {
            SetDisplayInstrumentPoints(displayInstrumentPoints);
            SetDisplayInstrumentCone(displayInstrumentCone);
            SetDisplayInstrumentObject(displayInstrumentObject);
        }
        else
        {
            raycastObject.ResetMaterialToInitial();
            raycastResultsAvailable = false;
            raycastRequested = false;
        }
        if (debug)
        {
            pointsMesh.Clear();
        }
    }

    public void Initialize()
    {
        stopwatch = new Stopwatch();
        camera = Camera.main;
        screenCenter = new Vector3(Screen.width / 2, Screen.height / 2, 0);
        raycastObject = new RaycastObject(objectStudied, ppu, true, textureScaleFactor);
        passedInstrumentSamplingPoints = instrumentSamplingPoints;

        Bounds bounds = raycastObject.objectBounds;
        isoDepthOffset = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z) / (2 * isoDepthCount);

        textureData = new int[raycastObject.textureWidth, raycastObject.textureHeight];
        initialInstrumentColor = raycastObject.GetInitialColor();

        // works but only because we initialize unityRaycasting script before in RaycastingManager
        cameraInstrument = GameObject.Find("CameraInstrument");

        SetDisplayInstrumentPoints(displayInstrumentPoints);

        try
        {
            Mesh instrumentMesh = instrument.GetComponentInChildren<MeshFilter>().sharedMesh;
            if (instrumentMesh == null)
            {
                throw new Exception("MeshFilter not found in instrument object");
            }
            MeshCollider instrumentMeshCollider = instrument.GetComponentInChildren<MeshCollider>(false);
            if (instrumentMeshCollider == null)
            {
                throw new Exception("MeshCollider not found in instrument object");
            }
            instrumentRenderer = instrument.GetComponentInChildren<Renderer>();
            if (instrumentRenderer == null)
            {
                throw new Exception("Renderer not found in instrument object");
            }
            instrumentRenderer.enabled = false;

            instrumentBounds = ObjectHelper.GetObjectBounds(instrument.gameObject);
            instrumentOriginOffset = instrumentBounds.center - instrument.position - instrumentBounds.size/2;
            initialInstrumentSampledPoints = VolumeSampler.Sample(instrumentMesh, instrumentBounds.size);
            VolumeSampler.AddOriginOffset(ref initialInstrumentSampledPoints, instrumentOriginOffset);
            ComputeInstrumentPoints(true);
            instrumentSamplePoints = new NativeArray<InstrumentSamplePoint>(instrumentSamplingPoints, Allocator.Persistent);

            instrumentCone = GameObject.Find("InstrumentCone");
            if (instrumentCone == null)
            {
                Material coneMaterial = new Material(Shader.Find("HDRP/Lit"));
                instrumentCone = InstrumentHelper.CreateInstrumentConeMesh(instrumentBounds.size.z, rotationAngle, coneMaterial);
            }
            instrumentCone.GetComponent<Renderer>().enabled = false;
        }
        catch (Exception e)
        {
            Debug.LogError("Error while initializing the instrument: " + e.Message);
        }

        if (debug)
        {
            pointsMesh = new Mesh();
            GameObject pointsObject = new GameObject("DepthObjectPointsMesh");
            pointsMeshFilter = pointsObject.AddComponent<MeshFilter>();
            pointsMeshRenderer = pointsObject.AddComponent<MeshRenderer>();
            pointsMeshRenderer.material = new Material(Shader.Find("Standard"));
        }
    }

    // Called every frame: advances the asynchronous computation
    public void Update()
    {
        if (isolinesTask != null && isolinesTask.IsCompleted)
        {
            ApplyIsolinesTask(true);
        }
        if (raycastJobPending && raycastJobHandle.IsCompleted)
        {
            CompleteRaycastJob(true);
        }
        if (raycastRequested && !IsComputing && isActive)
        {
            raycastRequested = false;
            PerformRaycasting();
        }
    }

    // Called on submit: place the instrument towards the point of the object the controller points at
    public void PerformRaycastingFromController()
    {
        //Ray ray = camera.ScreenPointToRay(screenCenter);
        // Use controller
        Ray ray = new Ray(controller.transform.position, controller.transform.forward);

        if (Physics.Raycast(ray, out RaycastHit hit, maxHitDistance, layerMask))
        {
            if (raycastObject.colliderId == hit.colliderInstanceID)
            {
                objectHit = hit;
                PerformRaycasting();
            }
        }
    }

    // Start the computation: depth isolines (background thread) -> raycast jobs -> instrument reachability
    // Asynchronous: the steps are advanced in Update(). If a computation is already running, a new one starts after it.
    public void PerformRaycasting()
    {
        if (objectHit.collider == null)
        {
            return;
        }
        if (IsComputing)
        {
            raycastRequested = true;
            return;
        }

        stopwatch.Restart();
        PositionInstrument();
        StartIsolinesTask();
    }

    // Block until the running computation is done
    // Needed before changing data the computation reads (native arrays, texture data, sample points...)
    private void WaitForPendingComputation(bool applyResults = true)
    {
        if (isolinesTask != null)
        {
            try
            {
                isolinesTask.Wait();
            }
            catch (AggregateException)
            {
                // logged in ApplyIsolinesTask
            }
            ApplyIsolinesTask(applyResults);
        }
        if (raycastJobPending)
        {
            CompleteRaycastJob(applyResults);
        }
    }

    public void Dispose()
    {
        WaitForPendingComputation(false);
        DisposeNativeArrays();
    }

    // Dispose existing NativeArrays
    private void DisposeNativeArrays(bool disposeInstrumentSamplePoints = true)
    {
        // The running computation reads these arrays
        WaitForPendingComputation();
        if (raycastResults.IsCreated)
        {
            raycastResults.Dispose();
        }
        if (raycastCommands.IsCreated)
        {
            raycastCommands.Dispose();
        }
        if (instrumentSamplePoints.IsCreated && disposeInstrumentSamplePoints)
        {
            instrumentSamplePoints.Dispose();
        }
        if (objectSamplePoints.IsCreated)
        {
            objectSamplePoints.Dispose();
        }
    }

    private void PositionInstrument()
    {
        // place and rotate the instrument to face the hit point
        //instrument.position = cameraInstrument.transform.position;
        instrument.position = controller.transform.position;
        Vector3 normal = objectHit.point - instrument.position;
        Vector3 instrumentForward = instrument.forward;
        Vector3 axis = Vector3.Cross(instrumentForward, normal);
        float angle = Vector3.Angle(instrumentForward, normal);
        instrument.RotateAround(instrument.position, axis, angle);

        VolumeSampler.Position(ref instrumentSamplePoints, sampledInstrumentPoints, instrument.position, instrument.rotation);
    }

    // Compute the depth isolines around the hit point on a background thread
    private void StartIsolinesTask()
    {
        // Copy everything the computation needs: Unity objects can't be accessed from a background thread
        RaycastObject studiedObject = raycastObject;
        Matrix4x4 localToWorld = raycastObject.gameObject.transform.localToWorldMatrix;
        Vector2 objectHitPointUV = objectHit.textureCoord;
        Vector3 hitPoint = objectHit.point;
        int[,] data = textureData;
        int depthLines = nbDepthLines;
        float depthOffset = isoDepthOffset;
        Color isolineColor = placementColor;
        Color backgroundColor = initialInstrumentColor;

        isolinesTask = Task.Run(() => ComputeDepthIsolines(studiedObject, localToWorld, objectHitPointUV, hitPoint, data, depthLines, depthOffset, isolineColor, backgroundColor));
    }

    private static DepthIsolinesResult ComputeDepthIsolines(RaycastObject studiedObject, Matrix4x4 localToWorld, Vector2 objectHitPointUV, Vector3 hitPoint,
        int[,] textureData, int nbDepthLines, float isoDepthOffset, Color placementColor, Color initialInstrumentColor)
    {
        int textureWidth = studiedObject.textureWidth;
        int textureHeight = studiedObject.textureHeight;
        Array.Clear(textureData, 0, textureData.Length);
        List<ObjectSamplePoint> objectSamplePointsList = new();

        int x = (int)(objectHitPointUV.x * textureWidth);
        int y = (int)(objectHitPointUV.y * textureHeight);
        textureData[x, y] = 1;

        // Fill depth isolines in textureData and objectSamplePointsList
        for (int i = 1; i <= nbDepthLines; ++i)
        {
            float sphereRadius = i * isoDepthOffset / 2f;
            // Point weight decreases as we go further from the hit point
            float weight = 1f - 1f / nbDepthLines * (i - 1);
            var depthPoints = ObjectHelper.FindObjectDepthIsoline(studiedObject.meshVertices, studiedObject.meshUVs, studiedObject.meshTriangles, localToWorld,
                textureData, textureWidth, textureHeight, hitPoint, sphereRadius, i + 1);
            for (int j = 0; j < depthPoints.Count; ++j)
            {
                depthPoints[j].SetWeight(weight);
            }
            objectSamplePointsList.AddRange(depthPoints);
        }
        float weightHitPoint = objectSamplePointsList.Count > 0 ? objectSamplePointsList.Count : 1;
        objectSamplePointsList.Add(new ObjectSamplePoint(hitPoint, 1, weightHitPoint));

        // Color texture
        Color[] textureColors = new Color[textureWidth * textureHeight];
        for (int i = 0; i < textureWidth; ++i)
        {
            for (int j = 0; j < textureHeight; ++j)
            {
                textureColors[i + j * textureWidth] = textureData[i, j] != 0 ? placementColor : initialInstrumentColor;
            }
        }

        return new DepthIsolinesResult
        {
            objectSamplePoints = objectSamplePointsList.ToArray(),
            textureColors = textureColors
        };
    }

    // Isolines done: display them and schedule the raycast jobs (main thread)
    private void ApplyIsolinesTask(bool applyResults)
    {
        Task<DepthIsolinesResult> task = isolinesTask;
        isolinesTask = null;
        if (task.IsFaulted)
        {
            Debug.LogError("Error while computing the depth isolines: " + task.Exception);
            return;
        }
        if (!applyResults || !isActive)
        {
            return;
        }
        DepthIsolinesResult result = task.Result;

        // Dispose existing NativeArrays
        DisposeNativeArrays(false);
        nbRaysTotal = instrumentSamplingPoints * result.objectSamplePoints.Length;
        raycastCommands = new NativeArray<RaycastCommand>(nbRaysTotal, Allocator.Persistent);
        raycastResults = new NativeArray<RaycastHit>(nbRaysTotal, Allocator.Persistent);
        objectSamplePoints = new NativeArray<ObjectSamplePoint>(result.objectSamplePoints, Allocator.Persistent);
        raycastResultsAvailable = false;

        if (debug)
        {
            UpdateObjectPointsMesh();
        }

        raycastObject.SetTexture(result.textureColors);

        RaycastJob raycastJob = new RaycastJob
        {
            instrumentSamplingPoints = instrumentSamplingPoints,
            objectSamplePoints = objectSamplePoints,
            instrumentSamplePoints = instrumentSamplePoints,
            raycastCommands = raycastCommands,
            raycastCommandParams = raycastCommandParams,
            debug = debug
        };

        // Not completed here: Update() picks up the results once the jobs are done
        JobHandle commandsHandle = raycastJob.Schedule(nbRaysTotal, 64);
        raycastJobHandle = RaycastCommand.ScheduleBatch(raycastCommands, raycastResults, 512, 1, commandsHandle);
        JobHandle.ScheduleBatchedJobs();
        raycastJobPending = true;
    }

    // Raycast jobs done: compute and display the instrument reachability (main thread)
    private void CompleteRaycastJob(bool applyResults)
    {
        raycastJobHandle.Complete();
        raycastJobPending = false;
        raycastResultsAvailable = true;
        if (!applyResults || !isActive)
        {
            return;
        }
        UpdateInstrumentReachability();
        stopwatch.Stop();
        Debug.Log("Computation time : " + stopwatch.ElapsedMilliseconds + " ms");
    }

    private void UpdateInstrumentReachability()
    {
        if (!raycastResultsAvailable)
        {
            return;
        }
        RaycastHelper.ComputeInstrumentReachability(ref instrumentSamplePoints, raycastResults, objectSamplePoints, reachabilityPercentage);
        TextureColoringHelper.UpdateParticleSystem(instrumentSamplePoints, instrumentPointsParticleSystem, particleSize);

        if (displayInstrumentCone)
        {
            instrumentCone.GetComponent<Renderer>().enabled = true;
            // Check tip
            float exactLocalTipZ = InstrumentHelper.GetLocalTipZ(instrument);

            InstrumentHelper.UpdateConeReachability(
                instrumentCone,
                instrument,
                exactLocalTipZ,
                instrumentBounds.size.z,
                instrumentSamplePoints,
                rotationAngle
            );

        }
        if (displayInstrumentObject)
        {
            instrumentRenderer.enabled = true;
        }
    }

    private void ComputeInstrumentPoints(bool reduceSampledPoints = false)
    {
        sampledInstrumentPoints = InstrumentHelper.ComputeInstrumentPoints(instrumentSamplingMethod, initialInstrumentSampledPoints, ref reducedSampledPoints,
        ref instrumentSamplingPoints, instrumentBounds, rotationAngle, coneSamplingRotations, instrumentOriginOffset, reduceSampledPoints);
    }

    private void UpdateObjectPointsMesh()
    {
        Vector3[] vertices = new Vector3[objectSamplePoints.Length];
        int[] indices = new int[objectSamplePoints.Length];

        for (int i = 0; i < objectSamplePoints.Length; ++i)
        {
            vertices[i] = objectSamplePoints[i].point;
            indices[i] = i;
        }

        pointsMesh.Clear();
        pointsMesh.vertices = vertices;
        pointsMesh.SetIndices(indices, MeshTopology.Points, 0);
        pointsMeshFilter.mesh = pointsMesh;
    }

    // Job struct to create the rays for the raycasting process
    [BurstCompile]
    private struct RaycastJob : IJobParallelFor
    {
        [ReadOnly] public int instrumentSamplingPoints;
        [ReadOnly] public NativeArray<ObjectSamplePoint> objectSamplePoints;
        [ReadOnly] public NativeArray<InstrumentSamplePoint> instrumentSamplePoints;
        public NativeArray<RaycastCommand> raycastCommands;
        [ReadOnly] public QueryParameters raycastCommandParams;
        [ReadOnly] public bool debug;

        public void Execute(int index)
        {
            int objectSamplePointsCount = objectSamplePoints.Length;
            int i = index / objectSamplePointsCount;
            int j = index % objectSamplePointsCount;

            Vector3 instrumentPoint = instrumentSamplePoints[i].point;
            Vector3 rayOrigin = objectSamplePoints[j].point;
            Vector3 rayDirection = (instrumentPoint - rayOrigin).normalized;

            float distance = Vector3.Distance(instrumentPoint, rayOrigin);
            // no need to go further than the instrument point
            // and we shouldn't, we could hit an object behind the instrument

            if (debug)
            {
                Debug.DrawRay(rayOrigin, instrumentPoint - rayOrigin, Color.red, 1f);
            }
            
            raycastCommands[index] = new RaycastCommand(rayOrigin, rayDirection, raycastCommandParams, distance);
        }
    }
}