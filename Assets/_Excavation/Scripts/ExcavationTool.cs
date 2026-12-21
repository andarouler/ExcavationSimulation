using UnityEngine;
using UnityEngine.InputSystem;

// Sphere tool on the right controller: removes material while the trigger is held.
// Sits on a sphere mesh whose scale shows the tool size.
public class ExcavationTool : MonoBehaviour
{
    public ExcavationVolume target;
    public float radius = 0.015f;
    [Tooltip("Tool centre relative to the controller")]
    public Vector3 tipOffset = new Vector3(0f, 0f, 0.06f);
    [Tooltip("Rig object the tool attaches to at start")]
    public string controllerName = "Right Controller";

    InputAction dig;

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
        transform.localScale = Vector3.one * radius * 2f;

        dig = new InputAction(binding: "<XRController>{RightHand}/{TriggerButton}");
        dig.AddBinding("<Keyboard>/space");
        dig.Enable();
    }

    void Update()
    {
        if (dig.IsPressed())
            target.Carve(transform.position, radius);
    }

    void OnDestroy() => dig?.Dispose();
}
