using UnityEngine;

public class SkyboundAnimator : MonoBehaviour
{
    static readonly int Walking = Animator.StringToHash("IsWalking");
    static readonly int Jumping = Animator.StringToHash("IsJumping");
    static readonly int Lunging = Animator.StringToHash("IsLundge");
    Animator _animator;
    SkyboundPlayerController.Motion _last;
    [SerializeField] private SkyboundPlayerController player;
    private void Awake()
    {
        _animator = GetComponent<Animator>();
    }

    void OnEnable() => Apply(player.CurrentMotion);

    void Update()
    {
        if (player.CurrentMotion != _last)
            Apply(player.CurrentMotion);
    }

    void Apply(SkyboundPlayerController.Motion motion)
    {
        _last = motion;
        _animator.SetBool(Walking, motion == SkyboundPlayerController.Motion.Walk);
        _animator.SetBool(Jumping, motion == SkyboundPlayerController.Motion.Jump);
        _animator.SetBool(Lunging, motion == SkyboundPlayerController.Motion.Lunge);
    }
}
