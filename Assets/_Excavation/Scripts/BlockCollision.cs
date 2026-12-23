using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Transformers;

// Keeps the held block out of the table, floor and walls by pushing its target pose back out.
// Runs after the transformer that follows the hands, so the block slides along surfaces.
// Limitation: collides as a full box, carved parts included; use the remaining material once blocks get placed upside down
public class BlockCollision : XRBaseGrabTransformer
{
    const int Iterations = 4; // the block can touch several obstacles at once

    Collider block;
    Collider[] obstacles;

    protected override RegistrationMode registrationMode => RegistrationMode.SingleAndMultiple;

    public void Initialize(Collider block, Transform obstacleRoot)
    {
        this.block = block;
        obstacles = obstacleRoot.GetComponentsInChildren<Collider>();
    }

    public override void Process(XRGrabInteractable grabInteractable, XRInteractionUpdateOrder.UpdatePhase updatePhase, ref Pose targetPose, ref Vector3 localScale)
    {
        // The block sits at the origin of the interactable. PhysX takes its size from the current transform,
        // so while scaling the push lags one frame behind.
        Quaternion toBlock = Quaternion.Inverse(transform.rotation) * block.transform.rotation;
        for (int i = 0; i < Iterations; i++)
        {
            bool moved = false;
            foreach (var obstacle in obstacles)
            {
                if (!Physics.ComputePenetration(
                        block, targetPose.position, targetPose.rotation * toBlock,
                        obstacle, obstacle.transform.position, obstacle.transform.rotation,
                        out Vector3 direction, out float distance))
                    continue;
                targetPose.position += direction * distance;
                moved = true;
            }
            if (!moved)
                return;
        }
    }
}
