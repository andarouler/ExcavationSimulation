using MingRay;
using UnityEngine;

// Spawns a direct volume rendering of the dataset as a child of this transform on start.
public class VolumeLoader : MonoBehaviour
{
    public VolumeDataset dataset;

    void Start()
    {
        VolumeRenderedObject volume = VolumeObjectFactory.CreateObject(dataset);
        volume.transform.SetParent(transform, false);
    }
}
