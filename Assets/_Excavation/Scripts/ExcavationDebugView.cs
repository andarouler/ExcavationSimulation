using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

// Shows the damage to the find above the block, always. The debug view adds stroke counts and tints cut surfaces by
// their distance to the find (red = 0 mm, yellow = 10 mm, green = 20 mm or more).
// It is toggled with a right stick click or D on the keyboard.
[DefaultExecutionOrder(200)] // after ExcavationVolume
[RequireComponent(typeof(ExcavationVolume))]
public class ExcavationDebugView : MonoBehaviour
{
    public bool showDebug;

    ExcavationVolume volume;
    Renderer block;
    TextMeshPro text;
    InputAction toggle;

    void Start()
    {
        volume = GetComponent<ExcavationVolume>();
        block = GetComponent<VolumeLoader>().Volume.meshRenderer;
        text = new GameObject("Excavation Debug Text").AddComponent<TextMeshPro>();
        text.rectTransform.sizeDelta = new Vector2(0.6f, 0.16f);
        text.fontSize = 0.22f;
        text.fontStyle = FontStyles.Bold;
        text.alignment = TextAlignmentOptions.Bottom;

        toggle = new InputAction(binding: "<XRController>{RightHand}/{Primary2DAxisClick}");
        toggle.AddBinding("<Keyboard>/d");
        toggle.performed += _ => showDebug = !showDebug;
        toggle.Enable();
    }

    void LateUpdate()
    {
        block.sharedMaterial.SetFloat("_DistanceTint", showDebug ? 1f : 0f);
        text.gameObject.SetActive(block.gameObject.activeInHierarchy);
        var cam = Camera.main;
        if (cam == null)
            return;

        uint removed = 0, find = 0, transition = 0;
        for (int i = 0; i < volume.CurrentStep; i++)
        {
            removed += volume.Strokes[i].removedVoxels;
            find += volume.Strokes[i].findVoxels;
            transition += volume.Strokes[i].transitionVoxels;
        }
        var last = volume.CurrentStep > 0 ? volume.Strokes[volume.CurrentStep - 1] : new StrokeEvent();
        var mm = volume.VoxelMm;
        string damage = $"Damage: {find * mm.x * mm.y * mm.z:F0} mm³";
        text.text = !showDebug ? damage : $"Step {volume.CurrentStep} / {volume.LastStep}   scale {transform.lossyScale.x:F2}\n" +
                    $"Stroke: {last.removedVoxels} voxels, find {last.findVoxels}, transition {last.transitionVoxels}\n" +
                    $"Total: {removed} voxels, find {find}, transition {transition}\n" +
                    damage;
        text.color = find > 0 ? new Color(0.7f, 0f, 0f) : Color.black;

        var bounds = block.bounds;
        text.transform.position = new Vector3(bounds.center.x, bounds.max.y + 0.18f, bounds.center.z);
        text.transform.rotation = Quaternion.LookRotation(text.transform.position - cam.transform.position);
    }

    void OnDisable()
    {
        if (text != null)
            text.gameObject.SetActive(false); // the benchmark hides the volume, its text lives outside
    }

    void OnDestroy()
    {
        toggle?.Dispose();
        if (text != null)
            Destroy(text.gameObject);
    }
}
