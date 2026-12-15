using Unity.Netcode;
using UnityEngine;

public class SkyboundFinishLine : NetworkBehaviour
{
    private void OnTriggerEnter(Collider other)
    {
        if (other.TryGetComponent(out SkyboundPlayerController player))
            SkyboundGamemanager.Instance?.RegisterFinish(this, player);
    }
}