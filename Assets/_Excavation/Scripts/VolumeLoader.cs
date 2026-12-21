using MingRay;
using UnityEngine;
using TransferFunction = MingRay.TransferFunction;

// Spawns a direct volume rendering of the dataset as a child of this transform on start.
// The longest axis spans one unit of this transform; the others keep the dataset's proportions.
public class VolumeLoader : MonoBehaviour
{
    public VolumeDataset dataset;
    [Tooltip("Optional; MingRay's default ramp is used when empty")]
    public TransferFunction transferFunction;

    void Start()
    {
        // Raw imports are always a unit cube; isotropic voxels are assumed (see Tools/testdata/make_block.py)
        dataset.scale = new Vector3(dataset.dimX, dataset.dimY, dataset.dimZ) / Mathf.Max(dataset.dimX, dataset.dimY, dataset.dimZ);
        VolumeRenderedObject volume = VolumeObjectFactory.CreateObject(dataset);
        volume.transform.SetParent(transform, false);
        if (transferFunction != null)
            volume.SetTransferFunction(transferFunction);
    }
}
