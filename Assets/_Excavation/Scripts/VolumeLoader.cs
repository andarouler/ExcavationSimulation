using MingRay;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Transformers;
using TransferFunction = MingRay.TransferFunction;

// Spawns a direct volume rendering of the dataset as a child of this transform on start.
// The longest axis spans one unit of this transform; the others keep the dataset's proportions.
public class VolumeLoader : MonoBehaviour
{
    public VolumeDataset dataset;
    [Tooltip("Optional; MingRay's default ramp is used when empty")]
    public TransferFunction transferFunction;
    [Tooltip("Optional; toggled with the right controller's B button or X on the keyboard")]
    public TransferFunction xrayTransferFunction;
    [Tooltip("Gradient-based shading, makes surfaces look solid")]
    public bool lighting = true;
    [Tooltip("Grip grabs, moves and rotates the block; both grips scale it")]
    public bool grabbable = true;

    VolumeRenderedObject volume;
    public VolumeRenderedObject Volume => volume;
    InputAction toggleXray;
    bool xray;

    void Start()
    {
        // Raw imports are always a unit cube; isotropic voxels are assumed (see Tools/testdata/make_block.py)
        dataset.scale = new Vector3(dataset.dimX, dataset.dimY, dataset.dimZ) / Mathf.Max(dataset.dimX, dataset.dimY, dataset.dimZ);
        volume = VolumeObjectFactory.CreateObject(dataset);
        volume.transform.SetParent(transform, false);
        if (transferFunction != null)
            volume.SetTransferFunction(transferFunction);
        volume.SetLightingEnabled(lighting);
        if (grabbable)
            MakeGrabbable();

        if (xrayTransferFunction != null)
        {
            toggleXray = new InputAction(binding: "<XRController>{RightHand}/secondaryButton");
            toggleXray.AddBinding("<Keyboard>/x");
            toggleXray.performed += _ =>
            {
                xray = !xray;
                volume.SetTransferFunction(xray ? xrayTransferFunction : transferFunction);
            };
            toggleXray.Enable();
        }
    }

    void MakeGrabbable()
    {
        // Collider first: the interactable collects child colliders when it is added
        volume.meshRenderer.gameObject.AddComponent<BoxCollider>(); // unit cube = the block
        gameObject.AddComponent<XRGeneralGrabTransformer>().allowTwoHandedScaling = true;
        var grab = gameObject.AddComponent<XRGrabInteractable>();
        grab.selectMode = InteractableSelectMode.Multiple;
        grab.movementType = XRBaseInteractable.MovementType.Instantaneous;
        grab.useDynamicAttach = true; // hold the block where it was grabbed, not at its centre
        grab.throwOnDetach = false;
        var body = GetComponent<Rigidbody>();
        body.isKinematic = true;
        body.useGravity = false;
    }

    void OnDestroy() => toggleXray?.Dispose();
}
