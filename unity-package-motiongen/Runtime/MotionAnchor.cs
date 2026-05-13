using UnityEngine;
namespace MotionGen;


[ExecuteAlways]
public class MotionAnchor : MonoBehaviour
{
    public string anchorName;
    public Vector3 approachDirection = Vector3.back;
    [HideInInspector] public bool isLlmCreated;

    public Vector3 GetApproachDirectionWorld()
    {
        var localDirection = approachDirection.sqrMagnitude > 0.0001f ? approachDirection.normalized : Vector3.back;
        var worldDirection = transform.TransformDirection(localDirection);
        return worldDirection.sqrMagnitude > 0.0001f ? worldDirection.normalized : transform.forward;
    }

    private void OnValidate()
    {
        if (string.IsNullOrWhiteSpace(anchorName))
            anchorName = gameObject.name;

        if (approachDirection.sqrMagnitude <= 0.0001f)
            approachDirection = Vector3.back;
    }

    private void OnDrawGizmos()
    {
        Gizmos.color = isLlmCreated ? Color.magenta : Color.cyan;
        Gizmos.DrawWireSphere(transform.position, 0.15f);
        Gizmos.DrawRay(transform.position, GetApproachDirectionWorld() * 0.6f);
    }
}