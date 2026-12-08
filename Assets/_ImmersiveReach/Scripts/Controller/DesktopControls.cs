using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Inputs;

namespace Controller
{
    // Mouse/keyboard fallback for the XR Rig when no headset is active.
    // Hold right mouse button to look around, WASD to move, Q/E to go down/up.
    public class DesktopControls : MonoBehaviour
    {
        public float speed = 1.5f;
        public float mouseSensitivity = 0.15f;
        public float eyeHeight = 1.7f;

        private Transform rig;
        private Transform cameraTransform;
        private float yaw;
        private float pitch;

        public void Initialize(Transform controller)
        {
            cameraTransform = Camera.main.transform;
            rig = cameraTransform.root;

            // Without tracked devices the modality manager would hide the controller holding the instrument
            XRInputModalityManager modalityManager = rig.GetComponentInChildren<XRInputModalityManager>();
            if (modalityManager != null)
            {
                modalityManager.enabled = false;
            }
            // Locomotion (gravity, teleport) would fight with the direct movement below
            Transform locomotion = rig.Find("Locomotion");
            if (locomotion != null)
            {
                locomotion.gameObject.SetActive(false);
            }

            Vector3 cameraPosition = cameraTransform.position;
            cameraTransform.position = new Vector3(cameraPosition.x, rig.position.y + eyeHeight, cameraPosition.z);
            yaw = cameraTransform.eulerAngles.y;

            // The instrument follows the view instead of a tracked controller
            controller.gameObject.SetActive(true);
            controller.SetParent(cameraTransform, false);
            controller.SetLocalPositionAndRotation(GameManager.cameraInstrumentOffset, Quaternion.identity);
        }

        private void Update()
        {
            Mouse mouse = Mouse.current;
            if (mouse != null && mouse.rightButton.isPressed)
            {
                Vector2 delta = mouse.delta.ReadValue() * mouseSensitivity;
                yaw += delta.x;
                pitch = Mathf.Clamp(pitch - delta.y, -89f, 89f);
                cameraTransform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            }

            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
            {
                return;
            }
            Vector3 input = new(Axis(keyboard.dKey, keyboard.aKey), Axis(keyboard.eKey, keyboard.qKey), Axis(keyboard.wKey, keyboard.sKey));
            Vector3 move = cameraTransform.right * input.x + Vector3.up * input.y + cameraTransform.forward * input.z;
            rig.position += Vector3.ClampMagnitude(move, 1f) * speed * Time.deltaTime;
        }

        private static float Axis(UnityEngine.InputSystem.Controls.KeyControl positive, UnityEngine.InputSystem.Controls.KeyControl negative)
        {
            return (positive.isPressed ? 1f : 0f) - (negative.isPressed ? 1f : 0f);
        }
    }
}
