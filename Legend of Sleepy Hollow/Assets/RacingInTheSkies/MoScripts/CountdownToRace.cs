using UnityEngine;

public class CountdownToRace : MonoBehaviour
{
    [SerializeField] float timeLeft = 5;
    [SerializeField] AudioSource countdown;
    [SerializeField] AudioClip goSound;
    internal float Duration => timeLeft;

    internal void PlayCountdown() => countdown.Play();

    internal void PlayGo()
    {
        countdown.Stop();
        countdown.PlayOneShot(goSound);
    }

    internal void Stop() => countdown.Stop();
}