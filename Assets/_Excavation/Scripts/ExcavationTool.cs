using UnityEngine;
using UnityEngine.InputSystem;

// Sphere tool on the right controller: removes material while the trigger is held.
// Left Y / X buttons grow / shrink the tool. Left trigger undoes, left stick click redoes a stroke.
// Sits on a sphere mesh whose scale shows the tool size.
public class ExcavationTool : MonoBehaviour
{
    public ExcavationVolume target;
    [Tooltip("Size in the hand; scaling the block does not change it")]
    public float radiusMm = 15f;
    [Tooltip("Tool centre relative to the controller")]
    public Vector3 tipOffset = new Vector3(0f, 0f, 0.06f);
    [Tooltip("Rig object the tool attaches to at start")]
    public string controllerName = "Right Controller";
    public float minRadiusMm = 5f, maxRadiusMm = 100f;
    [Tooltip("Radius change per second while Y / X is held, relative")]
    public float resizeRate = 1f;

    InputAction dig, grow, shrink, undo, redo;

    void Start()
    {
        // XRI activates controller objects only once they are tracked, so search inactive ones too
        var controller = System.Array.Find(
            FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None),
            t => t.name == controllerName);
        if (controller != null)
            transform.SetParent(controller, false);
        else
            Debug.LogWarning($"ExcavationTool: '{controllerName}' not found, tool stays in place");
        transform.localPosition = tipOffset;
        ShowSize();

        dig = new InputAction(binding: "<XRController>{RightHand}/{TriggerButton}");
        dig.AddBinding("<Keyboard>/space");
        dig.Enable();
        grow = new InputAction(binding: "<XRController>{LeftHand}/secondaryButton");
        grow.AddBinding("<Keyboard>/equals");
        grow.Enable();
        shrink = new InputAction(binding: "<XRController>{LeftHand}/primaryButton");
        shrink.AddBinding("<Keyboard>/minus");
        shrink.Enable();
        undo = new InputAction(binding: "<XRController>{LeftHand}/{TriggerButton}");
        undo.AddBinding("<Keyboard>/z");
        undo.performed += _ => target.Undo();
        undo.Enable();
        redo = new InputAction(binding: "<XRController>{LeftHand}/{Primary2DAxisClick}");
        redo.AddBinding("<Keyboard>/y");
        redo.performed += _ => target.Redo();
        redo.Enable();
    }

    void Update()
    {
        float resize = (grow.IsPressed() ? 1f : 0f) - (shrink.IsPressed() ? 1f : 0f);
        if (resize != 0f)
        {
            radiusMm = Mathf.Clamp(radiusMm * Mathf.Exp(resize * resizeRate * Time.deltaTime), minRadiusMm, maxRadiusMm);
            ShowSize();
        }
        if (dig.IsPressed())
            target.Carve(new Pose(transform.position, transform.rotation), radiusMm, "sphere");
        else if (dig.WasReleasedThisFrame())
            target.EndStroke();
    }

    void ShowSize() => transform.localScale = Vector3.one * (radiusMm * 0.002f); // unit sphere, mm radius to m diameter

    void OnDestroy()
    {
        dig?.Dispose();
        grow?.Dispose();
        shrink?.Dispose();
        undo?.Dispose();
        redo?.Dispose();
    }
}
