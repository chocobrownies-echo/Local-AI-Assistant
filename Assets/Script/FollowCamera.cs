using UnityEngine;

public class FollowCamera : MonoBehaviour
{
    public Transform target;
    public Vector3 offset = new Vector3(0f, 3f, -7f);
    public float positionSmooth = 6f;
    public float rotationSmooth = 4f;

    void LateUpdate()
    {
        if (target == null) return;

        Vector3 wanted = target.TransformPoint(offset);
        transform.position = Vector3.Lerp(transform.position, wanted, positionSmooth * Time.deltaTime);

        Quaternion look = Quaternion.LookRotation(target.position + Vector3.up - transform.position);
        transform.rotation = Quaternion.Slerp(transform.rotation, look, rotationSmooth * Time.deltaTime);
    }
}