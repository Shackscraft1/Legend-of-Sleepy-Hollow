using UnityEngine;

public class SkyboundCoveyorBelt : MonoBehaviour
{
    [SerializeField] private float velocity = 10f;
    private void OnCollisionStay(Collision collision)
    {
        if (!collision.gameObject.TryGetComponent<CharacterController>(out var controller)) return;
        controller.Move(transform.forward * velocity * Time.fixedDeltaTime);
    }

}

