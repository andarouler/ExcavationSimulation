using System;
using UnityEngine;

// One line of the session log. Fields are written as JSON, see ExcavationLog.
[Serializable]
public class ExcavationEvent
{
    public string type;  // session, stroke, undo, redo
    public float time;   // seconds since the session started
    public int step;     // timeline position after the event
    public Pose head;    // world space

    public virtual bool Complete => true;
}

[Serializable]
public class SessionEvent : ExcavationEvent
{
    public string startedUtc;
    public string dataset;
    public Vector3Int voxels;
    public Vector3 voxelMm; // at scale 1
}

[Serializable]
public struct ToolState
{
    public Pose tool;        // world space, at the tool's tip
    public float radiusMm;   // in the hand; divide by blockScale for the size relative to the find
    public Pose block;       // world space
    public float blockScale; // 1 = physical size
}

// Counts arrive a few frames late from the GPU, so they grow while digging and settle shortly after release
[Serializable]
public class StrokeEvent : ExcavationEvent
{
    public string tool;
    public float duration;
    public ToolState start, end; // first and last contact with the block
    public uint removedVoxels;   // all material, without air
    public uint findVoxels;      // damage
    public uint transitionVoxels;
    public Vector3 damageCentreVoxel; // centroid of the removed find voxels, only valid if findVoxels > 0
    public bool countsValid = true;

    [NonSerialized] public bool ended;
    [NonSerialized] public int pendingReadbacks;
    public override bool Complete => ended && pendingReadbacks == 0;
}
